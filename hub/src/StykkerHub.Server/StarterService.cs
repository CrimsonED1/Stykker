using System.Diagnostics;
using System.Text.Json;
using Stykker.Shared.Modules;

namespace StykkerHub.Server;

// Der Starter als Dienst der Zentrale (docs/plan-hub-module.md, M7). Er bleibt ein eigenes Programm mit eigenem Tray und
// startet die Zentrale; die Zentrale beendet ihn nie. Sie liest nur seine Liste (starter.json) und ob er läuft, und
// holt auf Wunsch sein Fenster nach vorn (dasselbe Signal wie ein zweiter Start des Starters).
//
// Abweichung vom Plan: kein eigener Webserver im Starter (17405) und keine Seite im Frame. Die Seite des Starters spricht
// über Photino mit ihrem Fenster, nicht über HTTP; das umzubauen lohnt erst, wenn der Starter vom Handy aus bedient werden soll.
public sealed class StarterService : IStykkerModule
{
    public const string MutexName = @"Local\StykkerStarter.Single";

    public ModuleInfo Info { get; } = new("starter", "Starter", "Programs and updates", "--m-start", Service: true, HasPage: false);

    public void AddServices(IServiceCollection services, ModuleContext ctx) { }
    public void Map(IEndpointRouteBuilder routes) { }
    public Task StartAsync(IServiceProvider services, CancellationToken ct) => Task.CompletedTask;
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Stykker", "Starter");

    private static bool Running()
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (!Mutex.TryOpenExisting(MutexName, out var mutex)) return false;
        mutex.Dispose();
        return true;
    }

    public ModuleTile Tile()
    {
        bool running = Running();
        var programs = StarterList.Read(Path.Combine(Root, "starter.json"));
        // Ein Programm läuft, wenn ein Prozess aus seinem Ordner kommt (so zählt der Starter selbst, nach Ordner)
        int up = programs.Count == 0 ? 0 : StarterList.CountRunning(programs, Root, RunningFolders());
        var lines = new List<string> { programs.Count == 0 ? "No programs" : string.Join(", ", programs.Select(p => p.Name)) };
        if (!running) lines.Add("The Starter is not running.");
        var actions = new List<ModuleAction> { new("open", "Open Starter", "button", Enabled: running) };
        return new ModuleTile(running ? TileState.Ok : TileState.Warn, running ? $"{up} of {programs.Count} programs running" : "Not running",
            lines, Actions: actions);
    }

    // Die Programmdateien aller Prozesse über den Prozessgriff (ProcessPath), nicht über MainModule: das las je Prozess die
    // Modulliste und brauchte unter Last länger als die 2 s, die eine Kachel hat; die Kachel zeigte dann "No answer.".
    private static List<string> RunningFolders()
    {
        var result = new List<string>();
        if (!OperatingSystem.IsWindows()) return result;
        foreach (var p in Process.GetProcesses())
        {
            using (p)
                if (Stykker.Shared.Windows.ProcessPath.Of(p.Id) is { } file) result.Add(file);
        }
        return result;
    }

    public Task<ModuleTile> RunAsync(string actionId, CancellationToken ct)
    {
        if (actionId != "open") throw new InvalidOperationException("Unknown action.");
        if (!OperatingSystem.IsWindows() || !EventWaitHandle.TryOpenExisting(MutexName + ".open", out var open))
            throw new InvalidOperationException("The Starter is not running.");
        using (open) open.Set();
        return Task.FromResult(Tile());
    }
}

// Die Programme aus starter.json: nur Id und Name; der Rest der Datei gehört dem Starter.
public static class StarterList
{
    // Folder: läuft das Programm ohne lokale Kopie direkt aus dem Ordner seiner Quelle (copyToLocal: false), ist es
    // dieser Ordner, sonst null (die Kopien liegen unter dem Ordner des Starters, je Programm einer).
    public sealed record Entry(string Id, string Name, string? Folder = null);

    // Wie der Starter (ProgramService.CurrentDir): Kopien unter <Starter>\<id>\, ohne Kopie der Ordner der Quelle.
    public static int CountRunning(IReadOnlyList<Entry> programs, string root, IReadOnlyList<string> files) =>
        programs.Count(p =>
        {
            string folder = (p.Folder ?? Path.Combine(root, p.Id)).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return files.Any(f => f.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
        });

    public static List<Entry> Read(string file)
    {
        try
        {
            if (!File.Exists(file)) return [];
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("programs", out var list) || list.ValueKind != JsonValueKind.Array) return [];
            return list.EnumerateArray()
                .Where(p => p.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                .Select(p => new Entry(p.GetProperty("id").GetString()!,
                    p.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : p.GetProperty("id").GetString()!,
                    InPlaceFolder(p)))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    private static string? InPlaceFolder(JsonElement p)
    {
        if (!p.TryGetProperty("copyToLocal", out var copy) || copy.ValueKind != JsonValueKind.False) return null;
        if (!p.TryGetProperty("sourceExe", out var exe) || exe.ValueKind != JsonValueKind.String || exe.GetString() is not { Length: > 0 } path)
            return null;
        try { return Path.GetDirectoryName(Path.GetFullPath(path)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }
}
