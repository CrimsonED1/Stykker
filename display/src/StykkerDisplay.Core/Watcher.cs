namespace StykkerDisplay;

// Hält den gemerkten Zustand ohne Fenster (für das Modul in der Zentrale): alle 3 s die Monitore lesen.
//  - Nach dem Start und nach dem Aufwachen (Standby, Bildschirm wieder an) 30 s lang den gemerkten Zustand durchsetzen:
//    Windows stellt die Anordnung dann oft verspätet aus seiner Datenbank her und schaltet einen abgeschalteten Monitor
//    wieder dazu. Das darf nicht als Wunsch des Benutzers gelten, sonst ist er beim nächsten Start wieder an.
//  - Neu aufgetaucht (TV eingeschaltet): gemerkten Zustand herstellen.
//  - Schon da gewesen und anders geschaltet, nicht durch uns: als neuen Wunsch übernehmen (Windows-Einstellungen).
//  - Anordnung: ist sie außerhalb der 30 s gut 12 s unverändert, wird sie für den jetzigen Satz aktiver Monitore gemerkt;
//    in den 30 s nach Start und Aufwachen wird sie wieder hergestellt (Windows vertauscht die Monitore dabei manchmal).
// Ist die Automatik aus (Settings.Automatic), passiert nichts von selbst; wird sie wieder an, gilt das wie ein Start.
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
    // Wie viele Läufe die Anordnung schon unverändert ist; bei StableTicks wird sie gemerkt.
    private const int StableTicks = 4;
    private string _layout = "";
    private int _stable;
    private bool _automatic = true;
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
            var automatic = Controller.Automatic;
            if (automatic && !_automatic) _enforceUntil = utc + EnforceFor; // wieder an: wie ein Start
            _automatic = automatic;
            if (!automatic)
            {
                _stable = 0;
            }
            else if (_available == null || utc < _enforceUntil)
            {
                // Erster Lauf und die Zeit danach: alles Gemerkte herstellen, wie die App beim Start
                if (Controller.Deviates(now))
                {
                    OwnChange();
                    Controller.ApplySaved();
                    now = Displays.List();
                }
                if (Controller.RestoreLayout()) OwnChange();
                _stable = 0;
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
                TrackLayout(utc);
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

    private void TrackLayout(DateTime utc)
    {
        var layout = string.Join(";", Displays.ActivePositions().OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => $"{kv.Key.ToUpperInvariant()}={kv.Value.X},{kv.Value.Y}"));
        if (layout != _layout || utc < _quietUntil) { _layout = layout; _stable = 0; return; }
        if (++_stable == StableTicks) Controller.RememberLayout();
    }

    public void Dispose()
    {
        _timer.Dispose();
        _power?.Dispose();
    }
}
