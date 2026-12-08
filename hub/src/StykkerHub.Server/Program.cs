using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Stykker.Pairing;
using Stykker.Shared.Config;
using Stykker.Shared.Modules;
using Stykker.Shared.Web;
using Stykker.Shared.Windows;
using StykkerHub.Core;
using StykkerHub.Platform.Windows;
using StykkerHub.Server;
using StykkerHub.Server.Components;

// StykkerHub-Server: die Messwerte dieser Maschine als Web-Oberfläche auf http://127.0.0.1:17400.
// Nur auf der eigenen Maschine erreichbar – ein Ressourcenmonitor hat im Netz nichts zu suchen. Das Fenster
// (StykkerHub.exe) zeigt dieselben Seiten.
if (args.Contains("--help") || args.Contains("-h"))
{
    Console.WriteLine("""
        StykkerHub-Server - the Stykker hub: every Stykker tool as a module in this process (SYS, Display, …),
        external services, and the monitor of this machine (CPU, memory, GPU, storage and network)

          --port <number>   web port (default 17400)
          --no-tray         no tray icon (the window starts the server this way: it has an icon itself)
          --no-browser      do not open a browser on start
          --basic           no system access: every value shows "-" (for trying that mode on Windows)
          --design-system <folder>
                            the shared design system served under /ds
                            (default: shared/design-system of the repository this program is in)
          --hub-config <file>
                            the hub's modules instead of %APPDATA%\Stykker\stykker.json (trial runs)
          --pairing-file <file>
                            the pairing store instead of %APPDATA%\Stykker\pairing.dat (trial runs)
          --no-modules      load no Stykker tool as a module (trial runs)
          --help            this text

        Endpoints: / (the monitor), /hub (the hub: every Stykker module under one bar, each in a frame),
        /api/snapshot (the current reading and the history as JSON), /api/hub (the modules and whether they run).

        The hub lists the modules from %APPDATA%\Stykker\stykker.json; without that file SYS (17402) and LLM (17401).
        A foreign service with "external", "port" and "target" (this PC only: 127.0.0.1, localhost, one of its IP
        addresses, or a name from "hostNames") is forwarded on its port. Its token is the "token" field of the entry.
        The hub starts no service: "start" is ignored. Only this PC and paired devices with the admin role for that
        module get through.
        stykker.json may also list "hostNames" (top level): further names this PC answers to, such as its Tailscale name.

        The server binds the port immediately and reads nothing until a viewer appears: the measuring loop
        starts with the first request and stops again 15 seconds after the last one. A closed window therefore
        costs nothing.
        """);
    return;
}

int port = int.TryParse(args.SkipWhile(a => a != "--port").Skip(1).FirstOrDefault(), out var parsedPort) ? parsedPort : StykkerPorts.Hub;
bool noBrowser = args.Contains("--no-browser");
bool basic = args.Contains("--basic");
string url = $"http://127.0.0.1:{port}/hub";   // immer die Zentrale mit ihrer Leiste
// Die gemeinsame Kopplung aller Module (docs/plan-stykkernode.md). --pairing-file nimmt eine andere Ablage (Versuche).
string pairingFile = args.SkipWhile(a => a != "--pairing-file").Skip(1).FirstOrDefault() ?? PairingStore.DefaultFile();
// Ob Geräte von außen gekoppelt sein müssen: "pairingRequired" in stykker.json (--hub-config wie unten), wirkt ohne Neustart
var pairingSwitch = new PairingSwitch(args.SkipWhile(a => a != "--hub-config").Skip(1).FirstOrDefault() ?? HubModules.DefaultFile());
var pairing = new PairingService(new PairingStore(pairingFile), pairingRequired: () => pairingSwitch.Required);
// Der Ausweis des Hub-Fensters, bei jedem Start neu (HubWindowKey, /hub/window)
string windowKey;
try { windowKey = HubWindowKey.Create(pairingFile, port); }
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
{
    // Ohne Datei kommt das Fenster nicht an sein Gerät; LLM zeigt dann seine Anmeldeseite. Der Hub läuft trotzdem.
    Console.Error.WriteLine($"[hub] window key: {ex.Message}");
    windowKey = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
}
// Die Module aus stykker.json. --hub-config nimmt eine andere Datei (Probeläufe). Ohne Datei gilt die Vorgabe.
string? hubConfig = args.SkipWhile(a => a != "--hub-config").Skip(1).FirstOrDefault();
// Ein Ziel darf nur dieser PC sein: seine IPv4-Adressen werden hier gelesen (ServiceTargetRule)
var hubModules = HubModules.Load(hubConfig, ServiceTargetRule.ReadThisPcAddresses());
// Zusatznamen für den Host-Kopf aus derselben Datei ("hostNames"), etwa der Name des PCs im Tailscale-Netz
var extraHostNames = HostNames.LoadExtra(hubConfig ?? HubModules.DefaultFile());
// Der Port wird nur dann im Netz geöffnet, wenn der Netzschalter beim Start an ist. Ein Umschalten wirkt nach dem
// nächsten Start: so fragt die Windows-Firewall nicht bei jedem, der den Monitor nur lokal benutzt.
bool network = pairing.RemoteEnabled;

