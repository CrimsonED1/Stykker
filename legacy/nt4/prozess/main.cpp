// NT4PROZ.EXE: liest Prozessdaten (Drehzahl, Vorschub, Status ...) an der Maschine und schickt sie
// dauerhaft per HTTP an den Server.
//
// Laeuft auf Windows NT 4.0 (und XP). Nur Win32, DDEML und Winsock, keine C++-Standardbibliothek und
// keine Gleitkommazahlen: Die statische UCRT nutzt dafuer SSE, und das gibt es auf NT 4 nicht.
// Zahlen werden als Text gelesen und fuer das Totband als Festkomma mit drei Nachkommastellen verglichen.
//
// Quelle der Werte:
//   DDE  der NCDDE-Server der Bediensoftware (HMI Advanced / MMC), Dienst und Thema in der INI.
//        Jeder Wert ist ein DDE-Item, z. B. /Channel/Spindle/actSpeed[u1,1].
//   SIM  simulierte Werte, zum Testen ohne Steuerung (VM, Buero).
//
// Ablauf:
//   Lese-Teil (Hauptthread): liest alle n ms alle Werte. Geaenderte Werte (Totband) und alle
//   Vollbild-Sekunden alle Werte kommen als eine Zeile "JJJJMMTThhmmssmmm;Name=Wert;..." in die
//   Pufferdatei auf der Platte.
//   Sende-Teil (eigener Thread): schickt den Puffer stueckweise an POST /nt4/api/data. Erst wenn der
//   Server bestaetigt, rueckt die Sendeposition vor. Faellt Netz oder Server aus, waechst der Puffer
//   (bis MaxPufferMB) und wird spaeter nachgeschickt. Kein Wert geht dabei verloren.
//
// Aufruf:
//   NT4PROZ.EXE              sammeln und senden, ohne Fenster (fuer den Autostart)
//   NT4PROZ.EXE -once        alle Werte einmal lesen und anzeigen
//   NT4PROZ.EXE -probe       DDE-Server und -Themen auf diesem Rechner suchen, Bericht NT4PROZ-SUCHE.TXT
//   NT4PROZ.EXE -stop        laufenden Sammler beenden
// Einstellungen stehen in NT4PROZ.INI neben der EXE (Vorlage: NT4PROZ.example.ini).

#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <windows.h>
#include <ddeml.h>

#define MAX_ITEMS     64
#define NAME_CAP      41
#define ITEM_CAP      160
#define VALUE_CAP     121
#define LINE_CAP      (MAX_ITEMS * (NAME_CAP + VALUE_CAP + 2) + 64)
#define CHUNK_MAX     32768
#define REPLY_LIMIT   (64 * 1024)
#define LOG_MAX_BYTES (512 * 1024)

static const char kVersion[] = "0.1";
static const char kStopEvent[] = "StykkerNt4ProzStop";
static const char kRunMutex[] = "StykkerNt4ProzLauf";

// ---------------------------------------------------------------------------------------------
// Kleine Helfer ohne CRT

static void StrCopy(char* dst, int cap, const char* src)
{
    lstrcpynA(dst, src, cap);
}

static void StrCat(char* dst, int cap, const char* src)
{
    int n = lstrlenA(dst);
    if (n < cap - 1)
        lstrcpynA(dst + n, src, cap - n);
}

static char LowerAscii(char c)
{
    return (c >= 'A' && c <= 'Z') ? (char)(c - 'A' + 'a') : c;
}

static bool StartsWithI(const char* text, const char* prefix)
{
    for (; *prefix; ++text, ++prefix)
        if (LowerAscii(*text) != LowerAscii(*prefix))
            return false;
    return true;
}

// Sucht needle in text, ohne Gross/Klein zu beachten.
static bool ContainsI(const char* text, const char* needle)
{
    for (; *text; ++text)
        if (StartsWithI(text, needle))
            return true;
    return false;
}

static const char* SkipSpaces(const char* p)
{
    while (*p == ' ' || *p == '\t')
        ++p;
    return p;
}

static DWORD ParseDec(const char* p, bool* ok)
{
    DWORD v = 0;
    bool any = false;
    for (; *p >= '0' && *p <= '9'; ++p)
    {
        v = v * 10 + (DWORD)(*p - '0');
        any = true;
    }
    if (ok)
        *ok = any;
    return v;
}

// Zahl als Festkomma mit drei Nachkommastellen ("1523.4" -> 1523400). Weitere Stellen werden
// abgeschnitten. Liefert false fuer alles, was keine einfache Dezimalzahl ist (Text, Exponent).
static bool ParseFixed(const char* s, __int64* out)
{
    s = SkipSpaces(s);
    bool neg = false;
    if (*s == '-' || *s == '+')
        neg = *s++ == '-';
    __int64 v = 0;
    int digits = 0, frac = -1;
    for (;; ++s)
    {
        if (*s >= '0' && *s <= '9')
        {
            if (frac < 3)
            {
                if (v > 0x7FFFFFFFFFFFLL)
                    return false;
                v = v * 10 + (*s - '0');
                if (frac >= 0)
                    ++frac;
            }
            ++digits;
        }
        else if (*s == '.' && frac < 0)
            frac = 0;
        else
            break;
    }
    s = SkipSpaces(s);
    if (*s || digits == 0)
        return false;
    if (frac < 0)
        frac = 0;
    for (; frac < 3; ++frac)
        v *= 10;
    *out = neg ? -v : v;
    return true;
}

// Namen wie auf dem Server: Buchstaben, Ziffern, _ . -, hoechstens 40 Zeichen.
// Namen mit _ am Anfang sind fuer Meldungen des Sammlers reserviert (_start, _dde, _verloren).
static bool IsValidName(const char* name)
{
    int n = lstrlenA(name);
    if (n < 1 || n > NAME_CAP - 1 || name[0] == '_')
        return false;
    for (int i = 0; i < n; ++i)
    {
        char c = name[i];
        if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '.' ||
              c == '-'))
            return false;
    }
    return true;
}

// Wert fuer die Zeile aufbereiten: nur druckbares ASCII, ; und = werden zu _, Leerzeichen am Rand weg.
static void CleanValue(const char* src, int srcLen, char* dst)
{
    int n = 0;
    for (int i = 0; i < srcLen && src[i] && n < VALUE_CAP - 1; ++i)
    {
        char c = src[i];
        if (c == ';' || c == '=')
            c = '_';
        else if (c < ' ' || c > '~')
            c = ' ';
        dst[n++] = c;
    }
    while (n > 0 && dst[n - 1] == ' ')
        --n;
    dst[n] = 0;
    int lead = 0;
    while (dst[lead] == ' ')
        ++lead;
    if (lead)
        lstrcpyA(dst, dst + lead);
}

static void Stamp(char* out)
{
    SYSTEMTIME st;
    GetLocalTime(&st);
    wsprintfA(out, "%04d%02d%02d%02d%02d%02d", st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond);
}

// Zeitstempel fuer Messzeilen, mit Millisekunden: JJJJMMTThhmmssmmm
static void StampMs(char* out)
{
    SYSTEMTIME st;
    GetLocalTime(&st);
    wsprintfA(out, "%04d%02d%02d%02d%02d%02d%03d", st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond,
              st.wMilliseconds);
}

// Zeitabstand in ms, auch ueber den Ueberlauf von GetTickCount (49 Tage) hinweg.
static int TickDiff(DWORD later, DWORD earlier)
{
    return (int)(later - earlier);
}

// ---------------------------------------------------------------------------------------------
// Einstellungen aus NT4PROZ.INI

struct Item
{
    char    name[NAME_CAP];
    char    item[ITEM_CAP];
    bool    hasDead;
    __int64 dead;        // Totband als Festkomma
    char    sent[VALUE_CAP];
    bool    sentValid;
    HSZ     hsz;
};

