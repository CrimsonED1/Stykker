using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Stykker.Shared;
using Stykker.Shared.Web;
using Stykker.Shared.Windows;
using StykkerSys.Core;
using StykkerSys.Platform.Windows;
using StykkerSys.Web.Components;
using StykkerSys.Web.Components.Pages;

namespace StykkerSys.Web;

// Die Web-Seite von StykkerSYS ohne Host: Dienste, Seiten, Skripte und API. StykkerSYS-Server hängt sie unter "/" ein,
// die Zentrale als Modul unter "/sys/" (docs/plan-hub-module.md, M2). Alle Adressen der Seiten sind relativ.
public static class SysWeb
{
    public static void AddServices(IServiceCollection services, bool basic)
    {
        services.AddSingleton<IProcessProbe>(_ => CreateProbe(basic));
        services.AddSingleton(sp => new ProcessSampler(sp.GetRequiredService<IProcessProbe>()));
        services.AddSingleton<SysService>();
        services.AddSingleton<IDiskProbe>(_ => CreateDiskProbe(basic));
        services.AddSingleton(sp => new DiskSampler(sp.GetRequiredService<IDiskProbe>()));
        services.AddSingleton<DiskService>();
        services.AddSingleton<IHardwareProbe>(_ => CreateHardwareProbe(basic));
        services.AddSingleton(sp => new OverviewSampler(sp.GetRequiredService<IHardwareProbe>()));
        services.AddSingleton<OverviewService>();
    }

    // routes: "/" beim Server, die Gruppe "/sys" in der Zentrale. Die Zahlen gehen mit einer Nachkommastelle hinaus
    // (OneDecimalJson), unabhängig von den JSON-Vorgaben des Hosts.
    public static void Map(IEndpointRouteBuilder routes)
    {
        var json = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        json.Converters.Add(new OneDecimalJson());

        routes.MapGet("/", (IServiceProvider sp) => PageAsync<Processes>(sp));
        routes.MapGet("/overview", (IServiceProvider sp) => PageAsync<Overview>(sp));
        routes.MapGet("/disks", (IServiceProvider sp) => PageAsync<Disks>(sp));
        foreach (var (file, type) in new[] { ("app.css", "text/css"), ("sys.js", "text/javascript"), ("disks.js", "text/javascript"), ("overview.js", "text/javascript") })
            routes.MapGet("/" + file, () => Results.Text(Asset(file), type + "; charset=utf-8"));

        routes.MapGet("/api/snapshot", (SysService service) => Results.Json(service.Snapshot(), json));
        // Die Laufwerke (Seite disks): dieselbe Schleife wie bei den Prozessen, nur sichtbar, solange jemand die Seite ansieht
        routes.MapGet("/api/disks", (DiskService service) => Results.Json(service.Snapshot(), json));
        // Die Übersicht: Prozessor, Speicher, GPU und größte Programme, dazu die Laufwerke – eine Abfrage je Takt.
        routes.MapGet("/api/overview", (OverviewService overview, DiskService disks) =>
            Results.Json(new OverviewResponse(overview.Snapshot(), disks.Snapshot()), json));

        // ── Aktionen ──
        // Drei Türen, alle nur für die eigene Seite: der Rumpf muss JSON sein (ein fremdes Formular kann das ohne
        // CORS-Prüfung nicht senden) und die Herkunft muss die eigene sein. Zusätzlich bleiben System-PIDs und dieses
        // Werkzeug selbst gesperrt (siehe ProcessActions). Ein Gerät aus dem Netz braucht dafür die Rolle admin in SYS.
        routes.MapPost("/api/process/end", (HttpContext ctx, ProcessEndRequest body) => AdminOnly(ctx, () => ProcessActions.End(body.Pid, body.Tree)));
        routes.MapPost("/api/process/priority", (HttpContext ctx, ProcessPriorityRequest body) => AdminOnly(ctx, () => ProcessActions.SetPriority(body.Pid, body.Level ?? "")));
        // Der Explorer öffnet sich am PC: das hat nur von dort aus Sinn.
        routes.MapPost("/api/process/open", (HttpContext ctx, ProcessOpenRequest body, IProcessProbe probe) => !PairingGate.IsLocal(ctx)
            ? Results.Json(new ActionResult(false, "The Explorer opens on the PC. Use this from the PC itself."), statusCode: StatusCodes.Status403Forbidden)
            : LocalRequests.Guarded(ctx, () =>
            {
                string? path = probe.PathOf(body.Pid);
                if (path == null) return new ActionResult(false, $"No file path for PID {body.Pid}: Windows gave none, or the process is protected.");
                if (!OperatingSystem.IsWindows()) return new ActionResult(false, "Opening a folder is a Windows-only helper.");
                return StykkerSys.Platform.Windows.Shell.RevealFile(path) ? new ActionResult(true, $"Shown in the Explorer: {path}") : new ActionResult(false, "The Explorer did not take the request.");
            }));
    }

    private static IResult AdminOnly(HttpContext ctx, Func<ActionResult> action) => PairingGate.IsAdmin(ctx)
        ? LocalRequests.Guarded(ctx, action)
        : Results.Json(new ActionResult(false, "This device may only watch. The PC can make it an admin of SYS in the Stykker hub."), statusCode: StatusCodes.Status403Forbidden);

    // Die Seiten sind statisch: einmal als HTML gerendert, die Werte holt das Skript. Ohne Router und ohne Blazor-Laufzeit.
    private static async Task<IResult> PageAsync<TPage>(IServiceProvider services) where TPage : IComponent
    {
        await using var renderer = new HtmlRenderer(services, services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance);
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await renderer.RenderComponentAsync<Components.Shell>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Page"] = typeof(TPage) }));
            return output.ToHtmlString();
        });
        return Results.Content("<!DOCTYPE html>\n" + html.Replace("<!DOCTYPE html>", "", StringComparison.OrdinalIgnoreCase), "text/html; charset=utf-8");
    }

    private static readonly Dictionary<string, string> Assets = [];
    private static string Asset(string name)
    {
        lock (Assets)
        {
            if (Assets.TryGetValue(name, out var text)) return text;
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("sys/" + name)
                ?? throw new FileNotFoundException(name);
            using var reader = new StreamReader(stream);
            return Assets[name] = reader.ReadToEnd();
        }
    }

    // Die Windows-Sonde nur auf Windows; sonst (oder mit --basic) bleiben GPU-Werte und Pfade leer.
    private static IProcessProbe CreateProbe(bool basic) =>
        basic || !OperatingSystem.IsWindows() ? new BasicProcessProbe() : new WindowsProcessProbe();

    // Dieselbe Regel für die Laufwerke: ohne Windows oder mit --basic keine Zahlen, sondern „–"
    private static IDiskProbe CreateDiskProbe(bool basic) =>
        basic || !OperatingSystem.IsWindows() ? new BasicDiskProbe() : new WindowsDiskProbe();

    // Und für die Übersicht: Prozessor, Speicher und GPU nur unter Windows
    private static IHardwareProbe CreateHardwareProbe(bool basic) =>
        basic || !OperatingSystem.IsWindows() ? new BasicHardwareProbe() : new WindowsHardwareProbe();
}

public sealed record ProcessEndRequest(int Pid, bool Tree);
public sealed record ProcessPriorityRequest(int Pid, string? Level);
public sealed record ProcessOpenRequest(int Pid);
