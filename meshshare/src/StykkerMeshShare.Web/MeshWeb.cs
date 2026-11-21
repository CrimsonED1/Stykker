using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging.Abstractions;
using Stykker.Pairing;
using Stykker.Shared.Web;
using StykkerMeshShare.Core;
using StykkerMeshShare.Server.Components;
using StykkerMeshShare.Server.Components.Pages;

namespace StykkerMeshShare.Server;

// Die Einstellungen eines MeshShare-Knotens, aus den Startargumenten. prefix: "" beim Server (--port, --folder, …),
// "--mesh-" in der Zentrale (--mesh-port, --mesh-folder, … für Probeläufe).
public sealed record MeshSetup(int Port, bool LocalOnly, string DataDir, string Folder, string NodeName, bool Discovery,
    IReadOnlyList<string> Peers, ServerSettings Settings)
{
    public static MeshSetup From(string[] args, string prefix = "--")
    {
        string? Arg(string name) => args.SkipWhile(a => a != prefix + name).Skip(1).FirstOrDefault();
        IEnumerable<string> Args(string name)
        {
            for (int i = 0; i < args.Length - 1; i++) if (args[i] == prefix + name) yield return args[i + 1];
        }
        bool localOnly = args.Contains(prefix + "local-only");
        int port = int.TryParse(Arg("port"), out var parsed) ? parsed : StykkerPorts.MeshShare;
        string dataDir = Path.GetFullPath(Arg("data-dir") ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Stykker", "MeshShare"));
        Directory.CreateDirectory(dataDir);
        var settings = new ServerSettings(dataDir);
        string folder = Path.GetFullPath(Arg("folder") ?? settings.Folder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "StykkerMeshShare"));
        if (Arg("folder") != null) settings.SetFolder(folder);
        return new MeshSetup(port, localOnly, dataDir, folder, Arg("name") ?? Environment.MachineName,
            !localOnly && !args.Contains(prefix + "no-discovery"), Args("peer").ToList(), settings);
    }
}

// Die Web-Seite von StykkerMeshShare ohne Host (docs/plan-meshshare-modul.md): Dienste, Seite, Skripte, API und Abgleich.
// StykkerMeshShare-Server hängt alles unter "/" ein; die Zentrale ebenso auf Port 17404 und die Oberfläche (ohne
// Abgleich) unter /meshshare/. Alle Adressen der Seite sind relativ.
public static class MeshWeb
{
    public static readonly string Version = typeof(MeshNode).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";

    public static MeshNode AddServices(IServiceCollection services, MeshSetup setup)
    {
        var node = new MeshNode(new MeshOptions { Folder = setup.Folder, DataDir = setup.DataDir, NodeName = setup.NodeName });
        if (setup.Settings.MinFreeGb is double minFreeGb) node.MinFreeBytes = (long)(minFreeGb * 1024 * 1024 * 1024);
        services.AddSingleton(node);
        services.AddSingleton(setup.Settings);
        services.AddSingleton<FolderWatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<FolderWatcher>());
        services.AddSingleton(sp => new PeerManager(node, setup.Settings, setup.Port, setup.Discovery, setup.Peers));
        services.AddHostedService(sp => sp.GetRequiredService<PeerManager>());
        return node;
    }

    // Alles unter der Wurzel: Abgleich mit den anderen PCs, Oberfläche und API (der Server, und Port 17404 in der Zentrale).
    public static void MapRoot(IEndpointRouteBuilder routes, MeshSetup setup, bool allowShutdown)
    {
        var node = routes.ServiceProvider.GetRequiredService<MeshNode>();
        MeshEndpoints.Map(routes, node);
        MapUi(routes, setup, allowShutdown);
    }

    // Nur die Oberfläche und ihre API, ohne Abgleich (die Zentrale unter /meshshare/).
    public static void MapUi(IEndpointRouteBuilder routes, MeshSetup setup, bool allowShutdown)
    {
        var node = routes.ServiceProvider.GetRequiredService<MeshNode>();
        UiEndpoints.Map(routes, node, setup.Settings, setup.Port, setup.LocalOnly, Version, allowShutdown);
        routes.MapGet("/", (IServiceProvider sp) => PageAsync(sp));
        routes.MapGet("/{**file}", (string file) => Asset(file));
    }

    // Die eingebetteten Dateien aus web/ (Stil, Skripte, Manifest, Symbole). Nur bekannte Namen, keine Pfade nach außen.
    private static IResult Asset(string file)
    {
        var name = "meshshare/" + file.Replace('\\', '/');
        if (file.Contains("..", StringComparison.Ordinal) || !Names.Contains(name)) return Results.NotFound();
        var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;
        var type = Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".png" => "image/png",
            ".webmanifest" => "application/manifest+json",
            _ => "application/octet-stream",
        };
        return Results.Stream(stream, type);
    }

    private static readonly HashSet<string> Names = new(Assembly.GetExecutingAssembly().GetManifestResourceNames(), StringComparer.Ordinal);

    // Statisch gerendert, ohne Router und ohne Blazor-Laufzeit; die Werte holt das Skript.
    private static async Task<IResult> PageAsync(IServiceProvider services)
    {
        await using var renderer = new HtmlRenderer(services, services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance);
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await renderer.RenderComponentAsync<Shell>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Page"] = typeof(Home) }));
            return output.ToHtmlString();
        });
        return Results.Content("<!DOCTYPE html>\n" + html.Replace("<!DOCTYPE html>", "", StringComparison.OrdinalIgnoreCase), "text/html; charset=utf-8");
    }

    // Die Kette für Port 17404 in der Zentrale und für den Server: Zugang wie bisher (Heimnetz, Tailscale), Frame nur für
    // die Zentrale, Design-System unter /ds, dann alles unter der Wurzel.
    public static void UsePipeline(IApplicationBuilder app, MeshSetup setup, int hubPort, string designSystem, bool allowShutdown)
    {
        // In der Zentrale hat deren Routing schon einen Treffer gesetzt (etwa "/" = Monitor, "/hub"). Auf diesem Port gelten
        // nur die Wege von MeshShare: den Treffer verwerfen, das eigene Routing sucht neu.
        app.Use((context, next) =>
        {
            context.SetEndpoint(null);
            context.Request.RouteValues.Clear();
            return next(context);
        });
        NetworkAccess.Use(app);
        FrameAncestors.Use(app, hubPort);
        DesignSystemHost.Map(app, designSystem);
        app.UseRouting();
        app.UseEndpoints(endpoints => MapRoot(endpoints, setup, allowShutdown));
    }
}
