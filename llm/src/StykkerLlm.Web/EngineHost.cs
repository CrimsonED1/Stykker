using StykkerLlm.Core;
using StykkerLlm.Core.Eval;
using StykkerLlm.Platform.Windows;

namespace StykkerLlm.Server;

// Hält die MonitorEngine des Servers und lässt sie im Takt messen. Seit S3/S4 ist der Server die Engine:
// er schreibt immer, Fenster, TUI und Telefon sind Clients. Den Mutex des Datenordners hält nur das Fenster.
public sealed class EngineHost : IDisposable
{
    private readonly AppPaths _paths;
    // Windows: die volle Umsetzung (TCP-Tabellen, Prozesse, PDH, NVML). Überall sonst der Core-Ersatz ohne
    // Betriebssystem-Zugriff – der Server startet damit auch unter Linux, misst dann aber nur die von Hand
    // eingetragenen Server. Eine echte Linux-Umsetzung ist noch offen (src/StykkerLlm.Core/LinuxPlatform.cs.wip).
    private readonly IPlatform _platform;
    private CancellationTokenSource? _cts;
    public MonitorEngine Engine { get; }
    public bool ReadOnly => Engine.ReadOnly;
    public event Action? Ticked;

    // Zugang, Schlüssel und Aktionen (S2/S3); der Schlüssel wird beim ersten Start erzeugt und an den Benutzer gebunden
    public AccessControl Access { get; }
    public string Key { get; }
    public BenchmarkService Benchmarks { get; } = new();
    // Fertige lange Läufe (Testwarteschlange, Benchmark) für die Browser-Meldung (TabStatus)
    public DoneEvents Done { get; } = new();
    // Was passiert ist (Karte „Activity“): Absturz, Neustart, Leerlauf-Entladen, fertige Läufe
    public ActivityLog Activity { get; } = new();
    // Der Verlauf der Hardware-Minibar (ein Eintrag je Messtakt, für alle Browser gemeinsam)
    public MiniHistory MiniHistory { get; } = new();
    // Die Modelltests des Servers gehören in den Zustand: Fenster, TUI und Telefon lesen sonst eine leere Warteschlange
    public EvalQueue? Queue { get; set; }
    // Die gekoppelten Nodes (dieser Server als Hub, docs/nodes.md)
    public SimHost? Sim { get; }
    // Wer den Server gerade braucht (Fenster, TUI, Webseiten, Hubs) – ist niemand mehr da, beendet er sich
    public ServerHolds Holds { get; } = new(DateTime.Now, ServerHolds.ProcessRunning);
    // Die Model-Hosts, die sich hier einwählen (docs/plan-hosts-gateway.md)
    public HostHub Hosts { get; }
    public HostScheduler HostScheduler { get; }

