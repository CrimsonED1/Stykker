using Stykker.Shared.Net;
using Stykker.Shared.Disk;

namespace StykkerLlm.Core;

// Anhaltender Hinweis für die Oberfläche (z. B. „Ziel-Kontext zu klein"): bleibt sichtbar, bis der Nutzer ihn bestätigt.
// LogFile ist gesetzt, wenn die Logdatei des betroffenen Servers weiterhilft (Knopf „Open log").
public sealed record MonitorNotice(string Text, bool Alarm = false, string? LogFile = null);

// Der Messtakt ohne Oberfläche: Erkennung, Abfragen der Server, Bibliothek, Proxys, Aufnahmen, GPU- und Systemwerte, Alarme und
// Aufräumen (Logs, Aufnahmen, Bibliothek im Nur-Lesen-Modus). Die Oberfläche (MAUI) ruft TickAsync im Takt auf,
// zeichnet danach den Zustand und hört auf die Ereignisse Notice und Alarm. Die Plattform gehört dem Aufrufer.
public sealed class MonitorEngine : IDisposable
{
    private const double VramWarnGb = 1.0;

    private readonly HttpClient _http;
    // Client für Benchmarks (ohne Zeitgrenze); der Simulator setzt seinen eigenen, damit Benchmarks auch dort laufen
    public Func<HttpClient>? BenchClient { get; set; }
    private readonly bool _ownsHttp;
    private readonly Func<DateTime> _now;
    private bool _discovered, _polling, _vramLow, _disposed;
    private DateTime _lastGpuRead = DateTime.MinValue, _lastProcQuery = DateTime.MinValue, _lastPrune = DateTime.MinValue, _lastRecover = DateTime.MinValue;
    private volatile bool _procBusy;
    private volatile List<(string Name, double Gb)> _vramTop = new();

    public IPlatform Platform { get; }
    public AppPaths Paths { get; }
    public AppSettings Settings { get; }
    public Library Library { get; }
    public ServerRegistry Registry { get; }
    // Neustarts an der Karte mit ihrem Zustandsband (UI-Top-10, Platz 5)
    public RestartBoard Restarts { get; } = new();
    public RecordingManager Recorder { get; }
    public ProxyManager Proxies { get; }
    // Zähler der Wege des Proxys seit Serverstart (Zeile „Routed“ in der Proxy-Karte)
    public ProxyRouteCounts RouteCounts { get; } = new();
    // Verbrauch der Cloud-Anbieter je Tag (Anfragen, Fehler, Ausgabe-Token); siehe CloudUsage
    public CloudUsage CloudUsage { get; }
    // Schalter „Claude Desktop auf den Stykker-Proxy" (3P-Ablage der App)
    public ClaudeDesktop Claude { get; }
    // Alle Proxy-Clients (Kopfleiste, Client-Dialog, Aktionen client.*); heute nur Claude (Clients/ProxyClients.cs)
    public ProxyClients Clients { get; }
    public RequestLog Csv { get; }
    // Jede Anfrage über den Proxy mit dem gewünschten Modellnamen und dem Ziel (proxy.csv neben requests.csv)
    public ProxyLog ProxyCsv { get; }
    // Hinweis für die Oberfläche, wenn der Pfad des Anfrageprotokolls außerhalb des Protokoll- und Datenordners lag und ersetzt wurde; sonst null
    public string? CsvLogNote { get; }

