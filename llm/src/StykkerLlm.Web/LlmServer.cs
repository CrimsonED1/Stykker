using System.Text;
using System.Text.Json;
using Stykker.Pairing;
using Stykker.Shared.Web;
using StykkerLlm.Core;
using StykkerLlm.Core.Eval;
using StykkerLlm.Platform.Windows;
using StykkerLlm.Server;
using StykkerLlm.Server.Components;

namespace StykkerLlm.Server;

// Wo der Server seine Dateien findet, wenn er nicht als eigenes Programm läuft (in der Zentrale, docs/plan-hub-module.md
// M5): ContentRoot = der Ordner mit wwwroot bzw. den Manifesten der statischen Dateien, ApplicationName = der Name, unter
// dem diese Manifeste stehen ("StykkerLLM-Server").
// Started: nach dem Start (die Zentrale liest daraus die Kachel), im Prozess der Zentrale.
public sealed record LlmServerHost(string ContentRoot, string ApplicationName, Action<EngineHost>? Started = null);

// Der Server als Methode: StykkerLLM-Server.exe ruft sie mit seinen Argumenten auf, die Zentrale in ihrem Prozess mit
// host und einem Abbruch für ihr Ende. Rückgabe: der Exit-Code.
public static class LlmServer
{
    public static async Task<int> RunAsync(string[] args, LlmServerHost? host = null, CancellationToken ct = default)
    {
        // StykkerLLM-Server: Web-Oberfläche auf http://127.0.0.1:17401, lokal immer, aus dem Heimnetz mit dem Schalter Home/VPN
        // und dem Zugangscode. Der Server hält die Engine; Fenster, TUI und Telefon sind Clients (S3/S4/S5).
        // Ein Server je Datenordner: läuft schon einer, öffnet ein zweiter Start nur den Browser.
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine("""
                StykkerLLM-Server - the web interface and the engine behind it

                  --data-dir <folder>   other data folder (default: the one of the app)
                  --port <number>       web port (default 17401; the Stykker-Proxy uses 17500)
                  --no-browser          do not open a browser on start
                  --no-tray             no tray icon (the window starts the server this way: it has an icon itself)
                  --stay                keep running when no window, terminal or web page is open (also a setting)
                  --pairing-file <file> the pairing file to use (default: the shared one, the same as StykkerHub and StykkerSys)
                  --hub-config <file>   the stykker.json whose "hostNames" this server also answers to (default: the hub's file,
                                        only with the default data folder)
                  --hub-port <number>   port of the hub that may show this page in a frame (default 17400; 0 = off)
                  --platform basic      no system access (like Linux): no auto-detection, no GPU/system values.
                                        Useful to try that mode on Windows.
                  --help                this text

                Start it from the window (it does that by itself), or with "stykker web".
                Without the window the tray icon opens the web interface and shuts the server down.
                Endpoints: / (web interface), /phone (sign-in), /api/state, /api/metrics (this machine only),
                           /api/whoami, /api/action. From the network only with Home/VPN on and the access code.
                """);
            return 0;
        }

        var dataDir = args.SkipWhile(a => a != "--data-dir").Skip(1).FirstOrDefault();
        var paths = AppPaths.FromDataDir(dataDir);
        Directory.CreateDirectory(paths.Root);
        int port = int.TryParse(args.SkipWhile(a => a != "--port").Skip(1).FirstOrDefault(), out var pp) ? pp : StykkerPorts.Llm;
        bool noBrowser = args.Contains("--no-browser");
        // Kopplungsablage: ohne Angabe die gemeinsame (Vorgabe) bzw. eine pairing.dat im Datenordner (AppPaths.PairingFile)
        var pairingFile = args.SkipWhile(a => a != "--pairing-file").Skip(1).FirstOrDefault();
        // Zusatznamen für den Host-Kopf aus stykker.json ("hostNames"), etwa der Name des PCs im Tailscale-Netz. --hub-config
        // nimmt eine andere Datei (Probeläufe). Ohne die Angabe gilt die Vorgabe nur, wenn der Datenordner die Vorgabe ist.
        var hubConfig = args.SkipWhile(a => a != "--hub-config").Skip(1).FirstOrDefault();
        var extraHostNames = hubConfig != null || paths.IsDefault
            ? Stykker.Pairing.HostNames.LoadExtra(hubConfig ?? Stykker.Pairing.HostNames.DefaultFile())
            : Array.Empty<string>();
        var hostRule = HostNameRule.ForThisPc(extraHostNames);
        // Ob Geräte von außen gekoppelt sein müssen: "pairingRequired" in stykker.json, derselbe Schalter wie für Hub und SYS.
        // Wie bei den Zusatznamen nur mit --hub-config oder dem Datenordner der Vorgabe; sonst immer mit Kopplung.
        var pairingSwitch = hubConfig != null || paths.IsDefault ? new Stykker.Pairing.PairingSwitch(hubConfig) : null;
        // Port der Zentrale, die diese Oberfläche in einem Frame zeigt (docs/plan-stykkernode.md); 0 = Einbetten aus
        int hubPort = int.TryParse(args.SkipWhile(a => a != "--hub-port").Skip(1).FirstOrDefault(), out var hp) ? hp : StykkerPorts.Hub;
        AppLog.Init("StykkerLLM-Server", paths);
        AppLog.CatchUnhandled();
        AppLog.Write($"start: port {port}, args {string.Join(' ', args.Where(a => a.StartsWith("--", StringComparison.Ordinal)))}");
        // „--platform basic“ nimmt die Umsetzung ohne Betriebssystem-Zugriff (der Weg, auf dem der Server unter Linux
        // läuft). Ohne den Schalter entscheidet das System selbst; siehe EngineHost.CreatePlatform.
        var platformName = args.SkipWhile(a => a != "--platform").Skip(1).FirstOrDefault();
        var platform = EngineHost.CreatePlatform(platformName);
        string url = $"http://127.0.0.1:{port}";