    // sim != null: simulierte Server statt der echten (--sim, für Vorführung und Bilder der Dokumentation).
    // pairingFile: --pairing-file, eine andere Kopplungsablage (Probeläufe); sonst die Ablage nach AppPaths.PairingFile
    public EngineHost(AppPaths paths, IPlatform? platform = null, SimHost? sim = null, string? pairingFile = null)
    {
        _paths = paths;
        _platform = sim?.Platform ?? platform ?? CreatePlatform();
        Sim = sim;
        // Bewusst kein SingleInstance: den Mutex des Datenordners hält nur das Fenster (nur ein Fenster je Ordner).
        // Der Server dürfte ihn nie nehmen – sonst blockierte ein zuerst gestarteter Server das Fenster, das sich
        // lautlos beendete, und umgekehrt lief ein vom Fenster gestarteter Server nur lesend (S4: Server = Engine).
        // Ein zweiter Serverprozess wird schon in Program.cs über einen eigenen Mutex abgewiesen.
        var settings = AppSettings.Load(paths.SettingsFile);
        Engine = sim?.Engine ?? new MonitorEngine(_platform, paths, settings, readOnly: false);
        Engine.Notice += text => { StateJson.Notice(text); AppLog.Write("notice: " + text); };
        Engine.ServerLost += lost =>
        {
            lock (_losses) { _losses.Insert(0, lost); if (_losses.Count > MaxLosses) _losses.RemoveAt(_losses.Count - 1); }
            Activity.Add(ActivityKind.Crash, Strings.TabLost(lost.Name), lost.Cause, lost.When);
            AppLog.Write($"server lost: {lost.Name} {lost.Url} {lost.Cause}");
            StateJson.Notice(Strings.LostBalloon(lost.Name));
            TryRestartAfterCrash(lost);
        };
        // Eine Ablage für Geräte und Hosts: beide Adapter teilen sich den Dienst
        var pairing = SharedPairing.Open(paths, _platform, pairingFile);
        Access = new AccessControl(pairing);
        Hosts = new HostHub(new HostRegistry(pairing));
        Hosts.Log += AppLog.Write;
        HostScheduler = new HostScheduler(Hosts);
        HostScheduler.Log += AppLog.Write;
        // P6: Server der Hosts über den eigenen Proxy anbieten, fehlende Modelle auf einem passenden Host starten
        Engine.Proxies.HostSources = () => Hosts.List().Where(h => h.Connected && h.State != null)
            .Select(h => new HostServers(h.Entry.Id, h.Name.Length > 0 ? h.Name : h.Entry.Name, h.State!.Servers));
        Engine.Proxies.HostClient = Hosts.ClientFor;
        Engine.Proxies.HostStart = (model, ct) => HostScheduler.StartAsync(model, ct);
        Engine.Proxies.StartableModels = () => { HostScheduler.Refresh(); return HostScheduler.KnownModels(); };
        Key = ServerClient.ReadKey(paths, _platform) ?? ServerClient.WriteKey(paths, _platform);
        Engine.IdleUnloadDue += OnIdleUnload;
        Benchmarks.Finished += (result, regression) => Done.Bench(result, regression, DateTime.Now);
        Done.Added += Activity.Add;
    }

    // Zuletzt verschwundene Server ( Absturz, von außen beendet) für die Oberflächen
    // Platz 3 (UI-Top-10): mehrere Verluste bleiben als Stapel stehen, der neueste oben; jeder lässt sich einzeln wegklicken
    public ServerLost? LastLost { get { lock (_losses) return _losses.Count > 0 ? _losses[0] : null; } }
    public IReadOnlyList<ServerLost> Losses { get { lock (_losses) return _losses.ToArray(); } }
    private readonly List<ServerLost> _losses = new();
    private const int MaxLosses = 5;

    // Die Plattform des Servers. Auf Windows die volle Umsetzung, sonst der Core-Ersatz ohne Systemzugriff
    // (das ist der Weg, auf dem der Server unter Linux läuft). „--platform basic“ erzwingt den Ersatz auch unter
    // Windows – damit lässt sich der eingeschränkte Weg prüfen, ohne ein Linux zu brauchen.
    public static IPlatform CreatePlatform(string? name = null)
    {
        name ??= Environment.GetEnvironmentVariable("STYKKER_PLATFORM");
        return !OperatingSystem.IsWindows() || string.Equals(name, "basic", StringComparison.OrdinalIgnoreCase)
            ? new BasicPlatform()
            : new WindowsPlatform();
    }

    // Ein Server ist so lange still, dass sein Profil ihn jetzt entladen möchte
    private async void OnIdleUnload(ServerWatcher watcher, Profile profile)
    {
        if (UnloadServer == null) return;
        try
        {
            bool ok = await UnloadServer(watcher).ConfigureAwait(false);
            StateJson.Notice(ok ? Strings.IdleUnloadDone(profile.Name)
                : Strings.IdleUnloadQueued(profile.Name, IdleUnload.MinutesOf(profile)));
            if (ok) Activity.Add(ActivityKind.Unload, Strings.IdleUnloadDone(profile.Name), Strings.ActivityUnloadDetail(IdleUnload.MinutesOf(profile)));
        }
        catch { /* beim nächsten Takt noch einmal */ }
    }

