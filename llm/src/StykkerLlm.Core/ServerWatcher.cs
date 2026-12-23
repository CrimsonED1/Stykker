using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StykkerLlm.Core;

// CtxUsed = Token im Kontext des Slots (Prompt + bisher Erzeugtes); MaxTokens <= 0: unbegrenzt.
// PromptProgress 0..1: meldet der Server den Cache, der Anteil der neu zu lesenden Token, sonst aus dem Log (oder -1,
// solange noch keine Fortschrittszeile kam). PromptDone = neu gelesene Token, PromptCached = Token aus dem Prompt-Cache
// (-1 = der Server meldet es nicht), PromptTps = Lesegeschwindigkeit dieser Anfrage (0 = noch unbekannt).
public sealed record SlotView(int Id, bool Busy, bool ReadingPrompt, double Tps, int Generated, int CtxUsed, int CtxMax,
    int MaxTokens, int PromptDone, double PromptProgress, long Task, int PromptCached = -1, double PromptTps = 0);

public enum ReqStatus { Done, Truncated, Cancelled }

// Seen = null: Eintrag stammt aus dem beim Start eingelesenen alten Log (Uhrzeit unbekannt).
// PromptTokens = die gelesenen Token (ohne die aus dem Cache wiederverwendeten), PromptTotal = der ganze Prompt, wenn bekannt.
// PromptReused = wiederverwendete Token (aus dem Prompt-Cache), -1 = unbekannt.
// PromptReusedEstimated = PromptReused ist geschätzt (Strata: aus seinen Fortschrittszeilen, nicht vom Server gemeldet).
public sealed record FinishedRequest(int Seq, string Server, string Model, int Task, int Slot, int PromptTokens, double PromptTps,
    double GenTps, int GenTokens, double Seconds, DateTime? Seen, ReqStatus Status, string Client = "", int PromptTotal = 0, string ServerKey = "",
    int PromptReused = -1, bool PromptReusedEstimated = false)
{
    // Lesedauer in Sekunden: gelesene Token durch Lesegeschwindigkeit (llama: „prompt eval time“, Strata: „prompt_ms“)
    public double PromptSec => PromptTps > 0 && PromptTokens > 0 ? PromptTokens / PromptTps : 0;
}

// Lesephase einer Anfrage als Bereich der Kurve: From/To sind Indizes wie ServerWatcher.HistoryAt (0 = älteste Probe)
public sealed record ReadPhase(int From, int To, int Tokens, int Reused, double Seconds);

// Fragt einen llama-server ab (/slots, /v1/models, /props) und liest dessen Log inkrementell mit.
// Schlüssel im ServerRegistry ist Host:Port. Nach Dispose() wird nichts mehr abgefragt und alles freigegeben.
public sealed class ServerWatcher : IDisposable
{
    public const int HistoryLength = 300;
    private const int OfflineAfterFails = 5;
    private static int _seqCounter;

    public ServerInfo Info { get; private set; }
    public string Key => Info.Key;

    // Der Schlüssel, unter dem **gespeicherte Profile** diesen Server führen (Programm + Argumente, wie `Profile.Key`).
    // `Key` oben ist Host:Port – damit lässt sich kein Profil finden, deshalb dieser zweite Schlüssel. Leer, wenn der
    // Prozess keine lesbare Kommandozeile hat (dann kam er nicht aus einem Profil).
    public string ProfileKey => Info.Program is { Length: > 0 } program ? Library.MakeKey(program, Info.Args) : "";
    public string Url => Info.Url;
    public string? Log => Info.LogFile;
    // Anzeigename: Alias bzw. Modelldatei aus der Kommandozeile, sonst Angaben aus /props
    public string Name => !Info.NameIsGeneric ? Info.Name
        : !string.IsNullOrEmpty(Props?.ModelAlias) ? Props!.ModelAlias!
        : Props?.ModelPath is { Length: > 0 } pp ? ServerInfo.ModelName(pp)
        : Info.Name;
    public string Model { get; private set; } = "–";
    public bool Online { get; private set; }
    // Server antwortet mit HTTP 503: Modell wird noch geladen (nicht offline)
    public bool Loading { get; private set; }
    // Startsequenz (Platz 4): seit wann der Server lädt, wann er bereit wurde, wann das erste Token kam; ReadySeconds = Dauer
    // vom Prozessstart bis bereit. Gemessen wird, wenn das Laden zu sehen war (HTTP 503) oder der Prozess erst nach dem Beginn
    // der Beobachtung startete: manche Server lauschen erst, wenn das Modell geladen ist, und melden nie 503.
    public DateTime? LoadingSince { get; private set; }
    private DateTime? _reloadAt;
    // Beginn der laufenden Startsequenz: Prozessstart, sonst der erste Blick auf das Laden
    public DateTime? StartedAt => _reloadAt ?? (Info.StartTicks > 0 ? DateTime.FromFileTime(Info.StartTicks) : LoadingSince);
    public DateTime? ReadyAt { get; private set; }
    public DateTime? FirstTokenAt { get; private set; }
    public double? ReadySeconds { get; private set; }
    internal bool ReadyRecorded;
    // Seit wann StykkerLLM nach Servern sucht (ServerRegistry); null = unbekannt, dann zählt nur ein beobachtetes Laden
    internal DateTime? WatchedFrom { get; init; }
    // Die Messung gehört zu einem Prozess, den die Erkennung noch nicht gemeldet hat (oder zum Aufwachen desselben):
    // noch nicht in den Verlauf schreiben
    internal bool ReadyProvisional => _reloadAt != null;

    private void NoteReady(DateTime now)
    {
        if (ReadyAt != null) return;
        DateTime? process = Info.StartTicks > 0 ? DateTime.FromFileTime(Info.StartTicks) : null;
        bool plausible = process is DateTime p && p <= now && now - p <= TimeSpan.FromHours(1);
        DateTime start;
        if (_reloadAt is DateTime reload) start = reload;
        else if (LoadingSince is DateTime seen) start = plausible ? process!.Value : seen;
        else if (plausible && WatchedFrom is DateTime from && process > from) start = process!.Value;
        else return;
        ReadyAt = now;
        ReadySeconds = (now - start).TotalSeconds;
    }
    // Server schläft (--sleep-idle-seconds): Modell entladen, /slots wird dann nicht abgefragt (würde ihn aufwecken)
    public bool Sleeping { get; private set; }
    public LlamaProps? Props { get; private set; }
    // Rohtext der letzten /props-Antwort (für das Details-Fenster)
    public string? PropsJson { get; private set; }
    public IReadOnlyList<SlotView> Slots { get; private set; } = Array.Empty<SlotView>();
    public double[] History { get; } = new double[HistoryLength];   // Ringpuffer Gesamt-Token/s
    private readonly bool[] _promptFlags = new bool[HistoryLength];   // in diesem Schritt las irgendein Slot den Prompt
    private readonly DateTime[] _histAt = new DateTime[HistoryLength];   // Zeitpunkt je Probe (für die Lesephasen in der Kurve)
    public int HistoryCount { get; private set; }
    private int _historyHead;
    public double Current { get; private set; }
    // Letzte Anfragen: das Pollen ändert die Liste, die Oberflächen lesen jede Sekunde – deshalb gesperrt, gelesen als Kopie
    private readonly List<FinishedRequest> _finished = new();
    public IReadOnlyList<FinishedRequest> Finished { get { lock (_finished) return _finished.ToArray(); } }
    private void AddFinished(FinishedRequest f) { lock (_finished) { _finished.Insert(0, f); if (_finished.Count > 12) _finished.RemoveAt(_finished.Count - 1); } }
    // Nur für Anfragen, die der Monitor live mitbekommen hat (nicht für das beim Start eingelesene Log)
    public event Action<FinishedRequest>? RequestFinished;