        // Name aus dem Datenordner (stabiler SHA-256-Kürzel). Früher stand hier zusätzlich string.GetHashCode() – das ist in
        // .NET je Prozess zufällig, der Schutz gegen einen zweiten Server griff also nie.
        using var serverLock = new System.Threading.Mutex(true, "Local\\" + SingleInstance.NameFor(paths.Root) + "-server", out bool first);
        if (!first)
        {
            AppLog.Write("start: a server for this data folder already runs");
            if (!noBrowser) ServerUi.OpenBrowser(PairUrl(paths, port, platform, pairingFile));
            return 0;
        }

        string contentRoot = host?.ContentRoot ?? AppContext.BaseDirectory;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = contentRoot, ApplicationName = host?.ApplicationName });
        // Auf allen Adressen lauschen: der Schalter Home/VPN entscheidet im AccessGate, wer von außen durchkommt
        // (sonst müsste der Prozess für jede Änderung neu starten). Ohne eingeschalteten Schalter bleibt nur 127.0.0.1 erreichbar.
        // Übergang 8078 → 17401 (Auftrag 4.3): auf dem Vorgabeport zusätzlich auf dem alten Port, dort nur für die Model-Hosts
        // (der Filter steht weiter unten). Ist 8078 belegt, startet der Server trotzdem, nur ohne den alten Port.
        bool legacyOpen = LegacyPort.Listens(port);
        if (legacyOpen && !LegacyPort.IsFree(LegacyPort.Port))
        {
            legacyOpen = false;
            AppLog.Write(Strings.LegacyPortBusy(port));
        }
        if (legacyOpen) AppLog.Write(Strings.LegacyPortOpen(port));
        builder.WebHost.UseUrls(legacyOpen
            ? new[] { $"http://0.0.0.0:{port}", $"http://0.0.0.0:{LegacyPort.Port}" }
            : new[] { $"http://0.0.0.0:{port}" });
        // Aus dem Build-Ordner (nicht veröffentlicht): CSS und blazor.web.js aus den Quellen/Paketen statt aus wwwroot
        if (!Directory.Exists(Path.Combine(contentRoot, "wwwroot"))) builder.WebHost.UseStaticWebAssets();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Logging.AddProvider(new AppLogProvider());
        builder.Services.AddSingleton(paths);
        // --sim: simulierte Server (eigene Welt, gleicher Datenordner); sonst die echte Plattform
        #if DEBUG
        var sim = args.Contains("--sim") ? new SimHost(args.Contains("--sim-empty") ? new List<SimServerSpec>() : SimServerSpec.Defaults(), dataDir: paths.Root) : null;   // nur Debug; --sim-empty: ohne Server (Startkarte)
        #else
        SimHost? sim = null;
        #endif
        sim?.World.Start();
#if DEBUG
        // --sim-crash: nach 25 s stürzt der Server auf 8082 mit Speichermangel ab, nach 35 s der auf 8081 (Bildschirmfotos des Banners)
        if (sim != null && args.Contains("--sim-crash"))
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(25));
                sim.World.Crash(8082, "ggml_backend_cuda_buffer_type_alloc_buffer: allocating 6144.00 MiB on device 0: cudaMalloc failed: out of memory",
                    "alloc_tensor_range: failed to allocate CUDA0 buffer of size 6442450944", "llama_init_from_model: failed to initialize the context");
                await Task.Delay(TimeSpan.FromSeconds(10));
                sim.World.Crash(8081, "ggml_abort: CUDA error: an illegal memory access was encountered");
            });