    public IReadOnlyList<ServerWatcher> Servers => Registry.Servers;
    public GpuSample? Gpu { get; private set; }
    public SystemSample? Sys { get; private set; }
    // Arbeitsspeicher laut Firmware: ändert sich im Betrieb nicht, deshalb einmal gelesen (U14)
    private MemoryInfo? _memory; private bool _memoryRead;
    public MemoryInfo? Memory { get { if (!_memoryRead) { _memoryRead = true; try { _memory = Platform.ReadMemoryInfo(); } catch (Exception ex) when (ex is not OutOfMemoryException) { _memory = null; } } return _memory; } }
    public IReadOnlyList<(string Name, double Gb)> VramTop => _vramTop;
    private volatile List<(string Name, double Gb)> _ramTop = new();
    // größte RAM-Belegungen je Programm (alle 5 s, Hintergrund-Task)
    public IReadOnlyList<(string Name, double Gb)> RamTop => _ramTop;
    // GPU-Auslastung je Prozess in Prozent (alle 5 s, Hintergrund-Task) – für die Liste in den GPU-Details
    private volatile List<(string Name, double Percent)> _gpuUtilTop = new();
    public IReadOnlyList<(string Name, double Percent)> GpuUtilTop => _gpuUtilTop;
    // Modelle auf der Karte ohne Server-API, z. B. eine Sprachausgabe als Python-Skript (alle 5 s, Hintergrund-Task)
    private readonly GpuModelWatch _gpuModelWatch;
    private volatile IReadOnlyList<GpuModel> _gpuModels = Array.Empty<GpuModel>();
    public IReadOnlyList<GpuModel> GpuModels => _gpuModels;
    // Laufwerke (jede Sekunde; die Raten brauchen zwei Abtastungen) und die Prozesse mit dem meisten Platten-E/A (alle 5 s)
    public DiskSample? Disks { get; private set; }
    // Netzwerk-Durchsatz aller Adapter (mit den Laufwerken jede Sekunde; der erste Wert kommt mit der zweiten Messung)
    public NetSample? Net { get; private set; }
    private DateTime _lastDiskRead = DateTime.MinValue;
    private volatile List<ProcessIoRow> _diskProcs = new();
    public IReadOnlyList<ProcessIoRow> DiskProcesses => _diskProcs;
    public DiskHistory DiskHistory { get; } = new();
    public GpuHistory GpuHistory { get; } = new();
    private const int DiskProcessCount = 12;
    public int Ticks { get; private set; }
    // Ausnahme des letzten Takts (der nächste Takt versucht es neu); null = alles gut
    public Exception? LastError { get; private set; }
    // GPU-Werte in jedem Takt lesen (Testläufe mit Bild); Aufnahmen tun das ohnehin
    public bool ForceGpuEveryTick { get; set; }
    public bool GpuEveryTick => ForceGpuEveryTick || Recorder.Active;
    // Kurze Meldung für die Oberfläche (z. B. "Recording saved …")
    public event Action<string>? Notice;
    // Etwas, das die Aufmerksamkeit des Nutzers verdient (Taskleiste blinken lassen): "low VRAM", "reply truncated", "request cancelled"
    public event Action<string>? Alarm;
    // Anhaltender Hinweis: bleibt in der Oberfläche stehen, bis DismissNotice() gerufen wird
    public MonitorNotice? CurrentNotice { get; private set; }
    public void DismissNotice() => CurrentNotice = null;
    // Anhaltenden Hinweis setzen (Proxy-Hinweis, Skript, Prüfung); null leert ihn
    public void SetNotice(string text, string? logFile = null) => CurrentNotice = new MonitorNotice(text, LogFile: logFile);
    // Die Liste der Aufnahmen hat sich geändert (Aufnahme beendet, gelöscht)
    public event Action? RecordingsChanged;
    // Ein lokaler Server ist verschwunden, ohne vom Monitor gestoppt worden zu sein (Absturz, Fenster zu, von außen beendet)
    public event Action<ServerLost>? ServerLost;
    /// <summary>Ein Server ist so lange still, dass sein Profil ihn jetzt entladen möchte.</summary>
    public event Action<ServerWatcher, Profile>? IdleUnloadDue;

    // Leerlauf-Entladen: merkt sich, wann jeder Server zuletzt gearbeitet hat, und meldet die,
    // deren Profil nach den eingestellten Minuten nichts mehr zu tun hat. Das Stoppen/Entladen macht der Aufrufer –
    // die Engine weiß nicht, wie man einen Server beendet.
    private void CheckIdleUnload(IReadOnlyList<ServerWatcher> servers, DateTime now)
    {
        foreach (var s in servers)
        {
            if (IdleUnload.IsBusy(s)) { s.MarkBusy(now); continue; }
            var profile = FindProfileFor(s);
            if (profile == null || IdleUnload.MinutesOf(profile) <= 0) continue;
            if (IdleUnload.Due(profile, s, now)) IdleUnloadDue?.Invoke(s, profile);
        }
    }

    // Welches gespeicherte Profil gehört zu diesem Server? Über den Bibliotheksschlüssel (Programm + Argumente);
    // hat der Startkoordinator etwas ergänzt, hilft der Port.
    private Profile? FindProfileFor(ServerWatcher s)
    {
        if (s.Info.Program is { Length: > 0 } program)
        {
            var key = Library.CompareKey(program, s.Info.Args, s.Info.WorkingDir);
            var byKey = Library.Profiles.FirstOrDefault(p => Library.CompareKey(p.Program, p.Args, p.WorkingDir) == key);
            if (byKey != null) return byKey;
        }
        return s.Info.Port is int port ? Library.Profiles.FirstOrDefault(p => p.Port == port) : null;
    }

