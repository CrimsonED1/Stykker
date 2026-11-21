namespace StykkerDisplay;

// Hält den gemerkten Zustand ohne Fenster (für das Modul in der Zentrale): alle 3 s die Monitore lesen.
//  - Neu aufgetaucht (TV eingeschaltet): gemerkten Zustand herstellen.
//  - Schon da gewesen und anders geschaltet, nicht durch uns: als neuen Wunsch übernehmen (Windows-Einstellungen).
// Dieselben Regeln wie im Tray der App (TrayApp), dort über die Ereignisse von Windows.
public sealed class Watcher : IDisposable
{
    private readonly Timer _timer;
    private readonly Action<string> _log;
    private HashSet<string>? _available;
    private Dictionary<string, bool> _active = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _quietUntil = DateTime.MinValue;
    private int _busy;

    public Watcher(Action<string> log)
    {
        _log = log;
        _timer = new Timer(_ => Tick(), null, TimeSpan.Zero, TimeSpan.FromSeconds(3));
    }

    // Nach einer eigenen Änderung kurz nichts übernehmen (Windows meldet sie verzögert).
    public void OwnChange() => _quietUntil = DateTime.UtcNow.AddSeconds(4);

    private void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var now = Displays.List();
            var ids = now.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (_available == null)
            {
                // Erster Lauf: alles Gemerkte herstellen, wie die App beim Start
                OwnChange();
                Controller.ApplySaved();
                now = Displays.List();
            }
            else
            {
                var appeared = ids.Where(id => !_available.Contains(id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (appeared.Count > 0)
                {
                    OwnChange();
                    Controller.ApplySaved(appeared);
                    now = Displays.List();
                }
                else if (DateTime.UtcNow > _quietUntil)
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

    public void Dispose() => _timer.Dispose();
}
