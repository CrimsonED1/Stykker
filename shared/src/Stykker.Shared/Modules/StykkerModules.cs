using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Stykker.Shared.Web;

namespace Stykker.Shared.Modules;

// Die Module im Prozess der Zentrale: laden, unter /<id>/ einhängen, Kacheln sammeln, Aktionen ausführen
// (docs/plan-hub-module.md, Abschnitte 3.1 bis 3.4). Ein Modul, das beim Laden oder Starten scheitert, zeigt eine
// Kachel "bad" mit der Meldung; die anderen laufen weiter.
public sealed class StykkerModules
{
    public static readonly TimeSpan TileTimeout = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan ActionTimeout = TimeSpan.FromSeconds(15);

    private readonly List<IStykkerModule> _modules;
    private readonly Dictionary<string, string> _failed = new(StringComparer.Ordinal);
    private readonly Action<string> _log;

    public StykkerModules(IEnumerable<IStykkerModule> modules, Action<string> log)
    {
        _log = log;
        _modules = [];
        foreach (var module in modules)
        {
            if (!ValidId(module.Info.Id) || _modules.Any(m => m.Info.Id == module.Info.Id))
            {
                log($"module {module.Info.Id}: invalid or duplicate id, not loaded");
                continue;
            }
            _modules.Add(module);
        }
    }

    public IReadOnlyList<IStykkerModule> All => _modules;

    public static bool ValidId(string id) =>
        id is { Length: > 0 and <= 32 } && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');

    // Das Modul, dem ein Pfad gehört: /<id> und /<id>/…, dazu die Aktionen der Zentrale /api/hub/modules/<id>/….
    // null = der Pfad gehört der Zentrale selbst. Die Zugangsprüfung nimmt daraus die Rolle (PairingGateOptions).
    public static string? ModuleOfPath(string path, IEnumerable<string> ids)
    {
        const string actions = "/api/hub/modules/";
        string rest;
        if (path.StartsWith(actions, StringComparison.OrdinalIgnoreCase)) rest = path[actions.Length..];
        else if (path.StartsWith('/')) rest = path[1..];
        else return null;
        var first = rest.Split('/', 2)[0];
        return ids.FirstOrDefault(id => id.Equals(first, StringComparison.OrdinalIgnoreCase));
    }

    public string? ModuleOfPath(string path) => ModuleOfPath(path, _modules.Select(m => m.Info.Id));

    // Vor dem Bauen: Module mit eigenem Port vorbereiten (App ablösen, Port frei machen). Ein Fehler schaltet nur das Modul ab.
    public async Task PrepareAsync(CancellationToken ct)
    {
        foreach (var module in _modules.OfType<IStykkerPortModule>().Where(m => !_failed.ContainsKey(m.Info.Id)))
        {
            try { await module.PrepareAsync(ct); }
            catch (Exception ex) { Fail(module, "prepare", ex); }
        }
    }

    // Die zusätzlichen Adressen für UseUrls.
    public IEnumerable<string> ExtraUrls() =>
        _modules.OfType<IStykkerPortModule>().Where(m => !_failed.ContainsKey(m.Info.Id))
            .SelectMany(m => m.ExtraPorts.Select(p => m.ExtraPortsLocalOnly ? $"http://127.0.0.1:{p}" : $"http://*:{p}"));

    // Vor der Prüfung der Zentrale: Anfragen auf dem Port eines Moduls gehen ganz in dessen eigene Kette.
    public void UsePorts(WebApplication app)
    {
        foreach (var module in _modules.OfType<IStykkerPortModule>().Where(m => !_failed.ContainsKey(m.Info.Id)))
            foreach (var port in module.ExtraPorts)
            {
                var p = port;
                app.MapWhen(c => c.Connection.LocalPort == p, branch => module.MapPort(branch));
            }
    }

    public void AddServices(IServiceCollection services, Func<ModuleInfo, ModuleContext> context)
    {
        // Ein Modul, dessen Vorbereitung scheiterte (z. B. Port belegt), bekommt keine Dienste: sonst liefe es halb.
        foreach (var module in _modules.Where(m => !_failed.ContainsKey(m.Info.Id)))
            Guard(module, () => module.AddServices(services, context(module.Info)), "load");
    }