    // Simulation != null: Engine des Simulators (eigene Daten, simulierte Plattform); Starten echter Programme ist dann ausgeschlossen
    public SimWorld? Simulation { get; }
    // Nur beobachten, nichts schreiben (zweite Oberfläche neben der GUI, z. B. "stykker status"): Bibliothek als Momentaufnahme,
    // kein requests.csv, keine Proxys, kein Aufräumen, keine Aufnahmen
    public bool ReadOnly { get; }
    public bool IsSimulated => Simulation != null;

    public MonitorEngine(IPlatform platform, AppPaths paths, AppSettings settings, HttpClient? http = null, Library? library = null, Func<DateTime>? now = null,
        SimWorld? simulation = null, Func<int, RouterProxy>? proxyFactory = null, bool readOnly = false)
    {
        Platform = platform; Paths = paths; Settings = settings; Simulation = simulation; ReadOnly = readOnly;
        _gpuModelWatch = new GpuModelWatch(platform);
        _now = now ?? (() => DateTime.Now);
        _ownsHttp = http == null;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        Library = library ?? (readOnly ? Library.LoadSnapshot(paths.LibraryFile) : Library.Load(paths.LibraryFile));
        // Startbestätigung: Schlüssel aus confirm.key (DPAPI), sonst gilt keine gespeicherte Bestätigung (siehe ConfirmKey)
        if (library == null) Library.ConfirmKey = ConfirmKey.LoadOrCreate(paths.ConfirmKeyFile, platform, create: !readOnly && simulation == null);
        var limits = settings.Limits;
        Recorder = new RecordingManager(paths.RecordingsDir);
        Recorder.ApplyLimits(limits);
        Registry = new ServerRegistry(platform, _http, Library, settings.ManualServers) { StartTimeout = settings.StartTimeout };
        Registry.RequestFinished += OnRequestFinished;
        Registry.ServerLost += l => ServerLost?.Invoke(l);
        var csvPath = paths.ResolveCsvLog(settings.CsvLog, out var csvNote);
        CsvLogNote = csvNote;
        // Ungültigen Pfad einmal bereinigen (Standard = Datenordner), sonst erscheint der Hinweis bei jedem Start
        if (csvNote != null && !readOnly) { settings.CsvLog = null; try { settings.Save(); } catch { } }
        Csv = new RequestLog(readOnly ? null : csvPath) { MaxBytes = limits.MaxCsvBytes };
        CloudUsage = new CloudUsage(readOnly ? null : paths.CloudUsageFile);
        ProxyCsv = new ProxyLog(readOnly ? null : Path.Combine(paths.LogsDir, "proxy.csv")) { MaxBytes = limits.MaxCsvBytes };
        _providerKeys = readOnly ? null : new ProviderKeys(paths.Root, platform);
        Proxies = new ProxyManager(() => Registry.Servers, settings, OnProxyRecord, factory: proxyFactory, http: _http,
            keys: _providerKeys);
        Claude = new ClaudeDesktop(platform, () => Proxies.Port, paths.Root);
        if (!readOnly)
        {
            var debugDir = Path.Combine(paths.LogsDir, "proxy-debug");
            Proxies.DebugBody = (r, body) => { if (Settings.ProxyDebug) ProxyLog.WriteDebug(debugDir, r, body); };
        }
        // Die Proxy-Clients: Claude Desktop und Claude Code. Hier kommt Codex dazu (Clients/ProxyClients.cs).
        Clients = new ProxyClients(new IProxyClient[]
        {
            new ClaudeClient(Claude, () => Proxies.Running, () => Proxies.Port, ClientProbe.System(), new ProcessClientStarter()),
        });
        // Hinweise des Proxys (z. B. „Ziel-Kontext zu klein") als anhaltenden Hinweis setzen (bleibt bis „Dismiss")
        Proxies.Hint += text =>
        {
            var key = Proxies.ServedKey();
            var log = key == null ? null : Registry.Servers.FirstOrDefault(s => s.Key == key)?.Log;
            SetNotice(text, log);
            Notice?.Invoke(text);
        };

        // Aufräumen nach Abstürzen (Hintergrund): Temp-Dateien, Aufnahmen ohne Ende-Zeile. Nicht im Nur-Lesen-Modus: dort
        // läuft vielleicht die GUI daneben, und ihre gerade laufende Aufnahme hat noch keine Ende-Zeile.
        if (!readOnly) _ = Task.Run(async () =>
        {
            AtomicFile.CleanTemp(paths.Root, TimeSpan.FromHours(1));
            AtomicFile.CleanTemp(paths.RecordingsDir, TimeSpan.FromHours(1));
            if (await Recorder.RepairAsync() > 0) RecordingsChanged?.Invoke();
        });
    }