struct Config
{
    char  dir[MAX_PATH];
    char  ini[MAX_PATH];
    char  host[128];
    int   port;
    char  machine[40];
    char  token[128];
    bool  sim;
    char  service[64];
    char  topic[64];
    int   readMs;
    int   sendSec;
    int   fullSec;
    char  buffer[MAX_PATH];
    char  pos[MAX_PATH];
    DWORD maxBytes;
    char  logFile[MAX_PATH];
};

static Config g_cfg;
static Item   g_items[MAX_ITEMS];
static int    g_itemCount;
static char   g_configErrors[1024];

static int Clamp(int v, int lo, int hi)
{
    return v < lo ? lo : v > hi ? hi : v;
}

static void AddConfigError(const char* text)
{
    StrCat(g_configErrors, sizeof(g_configErrors), text);
    StrCat(g_configErrors, sizeof(g_configErrors), "\r\n");
}

// [Werte] Name=Item oder Name=Item|Totband
static void LoadItems()
{
    static char section[32768];
    DWORD n = GetPrivateProfileSectionA("Werte", section, sizeof(section), g_cfg.ini);
    g_itemCount = 0;
    for (char* line = section; n && *line; line += lstrlenA(line) + 1)
    {
        const char* p = SkipSpaces(line);
        if (*p == ';' || *p == '#' || *p == 0)
            continue;
        char* eq = line;
        while (*eq && *eq != '=')
            ++eq;
        if (!*eq)
            continue;
        *eq = 0;
        char name[NAME_CAP + 8];
        StrCopy(name, sizeof(name), SkipSpaces(line));
        for (int i = lstrlenA(name) - 1; i >= 0 && (name[i] == ' ' || name[i] == '\t'); --i)
            name[i] = 0;
        char* value = (char*)SkipSpaces(eq + 1);
        *eq = '=';

        char msg[300];
        if (!IsValidName(name))
        {
            wsprintfA(msg, "[Werte] ungueltiger Name \"%s\" (Buchstaben, Ziffern, _ . -, kein _ am Anfang)", name);
            AddConfigError(msg);
            continue;
        }
        if (g_itemCount >= MAX_ITEMS)
        {
            AddConfigError("[Werte] mehr als 64 Werte, der Rest wird ignoriert");
            break;
        }
        Item* it = &g_items[g_itemCount];
        ZeroMemory(it, sizeof(*it));
        StrCopy(it->name, NAME_CAP, name);
        char* bar = value;
        while (*bar && *bar != '|')
            ++bar;
        if (*bar == '|')
        {
            *bar = 0;
            it->hasDead = ParseFixed(bar + 1, &it->dead) && it->dead >= 0;
            if (!it->hasDead)
            {
                wsprintfA(msg, "[Werte] %s: Totband \"%s\" ist keine Zahl", name, bar + 1);
                AddConfigError(msg);
            }
        }
        StrCopy(it->item, ITEM_CAP, value);
        for (int i = lstrlenA(it->item) - 1; i >= 0 && (it->item[i] == ' ' || it->item[i] == '\t'); --i)
            it->item[i] = 0;
        if (!it->item[0])
        {
            wsprintfA(msg, "[Werte] %s: kein Item angegeben", name);
            AddConfigError(msg);
            continue;
        }
        ++g_itemCount;
    }
}

static void LoadConfig()
{
    GetModuleFileNameA(NULL, g_cfg.dir, MAX_PATH);
    char* slash = NULL;
    for (char* p = g_cfg.dir; *p; ++p)
        if (*p == '\\')
            slash = p;
    if (slash)
        slash[1] = 0;
    StrCopy(g_cfg.ini, MAX_PATH, g_cfg.dir);
    StrCat(g_cfg.ini, MAX_PATH, "NT4PROZ.INI");

    char art[16];
    GetPrivateProfileStringA("Server", "Host", "127.0.0.1", g_cfg.host, sizeof(g_cfg.host), g_cfg.ini);
    g_cfg.port = (int)GetPrivateProfileIntA("Server", "Port", 5080, g_cfg.ini);
    GetPrivateProfileStringA("Maschine", "Name", "", g_cfg.machine, sizeof(g_cfg.machine), g_cfg.ini);
    GetPrivateProfileStringA("Maschine", "Schluessel", "", g_cfg.token, sizeof(g_cfg.token), g_cfg.ini);
    GetPrivateProfileStringA("Quelle", "Art", "DDE", art, sizeof(art), g_cfg.ini);
    g_cfg.sim = lstrcmpiA(art, "SIM") == 0;
    GetPrivateProfileStringA("Quelle", "Dienst", "ncdde", g_cfg.service, sizeof(g_cfg.service), g_cfg.ini);
    GetPrivateProfileStringA("Quelle", "Thema", "ncu", g_cfg.topic, sizeof(g_cfg.topic), g_cfg.ini);
    g_cfg.readMs = Clamp((int)GetPrivateProfileIntA("Takt", "Lesen", 1000, g_cfg.ini), 100, 60000);
    g_cfg.sendSec = Clamp((int)GetPrivateProfileIntA("Takt", "Senden", 5, g_cfg.ini), 1, 3600);
    g_cfg.fullSec = Clamp((int)GetPrivateProfileIntA("Takt", "Vollbild", 60, g_cfg.ini), 5, 86400);
    GetPrivateProfileStringA("Ablage", "Puffer", "C:\\PROZESS\\PUFFER.DAT", g_cfg.buffer, sizeof(g_cfg.buffer), g_cfg.ini);
    g_cfg.maxBytes = (DWORD)Clamp((int)GetPrivateProfileIntA("Ablage", "MaxPufferMB", 20, g_cfg.ini), 1, 500) * 1024 * 1024;
    GetPrivateProfileStringA("Ablage", "Protokoll", "C:\\PROZESS\\NT4PROZ.LOG", g_cfg.logFile, sizeof(g_cfg.logFile), g_cfg.ini);
    StrCopy(g_cfg.pos, MAX_PATH, g_cfg.buffer);
    StrCat(g_cfg.pos, MAX_PATH, ".POS");

    if (!g_cfg.machine[0])
        AddConfigError("[Maschine] Name fehlt");
    LoadItems();
    if (g_itemCount == 0)
        AddConfigError("[Werte] keine gueltigen Werte eingetragen");
}

// ---------------------------------------------------------------------------------------------
// Dateisystem und Protokoll

static bool EnsureDir(const char* dir)
{
    char path[MAX_PATH];
    StrCopy(path, MAX_PATH, dir);
    int n = lstrlenA(path);
    for (int i = 3; i <= n; ++i)
    {
        if (path[i] == '\\' || path[i] == 0)
        {
            char keep = path[i];
            path[i] = 0;
            if (!CreateDirectoryA(path, NULL) && GetLastError() != ERROR_ALREADY_EXISTS)
            {
                DWORD attr = GetFileAttributesA(path);
                if (attr == 0xFFFFFFFF || !(attr & FILE_ATTRIBUTE_DIRECTORY))
                    return false;
            }
            path[i] = keep;
        }
    }
    return true;
}

static bool EnsureParentDir(const char* file)
{
    char dir[MAX_PATH];
    StrCopy(dir, MAX_PATH, file);
    for (int i = lstrlenA(dir) - 1; i > 2; --i)
        if (dir[i] == '\\')
        {
            dir[i] = 0;
            return EnsureDir(dir);
        }
    return true;
}

static CRITICAL_SECTION g_logLock;

