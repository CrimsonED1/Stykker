// FAKENCDDE.EXE: kleiner DDE-Server, der sich als NCDDE ausgibt (Dienst "ncdde", Thema "ncu").
// Nur zum Testen von NT4PROZ.EXE ohne Steuerung, z. B. in der NT-4-VM. Keine Gleitkommazahlen.
//
// Jedes Item, das mit "/" beginnt, liefert einen Wert aus der Uhr. Items mit "unbekannt" im Namen
// werden abgelehnt (wie ein falscher Variablenname). Fenster schliessen = Server beendet, so laesst
// sich der Wiederaufbau der Verbindung in NT4PROZ pruefen.

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <ddeml.h>

static DWORD g_inst;
static HSZ   g_service, g_topic;
static HWND  g_wnd;
static DWORD g_requests;

static bool ContainsI(const char* text, const char* needle)
{
    for (; *text; ++text)
    {
        const char *a = text, *b = needle;
        while (*a && *b && (*a | 0x20) == (*b | 0x20))
            ++a, ++b;
        if (!*b)
            return true;
    }
    return false;
}

static HDDEDATA MakeValue(HSZ hszItem, const char* item)
{
    char  value[80];
    DWORD ms = GetTickCount(), t = ms / 1000;
    if (item[0] != '/' || ContainsI(item, "unbekannt"))
        return NULL;
    if (ContainsI(item, "Ovr"))
        wsprintfA(value, "%d", (t / 20) % 2 ? 100 : 90);
    else if (ContainsI(item, "Speed"))
        wsprintfA(value, "%lu.%03lu", 1000 + (t % 60) * 10, ms % 1000);
    else if (ContainsI(item, "Feed"))
        wsprintfA(value, "%lu.%03lu", 100 + t % 50, (ms / 3) % 1000);
    else if (ContainsI(item, "ProgramInfo"))
        lstrcpyA(value, "/_N_MPF_DIR/_N_WELLE1_MPF");
    else if (ContainsI(item, "progStatus"))
        wsprintfA(value, "%d", t % 40 < 30 ? 3 : 2);
    else if (ContainsI(item, "opMode"))
        lstrcpyA(value, "2");
    else
        wsprintfA(value, "%lu", t % 100);
    ++g_requests;
    InvalidateRect(g_wnd, NULL, TRUE);
    // CF_TEXT mit abschliessender Null, wie DDE-Server es ueblicherweise liefern.
    return DdeCreateDataHandle(g_inst, (LPBYTE)value, (DWORD)lstrlenA(value) + 1, 0, hszItem, CF_TEXT, 0);
}

static HDDEDATA CALLBACK Callback(UINT type, UINT fmt, HCONV, HSZ hsz1, HSZ hsz2, HDDEDATA, ULONG_PTR, ULONG_PTR)
{
    switch (type)
    {
    case XTYP_CONNECT:
        return (HDDEDATA)(DdeCmpStringHandles(hsz1, g_topic) == 0 ? TRUE : FALSE);
    case XTYP_WILDCONNECT:
    {
        if ((hsz1 && DdeCmpStringHandles(hsz1, g_topic) != 0) || (hsz2 && DdeCmpStringHandles(hsz2, g_service) != 0))
            return NULL;
        HSZPAIR pairs[2] = {{g_service, g_topic}, {NULL, NULL}};
        return DdeCreateDataHandle(g_inst, (LPBYTE)pairs, sizeof(pairs), 0, NULL, XTYP_WILDCONNECT, 0);
    }
    case XTYP_REQUEST:
    {
        if (fmt != CF_TEXT)
            return NULL;
        char item[256];
        DdeQueryStringA(g_inst, hsz2, item, sizeof(item), CP_WINANSI);
        return MakeValue(hsz2, item);
    }
    }
    return NULL;
}

static LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp)
{
    if (msg == WM_PAINT)
    {
        PAINTSTRUCT ps;
        HDC  hdc = BeginPaint(hwnd, &ps);
        char text[120];
        wsprintfA(text, "Fake NCDDE (ncdde|ncu) laeuft, %lu Anfragen. Schliessen = Server weg.", g_requests);
        TextOutA(hdc, 10, 10, text, lstrlenA(text));
        EndPaint(hwnd, &ps);
        return 0;
    }
    if (msg == WM_DESTROY)
    {
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcA(hwnd, msg, wp, lp);
}

int WINAPI WinMain(HINSTANCE inst, HINSTANCE, LPSTR, int show)
{
    if (DdeInitializeA(&g_inst, Callback, APPCLASS_STANDARD | CBF_FAIL_EXECUTES | CBF_FAIL_POKES | CBF_FAIL_ADVISES |
                                              CBF_SKIP_REGISTRATIONS | CBF_SKIP_UNREGISTRATIONS, 0) != DMLERR_NO_ERROR)
        return 1;
    g_service = DdeCreateStringHandleA(g_inst, "ncdde", CP_WINANSI);
    g_topic = DdeCreateStringHandleA(g_inst, "ncu", CP_WINANSI);
    DdeNameService(g_inst, g_service, NULL, DNS_REGISTER);

    WNDCLASSA wc;
    ZeroMemory(&wc, sizeof(wc));
    wc.lpfnWndProc = WndProc;
    wc.hInstance = inst;
    wc.hCursor = LoadCursor(NULL, IDC_ARROW);
    wc.hbrBackground = (HBRUSH)(COLOR_WINDOW + 1);
    wc.lpszClassName = "FakeNcdde";
    RegisterClassA(&wc);
    g_wnd = CreateWindowA("FakeNcdde", "Fake NCDDE", WS_OVERLAPPEDWINDOW, CW_USEDEFAULT, CW_USEDEFAULT, 520, 90, NULL,
                          NULL, inst, NULL);
    ShowWindow(g_wnd, show);

    MSG m;
    while (GetMessageA(&m, NULL, 0, 0) > 0)
    {
        TranslateMessage(&m);
        DispatchMessageA(&m);
    }
    DdeNameService(g_inst, g_service, NULL, DNS_UNREGISTER);
    DdeUninitialize(g_inst);
    return 0;
}