    // erzeugt = Token abgeschlossener Anfragen (Log) + laufende n_decoded der Slots
    private long _generatedDone;
    private long _generatedRunning;
    public long GeneratedTotal => _generatedDone + _generatedRunning;

    // Speicher und Clients des Server-Prozesses. Sie werden alle paar Sekunden in einem Hintergrund-Task
    // gemessen (PDH, Prozessabfragen) und als unveränderlicher Schnappschuss übergeben.
    private sealed record MemInfo(double? Vram, double? Shared, double? Ram, double? Commit, double? Cpu, string[] Clients)
    {
        public static readonly MemInfo Empty = new(null, null, null, null, null, Array.Empty<string>());
    }
    private volatile MemInfo _mem = MemInfo.Empty;
    // Ollama meldet den belegten VRAM selbst (size_vram); sonst die Messung des Serverprozesses.
    // LM Studio: Programm plus die von ihm gestarteten Engines (llama-server-Kinder); deren VRAM kommt aus der PDH-Messung je PID.
    public double? VramGb => Kind == BackendKind.Ollama ? (Online ? Models.Sum(m => m.VramBytes) / 1073741824.0 : null) : WithChildren(_mem.Vram, c => c.VramGb);
    public double? SharedGb => WithChildren(_mem.Shared, c => c.SharedGb);
    public double? RamGb => WithChildren(_mem.Ram, c => c.RamGb);            // Working Set: tatsächlich belegter RAM
    public double? CommitGb => WithChildren(_mem.Commit, c => c.CommitGb);   // Private Bytes: zugesagter Speicher
    public double? CpuPercent => WithChildren(_mem.Cpu, c => c.CpuPercent);  // CPU-Zeit des Prozesses, auf alle Kerne bezogen

    private double? WithChildren(double? own, Func<ServerWatcher, double?> get)
    {
        var kids = Children;
        if (kids.Count == 0) return own;
        double? sum = own;
        foreach (var k in kids) if (get(k) is double v) sum = (sum ?? 0) + v;
        return sum;
    }
    public int? Pid => Info.Pid;                 // Prozess, der am Port lauscht (auch wenn /slots nicht antwortet)
    public string[] Clients => _mem.Clients;     // Programme mit Verbindung zum Server
    public bool Unified { get; private set; }    // kv_unified: alle Slots teilen einen Kontext
    public double? ModelFileGb { get; private set; }
    public int? QueueCount { get; private set; }   // Anfragen, die auf einen freien Slot warten (llama-server /metrics, requests_deferred)
    // Letzte Werte aus /metrics (llama-server mit --metrics): Token-Zähler seit Serverstart, laufende Anfragen; null = kein /metrics
    public LlamaMetricsApi.Requests? Counters { get; private set; }

    // Spekulatives Decoding: entworfene und angenommene Token seit dem Start des Servers.
    // Ohne Entwürfe bleibt Drafted = 0, und die Oberflächen zeigen nichts an.
    public LlamaSpecApi.Spec Spec { get; private set; }
    public bool SpecActive => Spec.Drafted > 0;
    public double SpecRate => LlamaSpecApi.Rate(Spec);

    // Leerlauf: seit wann dieser Server zum letzten Mal gearbeitet hat. null = noch nie; dann
    // zählt `Since` (seit der Monitor ihn sieht). Die Engine markiert das nach jedem Takt.
    public DateTime? LastBusyAt { get; private set; }
    public DateTime Since { get; } = DateTime.Now;
    internal void MarkBusy(DateTime now) => LastBusyAt = now;

    // Speicher, der im Windows-Shared-Memory liegt (also im RAM und damit langsam) statt im Speicher der Karte:
    // Ollama meldet es direkt (size_vram kleiner als size). Sonst zählt die gemessene Shared-GPU-Belegung des Prozesses, aber
    // nur bei voller Karte: Windows zählt dort auch normale Übergabepuffer mit (live 0,2 bis 0,4 GB bei 0,7 bis 4,3 GB frei,
    // ohne Tempoverlust). cardFreeGb = freier Speicher der ganzen Karte; unbekannt = keine Warnung.
    public const double CardFullFreeGb = 0.5;
    public static double? SpillGb(IReadOnlyList<LoadedModel> models, double? sharedGb, double? cardFreeGb)
    {
        double byModel = 0;
        foreach (var m in models)
            if (m.SizeBytes > 0 && m.VramBytes > 0 && m.SizeBytes > m.VramBytes)
                byModel = Math.Max(byModel, (m.SizeBytes - m.VramBytes) / 1073741824.0);
        if (byModel > 0) return byModel;
        return sharedGb is double g && g >= 0.25 && cardFreeGb is < CardFullFreeGb ? g : null;
    }

    // nur vom Hintergrund-Task benutzt (unter _memLock)
    private readonly object _memLock = new();
    private bool _disposed;
    private TimeSpan _cpuPrev; private DateTime _cpuPrevAt; private int _cpuPrevPid;
    private IGpuMemoryQuery? _gpuQuery;
    private volatile bool _memBusy, _memReset;
    private DateTime _lastMemQuery = DateTime.MinValue;
    private DateTime _lastMetricsQuery = DateTime.MinValue;
    internal double? MetricsEverySeconds;   // Tests (wie ExternalEverySeconds)

    private readonly HttpClient _http;
    private readonly IPlatform _platform;
    private readonly Func<NetSnapshot> _net;
    private readonly ClientNamer _namer;
    private readonly Dictionary<int, (long Task, int N, DateTime T)> _prev = new();
    private readonly Dictionary<int, (long Task, double Tg3, DateTime At)> _live = new();
    private readonly Dictionary<int, Pending> _pending = new();
    private readonly HashSet<int> _cancelled = new();
    private readonly Dictionary<int, (long Task, double Frac, DateTime At)> _progress = new();   // Prompt-Fortschritt je Slot
    private readonly Dictionary<int, (long Task, int Done, DateTime At)> _readStart = new();     // erster Blick auf das Lesen je Slot (für die Lesegeschwindigkeit)
    private readonly Dictionary<int, int> _maxTok = new();                                      // max_tokens je Aufgabe
    private readonly Dictionary<int, int> _promptTotal = new();                                 // Prompt-Länge je Aufgabe (aus /slots, solange sie eingelesen wird)
    private readonly HashSet<int> _doneTasks = new();
    private readonly Queue<int> _doneOrder = new();
    private long _logPos = -1;
    private DateTime _lastModelQuery = DateTime.MinValue;
    private DateTime _lastPropsQuery = DateTime.MinValue;
    private int _fails;

    private sealed class Pending
    {
        public int PromptTok; public double PromptTps;
        public int GenTok; public double GenTps; public double TotalSec;
        public int LastGen;
    }

    public ServerWatcher(ServerInfo info, HttpClient http, IPlatform platform, Func<NetSnapshot> net, ClientNamer namer)
    {
        Info = info;
        _http = http;
        _platform = platform;
        _net = net;
        _namer = namer;
        SyncChildren(info.Children);
    }