// Ein Server je Port: läuft schon einer, öffnet ein zweiter Start nur die Oberfläche.
using var single = ToolHost.ClaimPort("StykkerHub", port, out bool first);
if (!first)
{
    if (!noBrowser) ToolHost.OpenBrowser(url);
    return;
}

// Die Stykker-Werkzeuge als Module in diesem Prozess (docs/plan-hub-module.md). Eine Zeile je Modul; sie laufen, solange
// die Zentrale läuft. --no-modules lässt sie weg (Probeläufe ohne Eingriff in diese Maschine).
// --modules a,b lädt nur diese; --no-takeover lässt laufende eigenständige Apps in Ruhe; --mesh-port, --mesh-folder,
// --mesh-data-dir, --mesh-local-only, --mesh-peer, --mesh-no-discovery stellen MeshShare für Probeläufe um.
string designSystem = DesignSystemHost.Resolve(args, "STYKKERHUB_DESIGN_SYSTEM");
var onlyModules = args.SkipWhile(a => a != "--modules").Skip(1).FirstOrDefault()?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
bool Wanted(string id) => !args.Contains("--no-modules") && (onlyModules == null || onlyModules.Contains(id));
var moduleList = new List<IStykkerModule>();
if (Wanted("sys")) moduleList.Add(new StykkerSys.Web.SysModule(Console.WriteLine, takeOver: !args.Contains("--no-takeover")));
if (Wanted("display") && OperatingSystem.IsWindows()) moduleList.Add(new StykkerDisplay.Module.DisplayModule(Console.WriteLine, takeOver: !args.Contains("--no-takeover")));
// Scan: der Flachbett-Scanner dieses PCs (WIA), PDFs nach Dokumente\Scans oder --scan-folder
if (Wanted("scan") && OperatingSystem.IsWindows())
    moduleList.Add(new StykkerScan.Module.ScanModule(Console.WriteLine, args.SkipWhile(a => a != "--scan-folder").Skip(1).FirstOrDefault()));
if (Wanted("meshshare"))
    moduleList.Add(new StykkerMeshShare.Server.MeshShareModule(StykkerMeshShare.Server.MeshSetup.From(args, "--mesh-"), port, designSystem,
        takeOver: !args.Contains("--no-takeover"), Console.WriteLine));