    // ── Modelltest der Sicherheitsprüfung (ClassifierTest): je Cloud-Anbieter, ein Lauf je Engine ──

    private readonly ProviderKeys? _providerKeys;
    // Ein Modelltest zur Zeit – Sicherheitsprüfung oder Bilder –, beide gehen an dieselben Anbieter. Stoppen gilt für den laufenden.
    private readonly object _classifierGate = new();
    private bool _classifierBusy;
    private CancellationTokenSource? _classifierCts;
    // Der letzte Bildtest („Test vision models“); null = noch keiner gestartet
    public VisionTest? VisionRun { get; private set; }
    // Der HttpClient des Bildtests (Tests setzen einen Fake); sonst ein eigener ohne Zeitgrenze, die Klasse begrenzt je Anfrage
    public Func<HttpClient>? VisionClient { get; set; }
    // Der letzte Modelltest (läuft er gerade, ist Running gesetzt); null = noch keiner gestartet
    public ClassifierTest? ClassifierRun { get; private set; }
    // Der HttpClient des Modelltests (Tests setzen einen Fake); sonst ein eigener ohne Zeitgrenze, die Klasse begrenzt je Anfrage
    public Func<HttpClient>? ClassifierClient { get; set; }

    // Startet den Modelltest für einen eingetragenen Anbieter. Ohne Schlüssel oder ohne gelistete Modelle geht nichts ins Netz.
    // retryUnavailable: Modelle, die beim letzten Lauf 404 geantwortet haben, werden auch dieses Mal gefragt
    public bool StartClassifierTest(string providerUrl, bool retryUnavailable, out string? error)
    {
        error = null;
        if (ReadOnly || _providerKeys == null) { error = Strings.ReadOnlyEngine; return false; }
        if (!TestSource(providerUrl, out var url, out var listed, out var local, out error)) return false;

        // Ein Lauf je Engine: der Schalter gilt schon ab hier, nicht erst wenn der Hintergrund-Task läuft
        CancellationTokenSource cts;
        lock (_classifierGate)
        {
            if (_classifierBusy) { error = Strings.ClassifierTestRunning; return false; }
            _classifierBusy = true;
            _classifierCts?.Dispose();
            cts = _classifierCts = new CancellationTokenSource();
        }
        ClassifierTest run;
        bool ownsHttp = ClassifierClient == null;
        HttpClient http;
        try
        {
            var request = ClassifierTest.PickRequest(Path.Combine(Paths.LogsDir, "proxy-debug"));
            http = ClassifierClient?.Invoke() ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            // Die angehakten Modelle des Anbieters laufen zuerst
            var offered = Proxies.ProviderStates().Where(p => p.Url.Equals(url, StringComparison.OrdinalIgnoreCase)).SelectMany(p => p.Offered).ToArray();
            run = new ClassifierTest(url, listed, request, _providerKeys, http, Path.Combine(Paths.LogsDir, ClassifierTest.CsvFile), _now,
                offered: offered, deadPath: Path.Combine(Paths.LogsDir, ClassifierTest.DeadFile), retryUnavailable: retryUnavailable, local: local);
        }
        catch
        {
            lock (_classifierGate) _classifierBusy = false;   // nichts läuft: der Schalter darf nicht hängen bleiben
            throw;
        }
        ClassifierRun = run;
        _ = Task.Run(async () =>
        {
            try { await run.RunAsync(cts.Token).ConfigureAwait(false); }
            catch (Exception) { }
            finally
            {
                if (ownsHttp) http.Dispose();
                lock (_classifierGate) _classifierBusy = false;
            }
        });
        return true;
    }

    // Was ein Modelltest prüft: ein eingetragener Anbieter (mit Schlüssel und gelisteten Modellen) oder dieser PC
    // (ClassifierTest.LocalSource: die laufenden lokalen Server, ohne Schlüssel). local ist nur für diesen PC gesetzt.
    private bool TestSource(string source, out string url, out string[] models, out IReadOnlyDictionary<string, LocalTestTarget>? local, out string? error)
    {
        url = ProviderKeys.Normalize(source);
        models = Array.Empty<string>();
        local = null;
        error = null;
        if (url == ClassifierTest.LocalSource)
        {
            local = Proxies.LocalTestTargets();
            models = local.Keys.ToArray();
            if (models.Length == 0) { error = Strings.TestNoLocalModels; return false; }
            return true;
        }
        var u = url;
        if (!Proxies.Providers.Any(p => ProviderKeys.Normalize(p.BaseUrl).Equals(u, StringComparison.OrdinalIgnoreCase)))
        { error = Strings.ProxyProviderUnknown; return false; }
        if (!Proxies.HasProviderKey(url)) { error = Strings.ClassifierTestNoKey; return false; }
        // Die Modelle holt ProviderModelLists (gedrosselt, im Hintergrund); beim ersten Mal kann die Liste noch leer sein
        models = Proxies.ProviderModelLists(url).Listed;
        if (models.Length == 0) { error = Strings.ClassifierTestNoModels; return false; }
        return true;
    }