static void LogLocal(const char* text)
{
    SYSTEMTIME st;
    GetLocalTime(&st);
    char line[700];
    wsprintfA(line, "%04d-%02d-%02d %02d:%02d:%02d %s\r\n", st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute,
              st.wSecond, text);

    EnterCriticalSection(&g_logLock);
    EnsureParentDir(g_cfg.logFile);
    HANDLE h = CreateFileA(g_cfg.logFile, GENERIC_WRITE, FILE_SHARE_READ, NULL, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (h != INVALID_HANDLE_VALUE)
    {
        DWORD size = GetFileSize(h, NULL);
        if (size != 0xFFFFFFFF && size > LOG_MAX_BYTES)
        {
            // Protokoll begrenzen: alte Haelfte als .OLD behalten.
            CloseHandle(h);
            char old[MAX_PATH];
            StrCopy(old, MAX_PATH, g_cfg.logFile);
            StrCat(old, MAX_PATH, ".OLD");
            MoveFileExA(g_cfg.logFile, old, MOVEFILE_REPLACE_EXISTING);
            h = CreateFileA(g_cfg.logFile, GENERIC_WRITE, FILE_SHARE_READ, NULL, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
        }
    }
    if (h != INVALID_HANDLE_VALUE)
    {
        SetFilePointer(h, 0, NULL, FILE_END);
        DWORD written;
        WriteFile(h, line, (DWORD)lstrlenA(line), &written, NULL);
        CloseHandle(h);
    }
    LeaveCriticalSection(&g_logLock);
}

// ---------------------------------------------------------------------------------------------
// Ausgabe fuer -once und -probe: stdout, wenn umgeleitet, sonst am Ende als Meldungsfenster

struct MemBuf
{
    char* data;
    DWORD len;
    DWORD cap;
};

static bool MemAppend(MemBuf* m, const char* data, DWORD len, DWORD limit)
{
    if (m->len + len + 1 > limit)
        return false;
    if (m->len + len + 1 > m->cap)
    {
        DWORD cap = m->cap ? m->cap : 4096;
        while (cap < m->len + len + 1)
            cap *= 2;
        char* p = m->data ? (char*)HeapReAlloc(GetProcessHeap(), 0, m->data, cap)
                          : (char*)HeapAlloc(GetProcessHeap(), 0, cap);
        if (!p)
            return false;
        m->data = p;
        m->cap = cap;
    }
    CopyMemory(m->data + m->len, data, len);
    m->len += len;
    m->data[m->len] = 0;
    return true;
}

static void MemFree(MemBuf* m)
{
    if (m->data)
        HeapFree(GetProcessHeap(), 0, m->data);
    ZeroMemory(m, sizeof(*m));
}

static MemBuf g_out;

static void Out(const char* text)
{
    MemAppend(&g_out, text, (DWORD)lstrlenA(text), 4 * 1024 * 1024);
}

static void FlushOut(const char* title)
{
    HANDLE h = GetStdHandle(STD_OUTPUT_HANDLE);
    if (h != NULL && h != INVALID_HANDLE_VALUE)
    {
        DWORD written;
        if (g_out.len)
            WriteFile(h, g_out.data, g_out.len, &written, NULL);
    }
    else if (g_out.len)
    {
        if (g_out.len > 3000)
        {
            g_out.data[3000] = 0;
            Out("\r\n...");
        }
        MessageBoxA(NULL, g_out.data, title, MB_OK | MB_ICONINFORMATION);
    }
    MemFree(&g_out);
}

// ---------------------------------------------------------------------------------------------
// HTTP/1.0 ueber Winsock (wie NT4DNC)

struct HttpResult
{
    int   status;
    char  error[256];
};

static bool SendAll(SOCKET s, const char* data, int len)
{
    while (len > 0)
    {
        int n = send(s, data, len, 0);
        if (n <= 0)
            return false;
        data += n;
        len -= n;
    }
    return true;
}

// Fuehrt eine Anfrage aus und sammelt den Antwortkoerper in reply.
static bool HttpRequest(const char* method, const char* path, const char* extraHeaders, const char* body, DWORD bodyLen,
                        MemBuf* reply, HttpResult* r)
{
    ZeroMemory(r, sizeof(*r));

    sockaddr_in addr;
    ZeroMemory(&addr, sizeof(addr));
    addr.sin_family = AF_INET;
    addr.sin_port = htons((u_short)g_cfg.port);
    addr.sin_addr.s_addr = inet_addr(g_cfg.host);
    if (addr.sin_addr.s_addr == INADDR_NONE)
    {
        hostent* he = gethostbyname(g_cfg.host);
        if (!he)
        {
            wsprintfA(r->error, "Server %s nicht gefunden", g_cfg.host);
            return false;
        }
        CopyMemory(&addr.sin_addr, he->h_addr_list[0], sizeof(addr.sin_addr));
    }

    SOCKET s = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (s == INVALID_SOCKET)
    {
        StrCopy(r->error, sizeof(r->error), "socket() fehlgeschlagen");
        return false;
    }
    int timeoutMs = 15000;
    setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, (const char*)&timeoutMs, sizeof(timeoutMs));

    if (connect(s, (sockaddr*)&addr, sizeof(addr)) != 0)
    {
        wsprintfA(r->error, "Keine Verbindung zu %s:%d", g_cfg.host, g_cfg.port);
        closesocket(s);
        return false;
    }

    char req[1400];
    wsprintfA(req,
              "%s %s HTTP/1.0\r\n"
              "Host: %s:%d\r\n"
              "User-Agent: StykkerNt4Proz/%s\r\n"
              "X-Nt4-Machine: %s\r\n"
              "X-Nt4-Token: %s\r\n"
              "Connection: close\r\n",
              method, path, g_cfg.host, g_cfg.port, kVersion, g_cfg.machine, g_cfg.token);
    if (extraHeaders)
        StrCat(req, sizeof(req), extraHeaders);
    if (body)
    {
        char extra[96];
        wsprintfA(extra, "Content-Type: text/plain\r\nContent-Length: %lu\r\n", bodyLen);
        StrCat(req, sizeof(req), extra);
    }
    StrCat(req, sizeof(req), "\r\n");

    if (!SendAll(s, req, lstrlenA(req)) || (body && bodyLen && !SendAll(s, body, (int)bodyLen)))
    {
        StrCopy(r->error, sizeof(r->error), "Senden an den Server fehlgeschlagen");
        closesocket(s);
        return false;
    }

    MemBuf all = {};
    bool   ok = true;
    char   buf[4096];
    for (;;)
    {
        int n = recv(s, buf, sizeof(buf), 0);
        if (n == SOCKET_ERROR)
        {
            StrCopy(r->error, sizeof(r->error), "Server antwortet nicht (Zeitueberschreitung)");
            ok = false;
            break;
        }
        if (n == 0)
            break;
        if (!MemAppend(&all, buf, (DWORD)n, REPLY_LIMIT))
        {
            StrCopy(r->error, sizeof(r->error), "Antwort zu gross");
            ok = false;
            break;
        }
    }
    closesocket(s);

    if (ok)
    {
        char* split = NULL;
        for (DWORD i = 0; all.data && i + 3 < all.len; ++i)
            if (all.data[i] == '\r' && all.data[i + 1] == '\n' && all.data[i + 2] == '\r' && all.data[i + 3] == '\n')
            {
                split = all.data + i;
                break;
            }
        if (!split)
        {
            StrCopy(r->error, sizeof(r->error), "Ungueltige Antwort vom Server");
            ok = false;
        }
        else
        {
            const char* p = all.data;
            while (*p && *p != ' ')
                ++p;
            r->status = (int)ParseDec(SkipSpaces(p), NULL);
            const char* bodyStart = split + 4;
            MemAppend(reply, bodyStart, all.len - (DWORD)(bodyStart - all.data), REPLY_LIMIT);
        }
    }
    MemFree(&all);
    return ok;
}

// Erste Zeile des Antwortkoerpers.
static void FirstLine(const MemBuf* m, char* out, int cap)
{
    int i = 0;
    while (m->data && m->data[i] && m->data[i] != '\r' && m->data[i] != '\n' && i < cap - 1)
    {
        out[i] = m->data[i];
        ++i;
    }
    out[i] = 0;
}

// ---------------------------------------------------------------------------------------------
// Pufferdatei
//
// PUFFER.DAT  Zeilen in Erfassungsreihenfolge, wird nur angehaengt.
// PUFFER.DAT.POS  "<PufferId> <Sendeposition>": alles vor der Position hat der Server bestaetigt.
// Ist alles gesendet, wird der Puffer geleert und bekommt eine neue Id. So erkennt der Server,
// welche Bytes er schon hat, wenn eine Bestaetigung unterwegs verloren ging.

static CRITICAL_SECTION g_bufLock;
static char             g_bufId[12];
static DWORD            g_sendPos;
static DWORD            g_lost; // Zeilen, die wegen vollem Puffer nicht gespeichert wurden

static void NewBufferId()
{
    FILETIME ft;
    GetSystemTimeAsFileTime(&ft);
    wsprintfA(g_bufId, "%08lX", ft.dwLowDateTime ^ (GetTickCount() << 7) ^ GetCurrentProcessId());
}

static void SavePos()
{
    char text[64], temp[MAX_PATH];
    wsprintfA(text, "%s %lu\r\n", g_bufId, g_sendPos);
    StrCopy(temp, MAX_PATH, g_cfg.pos);
    StrCat(temp, MAX_PATH, ".TMP");
    HANDLE h = CreateFileA(temp, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (h == INVALID_HANDLE_VALUE)
        return;
    DWORD written;
    WriteFile(h, text, (DWORD)lstrlenA(text), &written, NULL);
    FlushFileBuffers(h);
    CloseHandle(h);
    MoveFileExA(temp, g_cfg.pos, MOVEFILE_REPLACE_EXISTING);
}

static DWORD BufferSize()
{
    HANDLE h = CreateFileA(g_cfg.buffer, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING,
                           FILE_ATTRIBUTE_NORMAL, NULL);
    if (h == INVALID_HANDLE_VALUE)
        return 0;
    DWORD size = GetFileSize(h, NULL);
    CloseHandle(h);
    return size == 0xFFFFFFFF ? 0 : size;
}

static void LoadPos()
{
    EnsureParentDir(g_cfg.buffer);
    g_bufId[0] = 0;
    g_sendPos = 0;
    char text[64] = "";
    HANDLE h = CreateFileA(g_cfg.pos, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    if (h != INVALID_HANDLE_VALUE)
    {
        DWORD got = 0;
        ReadFile(h, text, sizeof(text) - 1, &got, NULL);
        text[got] = 0;
        CloseHandle(h);
        int i = 0;
        while (i < 11 && ((text[i] >= '0' && text[i] <= '9') || (text[i] >= 'A' && text[i] <= 'F')))
        {
            g_bufId[i] = text[i];
            ++i;
        }
        g_bufId[i] = 0;
        if (text[i] == ' ')
            g_sendPos = ParseDec(text + i + 1, NULL);
    }
    DWORD size = BufferSize();
    if (!g_bufId[0] || g_sendPos > size)
    {
        // Keine oder kaputte Position: alles Vorhandene unter neuer Id noch einmal senden.
        NewBufferId();
        g_sendPos = 0;
        SavePos();
    }
}

static bool AppendRaw(HANDLE h, const char* text)
{
    DWORD len = (DWORD)lstrlenA(text), written = 0;
    return WriteFile(h, text, len, &written, NULL) && written == len;
}

// Haengt eine fertige Zeile (mit \r\n) an den Puffer an.
static void BufferAppend(const char* line)
{
    EnterCriticalSection(&g_bufLock);
    HANDLE h = CreateFileA(g_cfg.buffer, GENERIC_WRITE, FILE_SHARE_READ, NULL, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (h == INVALID_HANDLE_VALUE)
    {
        ++g_lost;
        LeaveCriticalSection(&g_bufLock);
        return;
    }
    DWORD size = GetFileSize(h, NULL);
    if (size == 0xFFFFFFFF || size + (DWORD)lstrlenA(line) + 64 > g_cfg.maxBytes)
    {
        if (g_lost == 0)
            LogLocal("Puffer voll, neue Werte werden verworfen, bis der Server wieder erreichbar ist");
        ++g_lost;
    }
    else
    {
        SetFilePointer(h, 0, NULL, FILE_END);
        if (g_lost)
        {
            char note[64], stamp[20];
            StampMs(stamp);
            wsprintfA(note, "%s;_verloren=%lu\r\n", stamp, g_lost);
            if (AppendRaw(h, note))
                g_lost = 0;
        }
        if (!AppendRaw(h, line))
            ++g_lost;
    }
    CloseHandle(h);
    LeaveCriticalSection(&g_bufLock);
}

enum SendState
{
    SendIdle,  // nichts mehr zu senden
    SendMore,  // gesendet, es liegt noch mehr im Puffer
    SendFailed,
};

static char g_sendError[300];

// Schickt das naechste Stueck des Puffers. Nur ganze Zeilen, hoechstens CHUNK_MAX Byte.
static SendState SendChunk()
{
    static char chunk[CHUNK_MAX];
    DWORD start, len = 0;

    EnterCriticalSection(&g_bufLock);
    DWORD size = BufferSize();
    if (g_sendPos > size)
    {
        NewBufferId();
        g_sendPos = 0;
        SavePos();
    }
    if (g_sendPos == size)
    {
        if (size > 0)
        {
            // Alles bestaetigt: Puffer leeren, dann neue Id. In dieser Reihenfolge, damit nach einem
            // Absturz dazwischen nie alte Daten unter einer neuen Id noch einmal gesendet werden.
            HANDLE h = CreateFileA(g_cfg.buffer, GENERIC_WRITE, FILE_SHARE_READ, NULL, OPEN_EXISTING,
                                   FILE_ATTRIBUTE_NORMAL, NULL);
            if (h != INVALID_HANDLE_VALUE)
            {
                SetFilePointer(h, 0, NULL, FILE_BEGIN);
                SetEndOfFile(h);
                CloseHandle(h);
                NewBufferId();
                g_sendPos = 0;
                SavePos();
            }
        }
        LeaveCriticalSection(&g_bufLock);
        return SendIdle;
    }
    start = g_sendPos;
    HANDLE h = CreateFileA(g_cfg.buffer, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING,
                           FILE_ATTRIBUTE_NORMAL, NULL);
    if (h != INVALID_HANDLE_VALUE)
    {
        SetFilePointer(h, (LONG)start, NULL, FILE_BEGIN);
        DWORD want = size - start < CHUNK_MAX ? size - start : CHUNK_MAX;
        ReadFile(h, chunk, want, &len, NULL);
        CloseHandle(h);
    }
    char bufId[12];
    StrCopy(bufId, sizeof(bufId), g_bufId);
    LeaveCriticalSection(&g_bufLock);

    // Nur bis zum letzten Zeilenende senden.
    while (len > 0 && chunk[len - 1] != '\n')
        --len;
    if (len == 0)
    {
        StrCopy(g_sendError, sizeof(g_sendError), "Pufferzeile ohne Zeilenende oder Puffer nicht lesbar");
        return SendFailed;
    }

    char headers[200], stamp[16];
    Stamp(stamp);
    wsprintfA(headers, "X-Nt4-Clock: %s\r\nX-Nt4-Buffer: %s\r\nX-Nt4-Offset: %lu\r\n", stamp, bufId, start);
    MemBuf     reply = {};
    HttpResult r;
    bool       got = HttpRequest("POST", "/nt4/api/data", headers, chunk, len, &reply, &r);
    char       first[200];
    FirstLine(&reply, first, sizeof(first));
    MemFree(&reply);
    if (!got)
    {
        StrCopy(g_sendError, sizeof(g_sendError), r.error);
        return SendFailed;
    }
    if (r.status != 200 || !StartsWithI(first, "OK "))
    {
        wsprintfA(g_sendError, "Server meldet %d %s", r.status, first);
        return SendFailed;
    }
    DWORD end = ParseDec(first + 3, NULL);
    if (end != start + len)
    {
        wsprintfA(g_sendError, "Server bestaetigt %lu statt %lu", end, start + len);
        return SendFailed;
    }

    EnterCriticalSection(&g_bufLock);
    // Puffer koennte inzwischen geleert worden sein (nur dieser Thread leert ihn, also nein),
    // trotzdem nur vorruecken, wenn Id und Position noch passen.
    if (lstrcmpA(bufId, g_bufId) == 0 && g_sendPos == start)
    {
        g_sendPos = end;
        SavePos();
    }
    LeaveCriticalSection(&g_bufLock);
    return SendMore;
}

static HANDLE g_stop;

static DWORD WINAPI SenderThread(void*)
{
    bool failed = false;
    int  waitMs = 0;
    for (;;)
    {
        if (WaitForSingleObject(g_stop, (DWORD)waitMs) == WAIT_OBJECT_0)
            break;
        SendState s = SendChunk();
        if (s == SendFailed)
        {
            if (!failed)
            {
                char msg[400];
                wsprintfA(msg, "Senden fehlgeschlagen: %s (Werte bleiben im Puffer)", g_sendError);
                LogLocal(msg);
            }
            failed = true;
            // Bei Ausfall seltener versuchen, hoechstens jede Minute.
            waitMs = waitMs < g_cfg.sendSec * 1000 ? g_cfg.sendSec * 1000 : waitMs * 2;
            if (waitMs > 60000)
                waitMs = 60000;
            continue;
        }
        if (failed)
        {
            LogLocal("Server wieder erreichbar, Puffer wird nachgeschickt");
            failed = false;
        }
        waitMs = s == SendMore ? 0 : g_cfg.sendSec * 1000;
    }
    return 0;
}

// ---------------------------------------------------------------------------------------------
// Quelle DDE (NCDDE der Bediensoftware)

static DWORD g_ddeInst;
static HCONV g_conv;
static HSZ   g_hszService, g_hszTopic;
static bool  g_convLost;

static HDDEDATA CALLBACK DdeCallback(UINT type, UINT, HCONV conv, HSZ, HSZ, HDDEDATA, ULONG_PTR, ULONG_PTR)
{
    if (type == XTYP_DISCONNECT && conv == g_conv)
        g_convLost = true;
    return NULL;
}

static const char* DdeErrorText(UINT err)
{
    switch (err)
    {
    case DMLERR_NO_ERROR: return "kein Fehler";
    case DMLERR_NO_CONV_ESTABLISHED: return "keine Verbindung (Dienst/Thema unbekannt)";
    case DMLERR_NOTPROCESSED: return "Item vom Server abgelehnt (Name falsch oder nicht verfuegbar)";
    case DMLERR_BUSY: return "Server beschaeftigt";
    case DMLERR_DATAACKTIMEOUT: return "Zeitueberschreitung";
    case DMLERR_SERVER_DIED: return "Server beendet";
    case DMLERR_INVALIDPARAMETER: return "ungueltiger Parameter";
    case DMLERR_SYS_ERROR: return "Systemfehler";
    default: return "anderer DDE-Fehler";
    }
}

static bool DdeStart()
{
    if (DdeInitializeA(&g_ddeInst, DdeCallback, APPCMD_CLIENTONLY, 0) != DMLERR_NO_ERROR)
        return false;
    g_hszService = DdeCreateStringHandleA(g_ddeInst, g_cfg.service, CP_WINANSI);
    g_hszTopic = DdeCreateStringHandleA(g_ddeInst, g_cfg.topic, CP_WINANSI);
    for (int i = 0; i < g_itemCount; ++i)
        g_items[i].hsz = DdeCreateStringHandleA(g_ddeInst, g_items[i].item, CP_WINANSI);
    return true;
}

static void DdeDrop()
{
    if (g_conv)
        DdeDisconnect(g_conv);
    g_conv = NULL;
    g_convLost = false;
}

static bool DdeEnsureConnected()
{
    if (g_convLost)
        DdeDrop();
    if (!g_conv)
        g_conv = DdeConnect(g_ddeInst, g_hszService, g_hszTopic, NULL);
    return g_conv != NULL;
}

// Ein Item per XTYP_REQUEST als Text lesen.
static bool DdeRead(HSZ item, char* value, UINT* err)
{
    *err = DMLERR_NO_ERROR;
    HDDEDATA data = DdeClientTransaction(NULL, 0, g_conv, item, CF_TEXT, XTYP_REQUEST, 2000, NULL);
    if (!data)
    {
        *err = DdeGetLastError(g_ddeInst);
        return false;
    }
    char  raw[512];
    DWORD n = DdeGetData(data, (LPBYTE)raw, sizeof(raw) - 1, 0);
    raw[n] = 0;
    DdeFreeDataHandle(data);
    CleanValue(raw, (int)n, value);
    return true;
}

// ---------------------------------------------------------------------------------------------
// Quelle SIM: Werte aus der Uhr, damit es ohne Steuerung etwas zu sehen gibt

static void SimRead(const Item* it, char* value)
{
    DWORD ms = GetTickCount();
    DWORD t = ms / 1000;
    if (ContainsI(it->item, "Ovr"))
    {
        // Override in Prozent, springt alle 30 s.
        static const int steps[] = {100, 100, 80, 100, 120};
        wsprintfA(value, "%d", steps[(t / 30) % 5]);
    }
    else if (ContainsI(it->item, "Speed"))
    {
        // Drehzahl als Dreieck 800..2000 U/min in 2 Minuten, Istwert mit kleinem Rauschen.
        DWORD p = t % 120, tri = p < 60 ? p : 120 - p;
        DWORD rpm = 800 + tri * 20;
        DWORD frac = ContainsI(it->item, "act") ? (ms / 7) % 1000 : 0;
        if (ContainsI(it->item, "act") && frac > 500)
            rpm -= 1;
        wsprintfA(value, "%lu.%03lu", rpm, frac);
    }
    else if (ContainsI(it->item, "Feed"))
    {
        DWORD p = t % 40;
        wsprintfA(value, "%lu.%03lu", p < 30 ? 250 + p * 5 : 0, p < 30 ? (ms / 3) % 1000 : 0);
    }
    else if (ContainsI(it->item, "ProgramInfo") || (ContainsI(it->item, "Prog") && !ContainsI(it->item, "Status")))
        wsprintfA(value, "/_N_MPF_DIR/_N_TEIL%lu_MPF", (t / 300) % 3 + 1);
    else if (ContainsI(it->item, "progStatus"))
        wsprintfA(value, "%d", t % 90 < 60 ? 3 : 2);
    else if (ContainsI(it->item, "opMode"))
        StrCopy(value, VALUE_CAP, "2");
    else if (ContainsI(it->item, "Alarm"))
        wsprintfA(value, "%d", (t / 45) % 4 == 3 ? 1 : 0);
    else
        wsprintfA(value, "%lu", t % 1000);
}

// ---------------------------------------------------------------------------------------------
// Lesen und Aufzeichnen

static bool Changed(const Item* it, const char* value)
{
    if (!it->sentValid)
        return true;
    __int64 a, b;
    if (it->hasDead && ParseFixed(value, &a) && ParseFixed(it->sent, &b))
    {
        __int64 d = a > b ? a - b : b - a;
        return it->dead == 0 ? d != 0 : d >= it->dead;
    }
    return lstrcmpA(value, it->sent) != 0;
}

static int   g_ddeState = -1; // -1 unbekannt, 0 keine Verbindung, 1 verbunden
static DWORD g_nextConnect;    // naechster Verbindungsversuch, nur gueltig mit g_waitConnect
static bool  g_waitConnect;

// Liest alle Werte einmal. Liefert die Zahl der gelesenen Werte (0, wenn die Quelle fehlt).
static int ReadAll(char values[][VALUE_CAP], bool ok[])
{
    if (g_cfg.sim)
    {
        for (int i = 0; i < g_itemCount; ++i)
        {
            SimRead(&g_items[i], values[i]);
            ok[i] = true;
        }
        return g_itemCount;
    }
    if (!g_conv || g_convLost)
    {
        if (g_waitConnect && TickDiff(GetTickCount(), g_nextConnect) < 0)
            return 0;
        if (!DdeEnsureConnected())
        {
            g_nextConnect = GetTickCount() + 10000;
            g_waitConnect = true;
            return 0;
        }
        g_waitConnect = false;
    }
    int  good = 0;
    bool dead = false, transportError = false;
    UINT err;
    for (int i = 0; i < g_itemCount && !dead; ++i)
    {
        ok[i] = DdeRead(g_items[i].hsz, values[i], &err);
        if (ok[i])
        {
            ++good;
            continue;
        }
        // NOTPROCESSED = dieses Item gibt es nicht, die Verbindung ist in Ordnung. Alles andere
        // (Zeitueberschreitung, Nachricht nicht zustellbar) kann heissen, dass der Server weg ist:
        // Wird er hart beendet, kommt kein XTYP_DISCONNECT, also die Verbindung selbst pruefen.
        dead = err == DMLERR_NO_CONV_ESTABLISHED || err == DMLERR_SERVER_DIED || g_convLost;
        if (!dead && err != DMLERR_NOTPROCESSED)
        {
            transportError = true;
            CONVINFO ci;
            ZeroMemory(&ci, sizeof(ci));
            ci.cb = sizeof(ci);
            dead = !DdeQueryConvInfo(g_conv, QID_SYNC, &ci) || !(ci.wStatus & ST_CONNECTED);
        }
    }
    // Server weg, oder kein einziger Wert wegen Zeitueberschreitungen: neu verbinden.
    if (dead || g_convLost || (good == 0 && transportError))
    {
        DdeDrop();
        g_nextConnect = GetTickCount() + 10000;
        g_waitConnect = true;
        return 0;
    }
    return good;
}

static DWORD g_lastFull;
static bool  g_firstFull = true;

static void Sample()
{
    static char values[MAX_ITEMS][VALUE_CAP];
    static bool ok[MAX_ITEMS];
    static char line[LINE_CAP];
    int good = ReadAll(values, ok);

    // Verbindungsstatus der Quelle als eigener Wert, nur bei Aenderung.
    int state = (g_cfg.sim || good > 0 || (g_conv && !g_convLost)) ? 1 : 0;
    char stamp[20];
    StampMs(stamp);
    StrCopy(line, LINE_CAP, stamp);
    int  before = lstrlenA(line);
    if (state != g_ddeState)
    {
        StrCat(line, LINE_CAP, state ? ";_dde=1" : ";_dde=0");
        char msg[200];
        wsprintfA(msg, state ? "Quelle verbunden (%s|%s)" : "Quelle nicht erreichbar (%s|%s)",
                  g_cfg.sim ? "SIM" : g_cfg.service, g_cfg.sim ? "-" : g_cfg.topic);
        LogLocal(msg);
        // Nach einer Unterbrechung alle Werte neu senden, nicht nur die geaenderten.
        if (state)
            g_firstFull = true;
        g_ddeState = state;
    }

    DWORD now = GetTickCount();
    bool  full = g_firstFull || TickDiff(now, g_lastFull) >= g_cfg.fullSec * 1000;
    if (state && full)
    {
        g_lastFull = now;
        g_firstFull = false;
    }
    if (state)
    {
        for (int i = 0; i < g_itemCount; ++i)
        {
            Item* it = &g_items[i];
            const char* v = ok[i] ? values[i] : "?";
            if (full || Changed(it, v))
            {
                StrCat(line, LINE_CAP, ";");
                StrCat(line, LINE_CAP, it->name);
                StrCat(line, LINE_CAP, "=");
                StrCat(line, LINE_CAP, v);
                StrCopy(it->sent, VALUE_CAP, v);
                it->sentValid = true;
            }
        }
    }
    if (lstrlenA(line) > before)
    {
        StrCat(line, LINE_CAP, "\r\n");
        BufferAppend(line);
    }
}

// ---------------------------------------------------------------------------------------------
// Modus: sammeln und senden

static int RunCollector()
{
    HANDLE mutex = CreateMutexA(NULL, TRUE, kRunMutex);
    if (mutex && GetLastError() == ERROR_ALREADY_EXISTS)
    {
        CloseHandle(mutex);
        return 3; // laeuft schon
    }
    if (g_configErrors[0])
    {
        LogLocal("Start abgebrochen, Fehler in NT4PROZ.INI:");
        LogLocal(g_configErrors);
        MessageBoxA(NULL, g_configErrors, "Stykker Prozessdaten: NT4PROZ.INI", MB_OK | MB_ICONERROR);
        return 1;
    }
    ResetEvent(g_stop);
    LoadPos();
    if (!g_cfg.sim && !DdeStart())
    {
        LogLocal("DDE konnte nicht gestartet werden");
        return 1;
    }

    char msg[300];
    wsprintfA(msg, "Start %s: Maschine %s, Quelle %s, %d Werte, Lesen %d ms, Server %s:%d", kVersion, g_cfg.machine,
              g_cfg.sim ? "SIM" : "DDE", g_itemCount, g_cfg.readMs, g_cfg.host, g_cfg.port);
    LogLocal(msg);
    char line[64], stamp[20];
    StampMs(stamp);
    wsprintfA(line, "%s;_start=%s\r\n", stamp, kVersion);
    BufferAppend(line);

    DWORD  tid;
    HANDLE sender = CreateThread(NULL, 0, SenderThread, NULL, 0, &tid);

    DWORD next = GetTickCount();
    for (;;)
    {
        int wait = TickDiff(next, GetTickCount());
        if (wait < 0)
            wait = 0;
        DWORD r = MsgWaitForMultipleObjects(1, &g_stop, FALSE, (DWORD)wait, QS_ALLINPUT);
        if (r == WAIT_OBJECT_0)
            break;
        if (r == WAIT_OBJECT_0 + 1)
        {
            // DDEML arbeitet mit Fensternachrichten, die muessen hier verteilt werden.
            MSG m;
            while (PeekMessageA(&m, NULL, 0, 0, PM_REMOVE))
            {
                TranslateMessage(&m);
                DispatchMessageA(&m);
            }
            continue;
        }
        Sample();
        next += (DWORD)g_cfg.readMs;
        // Hinkt das Lesen hinterher (langsame Quelle), nicht aufholen, sondern neu takten.
        if (TickDiff(GetTickCount(), next) > g_cfg.readMs)
            next = GetTickCount() + (DWORD)g_cfg.readMs;
    }

    if (sender)
    {
        WaitForSingleObject(sender, 20000);
        CloseHandle(sender);
    }
    if (!g_cfg.sim)
    {
        DdeDrop();
        DdeUninitialize(g_ddeInst);
    }
    LogLocal("Ende");
    if (mutex)
    {
        ReleaseMutex(mutex);
        CloseHandle(mutex);
    }
    return 0;
}

// ---------------------------------------------------------------------------------------------
// Modus: einmal lesen

static int RunOnce()
{
    char line[400];
    if (g_configErrors[0])
    {
        Out("Fehler in NT4PROZ.INI:\r\n");
        Out(g_configErrors);
    }
    wsprintfA(line, "Quelle %s", g_cfg.sim ? "SIM (simuliert)" : "DDE");
    Out(line);
    if (!g_cfg.sim)
    {
        wsprintfA(line, ", Dienst \"%s\", Thema \"%s\"", g_cfg.service, g_cfg.topic);
        Out(line);
    }
    Out("\r\n\r\n");

    if (!g_cfg.sim)
    {
        if (!DdeStart())
        {
            Out("DDE konnte nicht gestartet werden\r\n");
            return 1;
        }
        if (!DdeEnsureConnected())
        {
            UINT err = DdeGetLastError(g_ddeInst);
            wsprintfA(line, "Keine DDE-Verbindung: %s (%u)\r\nTipp: NT4PROZ.EXE -probe zeigt, welche Dienste es gibt.\r\n",
                      DdeErrorText(err), err);
            Out(line);
            DdeUninitialize(g_ddeInst);
            return 1;
        }
    }
    int bad = 0;
    for (int i = 0; i < g_itemCount; ++i)
    {
        char value[VALUE_CAP];
        UINT err = 0;
        bool ok = true;
        if (g_cfg.sim)
            SimRead(&g_items[i], value);
        else
            ok = DdeRead(g_items[i].hsz, value, &err);
        if (ok)
            wsprintfA(line, "%-18s = %s\r\n", g_items[i].name, value);
        else
        {
            wsprintfA(line, "%-18s FEHLER %s (%u)\r\n    Item %s\r\n", g_items[i].name, DdeErrorText(err), err,
                      g_items[i].item);
            ++bad;
        }
        Out(line);
    }
    if (!g_cfg.sim)
    {
        DdeDrop();
        DdeUninitialize(g_ddeInst);
    }
    DWORD size = BufferSize();
    wsprintfA(line, "\r\nPuffer %s: %lu Byte\r\n", g_cfg.buffer, size);
    Out(line);
    return bad ? 1 : 0;
}

// ---------------------------------------------------------------------------------------------
// Modus: DDE-Dienste suchen (nur lesen, schreibt nichts an die Steuerung)

static HANDLE g_report;

static void Report(const char* text)
{
    Out(text);
    if (g_report != INVALID_HANDLE_VALUE)
    {
        DWORD written;
        WriteFile(g_report, text, (DWORD)lstrlenA(text), &written, NULL);
    }
}

static void HszText(DWORD inst, HSZ hsz, char* out, int cap)
{
    out[0] = 0;
    if (hsz)
        DdeQueryStringA(inst, hsz, out, (DWORD)cap, CP_WINANSI);
}

// Fragt beim Thema "System" eines Dienstes die Standard-Items ab (Topics, SysItems, Formats).
static void ProbeSystemTopic(DWORD inst, const char* service)
{
    HSZ  hs = DdeCreateStringHandleA(inst, service, CP_WINANSI);
    HSZ  ht = DdeCreateStringHandleA(inst, "System", CP_WINANSI);
    HCONV c = DdeConnect(inst, hs, ht, NULL);
    if (c)
    {
        static const char* items[] = {"Topics", "SysItems", "Formats", "Status"};
        for (int i = 0; i < 4; ++i)
        {
            HSZ      hi = DdeCreateStringHandleA(inst, items[i], CP_WINANSI);
            HDDEDATA d = DdeClientTransaction(NULL, 0, c, hi, CF_TEXT, XTYP_REQUEST, 3000, NULL);
            char     line[700];
            if (d)
            {
                char  raw[512];
                DWORD n = DdeGetData(d, (LPBYTE)raw, sizeof(raw) - 1, 0);
                raw[n] = 0;
                DdeFreeDataHandle(d);
                for (DWORD k = 0; k < n; ++k)
                    if (raw[k] == '\t' || raw[k] == '\r' || raw[k] == '\n')
                        raw[k] = ' ';
                wsprintfA(line, "    %s|System!%s = %s\r\n", service, items[i], raw);
            }
            else
                wsprintfA(line, "    %s|System!%s: %s\r\n", service, items[i], DdeErrorText(DdeGetLastError(inst)));
            Report(line);
            DdeFreeStringHandle(inst, hi);
        }
        DdeDisconnect(c);
    }
    else
    {
        char line[200];
        wsprintfA(line, "    %s|System: kein Thema System\r\n", service);
        Report(line);
    }
    DdeFreeStringHandle(inst, hs);
    DdeFreeStringHandle(inst, ht);
}

// Ordner, in denen die Bediensoftware (MMC / HMI Advanced) ihre INI-Dateien hat.
static void ProbeIniFiles()
{
    static const char* folders[] = {"MMC2", "HMI_ADV", "USER", "OEM", "ADD_ON", "MMC0W32", "SIEMENS", ""};
    char line[MAX_PATH + 100];
    Report("\r\n== Ordner und INI-Dateien der Bediensoftware ==\r\n");
    for (char drive = 'C'; drive <= 'H'; ++drive)
    {
        char root[4] = {drive, ':', '\\', 0};
        if (GetDriveTypeA(root) != DRIVE_FIXED)
            continue;
        wsprintfA(line, "%s:", root);
        Report(line);
        char pattern[MAX_PATH];
        wsprintfA(pattern, "%s*", root);
        WIN32_FIND_DATAA fd;
        HANDLE f = FindFirstFileA(pattern, &fd);
        if (f != INVALID_HANDLE_VALUE)
        {
            do
            {
                if ((fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) && fd.cFileName[0] != '.')
                {
                    Report(" ");
                    Report(fd.cFileName);
                }
            } while (FindNextFileA(f, &fd));
            FindClose(f);
        }
        Report("\r\n");

        for (int i = 0; folders[i][0]; ++i)
        {
            wsprintfA(pattern, "%s%s\\*.INI", root, folders[i]);
            f = FindFirstFileA(pattern, &fd);
            if (f == INVALID_HANDLE_VALUE)
                continue;
            do
            {
                char path[MAX_PATH];
                wsprintfA(path, "%s%s\\%s", root, folders[i], fd.cFileName);
                wsprintfA(line, "  %s (%lu Byte)\r\n", path, fd.nFileSizeLow);
                Report(line);
                // Inhalt nur von den Dateien, in denen die Verbindung zur NC steht.
                if ((lstrcmpiA(fd.cFileName, "MMC.INI") == 0 || lstrcmpiA(fd.cFileName, "NETNAMES.INI") == 0 ||
                     lstrcmpiA(fd.cFileName, "MBDDE.INI") == 0) &&
                    fd.nFileSizeLow < 65536)
                {
                    HANDLE h = CreateFileA(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING,
                                           FILE_ATTRIBUTE_NORMAL, NULL);
                    if (h != INVALID_HANDLE_VALUE)
                    {
                        static char content[65537];
                        DWORD       got = 0;
                        ReadFile(h, content, 65536, &got, NULL);
                        content[got] = 0;
                        CloseHandle(h);
                        Report("  ---- Anfang ----\r\n");
                        Report(content);
                        Report("\r\n  ---- Ende ----\r\n");
                    }
                }
            } while (FindNextFileA(f, &fd));
            FindClose(f);
        }
    }
}

static int RunProbe()
{
    char path[MAX_PATH], line[700];
    StrCopy(path, MAX_PATH, g_cfg.dir);
    StrCat(path, MAX_PATH, "NT4PROZ-SUCHE.TXT");
    g_report = CreateFileA(path, GENERIC_WRITE, FILE_SHARE_READ, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);

    char stamp[16], host[64] = "";
    DWORD hostLen = sizeof(host);
    Stamp(stamp);
    GetComputerNameA(host, &hostLen);
    OSVERSIONINFOA os;
    ZeroMemory(&os, sizeof(os));
    os.dwOSVersionInfoSize = sizeof(os);
    GetVersionExA(&os);
    wsprintfA(line, "NT4PROZ %s Suche, %s, Rechner %s, Windows %lu.%lu Build %lu %s\r\n\r\n", kVersion, stamp, host,
              os.dwMajorVersion, os.dwMinorVersion, os.dwBuildNumber, os.szCSDVersion);
    Report(line);

    DWORD inst = 0;
    if (DdeInitializeA(&inst, DdeCallback, APPCMD_CLIENTONLY, 0) != DMLERR_NO_ERROR)
    {
        Report("DDE konnte nicht gestartet werden\r\n");
    }
    else
    {
        // 1. Alle DDE-Server, die auf eine Anfrage ohne Dienst und Thema antworten.
        Report("== DDE-Dienste und Themen (Rundruf) ==\r\n");
        char services[32][64];
        int  serviceCount = 0;
        HCONVLIST list = DdeConnectList(inst, NULL, NULL, NULL, NULL);
        if (!list)
        {
            wsprintfA(line, "  keine Antwort (%s)\r\n", DdeErrorText(DdeGetLastError(inst)));
            Report(line);
        }
        else
        {
            for (HCONV c = DdeQueryNextServer(list, NULL); c; c = DdeQueryNextServer(list, c))
            {
                CONVINFO ci;
                ZeroMemory(&ci, sizeof(ci));
                ci.cb = sizeof(ci);
                if (!DdeQueryConvInfo(c, QID_SYNC, &ci))
                    continue;
                char svc[64], topic[64];
                HszText(inst, ci.hszSvcPartner, svc, sizeof(svc));
                HszText(inst, ci.hszTopic, topic, sizeof(topic));
                wsprintfA(line, "  %s|%s\r\n", svc, topic);
                Report(line);
                bool known = false;
                for (int i = 0; i < serviceCount; ++i)
                    if (lstrcmpiA(services[i], svc) == 0)
                        known = true;
                if (!known && serviceCount < 32 && svc[0])
                    StrCopy(services[serviceCount++], 64, svc);
            }
            DdeDisconnectList(list);
        }

        // 2. Bekannte Namen gezielt, falls der Server auf den Rundruf nicht antwortet.
        Report("\r\n== Gezielte Anfrage an bekannte Dienstnamen ==\r\n");
        static const char* names[] = {"ncdde", "mbdde", "mmc", "hmi", "sinumerik", ""};
        bool configuredListed = false;
        for (int i = 0; names[i][0] || !configuredListed; ++i)
        {
            const char* svc = names[i];
            if (!names[i][0])
            {
                svc = g_cfg.service;
                configuredListed = true;
            }
            else if (lstrcmpiA(svc, g_cfg.service) == 0)
                configuredListed = true;
            HSZ       hs = DdeCreateStringHandleA(inst, svc, CP_WINANSI);
            HCONVLIST l = DdeConnectList(inst, hs, NULL, NULL, NULL);
            int       topics = 0;
            if (l)
            {
                for (HCONV c = DdeQueryNextServer(l, NULL); c; c = DdeQueryNextServer(l, c))
                {
                    CONVINFO ci;
                    ZeroMemory(&ci, sizeof(ci));
                    ci.cb = sizeof(ci);
                    if (!DdeQueryConvInfo(c, QID_SYNC, &ci))
                        continue;
                    char topic[64];
                    HszText(inst, ci.hszTopic, topic, sizeof(topic));
                    wsprintfA(line, "  %s|%s\r\n", svc, topic);
                    Report(line);
                    ++topics;
                }
                DdeDisconnectList(l);
            }
            if (!topics)
            {
                wsprintfA(line, "  %s: keine Antwort\r\n", svc);
                Report(line);
            }
            else
            {
                bool known = false;
                for (int k = 0; k < serviceCount; ++k)
                    if (lstrcmpiA(services[k], svc) == 0)
                        known = true;
                if (!known && serviceCount < 32)
                    StrCopy(services[serviceCount++], 64, svc);
            }
            DdeFreeStringHandle(inst, hs);
            if (!names[i][0])
                break;
        }

        // 3. Thema System der gefundenen Dienste
        if (serviceCount)
        {
            Report("\r\n== Thema System der gefundenen Dienste ==\r\n");
            for (int i = 0; i < serviceCount; ++i)
                ProbeSystemTopic(inst, services[i]);
        }

        // 4. Die eingestellten Werte einmal lesen
        wsprintfA(line, "\r\n== Werte aus NT4PROZ.INI ueber %s|%s ==\r\n", g_cfg.service, g_cfg.topic);
        Report(line);
        HSZ   hs = DdeCreateStringHandleA(inst, g_cfg.service, CP_WINANSI);
        HSZ   ht = DdeCreateStringHandleA(inst, g_cfg.topic, CP_WINANSI);
        HCONV c = DdeConnect(inst, hs, ht, NULL);
        if (!c)
        {
            wsprintfA(line, "  keine Verbindung: %s\r\n", DdeErrorText(DdeGetLastError(inst)));
            Report(line);
        }
        else
        {
            for (int i = 0; i < g_itemCount; ++i)
            {
                HSZ      hi = DdeCreateStringHandleA(inst, g_items[i].item, CP_WINANSI);
                HDDEDATA d = DdeClientTransaction(NULL, 0, c, hi, CF_TEXT, XTYP_REQUEST, 3000, NULL);
                if (d)
                {
                    char  raw[512], value[VALUE_CAP];
                    DWORD n = DdeGetData(d, (LPBYTE)raw, sizeof(raw) - 1, 0);
                    raw[n] = 0;
                    DdeFreeDataHandle(d);
                    CleanValue(raw, (int)n, value);
                    wsprintfA(line, "  %-18s %s = %s\r\n", g_items[i].name, g_items[i].item, value);
                }
                else
                    wsprintfA(line, "  %-18s %s: %s\r\n", g_items[i].name, g_items[i].item,
                              DdeErrorText(DdeGetLastError(inst)));
                Report(line);
                DdeFreeStringHandle(inst, hi);
            }
            DdeDisconnect(c);
        }
        DdeFreeStringHandle(inst, hs);
        DdeFreeStringHandle(inst, ht);
        DdeUninitialize(inst);
    }

    ProbeIniFiles();

    if (g_report != INVALID_HANDLE_VALUE)
    {
        CloseHandle(g_report);
        // Fuer das Meldungsfenster reicht der Hinweis auf die Datei.
        if (GetStdHandle(STD_OUTPUT_HANDLE) == NULL || GetStdHandle(STD_OUTPUT_HANDLE) == INVALID_HANDLE_VALUE)
        {
            MemFree(&g_out);
            wsprintfA(line, "Bericht geschrieben:\r\n%s\r\n\r\nBitte die Datei mitbringen.", path);
            Out(line);
        }
    }
    return 0;
}

// ---------------------------------------------------------------------------------------------

static int SplitArgs(char* cmd, char** argv, int max)
{
    char* p = cmd;
    if (*p == '"')
    {
        ++p;
        while (*p && *p != '"')
            ++p;
        if (*p)
            ++p;
    }
    else
        while (*p && *p != ' ')
            ++p;

    int n = 0;
    while (*p && n < max)
    {
        while (*p == ' ')
            ++p;
        if (!*p)
            break;
        argv[n++] = p;
        while (*p && *p != ' ')
            ++p;
        if (*p)
            *p++ = 0;
    }
    return n;
}

int WINAPI WinMain(HINSTANCE, HINSTANCE, LPSTR, int)
{
    InitializeCriticalSection(&g_logLock);
    InitializeCriticalSection(&g_bufLock);
    LoadConfig();

    char  cmd[1024];
    char* argv[4];
    StrCopy(cmd, sizeof(cmd), GetCommandLineA());
    int argc = SplitArgs(cmd, argv, 4);

    if (argc > 0 && lstrcmpiA(argv[0], "-stop") == 0)
    {
        HANDLE e = OpenEventA(EVENT_MODIFY_STATE, FALSE, kStopEvent);
        if (!e)
            return 1;
        SetEvent(e);
        CloseHandle(e);
        return 0;
    }
    if (argc > 0 && lstrcmpiA(argv[0], "-once") == 0)
    {
        int rc = RunOnce();
        FlushOut("Stykker Prozessdaten");
        return rc;
    }
    if (argc > 0 && lstrcmpiA(argv[0], "-probe") == 0)
    {
        int rc = RunProbe();
        FlushOut("Stykker Prozessdaten: Suche");
        return rc;
    }
    if (argc > 0)
    {
        Out("Aufruf: NT4PROZ.EXE [-once | -probe | -stop]\r\n");
        FlushOut("Stykker Prozessdaten");
        return 2;
    }

    WSADATA wsa;
    if (WSAStartup(MAKEWORD(1, 1), &wsa) != 0)
        return 1;
    g_stop = CreateEventA(NULL, TRUE, FALSE, kStopEvent);
    int rc = RunCollector();
    WSACleanup();
    return rc;
}