    // Neue Beschreibung vom Erkennungsdurchlauf (gleicher Host:Port). Wechselt der Prozess, beginnt die Messung neu.
    // true = ein anderer Prozess als vorher.
    public bool UpdateInfo(ServerInfo info)
    {
        bool newProcess = info.Pid != Info.Pid || info.StartTicks != Info.StartTicks;
        if (newProcess)
        {
            _memReset = true; IsStrata = null; _strataLast = -1;
            // Der neue Prozess war schon bereit, bevor die Erkennung ihn gemeldet hat: diese Messung gehört zu ihm
            DateTime? early = _reloadAt != null && ReadyAt is DateTime r && info.StartTicks > 0 && DateTime.FromFileTime(info.StartTicks) < r ? r : null;
            // Startsequenz von vorn, und nicht mehr online, bis der neue Prozess selbst antwortet
            Online = false; Loading = false; _fails = 0;
            LoadingSince = null; _reloadAt = null; ReadyAt = null; FirstTokenAt = null; ReadySeconds = null; ReadyRecorded = false;
            if (early is DateTime at) { ReadyAt = at; ReadySeconds = (at - DateTime.FromFileTime(info.StartTicks)).TotalSeconds; }
        }
        Info = info;
        SyncChildren(info.Children);
        return newProcess;
    }

    // ── Engines, die LM Studio selbst startet ──
    // Je Kind ein eigener, unsichtbarer Beobachter (nicht in der Serverliste: kein Stop, kein Save, keine Bibliothek, keine CSV).
    // Er liefert Slots, Token/s und VRAM je PID; die Karte des Programms zeigt die Werte.
    public IReadOnlyList<ServerWatcher> Children { get; private set; } = Array.Empty<ServerWatcher>();

    private void SyncChildren(IReadOnlyList<ManagedChild> want)
    {
        if (_disposed || (want.Count == 0 && Children.Count == 0)) return;
        var keep = new List<ServerWatcher>();
        foreach (var c in want)
        {
            var key = NetAddr.Key(c.Host, c.Port);
            var w = Children.FirstOrDefault(x => x.Key == key && x.Info.Pid == c.Pid && x.Info.StartTicks == c.StartTicks);
            w ??= new ServerWatcher(new ServerInfo
            {
                Key = key, Host = c.Host, Port = c.Port, Pid = c.Pid, StartTicks = c.StartTicks, DetectedBy = "child", ApiKey = c.ApiKey,
                Backend = BackendKind.LlamaCpp, Params = c.ModelPath == null ? null : LlamaServerArgs.Parse(new[] { "-m", c.ModelPath }),
            }, _http, _platform, _net, _namer);
            keep.Add(w);
        }
        var old = Children;
        Children = keep;
        foreach (var o in old.Where(o => !keep.Contains(o))) o.Dispose();
    }

    // ── Ollama und LM Studio (nur lesend) ──
    public BackendKind Kind => Info.Backend;
    public IReadOnlyList<LoadedModel> Models { get; private set; } = Array.Empty<LoadedModel>();
    // LM Studio: alle installierten Modelle (geladen oder nicht)
    public IReadOnlyList<LmStudioApi.ModelEntry> InstalledModels { get; private set; } = Array.Empty<LmStudioApi.ModelEntry>();
    public string? BackendVersion { get; private set; }
    private DateTime _lastExt = DateTime.MinValue;
    internal double? ExternalEverySeconds;   // Tests

    // Zustand der Karte eines Ollama-/LM-Studio-Servers
    public enum ExternalState { NotRunning, Idle, Loaded }
    public ExternalState External => !Online ? ExternalState.NotRunning : Models.Count == 0 ? ExternalState.Idle : ExternalState.Loaded;

    private async Task PollExternalAsync()
    {
        var now = DateTime.Now;
        StartMemoryQuery(now);
        var kids = Children;
        if (kids.Count > 0) await Task.WhenAll(kids.Select(c => c.PollAsync()));
        double kidsTps = kids.Sum(c => c.Current);
        bool kidsPrompt = kids.Any(c => c.Slots.Any(v => v.ReadingPrompt));
        double every = ExternalEverySeconds ?? (Kind == BackendKind.Ollama ? 2 : 3);
        if ((now - _lastExt).TotalSeconds < every)
        {
            if (kids.Count > 0) { Current = kidsTps; AddHistory(kidsTps, kidsPrompt); }   // Verlauf der Engines läuft in jedem Takt
            return;
        }
        _lastExt = now;
        double tps = kidsTps;
        try
        {
            if (Kind == BackendKind.Ollama)
            {
                BackendVersion ??= Info.BackendVersion ?? OllamaApi.ParseVersion(await GetStringAsync("/api/version"));
                var models = OllamaApi.ParsePs(await GetStringAsync("/api/ps")) ?? throw new InvalidDataException();
                Models = models;
            }
            else if (Kind == BackendKind.Vllm)
            {
                // vLLM meldet über /metrics; das Modell nennt /v1/models. Die VRAM-Angabe bleibt leer: vLLM liefert nur
                // eine Cache-Belegung in Prozent, keine Bytes – im Fenster erscheint dafür „–“ statt einer erfundenen Zahl.
                BackendVersion ??= Info.BackendVersion ?? VllmApi.ParseVersion(await GetStringAsync("/version"));
                var m = VllmApi.ParseMetrics(await GetStringAsync("/metrics"));
                tps = m.Tps ?? 0;
                QueueCount = m.Waiting;
                var names = VllmApi.ParseModels(await GetStringAsync("/v1/models")) ?? throw new InvalidDataException();
                Models = names.Select(n => new LoadedModel(n, 0, 0, null, null, "", "loaded")).ToList();
            }
            else
            {
                var all = LmStudioApi.ParseModels(await GetStringAsync("/api/v0/models")) ?? throw new InvalidDataException();
                InstalledModels = all;
                Models = LmStudioApi.Loaded(all);
            }
            _fails = 0; Online = true;
        }
        catch
        {
            if (++_fails >= 3 && Online) { Online = false; Models = Array.Empty<LoadedModel>(); _mem = MemInfo.Empty; }
            else if (!Online) { Models = Array.Empty<LoadedModel>(); }
            tps = Online ? kidsTps : 0;
        }
        Current = tps;
        AddHistory(tps, kidsPrompt);
    }