    // Bricht einen laufenden Modelltest ab (Sicherheitsprüfung oder Bilder); die bis dahin gemessenen Zeilen bleiben stehen
    public bool StopClassifierTest()
    {
        lock (_classifierGate)
        {
            if (!_classifierBusy || _classifierCts == null) return false;
            _classifierCts.Cancel();
        }
        return true;
    }

    // Startet den Bildtest für einen eingetragenen Anbieter: dieselben Prüfungen wie beim Modelltest der Sicherheitsprüfung,
    // eigene Datei vision-test.csv, dieselbe Liste der nicht verfügbaren Modelle
    public bool StartVisionTest(string providerUrl, bool retryUnavailable, out string? error)
    {
        error = null;
        if (ReadOnly || _providerKeys == null) { error = Strings.ReadOnlyEngine; return false; }
        if (!TestSource(providerUrl, out var url, out var listed, out var local, out error)) return false;

        CancellationTokenSource cts;
        lock (_classifierGate)
        {
            if (_classifierBusy) { error = Strings.VisionTestRunning; return false; }
            _classifierBusy = true;
            _classifierCts?.Dispose();
            cts = _classifierCts = new CancellationTokenSource();
        }
        VisionTest run;
        bool ownsHttp = VisionClient == null;
        HttpClient http;
        try
        {
            http = VisionClient?.Invoke() ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var offered = Proxies.ProviderStates().Where(p => p.Url.Equals(url, StringComparison.OrdinalIgnoreCase)).SelectMany(p => p.Offered).ToArray();
            run = new VisionTest(url, listed, _providerKeys, http, Path.Combine(Paths.LogsDir, VisionTest.CsvFile), _now,
                offered: offered, deadPath: Path.Combine(Paths.LogsDir, ClassifierTest.DeadFile), retryUnavailable: retryUnavailable, local: local);
        }
        catch
        {
            lock (_classifierGate) _classifierBusy = false;   // nichts läuft: der Schalter darf nicht hängen bleiben
            throw;
        }
        VisionRun = run;
        _ = Task.Run(async () =>
        {
            try { await run.RunAsync(cts.Token).ConfigureAwait(false); }
            catch (Exception) { }
            finally
            {
                if (ownsHttp) http.Dispose();
                lock (_classifierGate) _classifierBusy = false;
            }
        });
        return true;
    }

    // Welche Testanfrage der nächste Test nähme (für den Hinweis im Dialog): die letzte echte Prüfung oder das Beispiel
    public ClassifierRequest ClassifierSample() => ClassifierTest.PickRequest(Path.Combine(Paths.LogsDir, "proxy-debug"));

    // Die Zeilen der Sicherheitsprüfung für einen Anbieter: der letzte Lauf je Modell aus classifier-test.csv (auch nach einem
    // Neustart), darüber die Zeilen des laufenden oder letzten Laufs dieses Anbieters (auch wenn die CSV nicht schreiben konnte)
    public IReadOnlyList<ClassifierResult> ClassifierRows(string providerUrl)
    {
        var url = ProviderKeys.Normalize(providerUrl);
        var run = ClassifierRun;
        var current = run != null && run.ProviderUrl.Equals(url, StringComparison.OrdinalIgnoreCase) ? run.Results : Array.Empty<ClassifierResult>();
        return ModelTestTable.Overlay(ModelTestTable.LastClassifier(Path.Combine(Paths.LogsDir, ClassifierTest.CsvFile), url), current, r => r.Model);
    }