    // Automatischer Neustart nach einem Absturz. Hier im Server, weil er Engine und Startkoordinator
    // beisitzt; die Regel selbst liegt im Core (`CrashRestartPolicy`) und ist dort ohne Fenster prüfbar.
    public CrashRestartPolicy CrashRestart { get; } = new();
    public Func<Profile, Task<bool>>? StartProfile { get; set; }   // wird von Program.cs gesetzt

    // Leerlauf-Entladen: die Engine meldet, der Server entlädt (llama.cpp: stoppen,
    // Ollama/LM Studio: Modell entladen) – er hat den Startkoordinator.
    public Func<ServerWatcher, Task<bool>>? UnloadServer { get; set; }

    private void TryRestartAfterCrash(ServerLost lost)
    {
        var profile = lost.Key.Length == 0 ? null : Engine.Library.Profiles.FirstOrDefault(p => p.Key == lost.Key);
        if (profile is not { RestartOnCrash: true }) return;                    // Standard ist: kein Neustart
        if (!CrashRestart.Allows(lost.Key, profile, DateTimeOffset.Now))        // Grenze erreicht
        {
            StateJson.Notice(Strings.RestartGaveUp(profile.Name, CrashRestart.MaxRestartsClamped));
            Activity.Add(ActivityKind.RestartFailed, Strings.RestartGaveUp(profile.Name, CrashRestart.MaxRestartsClamped));
            return;
        }
        int attempt = CrashRestart.Count(lost.Key, DateTimeOffset.Now).Used;
        int delay = CrashRestart.DelaySecondsClamped;
        _ = Task.Run(async () =>
        {
            if (delay > 0) await Task.Delay(delay * 1000);
            bool ok = false;
            try { ok = StartProfile?.Invoke(profile).GetAwaiter().GetResult() ?? false; }
            catch { }
            StateJson.Notice(ok ? Strings.RestartDone(profile.Name, attempt) : Strings.RestartFailed(profile.Name));
            Activity.Add(ok ? ActivityKind.Restart : ActivityKind.RestartFailed, ok ? Strings.RestartDone(profile.Name, attempt) : Strings.RestartFailed(profile.Name));
        });
    }

    // withCode = false für ein Gerät mit der Rolle Viewer: ohne Zugangscode kann es sich nicht als Admin anmelden.
    public string StateJsonText(int port, bool withHistory = true, bool withCode = true) =>
        StateJson.WriteText(Engine, Access, Queue, port, DateTimeOffset.Now, withHistory, withCode);

    public void ClearLost() { lock (_losses) _losses.Clear(); }
    public void DismissLost(ServerLost lost) { lock (_losses) _losses.Remove(lost); }

    public void Start()
    {
        // Read-only ist ein Zustand, den der Nutzer nicht sehen kann, aber spürt (jede Aktion wird abgewiesen).
        // Deshalb steht er als anhaltender Hinweis in Fenster, Web, Telefon und TUI.
        if (Engine.ReadOnly) StateJson.Notice(Strings.ServerReadOnlyHint);
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Engine.TickAsync();
                    if (Queue is { } q) Done.Queue(q.Running, q.Jobs, DateTime.Now);   // Ende der Testwarteschlange → Meldung
                    MiniHistory.Add(MiniBar.Build(Engine.Gpu, Engine.Sys, Engine.Disks, Engine.Net));   // Linie hinter der Minibar
                    Ticked?.Invoke();
                }
                catch { }
                Access.Maintain();          // abgelaufenen Code ersetzen, alte Kopplungsanfragen aufräumen
                try { await Task.Delay(Math.Max(500, Engine.Settings.IntervalMs), ct); } catch { break; }
            }
        });
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try { Engine.Dispose(); } catch { }
        _platform.Dispose();
    }
}

