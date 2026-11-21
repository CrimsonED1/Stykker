using Stykker.Pairing;
using Stykker.Shared.Web;
using Stykker.Shared.Windows;
using StykkerMeshShare.Core;
using StykkerMeshShare.Server;

// StykkerMeshShare-Server: ein geteilter Ordner auf jedem PC. Jeder PC gleicht seinen Ordner mit allen anderen ab,
// die er kennt (von Hand eingetragen oder im Heimnetz gefunden). Es gibt keinen zentralen Server.
// Die Oberfläche (Dropzone, Sync-Status, Dateien) ist dieselbe im Fenster, im Browser und am Handy.
if (args.Contains("--help") || args.Contains("-h"))
{
    Console.WriteLine("""
        StykkerMeshShare-Server - a shared folder on every PC, synced with all others in the network

          --port <number>     web and sync port (default 17404); the LAN search uses the same number over UDP
          --folder <folder>   the shared folder (default: %USERPROFILE%\StykkerMeshShare, or settings.json)
          --data-dir <folder> index and settings (default: %APPDATA%\Stykker\MeshShare)
          --name <text>       the name other PCs see (default: this computer's name)
          --peer <host[:port]>
                              another PC to sync with, in addition to settings.json (may repeat)
          --no-discovery      do not search the home network (only the peers you entered)
          --local-only        listen on this machine only and do not search the network
                              (trial runs: two servers on one PC with --peer 127.0.0.1:<port>)
          --no-tray           no tray icon (the window starts the server this way)
          --no-browser        do not open a browser on start
          --design-system <folder>
                              the shared design system served under /ds
          --hub-port <number> the hub's port (default 17400): only the hub may show this page in a frame
          --help              this text

        Access: this machine, the home network (private addresses) and Tailscale (100.64.0.0/10), and only under
        this PC's own names (IP address, computer name, <name>.<tailnet>.ts.net, or hostNames in stykker.json).
        There is no pairing yet: everyone in the home network can read and add files. Changing the folder, the list
        of PCs and confirming held deletions work only on the PC itself.
        """);
    return;
}

var setup = MeshSetup.From(args);
int port = setup.Port;
int hubPort = int.TryParse(args.SkipWhile(a => a != "--hub-port").Skip(1).FirstOrDefault(), out var parsedHub) ? parsedHub : StykkerPorts.Hub;
bool noBrowser = args.Contains("--no-browser");
bool localOnly = setup.LocalOnly;
string url = $"http://127.0.0.1:{port}/";
string folder = setup.Folder;

// Läuft MeshShare schon als Modul in der Zentrale, nicht ein zweites Mal starten (docs/plan-meshshare-modul.md).
if (Stykker.Shared.Modules.StandaloneApps.InHub("meshshare"))
{
    Console.WriteLine("StykkerMeshShare runs in the Stykker hub. Opening the hub.");
    if (!noBrowser) ToolHost.OpenBrowser($"http://127.0.0.1:{StykkerPorts.Hub}/hub#meshshare");
    Environment.ExitCode = 3;
    return;
}

// Ein Server je Port: läuft schon einer, öffnet ein zweiter Start nur die Oberfläche.
using var single = ToolHost.ClaimPort("StykkerMeshShare", port, out bool first);
if (!first)
{
    if (!noBrowser) ToolHost.OpenBrowser(url);
    return;
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.WebHost.UseUrls(localOnly ? $"http://127.0.0.1:{port}" : $"http://*:{port}");
// Die Grenze für den Rumpf bleibt (30 MB); nur /api/upload hebt sie für sich auf.
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var node = MeshWeb.AddServices(builder.Services, setup);

var app = builder.Build();

// Zugang (nur das eigene Netz), Frame nur für die Zentrale, Design-System, dann Abgleich, Seite und API unter "/".
// Dieselbe Kette nimmt die Zentrale für Port 17404, wenn MeshShare dort als Modul läuft.
MeshWeb.UsePipeline(app, setup, hubPort, DesignSystemHost.Resolve(args, "STYKKERMESHSHARE_DESIGN_SYSTEM"), allowShutdown: true);

try { await app.StartAsync(); }
catch (IOException ex)
{
    Console.Error.WriteLine($"port {port} is busy: {ex.Message}");
    Environment.ExitCode = 1;
    return;
}
Console.WriteLine($"StykkerMeshShare: {url} – folder {folder}");
if (!noBrowser) ToolHost.OpenBrowser(url);

TrayIcon? tray = null;
if (OperatingSystem.IsWindows() && !args.Contains("--no-tray") && TrayIcon.Possible)
{
    tray = new TrayIcon(
        new[]
        {
            new TrayIcon.Item(1, "Open StykkerMeshShare"),
            new TrayIcon.Item(2, "Open the shared folder"),
            new TrayIcon.Item(3, "Shut down"),
        },
        id =>
        {
            if (id == 1) ToolHost.OpenBrowser(url);
            else if (id == 2) ToolHost.OpenBrowser(node.Folder);
            else if (id == 3) app.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
        },
        () => ToolHost.OpenBrowser(url));
    if (!tray.TryShow($"StykkerMeshShare – {url}", out var trayError)) Console.Error.WriteLine($"[tray] {trayError}");
    else TrayNotices.Start(node, tray, app.Lifetime.ApplicationStopping);
}

// Die Zentrale löst die App ab (Stykker.Shared.Modules.StandaloneApps.Close): auf ihre Bitte sauber beenden.
using var quitListener = OperatingSystem.IsWindows()
    ? Stykker.Shared.Modules.StandaloneApps.ListenForQuit("meshshare", () => app.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication())
    : null;
await app.WaitForShutdownAsync();
node.Dispose();   // offene Teildateien schließen, Index speichern
if (tray != null && OperatingSystem.IsWindows()) tray.Dispose();

