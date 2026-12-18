using Stykker.Pairing;
using Stykker.Shared;
using Stykker.Shared.Config;
using Stykker.Shared.Web;
using Stykker.Shared.Windows;
using Stykker.Shared.Modules;
using StykkerSys.Web;

// StykkerSYS-Server: die Prozessliste dieser Maschine als Web-Oberfläche auf http://127.0.0.1:17402.
// Nur auf der eigenen Maschine erreichbar – eine Liste mit „Beenden" hat im Netz nichts zu suchen. Das Fenster
// (StykkerSYS.exe) zeigt dieselben Seiten.
if (args.Contains("--help") || args.Contains("-h"))
{
    Console.WriteLine("""
        StykkerSYS-Server - the processes of this machine: CPU, memory and GPU per process

          --port <number>   web port (default 17402)
          --no-tray         no tray icon (the window starts the server this way: it has an icon itself)
          --no-browser      do not open a browser on start
          --basic           no system access: GPU values and file paths stay empty
          --design-system <folder>
                            the shared design system served under /ds
                            (default: shared/design-system of the repository this program is in)
          --hub-config <file>
                            the hub's stykker.json instead of %APPDATA%\Stykker\stykker.json (trial runs);
                            only its "hostNames" are read here
          --pairing-file <file>
                            the pairing store instead of %APPDATA%\Stykker\pairing.dat (trial runs)
          --hub-port <number>
                            the hub's port (default 17400): only the hub may show this page in a frame
          --help            this text

        Endpoints: / (web interface), /overview (processor, memory, GPU and drives at a glance),
        /disks (the drives and the disk traffic per program), /api/snapshot (the process list as JSON),
        /api/overview and /api/disks (as JSON), and the local-only
        POST /api/process/end, /api/process/priority, /api/process/open.

        The server binds the port immediately and reads nothing until a viewer appears: the list starts
        with the first request and stops again 15 seconds after the last one. A closed window therefore
        costs nothing.
        """);
    return;
}

int port = int.TryParse(args.SkipWhile(a => a != "--port").Skip(1).FirstOrDefault(), out var parsedPort) ? parsedPort : StykkerPorts.Sys;
bool noBrowser = args.Contains("--no-browser");
bool basic = args.Contains("--basic");
string url = $"http://127.0.0.1:{port}/";
// Die gemeinsame Kopplung aller Module (docs/plan-stykkernode.md). --pairing-file nimmt eine andere Ablage (Versuche).
// Ob Geräte von außen gekoppelt sein müssen: "pairingRequired" in stykker.json (--hub-config wie bei der Zentrale)
var pairingSwitch = new PairingSwitch(args.SkipWhile(a => a != "--hub-config").Skip(1).FirstOrDefault() ?? HubModules.DefaultFile());
var pairing = new PairingService(new PairingStore(args.SkipWhile(a => a != "--pairing-file").Skip(1).FirstOrDefault() ?? PairingStore.DefaultFile()),
    pairingRequired: () => pairingSwitch.Required);
// Im Netz nur, wenn der Netzschalter beim Start an ist (er wird in der Zentrale umgelegt und wirkt nach dem nächsten Start).
bool network = pairing.RemoteEnabled;
// Port der Zentrale, die diese Seite in einem Frame zeigen darf
int hubPort = int.TryParse(args.SkipWhile(a => a != "--hub-port").Skip(1).FirstOrDefault(), out var parsedHub) ? parsedHub : StykkerPorts.Hub;

// Läuft SYS schon als Modul in der Zentrale, nicht ein zweites Mal starten: die Zentrale zeigt es (docs/plan-hub-module.md).
if (StandaloneApps.InHub("sys"))
{
    Console.WriteLine("StykkerSYS runs in the Stykker hub. Opening the hub.");
    if (!noBrowser) ToolHost.OpenBrowser($"http://127.0.0.1:{StykkerPorts.Hub}/hub#sys");
    Environment.ExitCode = 3;
    return;
}

// Ein Server je Port: läuft schon einer, öffnet ein zweiter Start nur die Oberfläche.
using var single = ToolHost.ClaimPort("StykkerSYS", port, out bool first);
if (!first)
{
    if (!noBrowser) ToolHost.OpenBrowser(url);
    return;
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
// Ohne Netzschalter nur die eigene Maschine. Mit ihm auch das Netz – dort prüft PairingGate jede Anfrage.
builder.WebHost.UseUrls(network ? $"http://*:{port}" : $"http://127.0.0.1:{port}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
SysWeb.AddServices(builder.Services, basic);

var app = builder.Build();

// Die Liste wird hier absichtlich NICHT angefasst: sie entsteht beim ersten Abruf und liest nur, solange jemand
// zusieht (siehe SysService). So ist der Server nach dem Start sofort da, auch wenn noch kein Fenster offen ist.

// Zusatznamen für den Host-Kopf aus stykker.json ("hostNames"). --hub-config nimmt eine andere Datei, wie bei der Zentrale.
var extraHostNames = HostNames.LoadExtra(args.SkipWhile(a => a != "--hub-config").Skip(1).FirstOrDefault() ?? HubModules.DefaultFile());
// Zugang: diese Maschine ohne Anmeldung, das Netz nur mit Netzschalter und gekoppeltem Gerät. Steht vor allem anderen.
PairingGate.Use(app, pairing, new PairingGateOptions("sys", "StykkerSYS", ExtraHostNames: extraHostNames));
FrameAncestors.Use(app, hubPort);
DesignSystemHost.Map(app, DesignSystemHost.Resolve(args, "STYKKERSYS_DESIGN_SYSTEM"));

// Seiten, Skripte und API: dieselben wie im Modul der Zentrale, hier unter "/"
SysWeb.Map(app);

try { await app.StartAsync(); }
catch (IOException ex)
{
    // Port belegt: sagen statt abstürzen
    Console.Error.WriteLine($"port {port} is busy: {ex.Message}");
    Environment.ExitCode = 1;
    return;
}
if (!noBrowser) ToolHost.OpenBrowser(url);

// Tray-Symbol: ohne Fenster wäre der Server sonst nur über seine Adresse zu finden. Fehler sind kein Grund für
// einen Abbruch – dann läuft er eben ohne Symbol.
TrayIcon? tray = null;
if (OperatingSystem.IsWindows() && !args.Contains("--no-tray") && TrayIcon.Possible)
{
    tray = new TrayIcon(
        new[]
        {
            new TrayIcon.Item(1, "Open StykkerSYS"),
            new TrayIcon.Item(2, "Shut down"),
        },
        id =>
        {
            if (id == 1) ToolHost.OpenBrowser(url);
            else if (id == 2) app.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
        },
        () => ToolHost.OpenBrowser(url));
    if (!tray.TryShow($"StykkerSYS – {url}", out var trayError)) Console.Error.WriteLine($"[tray] {trayError}");
}

// Die Zentrale löst die App ab (StandaloneApps.Close): auf ihre Bitte sauber beenden.
using var quitListener = OperatingSystem.IsWindows()
    ? StandaloneApps.ListenForQuit("sys", () => app.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication())
    : null;
await app.WaitForShutdownAsync();
if (tray != null && OperatingSystem.IsWindows()) tray.Dispose();