    // Ollama: Modell aus dem Speicher nehmen (keep_alive = 0). Nur nach ausdrücklicher Bestätigung aufrufen.
    public async Task<bool> UnloadAsync(string model)
    {
        if (Kind != BackendKind.Ollama || _disposed) return false;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, Url.TrimEnd('/') + "/api/generate")
            { Content = new StringContent(OllamaApi.UnloadBody(model), Encoding.UTF8, "application/json") };
            using var resp = await _http.SendAsync(req);
            _lastExt = DateTime.MinValue;
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    // GET mit dem API-Schlüssel des Servers (falls einer gesetzt ist); der Wert verlässt diese Methode nie
    private Task<HttpResponseMessage> SendGetAsync(string path)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, Url.TrimEnd('/') + path);
        if (Info.ApiKey is { } key) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key.Reveal());
        return _http.SendAsync(req);
    }

    private async Task<string> GetStringAsync(string path)
    {
        using var resp = await SendGetAsync(path);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync();
    }

    public bool PromptAt(int i) => _promptFlags[(_historyHead - HistoryCount + i + HistoryLength) % HistoryLength];
    public double HistoryAt(int i) => History[(_historyHead - HistoryCount + i + HistoryLength) % HistoryLength];

    // Spitze und Ø aktiv gelten beide für den sichtbaren Verlauf
    public double Peak
    {
        get { double m = 0; for (int i = 0; i < HistoryCount; i++) m = Math.Max(m, HistoryAt(i)); return m; }
    }

    public double AverageActive()
    {
        double sum = 0; int n = 0;
        for (int i = 0; i < HistoryCount; i++) { var v = HistoryAt(i); if (v > 0) { sum += v; n++; } }
        return n == 0 ? 0 : sum / n;
    }

    // JSON ohne Ausnahmen lesen: fehlende oder falsch getypte Felder ergeben den Vorgabewert
    private static int JInt(JsonElement e, string name, int def = 0) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : def;
    private static long JLong(JsonElement e, string name, long def = 0) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var i) ? i : def;
    private static bool JBool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    // Eine kaputte Antwort oder ein Fehler darf nie bis in die Oberfläche durchschlagen
    public async Task PollAsync()
    {
        if (_disposed) return;
        try { if (Kind != BackendKind.LlamaCpp) await PollExternalAsync(); else await PollCoreAsync(); }
        catch { /* Werte bleiben stehen, der nächste Takt versucht es neu */ }
    }

    private async Task PollCoreAsync()
    {
        var now = DateTime.Now;

        // /props alle 3 s (weckt einen schlafenden Server nicht auf); schläft er, wird /slots nicht angefasst
        if ((now - _lastPropsQuery).TotalSeconds >= 3) await QueryPropsAsync(now);
        if (Sleeping)
        {
            _fails = 0; Loading = false; Online = true;
            Slots = Array.Empty<SlotView>(); Current = 0; _generatedRunning = 0;
            QueueCount = null;
            try { ReadLog(); } catch { }
            StartMemoryQuery(now);
            AddHistory(0, false);
            return;
        }

        string? slotsJson = null;
        bool loading = false;
        try
        {
            using var resp = await SendGetAsync("/slots");
            if (resp.IsSuccessStatusCode) slotsJson = await resp.Content.ReadAsStringAsync();
            else if ((int)resp.StatusCode == 503) loading = true;   // Modell wird geladen
        }
        catch { }

        try { ReadLog(); } catch { }
        StartMemoryQuery(now);

        if (loading)
        {
            _fails = 0;
            if (Online)   // war bereit und lädt wieder: der nächste Prozess, bevor die Erkennung ihn meldet
            {
                _reloadAt = LoadingSince = now;
                ReadyAt = null; FirstTokenAt = null; ReadySeconds = null; ReadyRecorded = false;
            }
            LoadingSince ??= now;
            GoOffline(true);
            return;
        }

        JsonDocument? doc = null;
        if (slotsJson != null)
        {
            try { doc = JsonDocument.Parse(slotsJson); } catch { }
            if (doc != null && doc.RootElement.ValueKind != JsonValueKind.Array) { doc.Dispose(); doc = null; }
        }

        if (doc == null)
        {
            // Erst nach mehreren Fehlschlägen in Folge offline; bis dahin die letzten Werte behalten
            if (++_fails < OfflineAfterFails)
            {
                if (Online) AddHistory(Current, Slots.Any(v => v.ReadingPrompt));
                return;
            }
            GoOffline(false);
            return;
        }
        _fails = 0;
        Loading = false;
        NoteReady(now);

        bool wasOnline = Online;
        Online = true;
        if (!wasOnline) _lastModelQuery = DateTime.MinValue;
        if ((now - _lastModelQuery).TotalSeconds > 15)
        {
            _lastModelQuery = now;   // auch bei Fehler: nicht öfter als alle 15 s versuchen
            await QueryModelAsync();
            if (IsStrata == null) await DetectStrataAsync();
        }
        if (IsStrata == true && await PollStrataAsync(doc, now)) return;

        // Wartende Anfragen: llama-server zählt sie in /metrics (requests_deferred). Alle 4 s reicht; Strata
        // liefert seine Live-Werte oben schon selbst.
        if ((now - _lastMetricsQuery).TotalSeconds >= (MetricsEverySeconds ?? 4))
        {
            _lastMetricsQuery = now;
            try
            {
                // Ein Abruf für beides: Warteschlange und die Zähler des spekulativen Decodings
                var metrics = await GetStringAsync("/metrics");
                var req = LlamaMetricsApi.Parse(metrics);
                QueueCount = req.Deferred;
                Counters = req;
                Spec = LlamaSpecApi.Parse(metrics);
            }
            catch { QueueCount = null; Counters = null; }
        }

        var list = new List<SlotView>();
        double sum = 0;
        long running = 0;
        using (doc)
        {
            foreach (var s in doc.RootElement.EnumerateArray())
            {
                if (s.ValueKind != JsonValueKind.Object || !s.TryGetProperty("id", out var idp) || !idp.TryGetInt32(out int id)) continue;
                bool busy = JBool(s, "is_processing");
                long task = JLong(s, "id_task", -1);
                int ctxMax = JInt(s, "n_ctx");
                int ctxNow = JInt(s, "n_prompt_tokens");   // Token im Kontext (Prompt + Erzeugtes)
                int promptDone = JInt(s, "n_prompt_tokens_processed");
                int promptCached = JInt(s, "n_prompt_tokens_cache", -1);   // neuere llama.cpp; zählt nicht zu promptDone
                int n = 0, remain = -1;
                if (s.TryGetProperty("next_token", out var nt))
                {
                    var first = nt.ValueKind == JsonValueKind.Array ? (nt.GetArrayLength() > 0 ? nt[0] : default) : nt;
                    n = JInt(first, "n_decoded");
                    remain = JInt(first, "n_remain", -1);
                }
                int maxTok = 0;
                if (s.TryGetProperty("params", out var prm))
                {
                    maxTok = JInt(prm, "max_tokens");
                    if (maxTok == 0) maxTok = JInt(prm, "n_predict");
                }
                if (maxTok <= 0 && remain >= 0) maxTok = n + remain;

                // Basalt: eigene Feldnamen in /slots (tok_s, generated, prompt_tokens, prefill_done, reused, started), kein next_token
                double serverTps = -1;
                if (BasaltSlot.TryRead(s) is { } bs)
                {
                    task = bs.Task; n = bs.Generated; ctxNow = bs.CtxUsed; promptDone = bs.PromptDone; promptCached = bs.PromptCached;
                    if (bs.MaxTokens > 0) maxTok = bs.MaxTokens;
                    serverTps = bs.Tps;
                }

                double tps = 0;
                if (busy)
                {
                    // Eigene Messung aus der Differenz erzeugter Token ...
                    if (_prev.TryGetValue(id, out var pv) && pv.Task == task && n > pv.N)
                        tps = (n - pv.N) / Math.Max(0.2, (now - pv.T).TotalSeconds);
                    // ... genauer: der Server-eigene 3-s-Wert aus dem Log, falls frisch
                    if (_live.TryGetValue(id, out var lv) && lv.Task == task && (now - lv.At).TotalSeconds < 6) tps = lv.Tg3;
                    // ... bei Basalt: der eigene Wert des Servers aus /slots
                    if (serverTps > 0) tps = serverTps;
                    sum += tps;
                    if (!_doneTasks.Contains((int)task)) running += n;
                    if (maxTok > 0) _maxTok[(int)task] = maxTok;
                    if (n == 0 && ctxNow > 0) { _promptTotal[(int)task] = ctxNow; if (_promptTotal.Count > 64) _promptTotal.Clear(); }
                }
                _prev[id] = (task, n, now);
                double frac = -1, promptTps = 0;
                bool reading = busy && n == 0;
                if (reading && _progress.TryGetValue(id, out var pg) && pg.Task == task) frac = pg.Frac;
                if (reading)
                {
                    // Mit Cache-Angabe: Anteil der neu zu lesenden Token (der Log-Wert zählt den Cache mit und stünde bei
                    // einem fast ganz gecachten Prompt sofort bei 90 %). Geschwindigkeit seit dem ersten Blick auf diese Anfrage.
                    if (promptCached >= 0 && ctxNow - promptCached > 0)
                        frac = Math.Clamp((double)promptDone / (ctxNow - promptCached), 0, 1);
                    if (!_readStart.TryGetValue(id, out var rs) || rs.Task != task) _readStart[id] = rs = (task, promptDone, now);
                    double sec = (now - rs.At).TotalSeconds;
                    if (sec >= 1 && promptDone > rs.Done) promptTps = (promptDone - rs.Done) / sec;
                }
                else _readStart.Remove(id);
                list.Add(new SlotView(id, busy, reading, tps, n, ctxNow, ctxMax, busy ? maxTok : 0, promptDone, frac, task,
                    promptCached, promptTps));
            }
        }
        Slots = list;
        NoteTasks();
        _generatedRunning = running;
        Current = sum;
        if (ReadyAt != null && FirstTokenAt == null && sum > 0) FirstTokenAt = DateTime.Now;
        AddHistory(sum, list.Any(v => v.ReadingPrompt));
    }

    // ── Strata: Live-Werte aus /metrics statt aus /slots und Log (siehe StrataApi) ──
    // null = noch nicht geprüft; die Erkennung läuft einmal je Serverprozess über /health
    public bool? IsStrata { get; private set; }
    private double _strataLast = -1;   // Zeitstempel der neuesten schon übernommenen abgeschlossenen Anfrage

    private async Task DetectStrataAsync()
    {
        try
        {
            using var resp = await SendGetAsync("/health");
            if (!resp.IsSuccessStatusCode) return;   // später erneut versuchen
            IsStrata = StrataApi.IsStrataHealth(await resp.Content.ReadAsStringAsync());
        }
        catch { }
    }

    // Protokoll des Strata-Servers: nur wenn StykkerLLM ihn gestartet hat, das Plan-Log (ServerLauncher.BuildPlan).
    // Ein von Hand gestarteter Server hat keins; sein Prompt-Cache bleibt dann unbekannt.
    private volatile string? _planLog;
    public string? PlanLog => _planLog;
    internal void UsePlanLog(string? path) => _planLog = path;
    private string? StrataLogPath => Info.LogFile ?? _planLog;
    private long _strataLogPos = -1;
    private readonly List<StrataApi.PromptLine> _strataPrompts = new();   // Prompt-Zeilen des Logs, die noch keiner Anfrage zugeordnet sind (älteste zuerst)
    private readonly StrataApi.ProgressLog _strataProgress = new();       // Fortschrittszeilen („[strata] reading the prompt: …“), Wiederverwendung geschätzt

    // Neue, vollständige Zeilen des Strata-Protokolls lesen (beim ersten Mal die letzten 256 KB, wie ReadLog)
    private void ReadStrataLog()
    {
        var path = StrataLogPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long len = fs.Length;
            bool initial = _strataLogPos < 0;
            long pos = initial ? Math.Max(0, len - 256 * 1024) : _strataLogPos;
            bool skipPartial = initial && pos > 0;           // mitten in einer Zeile eingestiegen: die angeschnittene verwerfen
            if (len < pos) pos = 0;                          // Log neu angelegt
            const long max = 4L * 1024 * 1024;
            if (len - pos > max) { pos = len - max; skipPartial = true; }
            if (len <= pos) { _strataLogPos = pos; return; }
            var buf = new byte[len - pos];
            fs.Seek(pos, SeekOrigin.Begin);
            int got = 0;
            while (got < buf.Length) { int r = fs.Read(buf, got, buf.Length - got); if (r <= 0) break; got += r; }
            int last = got > 0 ? Array.LastIndexOf(buf, (byte)'\n', got - 1) : -1;
            if (last < 0) return;                            // noch keine vollständige Zeile: beim nächsten Mal weiter
            int from = 0;
            if (skipPartial) { int nl = Array.IndexOf(buf, (byte)'\n', 0, last + 1); from = nl < 0 ? last + 1 : nl + 1; }
            _strataLogPos = pos + last + 1;
            if (from > last) return;
            var text = Encoding.UTF8.GetString(buf, from, last + 1 - from);
            foreach (var line in text.Split('\n'))
            {
                // Zwei Formate: „strata serve: prompt …“ (mit Wiederverwendung) und die Fortschrittszeilen „[strata] reading …“
                if (StrataApi.ParsePromptLine(line) is { } p) AddStrataPrompt(p);
                else if (_strataProgress.Feed(line) is { } opened) AddStrataPrompt(opened.ToPromptLine());
            }
        }
        catch { /* gesperrt oder weg: beim nächsten Takt wieder */ }
    }

    // Zu einer Anfrage (ihr Prompt in Token) die Zeile aus dem Log suchen: (gelesen, wiederverwendet); unbekannt = (total, -1).
    // Die Zeilen kommen in Reihenfolge, darum fliegt alles bis zum Treffer weg.
    // Estimated: die Wiederverwendung stammt aus den Fortschrittszeilen (geschätzt, siehe StrataApi.ProgressLog)
    private (int Read, int Reused, bool Estimated) StrataPromptOf(int total)
    {
        int idx = _strataPrompts.FindIndex(p => p.Total == total);
        if (idx < 0) return (total, -1, false);
        var p = _strataPrompts[idx];
        _strataPrompts.RemoveRange(0, idx + 1);
        return (p.Read, p.Reused, p.Estimated);
    }

    // Eine Prompt-Zeile in die Warteliste der Anfragen (älteste zuerst, höchstens 64)
    private void AddStrataPrompt(StrataApi.PromptLine p)
    {
        _strataPrompts.Add(p);
        if (_strataPrompts.Count > 64) _strataPrompts.RemoveAt(0);
    }

    // true = Werte gesetzt; false = /metrics unbrauchbar, dann gilt die normale /slots-Auswertung
    private async Task<bool> PollStrataAsync(JsonDocument slotsDoc, DateTime now)
    {
        StrataApi.Metrics? m;
        try { m = StrataApi.Parse(await GetStringAsync("/metrics")); } catch { m = null; }
        if (m == null) return false;
        slotsDoc.Dispose();
        ReadStrataLog();   // nach /metrics: die Zeile einer eben beendeten Anfrage steht dann meist schon im Log

        bool initial = _strataLast < 0;
        foreach (var r in m.Requests.Where(r => r.Time > _strataLast).OrderBy(r => r.Time).TakeLast(12))
        {
            // Strata meldet den ganzen Prompt (prompt_tokens); gelesen werden davon nur die nicht wiederverwendeten Token
            var (read, reused, estimated) = StrataPromptOf(r.PromptTokens);
            var f = new FinishedRequest(++_seqCounter, Name, Model, 0, 0, read,
                r.PromptMs > 0 ? read * 1000.0 / r.PromptMs : 0, r.DecodeTps, r.OutputTokens, r.Seconds,
                initial ? null : DateTime.Now, StrataApi.Status(r.Finish), initial ? "" : string.Join(" + ", Clients), r.PromptTokens, Key, reused,
                estimated);
            AddFinished(f);
            if (!initial) { _generatedDone += r.OutputTokens; RequestFinished?.Invoke(f); }
        }
        _strataLast = Math.Max(0, m.Requests.Count > 0 ? m.Requests.Max(r => r.Time) : 0);

        var l = m.Live;
        int ctxMax = m.MaxContext > 0 ? m.MaxContext : Props?.NCtx ?? 0;
        double frac = l.Reading && l.PromptTotal > 0 ? Math.Clamp((double)l.PromptRead / l.PromptTotal, 0, 1) : -1;
        long task = l.Busy ? m.TotalRequests + 1 : -1;
        var slot = new SlotView(0, l.Busy, l.Reading, l.Busy && !l.Reading ? l.Tps : 0, l.Busy ? l.Generated : 0,
            l.Busy ? l.PromptTokens + l.Generated : 0, ctxMax, l.Busy ? l.MaxTokens : 0, l.Reading ? l.PromptRead : l.PromptTokens, frac, task);
        Slots = new[] { slot };
        NoteTasks();
        _generatedRunning = slot.Generated;
        Current = slot.Tps;
        if (ReadyAt != null && FirstTokenAt == null && slot.Tps > 0) FirstTokenAt = DateTime.Now;
        AddHistory(slot.Tps, slot.ReadingPrompt);
        return true;
    }

    // Nicht erreichbar (oder lädt noch): letzte Werte verwerfen, Verlauf läuft mit Nullen weiter
    private void GoOffline(bool loading)
    {
        Online = false; Loading = loading; Sleeping = false;
        Slots = Array.Empty<SlotView>(); Model = "–"; ModelFileGb = null;
        QueueCount = null;
        Spec = default;
        _mem = MemInfo.Empty;
        _memReset = true;                              // PDH-Abfrage und CPU-Zeiten im Hintergrund-Task neu beginnen
        _prev.Clear(); _live.Clear(); _progress.Clear();
        _generatedRunning = 0;
        AddHistory(0, false); Current = 0;
    }

    // /v1/models alle 15 s (Modellwechsel); Modellgröße aus meta.size, sonst aus der Modelldatei laut /props
    private async Task QueryModelAsync()
    {
        try
        {
            using var m = JsonDocument.Parse(await GetStringAsync("/v1/models"));
            string id = "–";
            long? size = null;
            if (m.RootElement.ValueKind == JsonValueKind.Object && m.RootElement.TryGetProperty("data", out var data) &&
                data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0 &&
                data[0].ValueKind == JsonValueKind.Object)
            {
                if (data[0].TryGetProperty("id", out var idp) && idp.ValueKind == JsonValueKind.String) id = idp.GetString() ?? "–";
                if (data[0].TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object &&
                    meta.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.Number && sz.TryGetInt64(out var bytes) && bytes > 0) size = bytes;
            }
            Model = id;
            if (size != null) ModelFileGb = size.Value / 1073741824.0;
        }
        catch { }
    }

    // /props: Schlafzustand, Bauversion, Modellpfad. Weckt einen schlafenden Server nicht auf.
    private async Task QueryPropsAsync(DateTime now)
    {
        _lastPropsQuery = now;
        try
        {
            var raw = await GetStringAsync("/props");
            var p = LlamaProps.Parse(raw);
            if (p == null) return;
            Props = p; PropsJson = raw;
            Sleeping = p.IsSleeping;
            if (ModelFileGb == null && p.ModelPath is { Length: > 0 } path && File.Exists(path))
                ModelFileGb = new FileInfo(path).Length / 1073741824.0;
        }
        catch { }
    }

    // Alle paar Sekunden, nie auf dem UI-Thread: die Abfragen (PDH, Prozesse) können ein paar ms dauern
    private void StartMemoryQuery(DateTime now)
    {
        if (_memBusy || (now - _lastMemQuery).TotalSeconds < 3) return;
        _lastMemQuery = now;
        _memBusy = true;
        bool online = Online;
        _ = Task.Run(() =>
        {
            try { ReadMemory(online); }
            catch { }
            finally { _memBusy = false; }
        });
    }

    // Nur für Server auf diesem Rechner (mit bekannter PID): ist der Server online, dazu GPU-Speicher (PDH), RAM,
    // CPU und Clients. Läuft im Hintergrund-Task (nie zwei gleichzeitig je Server).
    private void ReadMemory(bool online)
    {
        lock (_memLock)
        {
            if (_disposed) return;
            if (_memReset)
            {
                _memReset = false;
                _gpuQuery?.Dispose(); _gpuQuery = null; _cpuPrevPid = 0;
            }
            var info = Info;
            if (info.Pid is not int pid || !online)
            {
                _mem = MemInfo.Empty;
                return;
            }
            // Strata: der lauschende Python-Server startet die Engine als Kindprozess; VRAM liegt dort, RAM und CPU zählen beide
            int? engine = IsStrata == true ? FindDescendant(pid, StrataApi.EngineProcess, 3) : null;
            int gpuPid = engine ?? pid;
            if (_gpuQuery == null || _gpuQuery.Pid != gpuPid)
            {
                _gpuQuery?.Dispose();
                _gpuQuery = _platform.OpenGpuMemory(gpuPid);
            }
            var clients = _namer.Names(_net().Connections, info.Port, Environment.ProcessId);
            var gm = _gpuQuery?.Read();
            double? cpuPct = null;
            double? ram = null, commit = null;
            var usage = _platform.ReadUsage(pid);
            if (engine is int ep && _platform.ReadUsage(ep) is { } eu)
                usage = usage == null ? eu : new ProcessUsage(usage.WorkingSetGb + eu.WorkingSetGb, usage.PrivateGb + eu.PrivateGb, usage.CpuTime + eu.CpuTime);
            if (usage is { } u)
            {
                // RAM = Prozess plus alle Nachfahren (venv-Starter → Python → Engine); eigene Kindserver (LM Studio) zählen
                // in WithChildren, deshalb hier ausgenommen
                HashSet<int>? managed = info.Children.Count == 0 ? null : info.Children.Select(c => c.Pid).ToHashSet();
                ram = ProcessTree.WorkingSetGb(_platform, pid, managed) ?? u.WorkingSetGb; commit = u.PrivateGb;
                var at = DateTime.Now;
                if (_cpuPrevPid == gpuPid && at > _cpuPrevAt && u.CpuTime >= _cpuPrev)
                    cpuPct = Math.Clamp(100.0 * (u.CpuTime - _cpuPrev).TotalSeconds / ((at - _cpuPrevAt).TotalSeconds * _platform.ProcessorCount), 0, 100);
                _cpuPrev = u.CpuTime; _cpuPrevAt = at; _cpuPrevPid = gpuPid;
            }
            _mem = new MemInfo(gm?.DedicatedGb, gm?.SharedGb, ram, commit, cpuPct, clients);
            ReadPaging(info, gpuPid);
        }
    }

    // Nachfahre mit diesem Programmnamen (Breitensuche, höchstens depth Ebenen: venv-python -> python -> strata)
    private int? FindDescendant(int pid, string name, int depth)
    {
        var level = new List<int> { pid };
        for (int d = 0; d < depth && level.Count > 0; d++)
        {
            var next = new List<int>();
            foreach (var p in level)
                foreach (var c in _platform.ChildProcesses(p))
                {
                    if (string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) return c.Pid;
                    next.Add(c.Pid);
                }
            level = next;
        }
        return null;
    }

    public void Dispose()
    {
        lock (_memLock)
        {
            _disposed = true;
            _gpuQuery?.Dispose(); _gpuQuery = null;
        }
        var kids = Children;
        Children = Array.Empty<ServerWatcher>();
        foreach (var k in kids) k.Dispose();
    }

    // Zeit seit der letzten Arbeit (Token oder Prompt lesen), am Anfang seit dem ersten Messwert; null = noch keiner
    private DateTime? _lastWork;
    public TimeSpan? QuietFor => _lastWork is DateTime t ? DateTime.Now - t : null;

    private void AddHistory(double v, bool readingPrompt)
    {
        if (v > 0 || readingPrompt || _lastWork == null) _lastWork = DateTime.Now;
        History[_historyHead] = v;
        _promptFlags[_historyHead] = readingPrompt;
        _histAt[_historyHead] = DateTime.Now;
        _historyHead = (_historyHead + 1) % HistoryLength;
        if (HistoryCount < HistoryLength) HistoryCount++;
    }

    // Lesephasen der letzten Anfragen (neueste zuerst) als Bereiche der Kurve. Ohne Lesezeit, ohne Uhrzeit oder ohne
    // Probe innerhalb der Lesezeit fehlt eine Anfrage (eine Lesephase, die zwischen zwei Proben liegt, ist nicht sichtbar).
    public IReadOnlyList<ReadPhase> ReadPhases()
    {
        var list = new List<ReadPhase>();
        foreach (var f in Finished)
        {
            if (f.Seen is not DateTime seen || f.PromptSec <= 0) continue;
            var start = seen.AddSeconds(-f.Seconds);
            var end = start.AddSeconds(f.PromptSec);
            int from = -1, to = -1;
            for (int i = 0; i < HistoryCount; i++)
            {
                var at = _histAt[(_historyHead - HistoryCount + i + HistoryLength) % HistoryLength];
                if (at < start || at > end) continue;
                if (from < 0) from = i;
                to = i;
            }
            if (from >= 0) list.Add(new ReadPhase(from, to, f.PromptTokens, f.PromptReused, f.PromptSec));
        }
        return list;
    }

    // Seit wann jede laufende Aufgabe (Slot-Task) arbeitet: für die Anfragespur unter der Kurve (Platz 9)
    private readonly Dictionary<(int Slot, long Task), DateTime> _taskSeen = new();

    private void NoteTasks()
    {
        lock (_taskSeen)
        {
            var now = DateTime.Now;
            var busy = Slots.Where(v => v.Busy).Select(v => (v.Id, v.Task)).ToHashSet();
            foreach (var k in _taskSeen.Keys.Where(k => !busy.Contains(k)).ToList()) _taskSeen.Remove(k);
            foreach (var k in busy) _taskSeen.TryAdd(k, now);
        }
    }

    // Anfragen als Bereiche der Kurve (UI-Top-10, Platz 9): fertige aus dem Log (Ende = gesehen, Anfang = Ende − Dauer),
    // laufende aus den Slots (seit die Aufgabe zuerst arbeitete). Ohne Probe in ihrer Zeit fehlt eine Anfrage.
    public IReadOnlyList<RequestSpan> RequestSpans()
    {
        var list = new List<RequestSpan>();
        foreach (var f in Finished)
        {
            if (f.Seen is not DateTime seen) continue;
            var (from, to) = Range(seen.AddSeconds(-Math.Max(0, f.Seconds)), seen);
            if (from < 0) continue;
            string tip = Strings.ChartReqTip(f.Client, f.PromptTokens, f.GenTokens, f.GenTps, f.Seconds, f.Status);
            list.Add(new RequestSpan(from, to, false, f.Status != ReqStatus.Done, tip));
        }
        lock (_taskSeen)
            foreach (var ((slot, _), since) in _taskSeen)
            {
                var (from, _) = Range(since, DateTime.Now);
                if (from >= 0) list.Add(new RequestSpan(from, HistoryCount - 1, true, false, Strings.ChartReqRunning(slot, (DateTime.Now - since).TotalSeconds)));
            }
        return list;
    }

    private (int From, int To) Range(DateTime start, DateTime end)
    {
        int from = -1, to = -1;
        for (int i = 0; i < HistoryCount; i++)
        {
            var at = _histAt[(_historyHead - HistoryCount + i + HistoryLength) % HistoryLength];
            if (at < start || at > end) continue;
            if (from < 0) from = i;
            to = i;
        }
        return (from, to);
    }

    // Liest nur neue, vollständige Zeilen (bis zum letzten Zeilenumbruch) per Byte-Offset.
    // _logPos rückt erst nach erfolgreichem Lesen vor.
    private void ReadLog()
    {
        var path = Log;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        string text;
        bool initial = _logPos < 0;
        long newPos;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long len = fs.Length;
            long pos = _logPos;
            bool skipPartial = false, restarted = false;
            if (initial)
            {
                pos = Math.Max(0, len - 256 * 1024);   // beim Start die letzten 256 KB
                skipPartial = pos > 0;
                ReadHeader(fs, len);
            }
            else if (len < pos)   // Log neu angelegt: Serverneustart
            {
                pos = 0; restarted = true;
                ReadHeader(fs, len);
            }
            const long max = 4L * 1024 * 1024;
            if (len - pos > max) { pos = len - max; skipPartial = true; }

            if (restarted)   // alter Zustand gehört zum früheren Serverlauf
            {
                _live.Clear(); _pending.Clear(); _cancelled.Clear(); _progress.Clear();
                _doneTasks.Clear(); _doneOrder.Clear(); _maxTok.Clear();
            }
            if (len == pos) { _logPos = pos; return; }

            var buf = new byte[len - pos];
            fs.Seek(pos, SeekOrigin.Begin);
            int got = 0;
            while (got < buf.Length) { int r = fs.Read(buf, got, buf.Length - got); if (r <= 0) break; got += r; }
            if (got <= 0) return;

            int last = Array.LastIndexOf(buf, (byte)'\n', got - 1);
            if (last < 0) { if (restarted) _logPos = 0; return; }   // noch keine vollständige Zeile: beim nächsten Mal weiter
            int from = skipPartial ? Array.IndexOf(buf, (byte)'\n') + 1 : 0;   // angeschnittene erste Zeile verwerfen
            text = Encoding.UTF8.GetString(buf, from, last + 1 - from);
            newPos = pos + last + 1;
        }
        catch { return; }
        _logPos = newPos;

        foreach (var line in text.Split('\n'))
        {
            if (line.Length < 20) continue;
            try { ParseLine(line, initial); } catch { /* eine unverständliche Zeile überspringen */ }
        }
        if (_pending.Count > 64)   // nie abgeschlossene Aufgaben nicht ewig mitschleppen
            foreach (var k in _pending.Keys.Order().Take(_pending.Count - 32).ToList()) _pending.Remove(k);
        if (_cancelled.Count > 64) _cancelled.Clear();
    }

    private static int I(Match m, int g) => LogPatterns.I(m, g);
    private static double D(Match m, int g) => LogPatterns.D(m, g);

    private void ParseLine(string line, bool initial)
    {
        Match m;
        if ((m = LogPatterns.Live().Match(line)).Success)
        {
            int slot = I(m, 1), t = I(m, 2);
            Pend(t).LastGen = I(m, 3);
            if (!initial)   // alte Werte aus dem Start-Log nicht als "frisch" behandeln
                _live[slot] = (t, D(m, 5), DateTime.Now);
        }
        else if ((m = LogPatterns.Prompt().Match(line)).Success)
        {
            var p = Pend(I(m, 1));
            p.PromptTok = I(m, 3);
            p.PromptTps = D(m, 4);
        }
        else if ((m = LogPatterns.Eval().Match(line)).Success)
        {
            var p = Pend(I(m, 1));
            p.GenTok = I(m, 3);
            p.GenTps = D(m, 4);
            p.TotalSec = Math.Max(p.TotalSec, D(m, 2) / 1000);
        }
        else if ((m = LogPatterns.Total().Match(line)).Success)
            Pend(I(m, 1)).TotalSec = D(m, 2) / 1000;
        else if ((m = LogPatterns.Progress().Match(line)).Success)
        {
            if (!initial) _progress[I(m, 1)] = (I(m, 2), D(m, 4), DateTime.Now);
        }
        else if ((m = LogPatterns.Cancel().Match(line)).Success)
            _cancelled.Add(I(m, 1));
        else if ((m = LogPatterns.Release().Match(line)).Success)
            OnRelease(I(m, 1), I(m, 2), m.Groups[4].Value == "1", initial);
    }

    // Serverstart-Zeilen am Loganfang (kv_unified, Modellpuffer beim Laden); nur beim ersten Lesen und nach Neustart des
    // Servers. Die Pufferzeilen stehen nach den Metadaten des Modells, deshalb mehr als die ersten 64 KB.
    private void ReadHeader(FileStream fs, long len)
    {
        try
        {
            var buf = new byte[(int)Math.Min(len, 512 * 1024)];
            fs.Seek(0, SeekOrigin.Begin);
            int got = fs.Read(buf, 0, buf.Length);
            string head = Encoding.UTF8.GetString(buf, 0, got);
            var m = LogPatterns.Unified().Match(head);
            if (m.Success) Unified = m.Groups[1].Value == "true";
            var buffers = ModelBuffers.Parse(head);
            if (buffers.Count > 0) Buffers = buffers;
        }
        catch { }
    }

    // Modellpuffer aus dem Ladelog (Größe je Gerät; „…_Mapped“ = bleibt in der eingeblendeten Datei). Leer = unbekannt.
    public IReadOnlyList<ModelBuffer> Buffers { get; private set; } = Array.Empty<ModelBuffer>();
    // Nachladen von der Platte: harte Seitenfehler, Anteil der Modelldatei im RAM, geschätztes Lesen (Abschnitt „Storage“)
    public PagingTracker Paging { get; } = new();
    private DateTime _lastResidency;

    // In der Speicherabfrage: Seitenfehler bei jedem Durchlauf, den RAM-Anteil der Modelldatei seltener (er ist teurer)
    private void ReadPaging(ServerInfo info, int pid)
    {
        var now = DateTime.Now;
        bool residencyNow = (now - _lastResidency).TotalSeconds >= 6;
        MappedFileResidency? residency = null;
        if (residencyNow)
        {
            _lastResidency = now;
            if (Kind == BackendKind.LlamaCpp && info.ModelPath is { Length: > 0 } mp)
            {
                try
                {
                    string full = Path.IsPathRooted(mp) ? mp : Path.GetFullPath(mp, info.WorkingDir ?? Environment.CurrentDirectory);
                    residency = _platform.ReadMappedResidency(pid, full);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { }
            }
        }
        Paging.Sample(now, pid, _platform.ReadHardFaults(pid), residency, residencyNow);
    }

    private Pending Pend(int task)
    {
        if (!_pending.TryGetValue(task, out var p)) _pending[task] = p = new Pending();
        return p;
    }

    private void OnRelease(int slot, int task, bool truncated, bool fromLog)
    {
        _pending.Remove(task, out var r);
        bool cancelled = _cancelled.Remove(task);
        _live.Remove(slot);
        if (r == null && !cancelled) return;
        r ??= new Pending();
        int gen = r.GenTok > 0 ? r.GenTok : r.LastGen;   // abgebrochen: Token aus der letzten n_gen-Zeile
        if (gen == 0 && !cancelled) return;
        bool atLimit = _maxTok.TryGetValue(task, out var mt) && mt > 0 && gen >= mt;   // Antwort lief ins max_tokens-Limit
        _maxTok.Remove(task);
        if (_maxTok.Count > 64) _maxTok.Clear();
        var status = cancelled ? ReqStatus.Cancelled : truncated || atLimit ? ReqStatus.Truncated : ReqStatus.Done;
        // Wiederverwendet = ganzer Prompt (aus /slots) minus die gelesenen Token (aus dem Log); ohne Prompt-Länge unbekannt
        int total = _promptTotal.Remove(task, out var pt) ? pt : 0;
        int reused = total > 0 && total >= r.PromptTok ? total - r.PromptTok : -1;
        var f = new FinishedRequest(++_seqCounter, Name, Model, task, slot, r.PromptTok, r.PromptTps, r.GenTps, gen, r.TotalSec,
            fromLog ? null : DateTime.Now, status, fromLog ? "" : string.Join(" + ", Clients), total, Key, fromLog ? -1 : reused);
        AddFinished(f);
        if (_doneTasks.Add(task)) { _doneOrder.Enqueue(task); if (_doneOrder.Count > 256) _doneTasks.Remove(_doneOrder.Dequeue()); }
        if (!fromLog) { _generatedDone += gen; RequestFinished?.Invoke(f); }
    }
}