#endif
        builder.Services.AddSingleton<EngineHost>(sp => new EngineHost(paths, platform, sim, pairingFile));
        builder.Services.AddSingleton(sp => new EvalQueue(paths));
        builder.Services.AddSingleton(sp => new PromptHistory(paths));   // frühere Prompts und die letzte Wahl
        // Agent-Läufe (Pi und andere): nur einer gleichzeitig, nicht während Modelltests (siehe AgentRunQueue)
        builder.Services.AddSingleton(sp => new AgentRunQueue(paths, sp.GetRequiredService<EngineHost>().Engine,
            () => sp.GetRequiredService<EvalQueue>().Running));
        builder.Services.AddSingleton(sp =>
        {
            var engine = sp.GetRequiredService<EngineHost>().Engine;
            return new MediaStudio(paths, () => (engine.Gpu?.FreeGb, engine.Sys is { } s ? s.RamTotalGb - s.RamUsedGb : null,
                engine.Sys is { CommitLimitGb: > 0 } c ? c.CommitLimitGb - c.CommitUsedGb : null));
        });
        builder.Services.AddSingleton(sp => new ActionContext
        {
            Engine = sp.GetRequiredService<EngineHost>().Engine,
            Launcher = new LaunchCoordinator(sp.GetRequiredService<EngineHost>().Engine, new RemotePrompt()) { Media = sp.GetRequiredService<MediaStudio>() },
            Access = sp.GetRequiredService<EngineHost>().Access,
            Queue = sp.GetRequiredService<EvalQueue>(),
            AgentRuns = sp.GetRequiredService<AgentRunQueue>(),
            Benchmarks = sp.GetRequiredService<EngineHost>().Benchmarks,
            Media = sp.GetRequiredService<MediaStudio>(),
            Hosts = sp.GetRequiredService<EngineHost>().Hosts,
            Shutdown = () => { sp.GetRequiredService<IHostApplicationLifetime>().StopApplication(); return Task.CompletedTask; },
            ServerPort = port,
        });
        // je Browser-Sitzung: Rückfragen als Dialog, Start/Stop über den LaunchCoordinator des Core
        builder.Services.AddScoped<WebPrompt>();
        builder.Services.AddScoped<ClientDialogs>();   // der offene Client-Dialog (Kopfleiste, Monitor)
        builder.Services.AddScoped<ProxyDialogs>();    // der offene Proxy-Dialog (Kopfleiste, Monitor)
        builder.Services.AddScoped(sp => new LaunchCoordinator(sp.GetRequiredService<EngineHost>().Engine, sp.GetRequiredService<WebPrompt>()) { Media = sp.GetRequiredService<MediaStudio>() });
        builder.Services.AddScoped<ViewerSession>();
        builder.Services.AddScoped<WebActions>();
        builder.Services.AddScoped<Toasts>();
        builder.Services.AddHttpContextAccessor();   // für die Rolle beim Vorab-Rendern (ViewerSession)
        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        builder.Services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler, HoldCircuits>();

        var app = builder.Build();
        var engineHost = app.Services.GetRequiredService<EngineHost>();
        engineHost.Queue = app.Services.GetRequiredService<EvalQueue>();   // die Warteschlange gehört in den Zustand aller Oberflächen
        // Neustart nach einem Absturz: der Server kann starten, also hängt er die Regel hier an
        // der globale Launcher (ohne Browser-Sitzung); der Launcher je Sitzung ist scoped und darf hier nicht geholt werden
        var launcher = app.Services.GetRequiredService<ActionContext>().Launcher;
        var media = app.Services.GetRequiredService<MediaStudio>();
        media.Finished += r => engineHost.Done.Media(r, DateTime.Now);
        engineHost.StartProfile = launcher.StartProfileAsync;
        engineHost.UnloadServer = launcher.UnloadIfIdleAsync;   // Leerlauf-Entladen
        var gate = new AccessGate(engineHost.Access, engineHost.Key, port, () => ThemeCatalog.Find(engineHost.Engine.Settings.Theme), hostRule,
            pairingSwitch == null ? null : () => pairingSwitch.Required);

        // ── Übergang 8078 → 17401 (Auftrag 4.3): auf dem alten Port nur die Wege der Model-Hosts, alles andere 410 ──
        if (legacyOpen)
        {
            bool hostNoted = false;   // die Zeile im Log kommt einmal je Start
            app.Use(async (ctx, next) =>
            {
                if (ctx.Connection.LocalPort != LegacyPort.Port) { await next(); return; }
                if (!LegacyPort.Passes(ctx.Request.Path.Value ?? "", ctx.Request.Method))
                {
                    ctx.Response.StatusCode = StatusCodes.Status410Gone;
                    await ctx.Response.WriteAsync(Strings.LegacyPortMoved(port));
                    return;
                }
                if (!hostNoted)
                {
                    hostNoted = true;
                    AppLog.Write(Strings.LegacyHostConnected);
                }
                await next();
            });
        }

        // ── Weiterleitung auf diesem PC (tailscale serve, HTTPS fürs Handy): mit X-Forwarded-For gilt die Anfrage als
        //    von außen, mit der echten Adresse, nie als dieser PC; X-Forwarded-Proto https setzt das Schema ──
        app.Use(async (ctx, next) =>
        {
            Stykker.Shared.Web.PairingGate.TrustLocalProxy(ctx);
            await next();
        });

        // ── Einbetten: mit --hub-port darf die Zentrale (derselbe Rechnername, dieser Port) die Oberfläche in einem Frame zeigen ──
        if (hubPort > 0)
        {
            app.Use(async (ctx, next) =>
            {
                ctx.Response.Headers.ContentSecurityPolicy =
                    "frame-ancestors " + FramePolicy.Ancestors(ctx.Request.Scheme, ctx.Request.Host.Value, hubPort);
                await next();
            });
        }

        // ── Zugang: Schlüssel (Fenster/TUI) oder Gerätecookie (Browser); von außen nur mit Home/VPN ──
        app.Use(async (ctx, next) =>
        {
            if (await gate.TryHandleAsync(ctx)) return;
            await next();
        });

        // ── Model-Hosts: der Host baut einen WebSocket auf und meldet sich mit seinem Token (docs/plan-hosts-gateway.md) ──
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        app.Map(HostProtocol.Path, async (HttpContext ctx) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
            var host = engineHost.Hosts.Registry.Find(ctx.Request.Headers[HostProtocol.TokenHeader].ToString());
            if (host == null) { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return; }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            await engineHost.Hosts.HandleAsync(ws, host, ctx.Connection.RemoteIpAddress?.ToString() ?? "", ctx.RequestAborted);
        });
        // Kopplung: der Host schickt den Code der Seite Hosts und bekommt sein Token (einmal). Fehlversuche verbrauchen den Code.
        app.MapPost("/hosts/pair", async (HttpContext ctx) =>
        {
            Dictionary<string, string>? body = null;
            try { body = await ctx.Request.ReadFromJsonAsync<Dictionary<string, string>>(ctx.RequestAborted); }
            catch (System.Text.Json.JsonException) { }
            var paired = engineHost.Hosts.Pairing.TryPair(body?.GetValueOrDefault("code"), body?.GetValueOrDefault("name"));
            if (paired is not { } p)
            {
                AppLog.Write($"host pairing refused from {ctx.Connection.RemoteIpAddress}");
                return Results.Json(new Dictionary<string, object> { ["ok"] = false, ["message"] = Strings.HostPairWrongCode }, statusCode: StatusCodes.Status401Unauthorized);
            }
            AppLog.Write($"host paired: {p.Entry.Name} ({ctx.Connection.RemoteIpAddress})");
            return Results.Json(new Dictionary<string, object> { ["ok"] = true, ["token"] = p.Token, ["id"] = p.Entry.Id, ["serverName"] = Environment.MachineName });
        });
        // Die frühere Seite Nodes (ersetzt durch Model-Hosts): alte Lesezeichen landen auf Hosts
        app.MapGet("/nodes", () => Results.Redirect("/hosts"));

        app.MapGet("/api/hosts", (HttpContext ctx) =>
            Results.Text(HostStateJson.Write(engineHost.Hosts.List(), DateTime.Now), "application/json"));

        // ── Lebensdauer: Fenster und TUI melden sich alle paar Sekunden (ServerHolds), beim Beenden ab ──
        app.MapPost("/api/hold", (string? id) =>
        {
            engineHost.Holds.Touch(id ?? "", DateTime.Now);
            return Results.Text("{\"ok\":true}", "application/json");
        });
        app.MapDelete("/api/hold", (string? id) =>
        {
            engineHost.Holds.Release(id ?? "");
            AppLog.Write($"hold released: {id}");
            return Results.Text("{\"ok\":true}", "application/json");
        });

        // Rückfrage beim Schließen eines Fensters: was passiert mit dem Server, wenn es jetzt geht (leaving = seine Miete,
        // ownPages = seine eigene Webseite, 1 solange sie steht). Nur lesen; gezählt wird wie beim tatsächlichen Beenden.
        bool stayArg = args.Contains("--stay");
        app.MapGet("/api/shutdown-outlook", (string? leaving, int? ownPages) =>
        {
            var shutdown = engineHost.Holds.Outlook(DateTime.Now, leaving ?? "", ownPages ?? 0,
                keepRunning: stayArg || engineHost.Engine.Settings.KeepServerRunning,
                busy: engineHost.Queue?.Running == true || engineHost.Benchmarks.Running || media.Running || media.Queue.Count > 0,
                proxyActive: engineHost.Engine.Proxies.All.Sum(proxy => proxy.ActiveRequests));
            var hint = shutdown.Hint();
            return Results.Json(new { wouldStop = shutdown.WouldStop, note = hint.Note, warning = hint.Warning, proxyActive = shutdown.ProxyActive });
        });

        // Fehlerbericht herunterladen (nur Dateien aus bug-reports\, nur Admin)
        app.MapGet("/api/bugreport", (string? file, HttpContext ctx) =>
        {
            if (!AccessRole.CanWrite(AccessGate.RoleOf(ctx)) || string.IsNullOrEmpty(file)) return Results.NotFound();
            var dir = Path.GetFullPath(Path.Combine(paths.Root, "bug-reports"));
            var full = Path.GetFullPath(Path.Combine(dir, Path.GetFileName(file)));
            return full.StartsWith(dir, StringComparison.OrdinalIgnoreCase) && File.Exists(full)
                ? Results.File(full, "application/zip", Path.GetFileName(full)) : Results.NotFound();
        });

        // ── Steuer-API für Fenster, TUI, Telefon und Skripte (S3) ──
        // Der Zustand nennt den Zugangscode nur für ein Gerät mit der Rolle Admin – sonst könnte sich ein Viewer
        // mit dem gelesenen Code als Admin anmelden. Fenster und TUI kommen mit dem Schlüssel herein und sehen alles.
        app.MapGet("/api/state", (HttpContext ctx) =>
            Results.Text(engineHost.StateJsonText(port, withCode: AccessRole.CanWrite(AccessGate.RoleOf(ctx))), "application/json"));

        // Rolle dieses Geräts: einmal je Browser-Sitzung abfragen, weil die Blazor-Schleife keinen HttpContext hat
        app.MapGet("/api/whoami", (HttpContext ctx) =>
            Results.Text($"{{\"role\":\"{AccessRole.Normalize(AccessGate.RoleOf(ctx))}\"}}", "application/json"));

        // Eigene Messwerte für Starship, waybar, Grafana – nur von diesem Rechner, ohne Schlüssel:
        // die Werte stehen auch in /api/state, aber hier in Prometheus-Text und ohne den Umweg über JSON.
        // Kein Geheimnis: das Gate lässt von außen ohnehin nur hereinkommen, was ohnehin schon alles sieht.
        app.MapGet("/api/metrics", (HttpContext ctx) =>
        {
            if (!NetAddr.IsLoopback(ctx.Connection.RemoteIpAddress?.ToString() ?? ""))
                return Results.Text("metrics are only served on this machine (127.0.0.1)", "text/plain; charset=utf-8", statusCode: 403);
            var text = MetricsText.Write(engineHost.Engine, DateTimeOffset.Now, engineHost.Engine.VramTop, engineHost.Engine.RamTop, engineHost.Engine.GpuUtilTop);
            return Results.Text(text, MetricsText.ContentType);
        });

        app.MapGet("/api/stream", async (HttpContext ctx) =>
        {
            ctx.Response.Headers.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";
            var withCode = AccessRole.CanWrite(AccessGate.RoleOf(ctx));
            var cts = ctx.RequestAborted;
            try
            {
                // Zustand sofort schicken, danach bei jedem Takt des Servers (kein eigener Takt: die Engine misst)
                var last = -1;
                while (!cts.IsCancellationRequested)
                {
                    var ticks = engineHost.Engine.Ticks;
                    if (ticks != last)
                    {
                        last = ticks;
                        var json = engineHost.StateJsonText(port, withCode: withCode);
                        await ctx.Response.WriteAsync($"data: {json}\n\n", Encoding.UTF8, cts);
                        await ctx.Response.Body.FlushAsync(cts);
                    }
                    await Task.Delay(250, cts);
                }
            }
            catch (OperationCanceledException) { /* Browser weg */ }
            catch (Exception ex)
            {
                // Der Client soll den Grund sehen statt nur eines abrupten Endes
                Console.Error.WriteLine($"[api/stream] {ex}");
                try
                {
                    await ctx.Response.WriteAsync($"event: error\ndata: {JsonSerializer.Serialize(ex.Message)}\n\n", Encoding.UTF8, CancellationToken.None);
                    await ctx.Response.Body.FlushAsync(CancellationToken.None);
                }
                catch { /* Verbindung schon weg */ }
            }
        });

        // Eine stehengebliebene Seite meldet Grund und letzten Fehler (stale.js), sonst stünde beides nur in der Konsole des Browsers
        var pageLog = new PageLog();
        app.MapPost("/api/pagelog", async (HttpContext ctx) =>
        {
            var buf = new char[PageLog.MaxChars * 2];
            using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            int n = await reader.ReadBlockAsync(buf.AsMemory(), ctx.RequestAborted);
            if (pageLog.Line(new string(buf, 0, n), DateTime.UtcNow) is { } line) AppLog.Write(line);
            return Results.NoContent();
        });

        app.MapPost("/api/action", async (HttpContext ctx, ActionContext actions) =>
        {
            string body;
            using (var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8))
                body = await reader.ReadToEndAsync(ctx.RequestAborted);
            var req = ActionRequest.Parse(body);
            // Rückfragen gibt es auf diesem Weg nicht: die Anfrage selbst ist die Bestätigung, ein Geheimnis kommt im Feld "secret".
            // Die Rolle entscheidet, ob überhaupt etwas ausgeführt wird (ActionApi).
            var result = await ActionApi.ExecuteAsync(req, actions, new RemotePrompt(req.Secret), ctx.RequestAborted, AccessGate.RoleOf(ctx));
            return Results.Text($"{{\"ok\":{(result.Ok ? "true" : "false")},\"message\":{JsonSerializer.Serialize(result.Message)}" +
                (result.Data == null ? "" : $",\"data\":{JsonSerializer.Serialize(result.Data)}") + "}", "application/json");
        });

        app.UseAntiforgery();

        // Benchmark als Markdown oder CSV (der Knopf im Fenster macht dasselbe)
        app.MapGet("/api/bench/{id}", (string id, EngineHost host) =>
        {
            var found = host.Engine.Library.Benchmarks.FirstOrDefault(b => b.Id.ToString("N") == id);
            if (found == null) return Results.NotFound();
            return Results.Text(BenchmarkExport.Markdown(new[] { found }), "text/markdown; charset=utf-8");
        });

        // Mehrere Ergebnisse nebeneinander (Vergleich auf der Benchmark-Seite): /api/bench/compare?ids=a,b,c
        app.MapGet("/api/bench/compare", (string? ids, EngineHost host) =>
        {
            var wanted = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
            var found = host.Engine.Library.Benchmarks.Where(b => wanted.Contains(b.Id.ToString("N"))).OrderBy(b => b.Started).ToList();
            return found.Count == 0 ? Results.NotFound() : Results.Text(BenchmarkExport.Markdown(found), "text/markdown; charset=utf-8");
        });

        app.MapGet("/api/bench/{id}/csv", (string id, EngineHost host) =>
        {
            var found = host.Engine.Library.Benchmarks.FirstOrDefault(b => b.Id.ToString("N") == id);
            if (found == null) return Results.NotFound();
            return Results.Text(BenchmarkExport.Csv(new[] { found }), "text/csv; charset=utf-8");
        });

        // Gemerktes Profil als Startskript herunterladen (Idee B2), nur Admin: /api/profile/{id}/script?kind=ps1|cmd.
        // PowerShell 5 liest Skripte ohne BOM als ANSI – mit BOM überleben Umlaute in Pfaden.
        app.MapGet("/api/profile/{id}/script", (string id, string? kind, HttpContext ctx, EngineHost host) =>
        {
            if (!AccessRole.CanWrite(AccessGate.RoleOf(ctx))) return Results.NotFound();
            var profile = host.Engine.Library.Profiles.FirstOrDefault(p => p.Id.ToString("N") == id);
            return profile == null || ScriptExport.ForProfile(profile, kind) is not { } script ? Results.NotFound() : ScriptFile(script);
        });

        // Dasselbe für einen Eintrag des Verlaufs (Seite /history/{key}); der Schlüssel steht in der Abfrage (er enthält | und \)
        app.MapGet("/api/history/script", (string? key, string? kind, HttpContext ctx, EngineHost host) =>
        {
            if (!AccessRole.CanWrite(AccessGate.RoleOf(ctx)) || string.IsNullOrEmpty(key)) return Results.NotFound();
            var entry = host.Engine.Library.FindHistory(key);
            return entry == null || ScriptExport.ForHistory(entry, kind) is not { } script ? Results.NotFound() : ScriptFile(script);
        });

        static IResult ScriptFile((string FileName, string Text) script)
        {
            var bytes = script.FileName.EndsWith(".ps1", StringComparison.Ordinal)
                ? Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(script.Text)).ToArray()
                : Encoding.UTF8.GetBytes(script.Text);
            return Results.File(bytes, "text/plain; charset=utf-8", script.FileName);
        }

        // Anfragen-Log herunterladen (Idee B3): ?log=requests (Log der Server, requests.csv) oder ?log=proxy (proxy.csv).
        // Die Dateien wachsen weiter, während man sie liest – darum mit FileShare.ReadWrite.
        app.MapGet("/api/requests.csv", (string? log, EngineHost host) =>
        {
            var e = host.Engine;
            e.Csv.Flush();
            var path = log == "proxy" ? e.ProxyCsv.Path : e.Csv.Path;
            if (path == null || !File.Exists(path)) return Results.NotFound();
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Results.File(stream, "text/csv; charset=utf-8", Path.GetFileName(path));
        });

        // Serverlog ansehen („Open log“ beim Hinweis, auf der Detailseite). Nur Dateien im Datenordner, sonst 404.
        app.MapGet("/api/log", (string? path, AppPaths data) =>
        {
            var text = LogTail.Read(data, path);
            return text == null ? Results.NotFound() : Results.Text(text, "text/plain; charset=utf-8");
        });

        // Agent-Läufe: die Szene läuft abgeschottet (Sandbox-Kopf, siehe AgentScene) unter /agent-scene/<id>/<sig>/; die Signatur
        // ersetzt dort das Cookie (die Zugangsprüfung lässt nur gültig signierte Pfade durch). Bild und Downloads je Lauf liegen
        // hinter dem Zugang wie die übrige Oberfläche. Ohne abschließenden Schrägstrich geht es auf die Adresse mit Schrägstrich,
        // sonst lösen sich die relativen Adressen der Szene nicht auf.
        app.MapGet("/agent-scene/{id}/{sig}/{**rest}", async (HttpContext ctx, string id, string sig, string? rest, AppPaths data) =>
        {
            if (!AgentScene.SigOk(id, sig)) { ctx.Response.StatusCode = StatusCodes.Status404NotFound; return; }
            if (string.IsNullOrEmpty(rest) && ctx.Request.Path.Value?.EndsWith('/') != true) ctx.Response.Redirect(AgentScene.Prefix(id));
            else await WriteScene(ctx, data, id, rest);
        });
        app.MapGet("/agent-run/{id}/{file}", (string id, string file, AppPaths data) =>
        {
            var path = AgentRunStore.DownloadFile(data, id, file);
            if (path == null) return Results.NotFound();
            var type = file.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png"
                : file.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) ? "application/x-ndjson" : "text/plain; charset=utf-8";
            return Results.File(path, type, file);
        });

        // Töne und Videos abspielen und herunterladen (?dl=1). Mit Teilabrufen (Range): ohne sie spielt Safari nichts ab.
        app.MapGet("/media/{id}/{file}", (string id, string file, string? dl, string? thumb, HttpContext ctx) =>
        {
            if ((thumb == null ? media.FileOf(id, file) : media.ThumbOf(id, file)) is not { } path) return Results.NotFound();
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(path, MediaStudio.ContentType(path), dl == null ? null : media.DownloadName(id, file), enableRangeProcessing: true);
        });

        // Das gemeinsame Design-System unter /ds (wie in StykkerSYS): die Hardware-Bausteine und ihre Stile kommen von dort.
        DesignSystemHost.Map(app, DesignSystemHost.Resolve(args, "STYKKERLLM_DESIGN_SYSTEM"));

        app.MapStaticAssets();
        // Blazor setzt von sich aus "frame-ancestors 'self'". Mit Zentrale kommt der Kopf von oben (FramePolicy), sonst bleibt die Vorgabe.
        app.MapRazorComponents<App>().AddInteractiveServerRenderMode(options =>
        {
            if (hubPort > 0) options.ContentSecurityFrameAncestorsPolicy = null;
        });

        engineHost.Start();
        try { await app.StartAsync(); }
        catch (IOException ex)
        {
            // Port belegt (ein anderer Server mit anderem Datenordner, oder ein fremdes Programm): sagen statt abstürzen
            Console.Error.WriteLine(Strings.ServerPortBusy(port, ex.Message));
            AppLog.Write(Strings.ServerPortBusy(port, ex.Message));
            sim?.Dispose();
            Environment.ExitCode = 1;
            return 1;
        }
        // Antwort auf die Suche anderer Stykker (Hosts koppeln) – nur solange Home/VPN an ist
        using var discovery = new DiscoveryResponder(() => engineHost.Access.RemoteEnabled, () => NodeDiscovery.Reply(port, engineHost.Access.RemoteEnabled));
        discovery.Start();
        media.StartQueue();
        host?.Started?.Invoke(engineHost);
        if (!noBrowser) ServerUi.OpenBrowser(PairUrl(paths, port, platform, pairingFile));

        // Tray-Symbol (seit 2026-10-02): ohne Fenster bleibt der Server sonst nur über die Prozessliste
        // erreichbar. Das Fenster startet den Server mit --no-tray, weil es selbst ein Symbol hat. Fehler sind kein Grund
        // für einen Abbruch – dann läuft der Server eben ohne Symbol (unter Linux gibt es keins).
        TrayIcon? tray = null;
        if (!args.Contains("--no-tray") && TrayIcon.Possible)
        {
            tray = new TrayIcon(
                new[]
                {
                    new TrayIcon.Item(1, Strings.TrayServerWeb),
                    new TrayIcon.Item(2, Strings.TrayServerStop),
                },
                id =>
                {
                    if (id == 1) ServerUi.OpenBrowser(url);
                    else if (id == 2) app.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
                },
                () => ServerUi.OpenBrowser(url));
            if (!tray.TryShow(Strings.TrayServerTip(url), out var trayError)) Console.Error.WriteLine($"[tray] {trayError}");
        }

        // Gebunden an Fenster/TUI/Webseite: ist niemand mehr da und läuft keine Arbeit, beendet sich der Server.
        // Ausnahme: --stay oder die Einstellung „Keep the server running“ (ein Node-PC ohne Bildschirm).
        var life = app.Services.GetRequiredService<IHostApplicationLifetime>();
        // Sofort beim Stoppsignal: WaitForShutdownAsync kehrt erst zurück, wenn alle Verbindungen zu sind
        life.ApplicationStopping.Register(media.StopAll);
        using var lifeTimer = new Timer(_ =>
        {
            try
            {
                if (stayArg || engineHost.Engine.Settings.KeepServerRunning) return;
                var now = DateTime.Now;
                bool busy = engineHost.Queue?.Running == true || engineHost.Benchmarks.Running || media.Running || media.Queue.Count > 0 || media.Loaded != null;
                if (engineHost.Holds.ShouldStop(now, busy))
                {
                    AppLog.Write(Strings.ServerAutoStop(engineHost.Holds.Describe(now)));
                    life.StopApplication();
                }
            }
            catch (Exception ex) { AppLog.Error("life check", ex); }
        }, null, 2000, 2000);

        // Läuft, bis jemand „Shut down“ drückt (Web, Telefon, API), niemand den Server mehr braucht oder der Prozess endet
        await app.WaitForShutdownAsync(ct);
        AppLog.Write("stop");
        app.Services.GetRequiredService<EvalQueue>().Dispose();
        await media.StopAndWaitAsync(TimeSpan.FromSeconds(5));
        await app.StopAsync();
        tray?.Dispose();
        engineHost.Dispose();
        sim?.Dispose();
        return 0;

        // Antwort der Szene: Status, Art, Inhalt und die Köpfe aus AgentScene (Sandbox, CORS, kein Cache, kein Cookie)
        static async Task WriteScene(HttpContext ctx, AppPaths data, string id, string? rest)
        {
            var reply = AgentScene.Serve(data, id, rest);
            ctx.Response.StatusCode = reply.Status;
            foreach (var (k, v) in reply.Headers) ctx.Response.Headers[k] = v;
            ctx.Response.ContentType = reply.ContentType;
            ctx.Response.ContentLength = reply.Body.Length;
            await ctx.Response.Body.WriteAsync(reply.Body);
        }

        // Der Browser startet mit dem Zugangscode, damit er ohne Umweg angemeldet ist (der Schlüssel bleibt für Fenster und TUI)
        static string PairUrl(AppPaths paths, int port, IPlatform platform, string? pairingFile)
        {
            try
            {
                // Dieselbe Ablage und dieselbe Übernahme wie der Server (die Übernahme läuft nur einmal, die Ablage merkt sich das)
                var access = new AccessControl(SharedPairing.Open(paths, platform, pairingFile));
                return $"{NetAddr.Url("127.0.0.1", port)}/pair?code={Uri.EscapeDataString(access.Code)}";
            }
            catch { return $"http://127.0.0.1:{port}/"; }
        }
    }
}