    // Die Auswahlwerte aller Modelle, die ihren letzten Test bestanden haben (dieser PC und alle Anbieter): für die Markierung
    // in den Auswahllisten des Routings. vision = Bildtest, sonst Sicherheitsprüfung.
    public IReadOnlySet<string> PassedChoices(bool vision)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var sources = Proxies.ProviderStates().Select(p => p.Url).Prepend(ClassifierTest.LocalSource);
        foreach (var src in sources)
        {
            var models = vision
                ? VisionRows(src).Where(r => ModelTestTable.AsVision(new[] { r }, r.Model) == ModelTestTable.UseState.Usable).Select(r => r.Model)
                : ClassifierRows(src).Where(r => ModelTestTable.AsAuto(new[] { r }, r.Model) == ModelTestTable.UseState.Usable).Select(r => r.Model);
            foreach (var m in models) set.Add(ProxyPanel.ChoiceValue(src, m));
        }
        return set;
    }

    // Dasselbe für den Bildtest (vision-test.csv und der letzte Bildtest)
    public IReadOnlyList<VisionResult> VisionRows(string providerUrl)
    {
        var url = ProviderKeys.Normalize(providerUrl);
        var run = VisionRun;
        var current = run != null && run.ProviderUrl.Equals(url, StringComparison.OrdinalIgnoreCase) ? run.Results : Array.Empty<VisionResult>();
        return ModelTestTable.Overlay(ModelTestTable.LastVision(Path.Combine(Paths.LogsDir, VisionTest.CsvFile), url), current, r => r.Model);
    }

    // Die letzten Beobachtungen des Proxys (für die Liste „Letzte Anfragen“: Werkzeuge, Denken, Client), neueste zuletzt
    private readonly Queue<ProxyRecord> _recentProxy = new();
    public IReadOnlyList<ProxyRecord> RecentProxy() { lock (_recentProxy) return _recentProxy.ToList(); }

    private void OnProxyRecord(ProxyRecord px)
    {
        lock (_recentProxy)
        {
            _recentProxy.Enqueue(px);
            while (_recentProxy.Count > 64) _recentProxy.Dequeue();
        }
        RouteCounts.Add(px);
        CloudUsage.Add(px);
        // Beobachtung des Proxys an alle laufenden Aufnahmen (Sitzungen sperren intern, der Aufruf kommt von einem Hintergrund-Thread)
        var w = Registry.Servers.FirstOrDefault(x => x.Key == px.ServerKey);
        Recorder.OnProxyRecord(px, w?.Name ?? Proxies.DisplayName(px.ServerKey), w?.Model ?? "");
        if (px.Path != "/v1/models" && px.Path != "/models") ProxyCsv.Append(px, Proxies.DisplayName(px.ServerKey));
    }

    private void OnRequestFinished(FinishedRequest f)
    {
        Csv.Append(f);
        Recorder.OnLogRequest(f, f.ServerKey, f.Model);
        if (f.Status != ReqStatus.Done) Alarm?.Invoke(f.Status == ReqStatus.Truncated ? "reply truncated" : "request cancelled");
    }

    private static async Task SafePollAsync(ServerWatcher s)
    {
        try { await s.PollAsync(); } catch { }
    }

    // Ein Takt (die Oberfläche ruft ihn jede Sekunde auf). Läuft nie doppelt: ein noch laufender Takt lässt den nächsten ausfallen.
    public async Task TickAsync()
    {
        if (_polling || _disposed) return;
        _polling = true;
        try
        {
            var now = _now();
            // Erkennung: der erste Takt wartet auf den ersten Durchlauf, danach läuft sie im Hintergrund (alle 3 s)
            if (!_discovered) { _discovered = true; await Registry.RefreshNowAsync(); }
            else Registry.Maintain(now);
            var servers = Registry.Servers;
            await Task.WhenAll(servers.Select(SafePollAsync));
            Registry.ObserveLibrary(now);
            CheckIdleUnload(servers, now);
            if (!ReadOnly) Proxies.Maintain();
            if (!ReadOnly) Claude.Maintain(now);
            // NVML-Aufrufe sind die teuersten Messungen: im Leerlauf nur alle 2 s (bei Aufnahme jede Sekunde)
            if (Gpu == null || GpuEveryTick || (now - _lastGpuRead).TotalSeconds >= 1.9)
            {
                Gpu = Platform.ReadGpu();
                _lastGpuRead = now;
                if (Gpu is { } gpuSample) GpuHistory.Add(gpuSample);
            }
            if ((now - _lastDiskRead).TotalSeconds >= 0.95)
            {
                _lastDiskRead = now;
                try { Disks = Platform.ReadDisks(); }
                catch { Disks = null; }   // ein Zählerfehler lässt die Karte leer, der Takt läuft weiter
                if (Disks is { } disks) DiskHistory.Add(disks);
                try { Net = Platform.ReadNetwork() ?? Net; }
                catch { Net = null; }
                // Nachladen von der Platte: das Lesen vom Laufwerk der Modelldatei zählt, solange der Server nachlädt
                foreach (var w in Registry.Servers)
                {
                    string? letter = ModelStorage.DriveOf(w.Info.ModelPath);
                    double? read = letter == null ? null
                        : Disks?.Volumes.FirstOrDefault(v => string.Equals(v.Letter, letter, StringComparison.OrdinalIgnoreCase))?.ReadBytesPerSec;
                    w.Paging.Tick(now, read);
                }
            }
            Sys = Platform.ReadSystem();
            if (Recorder.Active)
                foreach (var s in Recorder.Tick(servers, Gpu, Sys)) _ = StopRecordingAsync(s, limitReached: true);
            if (!ReadOnly) AutoRecord(servers, now);
            if (!_procBusy && (now - _lastProcQuery).TotalSeconds >= 5)
            {
                _lastProcQuery = now;
                var serverPids = servers.SelectMany(s => s.Info.Children.Select(c => c.Pid).Append(s.Info.Pid ?? 0))
                    .Concat(Registry.Launches.Select(l => l.Pid)).Where(p => p > 0).ToHashSet();
                _procBusy = true;   // Platzhalter-Abfrage (PDH) nicht auf dem UI-Thread
                _ = Task.Run(() =>
                {
                    try { if (Platform.ReadGpuTop(Math.Clamp(Settings.GpuTopCount > 0 ? Settings.GpuTopCount : 8, 3, 32)) is { } top) _vramTop = top.ToList(); }
                    catch { }
                    try { _gpuUtilTop = Platform.ReadGpuUtilTop(64)?.ToList() ?? new(); }
                    catch { }
                    try { _gpuModels = _gpuModelWatch.Update(Platform.ReadGpuProcesses(), serverPids); }
                    catch { }
                    try { _ramTop = Platform.ReadRamTop(12)?.ToList() ?? new(); }
                    catch { }
                    try { _diskProcs = Platform.ReadDiskProcesses(DiskProcessCount)?.ToList() ?? new(); }
                    catch { }
                    finally { _procBusy = false; }
                });
            }
            CheckVram();
            Csv.Flush();   // nachschreiben, falls die Datei vorher gesperrt war
            if (!ReadOnly) Housekeeping(now);
            Ticks++;
            LastError = null;
        }
        catch (Exception ex)
        {
            // Eine kaputte Antwort oder ein Messfehler darf nie einen Fehlerdialog auslösen; der nächste Takt versucht es neu
            LastError = ex;
        }
        finally { _polling = false; }
    }

    // Alarm: VRAM unter der Schwelle (einmal pro Unterschreitung, mit Hysterese)
    private void CheckVram()
    {
        if (Gpu == null) return;
        if (!_vramLow && Gpu.MemFreeGb < VramWarnGb) { _vramLow = true; Alarm?.Invoke("low VRAM"); }
        else if (_vramLow && Gpu.MemFreeGb > VramWarnGb + 0.3) _vramLow = false;
    }

    // Selten: Bibliothek im Nur-Lesen-Modus erneut versuchen (alle 30 s), alte Logs und Aufnahmen aufräumen (alle 10 min)
    private void Housekeeping(DateTime now)
    {
        if (Library.ReadOnly && now - _lastRecover > TimeSpan.FromSeconds(30))
        {
            _lastRecover = now;
            if (Library.TryRecover()) Notice?.Invoke(Strings.LibraryAvailableAgain);
        }
        if (now - _lastPrune < TimeSpan.FromMinutes(10)) return;
        _lastPrune = now;
        var limits = Settings.Limits;
        var keep = Registry.Launches.Select(l => l.LogFile).Concat(Registry.Servers.Select(s => s.Info.LogFile ?? "")).ToList();
        _ = Task.Run(async () =>
        {
            ServerLauncher.PruneLogs(Paths.LogsDir, limits.MaxLogBytes, keep, limits.MaxLogFiles);
            if (await Recorder.PruneAsync() > 0) RecordingsChanged?.Invoke();
        });
    }

    // ── Aufnahme ──

    // Aufnahme eines Servers starten; null mit Begründung in problem, wenn es nicht geht
    public RecordingSession? StartRecording(ServerWatcher s, out string? problem)
    {
        problem = null;
        if (ReadOnly) { problem = Strings.ReadOnlyEngine; return null; }
        if (Recorder.IsRecordingGlobal) { problem = Strings.GlobalRecordingRunning; return null; }
        var session = Recorder.Start(s.Key, Servers, Gpu?.Name ?? "", Proxies.IsRunningFor(s.Key));
        AfterRecordingStarted();
        return session;
    }

    // Aufnahme aller Server starten; einzelne laufende Aufnahmen gehen darin auf (werden zuvor beendet). Sie darf auch ohne
    // Server beginnen: Server, die später starten (Neustart, anderes Modell), nimmt sie als neue Abschnitte auf.
    public async Task<RecordingSession?> StartRecordingAllAsync(bool auto = false)
    {
        if (ReadOnly) { Notice?.Invoke(Strings.ReadOnlyEngine); return null; }
        foreach (var one in Recorder.Sessions.ToList()) await StopRecordingAsync(one, quiet: true);
        var session = Recorder.Start("all", Servers, Gpu?.Name ?? "", Proxies.AnyRunning, auto);
        AfterRecordingStarted();
        return session;
    }

    // Markierung in alle laufenden Aufnahmen (Skripte beschriften damit ihre Läufe); 0 = es läuft keine
    public int MarkRecording(string text) => ReadOnly ? 0 : Recorder.Mark(text);

    // Ruhezeit, nach der eine automatisch gestartete Aufnahme endet
    public static readonly TimeSpan AutoRecordIdle = TimeSpan.FromMinutes(10);
    private bool _autoBusy;

    // Einstellung „Automatisch aufnehmen“: sobald ein Server Token erzeugt und keine Aufnahme läuft, alle Server aufnehmen;
    // eine so gestartete Aufnahme endet nach AutoRecordIdle ohne Arbeit. Von Hand oder per Skript gestartete bleiben unberührt.
    private void AutoRecord(IReadOnlyList<ServerWatcher> servers, DateTime now)
    {
        if (_autoBusy) return;
        var sessions = Recorder.Sessions;
        var auto = sessions.FirstOrDefault(x => x.Auto);
        if (auto != null && now - auto.LastBusy >= AutoRecordIdle)
        {
            _autoBusy = true;
            _ = StopRecordingAsync(auto).ContinueWith(_ => _autoBusy = false, TaskScheduler.Default);
            return;
        }
        if (!Settings.AutoRecord || sessions.Count > 0 || !servers.Any(x => x.Current > 0)) return;
        _autoBusy = true;
        Notice?.Invoke(Strings.RecordingAutoStarted);
        _ = StartRecordingAllAsync(auto: true).ContinueWith(_ => _autoBusy = false, TaskScheduler.Default);
    }

    private void AfterRecordingStarted()
    {
        _lastGpuRead = DateTime.MinValue;   // frische GPU-Werte schon für den ersten Messpunkt
        _ = Recorder.PruneAsync().ContinueWith(t => { if (t.Result > 0) RecordingsChanged?.Invoke(); }, TaskContinuationOptions.OnlyOnRanToCompletion);
    }

    // Aufnahme beenden und speichern, ohne die Oberfläche zu blockieren
    public async Task<RecordingSummary?> StopRecordingAsync(RecordingSession s, bool quiet = false, bool limitReached = false)
    {
        var sum = await Recorder.StopAsync(s);
        if (!quiet)
            Notice?.Invoke(limitReached ? Strings.RecordingLimitReached((int)(Recorder.MaxSessionBytes / (1024 * 1024)))
                : sum != null ? Strings.RecordingSaved(sum.Requests, Fmt.Dur(sum.DurationSec)) : Strings.RecordingFailed);
        RecordingsChanged?.Invoke();
        return sum;
    }

    // ── Von Hand hinzugefügte Server ──

    public void AddManualServer(ManualServer m)
    {
        Settings.ManualServers.RemoveAll(x => x.Url.TrimEnd('/').Equals(m.Url, StringComparison.OrdinalIgnoreCase));
        Settings.ManualServers.Add(m);
        Settings.Save();
        Registry.SetManualServers(Settings.ManualServers);
        _ = Registry.RefreshNowAsync();
    }

    public void RemoveManualServer(ServerWatcher s)
    {
        Settings.ManualServers.RemoveAll(m => Uri.TryCreate(m.Url, UriKind.Absolute, out var u) && NetAddr.Key(u.DnsSafeHost, u.Port) == s.Key);
        Settings.Save();
        Registry.RemoveManual(s.Key, Settings.ManualServers);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopClassifierTest();
        Csv.Flush();
        CloudUsage.Flush();
        Recorder.Dispose();
        Proxies.Dispose();
        Registry.Dispose();   // speichert auch die Bibliothek
        if (_ownsHttp) _http.Dispose();
    }
}
