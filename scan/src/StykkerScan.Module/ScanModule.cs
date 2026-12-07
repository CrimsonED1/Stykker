using System.Reflection;
using System.Runtime.Versioning;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Stykker.Shared.Modules;
using Stykker.Shared.Web;

namespace StykkerScan.Module;

// Stykker Scan als Modul der Zentrale: Seiten am Flachbett dieses PCs scannen und als ein PDF speichern. Nach jeder
// Seite: noch eine Seite oder fertig. Das PDF lädt der Browser herunter; eine Kopie bleibt im Ordner
// (Dokumente\Scans, oder --scan-folder). Scannen, Entfernen und Speichern nur für Admins des Moduls.
[SupportedOSPlatform("windows")]
public sealed class ScanModule : IStykkerModule
{
    public const int Dpi = 300;
    private readonly Action<string> _log;
    private readonly ScanSession _session;
    private string? _scanner;
    private bool _looked;
    private DateTime _lookedAt = DateTime.MinValue;

    public ScanModule(Action<string> log, string? folder = null)
    {
        _log = log;
        _session = new ScanSession(() => WiaScanner.Scan(Dpi),
            folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Scans"));
    }

    public ModuleInfo Info { get; } = new("scan", "Scan", "Scan pages to PDF", "--m-scan");

    public void AddServices(IServiceCollection services, ModuleContext ctx) { }

    public Task StartAsync(IServiceProvider services, CancellationToken ct)
    {
        _ = Task.Run(LookForScanner, ct);   // WIA braucht etwas; die Zentrale soll derweil schon antworten
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    private void LookForScanner()
    {
        try
        {
            _scanner = WiaScanner.DeviceName();
        }
        catch (Exception ex) { _log($"scan: looking for the scanner: {ex.Message}"); }
        _looked = true;
        _lookedAt = DateTime.UtcNow;
    }

    public ModuleTile Tile()
    {
        int pages = _session.Pages.Count;
        if (_looked && _scanner == null && !_session.Busy)
            return new ModuleTile(TileState.Warn, "No scanner found", ["Connect the scanner and open Scan to look again."]);
        string headline = _session.Busy ? $"Scanning page {pages + 1} …"
            : pages > 0 ? $"{pages} {(pages == 1 ? "page" : "pages")} waiting"
            : "Ready";
        var lines = new List<string> { _scanner ?? "Looking for the scanner …" };
        if (_session.Error != null) lines.Add(_session.Error);
        return new ModuleTile(_session.Error != null ? TileState.Warn : TileState.Ok, headline, lines);
    }

    public Task<ModuleTile> RunAsync(string actionId, CancellationToken ct) => throw new InvalidOperationException("Unknown action.");

    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/", () => Results.Content(Page(), "text/html; charset=utf-8"));

        routes.MapGet("/api/state", () =>
        {
            // ohne Scanner höchstens alle 15 s neu suchen (jemand steckt ihn gerade an)
            if (_looked && _scanner == null && !_session.Busy && DateTime.UtcNow - _lookedAt > TimeSpan.FromSeconds(15)) LookForScanner();
            var pages = _session.Pages;
            return Results.Json(new
            {
                scanner = _scanner,
                busy = _session.Busy,
                error = _session.Error,
                dpi = Dpi,
                pages = pages.Select((p, i) => new { number = i + 1, kb = p.Jpeg.Length / 1024, width = p.Width, height = p.Height }),
                // ein Stempel je Stand, damit die Vorschau nach dem Entfernen einer Seite nicht aus dem Cache kommt
                stamp = string.Join(",", pages.Select(p => p.Jpeg.Length)),
                recent = _session.Recent().Select(f => new { name = f.Name, kb = f.Bytes / 1024, written = f.Written.ToString("yyyy-MM-dd HH:mm") }),
            }, statusCode: StatusCodes.Status200OK);
        });

        routes.MapGet("/api/pages/{number:int}", (int number) =>
        {
            var pages = _session.Pages;
            return number >= 1 && number <= pages.Count
                ? Results.File(pages[number - 1].Preview, "image/jpeg")
                : Results.NotFound();
        });

        routes.MapPost("/api/scan", (HttpContext context) => Admin(context, () =>
        {
            if (_session.Busy) return Results.Json(new { ok = false, message = "A page is being scanned already." }, statusCode: StatusCodes.Status409Conflict);
            _ = _session.ScanAsync().ContinueWith(t =>
            {
                if (_session.Error != null) _log("scan: " + _session.Error);
                else _log($"scan: page {_session.Pages.Count} scanned");
            }, TaskScheduler.Default);
            return Results.Json(new { ok = true });
        }));

        routes.MapPost("/api/pages/{number:int}/remove", (HttpContext context, int number) => Admin(context, () =>
            _session.Remove(number) ? Results.Json(new { ok = true })
                : Results.Json(new { ok = false, message = "That page is not there." }, statusCode: StatusCodes.Status409Conflict)));

        routes.MapPost("/api/discard", (HttpContext context) => Admin(context, () =>
        {
            _session.Discard();
            return Results.Json(new { ok = true });
        }));

        routes.MapPost("/api/finish", (HttpContext context, string? name) => Admin(context, () =>
        {
            try
            {
                string file = _session.Finish(name);
                _log($"scan: saved {file}");
                return Results.Json(new { ok = true, file });
            }
            catch (ScanException ex) { return Results.Json(new { ok = false, message = ex.Message }, statusCode: StatusCodes.Status409Conflict); }
            catch (IOException ex) { return Results.Json(new { ok = false, message = "Could not save the PDF: " + ex.Message }, statusCode: StatusCodes.Status409Conflict); }
        }));

        routes.MapGet("/api/files/{name}", (string name) =>
            _session.PathOf(name) is { } path ? Results.File(path, "application/pdf", name) : Results.NotFound());
    }

    // Aktionen nur von der eigenen Seite und nur für Admins dieses Moduls
    private static IResult Admin(HttpContext context, Func<IResult> action) =>
        !LocalRequests.SameOrigin(context) || !PairingGate.IsAdmin(context)
            ? Results.Json(new { ok = false, message = "Only an admin of Scan may scan." }, statusCode: StatusCodes.Status403Forbidden)
            : action();

    private static string? _page;
    private static string Page()
    {
        if (_page != null) return _page;
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("scan/index.html")!;
        using var reader = new StreamReader(stream);
        return _page = reader.ReadToEnd();
    }
}
