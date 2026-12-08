using StykkerMeshShare.Core;

namespace StykkerMeshShare.Server;

// Nimmt lokale Änderungen auf: der Watcher meldet sie (gesammelt, 1,5 s Ruhe), und ein voller Scan läuft trotzdem jede
// Minute, weil ein Watcher Ereignisse verlieren kann. War eine Datei noch in Arbeit, kommt nach 3 s ein weiterer Scan.
public sealed class FolderWatcher(MeshNode node) : IHostedService, IDisposable
{
    private FileSystemWatcher? _watcher;
    private Timer? _debounce;
    private Timer? _periodic;
    private int _running;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _debounce = new Timer(_ => ScanNow(), null, Timeout.Infinite, Timeout.Infinite);
        _periodic = new Timer(_ => ScanNow(), null, TimeSpan.Zero, TimeSpan.FromMinutes(1));
        node.FolderChanged += _ => Watch();
        Watch();
        return Task.CompletedTask;
    }

    // Beobachtet den aktuellen Ordner; nach einem Ordnerwechsel ruft der Knoten das erneut auf.
    private void Watch()
    {
        _watcher?.Dispose();
        _watcher = null;
        try
        {
            _watcher = new FileSystemWatcher(node.Folder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024,
            };
            // Eigene Hilfsdateien (.stykker\partial, .stykker\tmp) lösen keinen Scan aus: sie ändern sich bei jedem Download.
            _watcher.Changed += (_, e) => SoonUnlessOwn(e.Name);
            _watcher.Created += (_, e) => SoonUnlessOwn(e.Name);
            _watcher.Deleted += (_, e) => SoonUnlessOwn(e.Name);
            _watcher.Renamed += (_, e) => { if (!Own(e.Name) || !Own(e.OldName)) Soon(); };
            _watcher.Error += (_, _) => Soon();
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"[watch] {ex.Message} – changes are picked up once a minute.");
        }
    }

    public void Soon(int milliseconds = 1500) => _debounce?.Change(milliseconds, Timeout.Infinite);

    private static bool Own(string? name) => name != null && name.StartsWith(".stykker", StringComparison.OrdinalIgnoreCase);

    private void SoonUnlessOwn(string? name)
    {
        if (!Own(name)) Soon();
    }

    private void ScanNow()
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) { Soon(); return; }
        try
        {
            if (Guarded(node.Scan, message => Console.Error.WriteLine($"[scan] {message}")) && node.PendingRescan) Soon(3000);
        }
        finally { Interlocked.Exchange(ref _running, 0); }
    }

    // Der Scan läuft in einem Timer: eine Ausnahme dort beendet den ganzen Prozess (in der Zentrale alle Module).
    // Darum wird jede gemeldet und geschluckt; der nächste Scan kommt spätestens nach einer Minute.
    internal static bool Guarded(Action scan, Action<string> report)
    {
        try { scan(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { report(ex.Message); }
        catch (Exception ex) { report($"{ex.GetType().Name}: {ex.Message}"); }
        return false;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (_watcher != null) _watcher.EnableRaisingEvents = false;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce?.Dispose();
        _periodic?.Dispose();
    }
}