// Ein Slot aus Basalts /slots (eigene Feldnamen statt llama.cpp's next_token/id_task). Gemessen an Basalt 0.7.3:
// {"id":0,"is_processing":true,"state":"decoding","tok_s":192.2,"generated":53,"max_tokens":32768,"prompt_tokens":54916,
//  "prefill_done":54916,"reused":54856,"ctx_used":54969,"started":1797094645.53,...}. prefill_done zählt die
// wiederverwendeten Token mit; llama.cpp zählt sie nicht zu n_prompt_tokens_processed, darum hier abgezogen.
internal sealed record BasaltSlot(long Task, int Generated, int CtxUsed, int PromptDone, int PromptCached, int MaxTokens, double Tps)
{
    public static BasaltSlot? TryRead(JsonElement s)
    {
        if (s.ValueKind != JsonValueKind.Object || s.TryGetProperty("next_token", out _) || !s.TryGetProperty("tok_s", out var tk)
            || tk.ValueKind != JsonValueKind.Number || !s.TryGetProperty("generated", out _)) return null;
        long task = s.TryGetProperty("started", out var st) && st.ValueKind == JsonValueKind.Number ? (long)(st.GetDouble() * 1000) : -1;
        int prompt = Int(s, "prompt_tokens"), done = Int(s, "prefill_done"), reused = Int(s, "reused", -1);
        int read = reused >= 0 ? Math.Max(0, done - reused) : done;
        return new BasaltSlot(task, Int(s, "generated"), Int(s, "ctx_used", prompt), read, reused, Int(s, "max_tokens"), tk.GetDouble());
    }

    private static int Int(JsonElement e, string name, int def = 0) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : def;
}