// LLM: der eigene Server als zweite Web-Anwendung in diesem Prozess (17401, 17500, 17501). --llm-port, --llm-data-dir für Probeläufe.
// Der Starter: kein Modul, ein Dienst (eigenes Programm); die Zentrale zeigt seinen Stand und holt sein Fenster nach vorn
if (Wanted("starter")) moduleList.Add(new StykkerHub.Server.StarterService());
if (Wanted("llm")) moduleList.Add(new StykkerHub.Server.LlmModule(args, port, takeOver: !args.Contains("--no-takeover"), Console.WriteLine));
var modules = new StykkerModules(moduleList, Console.WriteLine);
// Module mit eigenem Port (MeshShare: 17404) vor dem Bauen vorbereiten: die laufende App ablösen, damit der Port frei ist
await modules.PrepareAsync(CancellationToken.None);

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
// Jedes Modul behält den Datenordner seiner eigenständigen App: %LOCALAPPDATA%\Stykker\<Name>
modules.AddServices(builder.Services, info => new ModuleContext(Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Stykker", info.Name)));
// Die Weiterleitungen fremder Dienste (docs/plan-stykkernode.md, Abschnitt 4.5): je Dienst ein eigener Port, neben dem der Zentrale.
// Ziel und Token der Weiterleitungen aus derselben Datei, jede Anfrage liest sie neu, wenn sie sich geändert hat
var hubFile = new HubConfigFile(hubConfig ?? HubModules.DefaultFile(), () => ServiceTargetRule.ReadThisPcAddresses());
var routes = ServiceForwarding.Plan(hubModules, port, hubFile, Console.WriteLine);
// Ohne Netzschalter nur die eigene Maschine. Mit ihm auch das Netz – dort prüft PairingGate jede Anfrage.
builder.WebHost.UseUrls(ServiceForwarding.Urls(port, network, routes).Concat(modules.ExtraUrls()).ToArray());
// Aus dem Build-Ordner (nicht veröffentlicht): CSS und die Seiten aus den Quellen statt aus wwwroot
if (!Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot"))) builder.WebHost.UseStaticWebAssets();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddSingleton<ISystemProbe>(_ => CreateProbe(basic));
builder.Services.AddSingleton(sp => new MetricsSampler(sp.GetRequiredService<ISystemProbe>()));
builder.Services.AddSingleton<HudService>();
builder.Services.AddRazorComponents();
// Alle Zahlen der Antworten auf eine Nachkommastelle (siehe OneDecimalJson).
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new OneDecimalJson()));
builder.Services.AddHttpForwarder();

var app = builder.Build();

// Die Messschleife wird hier absichtlich NICHT angefasst: sie entsteht beim ersten Abruf und liest nur, solange
// jemand zusieht (siehe HudService). So ist der Server nach dem Start sofort da, auch wenn noch kein Fenster offen ist.

// WebSockets gehen über die Weiterleitung (Qwen nutzt /acp).
app.UseWebSockets();
// Die Weiterleitungen stehen vor der Zugangsprüfung der Zentrale; sie prüfen jede Anfrage auf ihrem Port selbst.
ServiceForwarding.Use(app, pairing, routes, port, extraHostNames);
// Ebenso die Ports der Module (MeshShare 17404): dort gilt deren eigene Prüfung, nicht die der Zentrale.
modules.UsePorts(app);
// Zugang: diese Maschine ohne Anmeldung, das Netz nur mit Netzschalter und gekoppeltem Gerät. Steht vor allem anderen.
// Pfade eines Moduls (/display/…) prüfen die Rolle des Geräts in diesem Modul, alles andere die Rolle in "hud".
PairingGate.Use(app, pairing, new PairingGateOptions("hud", "StykkerHub", Home: "/hub", ExtraHostNames: extraHostNames,
    ModuleForPath: modules.ModuleOfPath));
FrameAncestors.Use(app, hubPort: 0);   // die Zentrale zeigt sich nur selbst in einem Frame (den Monitor)
// Leere 400 der Schnittstellen (Bindung) bekommen eine Meldung; nach der Zugangsprüfung, vor den Endpunkten
app.UseStatusCodePages(EmptyBadRequest.WriteAsync);
// no-cache: der Browser fragt jedes Mal nach (304, wenn gleich). Ohne die Angabe hält er hub.js nach einem Update
// noch eine Weile in der alten Fassung.
app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache" });
DesignSystemHost.Map(app, designSystem);

// Die Seiten der Razor-Komponenten tragen Anti-Fälschungs-Metadaten: ohne diese Middleware antwortet "/" mit 500.
app.UseAntiforgery();
app.MapGet("/api/snapshot", (HudService service) => Results.Json(service.Snapshot()));
// Die Module: ihre Seiten unter /<id>/, ihre Kacheln unter /api/hub/modules, ihre Aktionen (nur Admin des Moduls)
modules.Map(app);

// Die Zentrale: Leiste oben, das gewählte Modul im Frame darunter (docs/plan-stykkernode.md). Die Module stehen in
// stykker.json; ohne Datei gilt die Suite auf ihren festen Ports. Eigene Module hängen am Rechnernamen der Anfrage.
// Über den Dateianbieter statt über einen Pfad: aus dem Build-Ordner liegen die Dateien in den Quellen, nicht in wwwroot.
IResult WebFile(string name, string contentType)
{
    var file = app.Environment.WebRootFileProvider.GetFileInfo(name);
    return file.Exists ? Results.Stream(file.CreateReadStream(), contentType) : Results.NotFound();
}
app.MapGet("/hub", () => WebFile("hub.html", "text/html; charset=utf-8"));
// Das Hub-Fenster meldet sich an: StykkerLLM prüft auf seinem eigenen Port auch auf diesem PC ein Gerät (eine fremde
// Webseite im Browser soll dort nichts auslösen); ohne Gerät zeigte LLM im Frame seine Anmeldeseite mit Code. Das
// Fenster bringt den Schlüssel aus hub-window.<port>.key mit (HubWindowKey) und bekommt ein Gerät „This PC (hub)“
// (Admin in LLM). Es gibt höchstens eines: ein neues ersetzt die alten. Ein Browser ohne Schlüssel bekommt keines.
app.MapGet("/hub/window", (HttpContext context) =>
{
    var target = "/hub?window=1" + (context.Request.Query.ContainsKey("shell") ? "&shell=1" : "");
    if (!PairingGate.IsLocal(context) || !HubWindowKey.Matches(context.Request.Query["key"], windowKey))
        return Results.Redirect(target);
    try
    {
        if (pairing.RoleOf(context.Request.Cookies[PairingGate.CookieName], "llm") == null)
        {
            foreach (var old in pairing.Devices.Where(d => d.Name == HubWindowKey.DeviceName).ToList())
                pairing.RemoveDevice(old.Id);
            var (token, _) = pairing.AddLocalDevice(HubWindowKey.DeviceName, "127.0.0.1", "llm");
            context.Response.Cookies.Append(PairingGate.CookieName, token, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = context.Request.IsHttps,
                MaxAge = TimeSpan.FromDays(730),
                Path = "/",
            });
        }
    }
    catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"[hub] window device: {ex.Message}");
    }
    return Results.Redirect(target);
});
app.MapGet("/manifest.webmanifest", () => WebFile("manifest.webmanifest", "application/manifest+json"));
app.MapGet("/api/hub", async (HttpContext context) =>
{
    var host = context.Request.Host.Host;
    bool loopback = PairingGate.IsLocal(context);
    string? token = ServiceProxyRules.DeviceToken(context.Request.Headers.Cookie.ToString());
    string? remoteAddress = PairingGate.AddressText(context.Connection.RemoteIpAddress);
    // Ein fremder Dienst steht hier nur, wer ihn öffnen darf: diese Maschine immer, ein Gerät mit Rolle admin dafür (Plan 4.8)
    var visible = hubFile.Current().Where(m => !m.External
        || ServiceProxyRules.ListsForeignService(loopback, loopback ? null : pairing.RoleOf(token, m.Id, remoteAddress))).ToList();
    var answers = await Task.WhenAll(visible.Select(async module =>
    {
        var address = module.AddressFor(context.Request.Scheme, host);
        // Eine Weiterleitung zeigt, ob der Dienst läuft: ihr Ziel antwortet und das Token ist lesbar (sonst 503).
        // Ohne eigene Adresse ist der Eintrag die Zentrale selbst: sie antwortet gerade, also läuft sie.
        bool up;
        if (module.External && module.Target != null)
        {
            var route = routes.FirstOrDefault(r => r.Id == module.Id);
            up = route != null && (await route.ResolveAsync(context.RequestAborted)).Target != null;
        }
        else up = address == null || await HubProbe.AnswersAsync(module, address, context.RequestAborted);
        return new { id = module.Id, name = module.Name, url = address ?? "/", external = module.External, up, inProcess = false, kind = module.External ? module.Kind : "module", hasPage = true };
    }));
    // Module im Prozess laufen immer: gleich nach dem Monitor, vor den Werkzeugen auf eigenen Ports und den Diensten.
    // Ein Eintrag gleicher Id aus stykker.json wird vom Modul ersetzt.
    var inProcess = modules.All.Select(m => new { id = m.Info.Id, name = m.Info.Name, url = m.Info.Port is int p ? $"{context.Request.Scheme}://{host}:{StykkerPorts.ForScheme(context.Request.Scheme, p)}/" : $"/{m.Info.Id}/", external = m.Info.Service, up = true, inProcess = true, kind = m.Info.Service ? "service" : "module", hasPage = m.Info.HasPage });
    var list = answers.Where(a => a.id == HubModules.MonitorId)
        .Concat(inProcess)
        .Concat(answers.Where(a => a.id != HubModules.MonitorId && modules.All.All(m => m.Info.Id != a.id)));
    return Results.Json(new { modules = list });
});

