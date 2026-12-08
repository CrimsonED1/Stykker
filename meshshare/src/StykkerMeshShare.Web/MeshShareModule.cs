using Stykker.Shared.Modules;
using Stykker.Shared.Web;
using StykkerMeshShare.Core;

namespace StykkerMeshShare.Server;

// StykkerMeshShare als Modul der Zentrale (docs/plan-meshshare-modul.md, M4).
//  - Port 17404 wie bisher: Abgleich mit den anderen PCs, Oberfläche und Web-App am Handy, Zugang wie bisher
//    (Heimnetz, Tailscale; NetworkAccess). Die Prüfung der Zentrale gilt dort nicht.
//  - /meshshare/ in der Zentrale: dieselbe Oberfläche ohne Abgleich, hinter der Kopplung; Änderungen nur für Admins
//    von MeshShare. /api/shutdown gibt es dort nicht (es beendete die ganze Zentrale).
public sealed class MeshShareModule : IStykkerPortModule
{
    private readonly MeshSetup _setup;
    private readonly int _hubPort;
    private readonly string _designSystem;
    private readonly bool _takeOver;
    private readonly Action<string> _log;
    private IServiceProvider? _services;
    private IDisposable? _marker, _port;
    private string? _notice;

    public MeshShareModule(MeshSetup setup, int hubPort, string designSystem, bool takeOver, Action<string> log)
    {
        _setup = setup;
        _hubPort = hubPort;
        _designSystem = designSystem;
        _takeOver = takeOver;
        _log = log;
    }

    public ModuleInfo Info { get; } = new("meshshare", "MeshShare", "Shared folder on every PC", "--m-mesh");
    public IReadOnlyList<int> ExtraPorts => [_setup.Port];
    public bool ExtraPortsLocalOnly => _setup.LocalOnly;

    public Task PrepareAsync(CancellationToken ct)
    {
        bool closed = false;
        if (OperatingSystem.IsWindows()) _marker = StandaloneApps.TakeOver(Info.Id, [_setup.Port], _takeOver, _log, out closed);
        if (closed)
        {
            _notice = "StykkerMeshShare was running on its own and was closed; it runs in the hub now.";
            _log("meshshare: " + _notice);
        }
        // Derselbe Anspruch auf den Port wie der Server allein (ToolHost.ClaimPort): ein zweiter Abgleich startet nicht.
        // Ein gerade beendeter Server gibt Mutex und Port mit kurzer Verzögerung frei: einige Sekunden nachfassen.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var claim = ToolHost.ClaimPort("StykkerMeshShare", _setup.Port, out bool first);
            if (first) { _port = claim; break; }
            claim.Dispose();
            if (DateTime.UtcNow > deadline) throw new InvalidOperationException($"Port {_setup.Port} is held by another StykkerMeshShare.");
            Thread.Sleep(250);
        }
        return Task.CompletedTask;
    }

    public void AddServices(IServiceCollection services, ModuleContext ctx) => MeshWeb.AddServices(services, _setup);

    public void Map(IEndpointRouteBuilder routes)
    {
        var group = (RouteGroupBuilder)routes;
        // Lesen darf jedes gekoppelte Gerät; ändern (hochladen, löschen, senden, Reihenfolge, Pause) nur ein Admin von MeshShare.
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (!HttpMethods.IsGet(http.Request.Method) && !PairingGate.IsAdmin(http))
                return Results.Json(new Stykker.Shared.ActionResult(false, "This device may only watch. The PC can make it an admin of MeshShare in the Stykker hub."),
                    statusCode: StatusCodes.Status403Forbidden);
            return await next(context);
        });
        MeshWeb.MapUi(group, _setup, allowShutdown: false);
    }

    public void MapPort(IApplicationBuilder branch) => MeshWeb.UsePipeline(branch, _setup, _hubPort, _designSystem, allowShutdown: false);

    public Task StartAsync(IServiceProvider services, CancellationToken ct)
    {
        _services = services;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        _services?.GetService<MeshNode>()?.Dispose();   // offene Teildateien schließen, Index speichern
        _port?.Dispose();
        _marker?.Dispose();
        return Task.CompletedTask;
    }

    public ModuleTile Tile()
    {
        var services = _services ?? throw new InvalidOperationException("Not started.");
        var node = services.GetRequiredService<MeshNode>();
        var peers = services.GetRequiredService<PeerManager>().Peers.Where(p => !p.Duplicate).ToList();
        var totals = node.Summary;
        int online = peers.Count(p => p.Online);
        var queue = node.Queue;
        var progress = node.Progress;

        string state = TileState.Ok;
        string headline;
        if (node.FolderProblem is { } problem) { state = TileState.Bad; headline = problem; }
        else if (node.TransfersPaused) { state = TileState.Warn; headline = "Sync paused"; }
        else if (progress is { } t) headline = $"Receiving {Path.GetFileName(t.Path)}";
        else if (queue.Count > 0) headline = queue.Count == 1 ? "1 file waiting" : $"{queue.Count} files waiting";
        else headline = "In sync";
        if (node.LowSpace && state == TileState.Ok) state = TileState.Warn;

        var (peerLine, peerMetric) = PeerText(online, peers.Count, node.KnownNodes.Count(k => !k.Self));
        var lines = new List<string> { peerLine };
        if (node.LowSpace) lines.Add("Low disk space: receiving is held.");
        if (_notice != null) lines.Add(_notice);
        var metrics = new List<ModuleMetric>
        {
            new("PCs online", peerMetric),
            new("files", totals.Files.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("folder", Size(totals.Bytes)),
        };
        var actions = new List<ModuleAction> { new("sync", "Sync", "toggle", On: !node.TransfersPaused) };
        return new ModuleTile(state, headline, lines, metrics, actions);
    }

    // Zeile und Kennzahl zu den anderen PCs. Ohne anderen PC kein "0 of 0", derselbe Text wie auf der Seite. Die PCs aus
    // früheren Abgleichen zählen mit, auch wenn ihre Adresse gerade fehlt: sonst stünde "0/0" da, obwohl zwei bekannt sind.
    public static (string Line, string Metric) PeerText(int online, int peers, int known)
    {
        int total = Math.Max(peers, known);
        if (total == 0) return ("No other PC yet", "–");
        if (peers == 0) return ("No other PC connected", $"0/{total}");
        return ($"{online} of {total} PCs online", $"{online}/{total}");
    }

    public Task<ModuleTile> RunAsync(string actionId, CancellationToken ct)
    {
        if (actionId != "sync") throw new InvalidOperationException("Unknown action.");
        var node = _services!.GetRequiredService<MeshNode>();
        node.SetPaused(!node.TransfersPaused, "hub");
        return Task.FromResult(Tile());
    }

    // Mit Punkt wie der Rest der Oberfläche: sonst zeigte die Kachel auf einem deutschen Windows "38,2 GB"
    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 40 => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 40):0.0} TB"),
        >= 1L << 30 => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 30):0.0} GB"),
        >= 1L << 20 => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 20):0} MB"),
        _ => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{bytes / 1024.0:0} KB"),
    };
}
