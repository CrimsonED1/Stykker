using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Stykker.Shared.Modules;
using Stykker.Shared.Web;

namespace StykkerDisplay.Module;

// Stykker Display als Modul der Zentrale (docs/plan-hub-module.md, M1). Dieselbe Logik und dieselben Einstellungen wie
// die App (StykkerDisplay.Core, %LOCALAPPDATA%\Stykker\Display). Läuft die App, wird sie beim Start abgelöst.
// Schalten geht nur in der Windows-Sitzung des Benutzers; die Zentrale lädt das Modul nur unter Windows.
public sealed class DisplayModule : IStykkerModule
{
    private readonly Action<string> _log;
    private readonly bool _takeOver;
    private Instance.Claim? _claim;
    private Watcher? _watcher;
    private string? _notice;

    // takeOver: false lässt eine laufende Display-App in Ruhe (Probeläufe, --no-takeover)
    public DisplayModule(Action<string> log, bool takeOver = true)
    {
        _log = log;
        _takeOver = takeOver;
    }

    public ModuleInfo Info { get; } = new("display", "Display", "Displays on this PC", "--m-disp");

    public void AddServices(IServiceCollection services, ModuleContext ctx) { }

    public Task StartAsync(IServiceProvider services, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Display needs Windows.");
        // Das Ablösen der App kann bis zu 10 s dauern; die Zentrale soll derweil schon antworten.
        _ = Task.Run(() =>
        {
            try
            {
                if (!OperatingSystem.IsWindows()) return;
                _claim = Instance.TakeOver(_log, _takeOver);
                if (_claim.ClosedApp)
                {
                    _notice = "Stykker Display was running on its own and was closed; it runs in the hub now.";
                    _log("display: " + _notice);
                }
                _watcher = new Watcher(_log);
            }
            catch (Exception ex) { _log($"display: start: {ex.Message}"); }
        }, ct);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        _watcher?.Dispose();
        if (OperatingSystem.IsWindows()) _claim?.Dispose();
        return Task.CompletedTask;
    }

    // Kurze, feste Kennung je Monitor für Adressen und Aktionen (der Gerätepfad ist lang und voller Sonderzeichen).
    public static string ShortId(Monitor m) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(m.Id.ToUpperInvariant())))[..8].ToLowerInvariant();

    public ModuleTile Tile()
    {
        var list = Displays.List();
        int on = list.Count(m => m.Active);
        var off = list.Where(m => !m.Active).Select(m => m.Name).ToList();
        string headline = off.Count == 0 ? "All displays on" : string.Join(", ", off) + " off";
        var automatic = Controller.Automatic;
        var lines = new List<string> { $"{on} of {list.Count} displays on" };
        if (!automatic) lines.Add("Automatic is off: state and arrangement are not kept");
        if (_notice != null) lines.Add(_notice);
        var actions = list.Select(m => new ModuleAction("toggle:" + ShortId(m), m.Name, "toggle", m.Active,
            Enabled: !(m.Active && on <= 1))).ToList();
        actions.Add(new ModuleAction("automatic", "Automatic", "toggle", automatic));
        return new ModuleTile(TileState.Ok, headline, lines, Actions: actions);
    }

    public Task<ModuleTile> RunAsync(string actionId, CancellationToken ct)
    {
        if (actionId == "automatic")
        {
            Controller.SetAutomatic(!Controller.Automatic);
            _log($"display: automatic {(Controller.Automatic ? "on" : "off")} (hub)");
            return Task.FromResult(Tile());
        }
        if (!actionId.StartsWith("toggle:", StringComparison.Ordinal))
            throw new KeyNotFoundException("Unknown action.");
        var monitor = Displays.List().FirstOrDefault(m => ShortId(m) == actionId["toggle:".Length..])
            ?? throw new KeyNotFoundException("That display is not connected.");
        Switch(monitor, !monitor.Active);
        return Task.FromResult(Tile());
    }

    private void Switch(Monitor m, bool on)
    {
        _watcher?.OwnChange();
        Controller.Set(m, on);
        _log($"display: {m.Name} {(on ? "on" : "off")} (hub)");
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/", () => Results.Content(Page(), "text/html; charset=utf-8"));
        routes.MapGet("/api/displays", () =>
        {
            var list = Displays.List();
            var saved = Settings.Load();
            int on = list.Count(m => m.Active);
            return Results.Json(new
            {
                notice = _notice,
                automatic = saved.Automatic,
                displays = list.Select(m =>
                {
                    saved.Monitors.TryGetValue(m.Id, out var s);
                    var mode = m.Active ? Displays.CurrentMode(m) : s?.LastMode;
                    return new
                    {
                        id = ShortId(m), name = m.Name, on = m.Active, canSwitch = !(m.Active && on <= 1),
                        width = mode?.Width, height = mode?.Height, x = mode?.X, y = mode?.Y,
                        // Primär ist in Windows der aktive Monitor am Ursprung des Desktops (0,0).
                        primary = m.Active && mode is { X: 0, Y: 0 },
                        remembered = s != null,
                    };
                }),
            });
        });
        routes.MapGet("/api/events", () => Results.Json(new { lines = Log.Tail(200) }));
        routes.MapPost("/api/automatic", (HttpContext context, string? on) =>
        {
            if (!LocalRequests.SameOrigin(context) || !PairingGate.IsAdmin(context))
                return Results.Json(new { ok = false, message = "Only an admin of Display may change this." }, statusCode: StatusCodes.Status403Forbidden);
            if (!bool.TryParse(on, out bool turnOn))
                return Results.Json(new { ok = false, message = "Add on=true or on=false." }, statusCode: StatusCodes.Status400BadRequest);
            Controller.SetAutomatic(turnOn);
            _log($"display: automatic {(turnOn ? "on" : "off")} (hub)");
            return Results.Json(new { ok = true });
        });
        routes.MapPost("/api/displays/{id}", (HttpContext context, string id, string? on) =>
        {
            if (!LocalRequests.SameOrigin(context) || !PairingGate.IsAdmin(context))
                return Results.Json(new { ok = false, message = "Only an admin of Display may switch displays." }, statusCode: StatusCodes.Status403Forbidden);
            // Fehlt on oder ist es kein true/false: eine Meldung statt einer leeren 400
            if (!bool.TryParse(on, out bool turnOn))
                return Results.Json(new { ok = false, message = "Add on=true or on=false." }, statusCode: StatusCodes.Status400BadRequest);
            var monitor = Displays.List().FirstOrDefault(m => ShortId(m) == id);
            if (monitor == null) return Results.Json(new { ok = false, message = "That display is not connected." }, statusCode: StatusCodes.Status404NotFound);
            try
            {
                Switch(monitor, turnOn);
                return Results.Json(new { ok = true });
            }
            catch (Exception ex)
            {
                return Results.Json(new { ok = false, message = ex.Message }, statusCode: StatusCodes.Status409Conflict);
            }
        });
    }

    private static string? _page;
    private static string Page()
    {
        if (_page != null) return _page;
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("display/index.html")!;
        using var reader = new StreamReader(stream);
        return _page = reader.ReadToEnd();
    }
}