// ── Zugang verwalten: Netzschalter, Code, Geräte. Nur an dieser Maschine und nur von der eigenen Seite. ──
bool Local(HttpContext context) => PairingGate.IsLocal(context) && LocalRequests.SameOrigin(context);
app.MapGet("/api/hub/access", (HttpContext context) =>
{
    // Ein Gerät im Netz erfährt hier nur, dass es nicht an der Maschine sitzt: kein Code, keine Geräteliste.
    if (!PairingGate.IsLocal(context)) return Results.Json(new { local = false });
    pairing.Maintain();
    // Die Spalten der Geräteliste: Monitor, SYS, LLM und jedes weitere Modul aus stykker.json. Rollen je Spalte.
    var columns = AccessColumns(hubFile.Current(), modules.All.Select(m => (m.Info.Id, m.Info.Name)));
    return Results.Json(new
    {
        local = true,
        remote = pairing.RemoteEnabled,
        listening = network,
        code = PairingCodes.Pretty(pairing.Code),
        expiresIn = (int)Math.Max(0, (pairing.CodeExpires - DateTime.UtcNow).TotalSeconds),
        addresses = LanAddresses().Select(address => $"http://{address}:{port}/hub"),
        // Die Adressen, die der QR-Code wählen darf (die Adressen dieses PCs und die Zusatznamen aus stykker.json)
        qrAddresses = ReachableNames(extraHostNames),
        modules = columns.Select(c => new { id = c.Id, name = c.Name }),
        devices = pairing.Devices.Select(d => new
        {
            id = d.Id, name = d.Name, address = d.Address, lastSeen = d.LastSeen,
            roles = columns.ToDictionary(c => c.Id, c => d.RoleIn(c.Id)),
        }),
        // Geräte, die sich ohne Anmeldung gemeldet haben und auf Freigabe warten (Ziffern nur hier an der Maschine)
        requests = pairing.PendingRequests.Select(r => new
        {
            id = r.Id,
            name = r.Name,
            module = r.Module,
            moduleName = columns.Where(c => c.Id == r.Module).Select(c => c.Name).FirstOrDefault() ?? r.Module,
            code = PairingCodes.Pretty(r.Code),
            expiresIn = (int)Math.Max(0, (r.Expires - DateTime.UtcNow).TotalSeconds),
        }),
    });
});
// Der QR-Code für das Handy: die Adresse der Zentrale mit dem Code, den sie gerade zeigt. Nur an dieser Maschine. Die
// Adresse muss eine der Adressen sein, die /api/hub/access nennt, oder ein Name aus hostNames (sonst 400). Ohne
// Netzschalter, oder wenn der Port nicht im Netz steht, gibt es keinen QR-Code (409).
app.MapGet("/api/hub/qr", (HttpContext context, string? address) =>
{
    if (!PairingGate.IsLocal(context)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (HubQr.AddressProblem(address, ReachableNames(extraHostNames)) is { } problem)
        return Results.Json(new { ok = false, message = problem }, statusCode: StatusCodes.Status400BadRequest);
    if (!network || !pairing.RemoteEnabled)
        return Results.Json(new { ok = false, message = "Network access is off." }, statusCode: StatusCodes.Status409Conflict);
    context.Response.Headers.CacheControl = "no-store";
    return Results.Content(QrCode.Encode($"http://{address}:{port}/pair?code={pairing.Code}").ToSvg(6, 3), "image/svg+xml; charset=utf-8");
});
app.MapPost("/api/hub/remote", (HttpContext context, string? on) =>
{
    if (!Local(context)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    // Fehlt on oder ist es kein true/false: eine Meldung statt einer leeren 400
    if (!bool.TryParse(on, out bool remote))
        return Results.Json(new { ok = false, message = "Add on=true or on=false." }, statusCode: StatusCodes.Status400BadRequest);
    pairing.SetRemote(remote);
    return Results.Json(new { remote });
});
// Sauber beenden (das Fenster „Shut down“): die Module enden geordnet. Nur an dieser Maschine und von der eigenen Seite.
app.MapPost("/api/hub/shutdown", (HttpContext context, IHostApplicationLifetime lifetime) =>
{
    if (!Local(context)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    _ = Task.Run(async () => { await Task.Delay(300); lifetime.StopApplication(); });   // erst antworten, dann beenden
    return Results.Json(new { ok = true });
});
app.MapPost("/api/hub/code", (HttpContext context) =>
{
    if (!Local(context)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    pairing.RotateCode();
    return Results.Json(new { ok = true });
});
app.MapPost("/api/hub/devices/{id}/role", (HttpContext context, string id, string module, string role) =>
    !Local(context) ? Results.StatusCode(StatusCodes.Status403Forbidden)
    : pairing.SetRole(id, module, role) ? Results.Json(new { ok = true }) : Results.NotFound());
app.MapDelete("/api/hub/devices/{id}", (HttpContext context, string id) =>
    !Local(context) ? Results.StatusCode(StatusCodes.Status403Forbidden)
    : pairing.RemoveDevice(id) ? Results.Json(new { ok = true }) : Results.NotFound());
// Kopplung andersherum: die sechs Ziffern eines wartenden Geräts freigeben. Rolle wie bei PairingService.Approve: die
// Vorgabe ist admin in dem Modul, an dem das Gerät angefragt hat. Die Ziffern stehen im Körper, nicht in der Adresse.
app.MapPost("/api/hub/requests/approve", (HttpContext context, JsonElement body) =>
{
    if (!Local(context)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    string role = JsonText(body, "role") ?? PairingRoles.Admin;
    if (!PairingRoles.IsValid(role))
        return Results.Json(new { ok = false, message = "Role must be admin or viewer." }, statusCode: StatusCodes.Status400BadRequest);
    var approved = pairing.Approve(JsonText(body, "code"), role);
    if (approved == null)
        return Results.Json(new { ok = false, message = "No device is waiting with these six digits." }, statusCode: StatusCodes.Status404NotFound);
    return Results.Json(new { ok = true, name = approved.Name, module = approved.Module });
});
app.MapPost("/api/hub/requests/{id}/deny", (HttpContext context, string id) =>
    !Local(context) ? Results.StatusCode(StatusCodes.Status403Forbidden)
    : pairing.Deny(id) ? Results.Json(new { ok = true }) : Results.NotFound());

// ── Fremde Dienste („Services“ in den Geräten): eintragen, URL ersetzen, entfernen. Nur an dieser Maschine und von der
// eigenen Seite. Das Token geht nie in eine Antwort, nie in /api/hub und nie ins Log (ServiceTargetRule, LocalControlExchange).
// Der Tausch ist eine Anfrage an den Dienst; sein Ziel muss dieser PC sein (ServiceTargetRule). ──
var exchangeClient = new HttpClient(new SocketsHttpHandler
{
    UseProxy = false, AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(5),
}) { Timeout = TimeSpan.FromSeconds(10) };
app.MapGet("/api/hub/services", (HttpContext context) =>
{
    if (!Local(context)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var services = HubConfigWriter.List(hubFile.FilePath);
    return Results.Json(new
    {
        hubPort = port,
        // Ein Eintrag wirkt erst nach dem Neustart, wenn seine Weiterleitung noch nicht läuft (neuer Port)
        services = services.Select(s => new
        {
            id = s.Id, name = s.Name, port = s.Port, target = s.Target, tokenSet = s.TokenSet, url = s.Url, kind = s.Kind,
            running = s.Kind != "forward" || routes.Any(r => r.Id == s.Id && r.Port == s.Port),
        }),
        suggestedPort = Enumerable.Range(17450, 200).First(p => !services.Any(s => s.Port == p) && !hubModules.Any(m => m.Port == p)
            && p != port && p != StykkerPorts.Llm && p != StykkerPorts.Sys),
    });
});
// Ein Dienst, den die Zentrale nur zeigt (docs/plan-hub-module.md, M6): "link" öffnet einen neuen Tab, "frame" zeigt ihn
// unter der Leiste. Kein Port, kein Token; wirkt ohne Neustart. Nur an dieser Maschine und von der eigenen Seite.
app.MapPost("/api/hub/services/link", (HttpContext context, JsonElement body) =>
{
    if (!Local(context)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var written = HubConfigWriter.AddLink(hubFile.FilePath, (JsonText(body, "id") ?? "").Trim().ToLowerInvariant(),
        JsonText(body, "name") ?? "", JsonText(body, "url") ?? "", JsonText(body, "kind") ?? "frame");
    return ServiceAnswer(written.Ok, written.Ok ? written.Message + " Reload the hub page to see it." : written.Message,
        written.Ok ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest);
});
app.MapPost("/api/hub/services", async (HttpContext context, JsonElement body) =>
{
    if (!Local(context)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var name = (JsonText(body, "name") ?? "").Trim();
    var id = (JsonText(body, "id") ?? "").Trim().ToLowerInvariant();
    var servicePort = JsonInt(body, "port") ?? 0;
    // Name, Id und Port zuerst prüfen: ein Gerät soll nur gekoppelt werden, wenn der Eintrag danach auch geschrieben werden kann
    var check = HubConfigWriter.Check(hubFile.FilePath, id, name, servicePort, port);
    if (!check.Ok) return ServiceAnswer(false, check.Message, StatusCodes.Status400BadRequest);
    var target = TargetFromUrl(JsonText(body, "url"));
    if (target.Error != null) return ServiceAnswer(false, target.Error, StatusCodes.Status400BadRequest);
    var exchange = await LocalControlExchange.ExchangeAsync(exchangeClient, target.Address!, target.Secret!, null, context.RequestAborted);
    if (!exchange.Ok) return ServiceAnswer(false, exchange.Message, StatusCodes.Status400BadRequest);
    var written = HubConfigWriter.Add(hubFile.FilePath, new ServiceEntry(id, name, servicePort, target.Address!, exchange.Token!), port);
    if (!written.Ok)
        return ServiceAnswer(false, "The device was paired in Qwen, but stykker.json could not be written. Remove the device \"Stykker hub\" in Qwen. " + written.Message, StatusCodes.Status409Conflict);
    Console.WriteLine($"{name}: added on port {servicePort}; it forwards after a restart of the hub.");
    return ServiceAnswer(true, $"{name} is added. Restart the hub to open port {servicePort}.", StatusCodes.Status200OK, restart: true);
});
app.MapPost("/api/hub/services/{id}/url", async (HttpContext context, string id, JsonElement body) =>
{
    if (!Local(context)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var target = TargetFromUrl(JsonText(body, "url"));
    if (target.Error != null) return ServiceAnswer(false, target.Error, StatusCodes.Status400BadRequest);
    // Das Geräte-Token des Dienstes, falls es noch gilt, wird wiederverwendet (Qwen legt dann kein zweites Gerät an)
    var previous = HubConfigWriter.StoredToken(hubFile.FilePath, id);
    var exchange = await LocalControlExchange.ExchangeAsync(exchangeClient, target.Address!, target.Secret!, previous, context.RequestAborted);
    if (!exchange.Ok) return ServiceAnswer(false, exchange.Message, StatusCodes.Status400BadRequest);
    var written = HubConfigWriter.Replace(hubFile.FilePath, id, target.Address!, exchange.Token);
    if (!written.Ok) return ServiceAnswer(false, written.Message, StatusCodes.Status404NotFound);
    Console.WriteLine($"{id}: address replaced; it works at once.");
    return ServiceAnswer(true, "The address is replaced. It works at once.", StatusCodes.Status200OK);
});
app.MapDelete("/api/hub/services/{id}", (HttpContext context, string id) =>
{
    if (!Local(context)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var removed = HubConfigWriter.Remove(hubFile.FilePath, id);
    if (!removed.Ok) return ServiceAnswer(false, removed.Message, StatusCodes.Status404NotFound);
    return ServiceAnswer(true, "Removed. Its port closes at the next start of the hub. Remove the device \"Stykker hub\" in Qwen too.", StatusCodes.Status200OK);
});

// Die Adresse aus der Local-Control-URL: ergibt das Ziel (nur dieser PC, ServiceTargetRule) und das Geheimnis. Die Meldung
// nennt nie die URL oder das Geheimnis.
(string? Address, string? Secret, string? Error) TargetFromUrl(string? url)
{
    if (!LocalControlExchange.TryParseUrl(url, out var address, out var secret))
        return (null, null, "That is not a Local Control URL. Copy the URL Qwen shows under Local Control: it looks like http://<address>:<port>/#token=…");
    var allowed = ServiceTargetRule.Allowed(address, ServiceTargetRule.ReadThisPcAddresses(), HostNames.LoadExtra(hubFile.FilePath));
    if (allowed == null)
        return (null, null, "The address is not one of this PC's addresses, or a name listed under hostNames in stykker.json.");
    return (allowed, secret, null);
}

static IResult ServiceAnswer(bool ok, string message, int status, bool restart = false) =>
    Results.Json(new { ok, message, restart }, statusCode: status);

app.MapRazorComponents<App>();

try { await app.StartAsync(); }
catch (IOException ex)
{
    // Port belegt: sagen statt abstürzen
    Console.Error.WriteLine($"port {port} is busy: {ex.Message}");
    Environment.ExitCode = 1;
    return;
}
await modules.StartAsync(app.Services, CancellationToken.None);
if (!noBrowser) ToolHost.OpenBrowser(url);

// Tray-Symbol: ohne Fenster wäre der Server sonst nur über seine Adresse zu finden. Fehler sind kein Grund für
// einen Abbruch – dann läuft er eben ohne Symbol.
TrayIcon? tray = null;
if (OperatingSystem.IsWindows() && !args.Contains("--no-tray") && TrayIcon.Possible)
{
    tray = new TrayIcon(
        new[]
        {
            new TrayIcon.Item(1, "Open StykkerHub"),
            new TrayIcon.Item(2, "Shut down"),
        },
        id =>
        {
            if (id == 1) ToolHost.OpenBrowser(url);
            else if (id == 2) app.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
        },
        () => ToolHost.OpenBrowser(url));
    if (!tray.TryShow($"StykkerHub – {url}", out var trayError)) Console.Error.WriteLine($"[tray] {trayError}");
}

await app.WaitForShutdownAsync();
await modules.StopAsync(CancellationToken.None);
if (tray != null && OperatingSystem.IsWindows()) tray.Dispose();

// Die Spalten der Geräteliste (docs/plan-stykkernode.md, Abschnitt 4.9): Monitor (Rollenschlüssel "hud"), SYS, LLM und
// die übrigen Module aus stykker.json, ohne den Monitor-Eintrag selbst.
static List<(string Id, string Name)> AccessColumns(IEnumerable<HubModule> modules, IEnumerable<(string Id, string Name)> inProcess)
{
    var columns = new List<(string Id, string Name)> { ("hud", "Monitor"), ("sys", "SYS"), ("llm", "LLM") };
    foreach (var module in inProcess)
        if (columns.All(c => c.Id != module.Id)) columns.Add(module);
    foreach (var module in modules)
        if (module.Id != HubModules.MonitorId && columns.All(c => c.Id != module.Id)) columns.Add((module.Id, module.Name));
    return columns;
}

// Die Namen, unter denen die Zentrale im Netz erreichbar ist: die IPv4-Adressen dieser Maschine und die Zusatznamen
// aus stykker.json ("hostNames"). Der QR-Code darf nur eines davon nehmen.
static List<string> ReachableNames(IReadOnlyList<string> extraNames) =>
    LanAddresses().Concat(extraNames).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

// Ein Textfeld aus dem JSON-Körper einer Anfrage (null, wenn es fehlt oder kein Text ist)
static string? JsonText(JsonElement body, string name) =>
    body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
        ? value.GetString()
        : null;

// Eine ganze Zahl aus dem JSON-Körper (null, wenn es fehlt oder keine ganze Zahl ist)
static int? JsonInt(JsonElement body, string name) =>
    body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
        ? number
        : null;

// Die IPv4-Adressen dieser Maschine im Netz, unter denen ein Handy die Zentrale öffnen kann.
static IEnumerable<string> LanAddresses() =>
    NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
        .Select(a => a.Address.ToString())
        .Distinct();

// Die Windows-Sonde nur auf Windows; sonst (oder mit --basic) antwortet die Anzeige überall „–".
static ISystemProbe CreateProbe(bool basic)
{
    if (basic) return new BasicProbe();
    if (!OperatingSystem.IsWindows()) return new BasicProbe();
    return new WindowsProbe();
}
