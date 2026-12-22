namespace StykkerLlm.Core;

// Neustart an der Karte (UI-Top-10, Platz 5): Zustandsband je Server-Schlüssel (Adresse:Port) – Stopping, Loading, Ready,
// Failed – mit Zeitpunkt. Der Schlüssel bleibt gleich, weil der neue Server denselben Port bekommt; damit bleibt auch das
// Ziel des Proxys (er wartet beim Neustart, ProxyRouter.RestartWait/LoadingWait).
// Ergebnis von LaunchCoordinator.RestartAsync: NotStarted = nichts angefasst, der alte Server läuft weiter
public enum RestartOutcome { Started, NotStarted, Failed }

public enum RestartPhase { Stopping, Loading, Ready, Failed }

public sealed record RestartStatus(string Key, string Name, RestartPhase Phase, DateTime Since, string? Note = null)
{
    // „Stopping“, „Loading 12 s“, „Ready“, „Failed: …“
    public string Text(DateTime now) => Phase switch
    {
        RestartPhase.Stopping => Strings.RestartStopping,
        RestartPhase.Loading => Strings.RestartLoading((int)(now - Since).TotalSeconds),
        RestartPhase.Ready => Strings.RestartReady,
        _ => Strings.CardRestartFailed(Note),
    };
}

public sealed class RestartBoard
{
    // so lange bleibt „Ready“ bzw. „Failed“ stehen
    public static readonly TimeSpan ShowDone = TimeSpan.FromSeconds(8);
    private readonly Dictionary<string, RestartStatus> _map = new();

    public void Set(string key, string name, RestartPhase phase, string? note = null)
    {
        lock (_map) _map[key] = new RestartStatus(key, name, phase, DateTime.Now, note);
    }

    public RestartStatus? Get(string key, DateTime now)
    {
        lock (_map)
        {
            if (!_map.TryGetValue(key, out var s)) return null;
            if (s.Phase is RestartPhase.Ready or RestartPhase.Failed && now - s.Since > ShowDone) { _map.Remove(key); return null; }
            return s;
        }
    }

    public IReadOnlyList<RestartStatus> All(DateTime now)
    {
        lock (_map) return _map.Keys.ToList().Select(k => Get(k, now)).OfType<RestartStatus>().ToList();
    }

    public bool Busy(string key) { lock (_map) return _map.TryGetValue(key, out var s) && s.Phase is RestartPhase.Stopping or RestartPhase.Loading; }
}

// Was ein Neustart startet: Restart (dieselben Argumente), Restart with (Kontext und Slots geändert), Swap (ein Profil auf
// demselben Port). Reine Rechnung, ohne Prozesse.
public static class RestartPlan
{
    public static List<string> With(IReadOnlyList<string> args, int? ctx, int? slots)
    {
        var a = args.ToList();
        if (ctx is int c && c > 0) a = LlamaServerArgs.WithValue(a, "ctx", c.ToString(System.Globalization.CultureInfo.InvariantCulture), "-c");
        if (slots is int n && n > 0) a = LlamaServerArgs.WithValue(a, "np", n.ToString(System.Globalization.CultureInfo.InvariantCulture), "-np");
        return a;
    }

    // Swap: die Argumente des Profils mit dem Port des laufenden Servers (der Proxy behält sein Ziel)
    public static List<string> Swap(IReadOnlyList<string> profileArgs, int port) =>
        LlamaServerArgs.WithValue(profileArgs, "port", port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--port");

    // Ohne --port lief der Server auf dem Standardport; beim Neustart wird der Port fest eingetragen, damit er gleich bleibt
    public static List<string> KeepPort(IReadOnlyList<string> args, int port) =>
        LlamaServerArgs.Parse(args).Port == port ? args.ToList() : Swap(args, port);
}
