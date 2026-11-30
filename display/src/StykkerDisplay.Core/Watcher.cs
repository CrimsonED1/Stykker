namespace StykkerDisplay;

// Hält den gemerkten Zustand ohne Fenster (für das Modul in der Zentrale): alle 3 s die Monitore lesen.
//  - Nach dem Start und nach dem Aufwachen (Standby, Bildschirm wieder an) 30 s lang den gemerkten Zustand durchsetzen:
//    Windows stellt die Anordnung dann oft verspätet aus seiner Datenbank her und schaltet einen abgeschalteten Monitor
//    wieder dazu. Das darf nicht als Wunsch des Benutzers gelten, sonst ist er beim nächsten Start wieder an.
//  - Neu aufgetaucht (TV eingeschaltet): gemerkten Zustand herstellen.
//  - Schon da gewesen und anders geschaltet, nicht durch uns: als neuen Wunsch übernehmen (Windows-Einstellungen).
// Dieselben Regeln wie im Tray der App (TrayApp), dort über die Ereignisse von Windows.
public sealed class Watcher : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan EnforceFor = TimeSpan.FromSeconds(30);
    // Fehlen zwischen zwei Läufen deutlich mehr als 3 s, stand der Prozess still (Standby): wie ein Aufwachen behandeln.
    private static readonly TimeSpan WakeGap = TimeSpan.FromSeconds(15);

    private readonly Timer _timer;
    private readonly Action<string> _log;
    private readonly IDisposable? _power;
    private HashSet<string>? _available;
    private Dictionary<string, bool> _active = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _quietUntil = DateTime.MinValue;
    private DateTime _enforceUntil;
    private DateTime _lastTick = DateTime.MinValue;
    private int _busy;

    public Watcher(Action<string> log)
    {
        _log = log;
        _enforceUntil = DateTime.UtcNow + EnforceFor;
        if (OperatingSystem.IsWindows())
        {
            try { _power = new PowerEvents(Woke, log); }
            catch (Exception ex) { log($"display: power events: {ex.Message}"); }
        }
        _timer = new Timer(_ => Tick(), null, TimeSpan.Zero, Interval);
    }

    // Nach einer eigenen Änderung kurz nichts übernehmen (Windows meldet sie verzögert).
    public void OwnChange() => _quietUntil = DateTime.UtcNow.AddSeconds(4);

    private void Woke()
    {
        _enforceUntil = DateTime.UtcNow + EnforceFor;
        Log.Write("woke up: keeping the remembered state for 30 s");
    }

    private void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var utc = DateTime.UtcNow;
            if (_lastTick != DateTime.MinValue && utc - _lastTick > WakeGap) Woke();
            _lastTick = utc;

            var now = Displays.List();
            if (_available == null || utc < _enforceUntil)
            {
                // Erster Lauf und die Zeit danach: alles Gemerkte herstellen, wie die App beim Start
                if (Controller.Deviates(now))
                {
                    OwnChange();
                    Controller.ApplySaved();
                    now = Displays.List();
                }
            }
            else
            {
                var ids = now.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var appeared = ids.Where(id => !_available.Contains(id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (appeared.Count > 0)
                {
                    OwnChange();
                    Controller.ApplySaved(appeared);
                    now = Displays.List();
                }
                else if (utc > _quietUntil)
                {
                    var changed = now.Where(m => _active.TryGetValue(m.Id, out var was) && was != m.Active).ToList();
                    if (changed.Count > 0) Controller.AdoptActual(changed);
                }
            }
            _available = now.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _active = now.ToDictionary(m => m.Id, m => m.Active, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            _log($"display watcher: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        _power?.Dispose();
    }
}