    public void Map(WebApplication app)
    {
        // /display ohne Schrägstrich: die Seite braucht ihn, sonst gehen ihre relativen Adressen an die Zentrale. Als
        // Middleware, nicht als Route: das Routing unterscheidet /display und /display/ nicht (zwei Routen = 500).
        var ids = _modules.Select(m => m.Info.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value ?? "";
            if (HttpMethods.IsGet(context.Request.Method) && path.Length > 1 && ids.Contains(path[1..]))
            {
                context.Response.Redirect($"{path}/{context.Request.QueryString}");
                return;
            }
            await next();
        });
        foreach (var module in _modules.Where(m => !_failed.ContainsKey(m.Info.Id)))
            Guard(module, () => module.Map(app.MapGroup("/" + module.Info.Id)), "map");

        app.MapGet("/api/hub/modules", async () => Results.Json(new { modules = await TilesAsync() }));
        app.MapPost("/api/hub/modules/{id}/actions/{action}", async (HttpContext context, string id, string action) =>
        {
            // Die Zugangsprüfung hat die Rolle für dieses Modul gesetzt (Pfad → Modul). Dazu die eigene Herkunft.
            if (!LocalRequests.SameOrigin(context) || !PairingGate.IsAdmin(context))
                return Results.Json(new { ok = false, message = "Only an admin of this module may do that." }, statusCode: StatusCodes.Status403Forbidden);
            var module = _modules.FirstOrDefault(m => m.Info.Id == id);
            if (module == null || _failed.ContainsKey(id)) return Results.NotFound();
            try
            {
                var tile = await module.RunAsync(action, context.RequestAborted).WaitAsync(ActionTimeout, context.RequestAborted);
                return Results.Json(new { ok = true, tile });
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !context.RequestAborted.IsCancellationRequested)
            {
                _log($"module {id}: action {action}: {ex.Message}");
                return Results.Json(new { ok = false, message = ex is TimeoutException ? "No answer." : ex.Message }, statusCode: ActionErrorStatus(ex));
            }
        });
    }

    // Unbekannte Aktion oder unbekanntes Ziel (KeyNotFoundException) = 404, sonst ging die Aktion nicht (409).
    public static int ActionErrorStatus(Exception ex) =>
        ex is KeyNotFoundException ? StatusCodes.Status404NotFound : StatusCodes.Status409Conflict;

    public async Task StartAsync(IServiceProvider services, CancellationToken ct)
    {
        foreach (var module in _modules.Where(m => !_failed.ContainsKey(m.Info.Id)))
        {
            try { await module.StartAsync(services, ct); }
            catch (Exception ex) { Fail(module, "start", ex); }
        }
    }

    public async Task StopAsync(CancellationToken ct)
    {
        foreach (var module in _modules.Where(m => !_failed.ContainsKey(m.Info.Id)))
        {
            try { await module.StopAsync(ct); }
            catch (Exception ex) { _log($"module {module.Info.Id}: stop: {ex.Message}"); }
        }
    }

    public async Task<List<object>> TilesAsync()
    {
        var tiles = await Task.WhenAll(_modules.Select(async module =>
        {
            var tile = _failed.TryGetValue(module.Info.Id, out var message)
                ? ModuleTile.Problem(message)
                : await SafeTileAsync(module.Tile, TileTimeout);
            var info = module.Info;
            return (object)new { id = info.Id, name = info.Name, what = info.What, color = info.Color, url = info.Port is int p ? $":{p}/" : $"/{info.Id}/", service = info.Service, hasPage = info.HasPage, tile };
        }));
        return [.. tiles];
    }

    // Eine Kachel, die nicht rechtzeitig kommt oder eine Ausnahme wirft, wird "No answer" bzw. die Meldung.
    public static async Task<ModuleTile> SafeTileAsync(Func<ModuleTile> tile, TimeSpan timeout)
    {
        try { return await Task.Run(tile).WaitAsync(timeout); }
        catch (TimeoutException) { return ModuleTile.Problem("No answer."); }
        catch (Exception ex) { return ModuleTile.Problem(ex.Message); }
    }

    private void Guard(IStykkerModule module, Action action, string step)
    {
        try { action(); }
        catch (Exception ex) { Fail(module, step, ex); }
    }

    private void Fail(IStykkerModule module, string step, Exception ex)
    {
        _failed[module.Info.Id] = $"Could not {step}: {ex.Message}";
        _log($"module {module.Info.Id}: {step} failed: {ex.Message}");
    }
}
