using System.Text.Json;
using StykkerLlm.Core.Eval;

namespace StykkerLlm.Core;

// ── Aktionen an den Server (S3) ──
// Fenster, TUI, Telefon und Web schicken dieselben Aktionen an dieselbe Stelle: {"action":"start","arg":"…"}.
// Der Server führt sie gegen seine Engine aus. Rückfragen laufen über IUserPrompt; wer ohne Rückfrage handelt
// (API, Telefon), benutzt RemotePrompt: Rückfragen werden bejaht, Geheimnisse kommen im Feld "secret" mit.
public sealed class ActionRequest
{
    public string Action { get; set; } = "";
    public string? Arg { get; set; }        // Server-Key, Profil-ID, Modell-ID, Dateiname …
    public string? Arg2 { get; set; }       // zweiter Wert (z. B. Modell beim Entladen, Ziel beim Proxy)
    public string? Name { get; set; }       // Name für ein neues Profil
    public bool Flag { get; set; }          // Schalter (an/aus, leere Warteschlange, Code erneuern)
    public int Number { get; set; }         // Zahl (Wiederholungen, Intervall, Anzahl neuer Modelle)
    public List<string> Ids { get; set; } = new();
    public string? Secret { get; set; }     // Geheimnis für den Start, falls das Profil eines braucht
    public Dictionary<string, string> Values { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string? Get(string key) => Values.TryGetValue(key, out var v) && v.Length > 0 ? v : null;
    public int GetInt(string key, int def = 0) => int.TryParse(Get(key), out var i) ? i : def;
    public bool GetBool(string key) => Get(key) is "1" or "true" or "yes" or "on";
    public int[] GetInts(string key) => (Get(key) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(x => int.TryParse(x, out var i) ? i : 0).Where(i => i > 0).ToArray();

    public static ActionRequest Parse(string json)
    {
        var req = new ActionRequest();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            req.Action = J.Str(r, "action") ?? "";
            req.Arg = J.Str(r, "arg");
            req.Arg2 = J.Str(r, "arg2");
            req.Name = J.Str(r, "name");
            req.Flag = J.Bool(r, "flag");
            req.Number = J.Int(r, "number");
            req.Secret = J.Str(r, "secret");
            req.Ids = J.StrList(r, "ids");
            if (r.TryGetProperty("values", out var v) && v.ValueKind == JsonValueKind.Object)
                foreach (var p in v.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.String) req.Values[p.Name] = p.Value.GetString()!;
                    else if (p.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False) req.Values[p.Name] = p.Value.ToString();
        }
        catch { /* dann bleibt die Anfrage leer und wird abgelehnt */ }
        return req;
    }
}

public sealed record ActionResult(bool Ok, string Message = "", string? Data = null)
{
    public static ActionResult Fail(string message) => new(false, message);
    public static ActionResult Done(string message = "ok") => new(true, message);
}

// Was die Aktionen brauchen. Der Server baut das einmal; Fenster und TUI brauchen es nicht (sie schicken nur Aktionen).
public sealed class ActionContext
{
    public required MonitorEngine Engine { get; init; }
    public required LaunchCoordinator Launcher { get; init; }
    public AccessControl? Access { get; init; }
    public EvalQueue? Queue { get; init; }
    // Agent-Läufe (externe Agenten), siehe AgentRunQueue
    public AgentRunQueue? AgentRuns { get; init; }
    public BenchmarkService? Benchmarks { get; init; }
    // Ton- und Videomodelle (Media/)
    public MediaStudio? Media { get; init; }
    // Model-Hosts, die sich einwählen (docs/plan-hosts-gateway.md)
    public HostHub? Hosts { get; init; }
    // Server beenden (Web-Kopf, „stykker stop --server“)
    public Func<Task>? Shutdown { get; init; }
    public int ServerPort { get; init; }
}

// Rückfragen ohne Bildschirm: bejaht, nimmt ein mitgeschicktes Geheimnis, sammelt Meldungen
public sealed class RemotePrompt : IUserPrompt
{
    private readonly string? _secret;
    public RemotePrompt(string? secret = null) => _secret = secret;
    public List<string> Messages { get; } = new();

    public Task<string?> AskSecretAsync(string title, string text) => Task.FromResult(_secret);
    public Task<bool> ConfirmAsync(string title, string text, bool warning = false)
    {
        Messages.Add(text);
        return Task.FromResult(true);
    }
    public Task InformAsync(string title, string text, bool warning = false)
    {
        Messages.Add(text);
        return Task.CompletedTask;
    }
}

public static class ActionApi
{
    // Rollen: ein Viewer-Gerät darf alles lesen, aber nichts verändern. Die Liste ist bewusst leer – wer etwas
    // ergänzen will, schreibt es hier hinein; alles andere (auch unbekannte Aktionen) bleibt Admin-only.
    private static readonly HashSet<string> ViewerMayRun = new(StringComparer.Ordinal);

    public static bool ViewerAllowed(string? action) => action != null && ViewerMayRun.Contains(action);

    /// <param name="role">Rolle des Aufrufers (AccessRole). null = Admin (Schlüssel aus dem Datenordner, also Fenster/TUI).</param>
    public static async Task<ActionResult> ExecuteAsync(ActionRequest req, ActionContext ctx, IUserPrompt prompt, CancellationToken ct = default, string? role = null)
    {
        var e = ctx.Engine;
        if (!AccessRole.CanWrite(role) && !ViewerAllowed(req.Action)) return ActionResult.Fail(Strings.ViewerOnly);
        if (e.ReadOnly) return ActionResult.Fail(Strings.ReadOnlyEngine);
        ActionResult Ok(string msg = "ok", string? data = null) => new(true, msg, data);

        try
        {
            switch (req.Action)
            {
                // ── Server starten und stoppen ──
                case "start":
                {
                    var profile = FindProfile(e.Library, req.Arg);
                    if (profile == null) return ActionResult.Fail($"profile '{req.Arg}' not found");
                    bool ok = await ctx.Launcher.StartProfileAsync(profile);
                    // Bei einem Fehlschlag das **Programm** nennen, nicht die Profil-ID: über die API kommt als
                    // Argument die ID, und die half beim Suchen nicht weiter ("… could not be started: 3f2a…").
                    return ok ? Ok(profile.Name, profile.Id.ToString("N")) : ActionResult.Fail(Strings.StartFailed(profile.Program));
                }
                // Profil mit geänderten Argumenten starten (Passt-Rechner): Arg = Profil, „args“ = ganze Kommandozeile ohne Programm;
                // Flag = die Argumente vorher im Profil speichern
                case "start.with":
                {
                    var profile = FindProfile(e.Library, req.Arg);
                    if (profile == null) return ActionResult.Fail($"profile '{req.Arg}' not found");
                    var args = req.Get("args") is { } line ? CmdLine.Split(line) : profile.Args.ToList();
                    if (req.Flag) { e.Library.UpdateArgs(profile.Id, args); e.Library.Save(); }
                    bool ok = await new LaunchCoordinator(e, prompt).StartProfileWithAsync(profile, args);   // Rückfragen und Geheimnisse beim Aufrufer
                    return ok ? Ok(profile.Name, profile.Id.ToString("N")) : ActionResult.Fail(Strings.StartFailed(profile.Program));
                }
                // Neustart an der Karte (UI-Top-10 Platz 5): Arg = Server, „ctx“/„np“ = Restart with, Arg2 = Profil für Swap.
                // Eine Rückfrage; danach Stopp, Start auf demselben Port, Zustandsband in e.Restarts
                case "restart":
                {
                    var s = FindServer(e, req.Arg);
                    if (s == null) return ActionResult.Fail($"server '{req.Arg}' not found");
                    Profile? swap = req.Arg2 is { Length: > 0 } pid ? FindProfile(e.Library, pid) : null;
                    if (req.Arg2 is { Length: > 0 } && swap == null) return ActionResult.Fail($"profile '{req.Arg2}' not found");
                    var clients = s.Clients.Length > 0 ? Strings.StopClients(string.Join(", ", s.Clients)) : "";
                    string question = swap != null ? Strings.SwapConfirm(s.Name, swap.Name) : Strings.RestartConfirm(s.Name, clients);
                    if (!await prompt.ConfirmAsync(Strings.RestartTitle, question, warning: true)) return Ok("cancelled");
                    int? ctxNew = int.TryParse(req.Get("ctx"), out var c) ? c : null, npNew = int.TryParse(req.Get("np"), out var n) ? n : null;
                    var own = e.Library.FindProfile(s.Info);
                    var args = swap != null ? RestartPlan.Swap(swap.Args, s.Info.Port) : RestartPlan.With(s.Info.Args, ctxNew, npNew);
                    // mit dem prompt des Aufrufers: Geheimnisse und Warnungen werden vor dem Stopp dort gefragt
                    return await new LaunchCoordinator(e, prompt).RestartAsync(s, args, swap ?? own) switch
                    {
                        RestartOutcome.Started => Ok(swap?.Name ?? s.Name),
                        RestartOutcome.NotStarted => ActionResult.Fail(Strings.RestartKept(s.Name)),
                        _ => ActionResult.Fail(Strings.CardRestartFailed(null)),
                    };
                }
                case "start-history":
                {
                    var h = e.Library.History.FirstOrDefault(x => x.Key == req.Arg || x.Name == req.Arg);
                    if (h == null) return ActionResult.Fail($"history entry '{req.Arg}' not found");
                    bool ok = await ctx.Launcher.StartHistoryAsync(h);
                    return ok ? Ok(h.Name) : ActionResult.Fail(Strings.StartFailed(h.Program));
                }
                case "stop":
                {
                    var s = FindServer(e, req.Arg);
                    if (s == null) return ActionResult.Fail($"server '{req.Arg}' not found");
                    await ctx.Launcher.StopServerAsync(s);
                    return Ok(s.Name);
                }
                case "unload":
                {
                    var s = FindServer(e, req.Arg);
                    if (s == null || string.IsNullOrEmpty(req.Arg2)) return ActionResult.Fail("server or model missing");
                    await ctx.Launcher.UnloadModelAsync(s, req.Arg2!);
                    return Ok(req.Arg2!);
                }
                case "launch.dismiss":
                {
                    // Karte "starting …" wegklicken (der Prozess läuft weiter, falls er noch lebt)
                    if (!Guid.TryParse(req.Arg, out var dismissId)) return ActionResult.Fail("launch id missing");
                    if (e.Registry.Launches.All(x => x.Id != dismissId)) return ActionResult.Fail("launch not found");
                    e.Registry.DismissLaunch(dismissId);
                    return Ok();
                }
                case "launch.stop":
                {
                    // Der Prozess eines fehlgeschlagenen Starts (z. B. nach der Zeitüberschreitung) beenden
                    if (!Guid.TryParse(req.Arg, out var launchId)) return ActionResult.Fail("launch id missing");
                    var l = e.Registry.Launches.FirstOrDefault(x => x.Id == launchId);
                    if (l == null) return ActionResult.Fail("launch not found");
                    await ctx.Launcher.StopLaunchedAsync(l);
                    return Ok();
                }
                case "freevram":
                    await ctx.Launcher.FreeVramAsync();
                    return Ok();

                // ── Bibliothek ──
                case "save":
                {
                    var s = FindServer(e, req.Arg);
                    if (s == null) return ActionResult.Fail($"server '{req.Arg}' not found");
                    if (!s.Info.CanSave) return ActionResult.Fail(Strings.SaveBlockText(s.Info.SaveBlock));
                    // Platz 10: mode=update schreibt die Argumente ins Ursprungsprofil (Arg2), mode=variant legt eine Variante davon an
                    var mode = req.Get("mode");
                    if (mode == "update")
                    {
                        if (!TryProfile(e.Library, req.Arg2, out var up)) return ActionResult.Fail("profile not found");
                        e.Library.UpdateArgs(up!.Id, s.Info.Args);
                        e.Library.Save();
                        return Ok(up.Name);
                    }
                    var added = e.Library.AddProfile(s.Info, req.Name, DateTime.Now);
                    if (mode == "variant" && added != null && TryProfile(e.Library, req.Arg2, out var of))
                        e.Library.SetVariant(added.Id, req.Get("variant") is { Length: > 0 } v ? v : ProfileDiff.Fast, of!.Id);
                    e.Library.Save();
                    return Ok(req.Name ?? s.Name);
                }
                case "profile.rename":
                case "profile.note":
                {
                    if (!TryProfile(e.Library, req.Arg, out var p)) return ActionResult.Fail("profile not found");
                    if (req.Action == "profile.rename") e.Library.RenameProfile(p!.Id, req.Name ?? "");
                    else e.Library.SetNote(p!.Id, req.Name);
                    e.Library.Save();
                    return Ok();
                }
                case "profile.favorite":
                {
                    if (!TryProfile(e.Library, req.Arg, out var p)) return ActionResult.Fail("profile not found");
                    if (!e.Library.SetFavorite(p!.Id, req.Flag)) return ActionResult.Fail(Strings.FavFull);
                    e.Library.Save();
                    return Ok();
                }
                case "profile.args":
                {
                    if (!TryProfile(e.Library, req.Arg, out var p)) return ActionResult.Fail("profile not found");
                    e.Library.UpdateArgs(p!.Id, req.Get("args") is { } a ? CmdLine.Split(a) : Array.Empty<string>());
                    e.Library.Save();
                    return Ok();
                }
                // Automatischer Neustart nach einem Absturz: Schalter und Grenze je Profil
                case "profile.restart":
                {
                    if (!TryProfile(e.Library, req.Arg, out var p)) return ActionResult.Fail("profile not found");
                    p!.RestartOnCrash = req.Flag;
                    p.MaxRestarts = Math.Clamp(req.Number, 0, 10);   // 0 = Vorgabe der Policy (3)
                    e.Library.Save();
                    return Ok();
                }
                // Leerlauf-Entladen: Minuten ohne Anfrage, danach stoppt der Server
                case "profile.idleunload":
                {
                    if (!TryProfile(e.Library, req.Arg, out var p)) return ActionResult.Fail("profile not found");
                    p!.UnloadAfterIdleMin = Math.Clamp(req.Number, 0, 720);   // 0 = aus
                    e.Library.Save();
                    return Ok(p.UnloadAfterIdleMin == 0 ? Strings.IdleUnloadOff : Strings.IdleUnloadSet(p.UnloadAfterIdleMin));
                }
                case "profile.remove":
                {
                    if (!TryProfile(e.Library, req.Arg, out var p)) return ActionResult.Fail("profile not found");
                    e.Library.RemoveProfile(p!.Id);
                    e.Library.Save();
                    return Ok();
                }
                case "history.forget":
                    e.Library.ForgetHistory(req.Arg ?? "");
                    e.Library.Save();
                    return Ok();
                case "profile.add-history":
                {
                    // Aus dem Verlauf merken (das Fenster sendet das, wenn der Server die Bibliothek hält)
                    var h = e.Library.FindHistory(req.Arg ?? "");
                    if (h == null) return ActionResult.Fail("history entry not found");
                    if (h.Program.Length == 0) return ActionResult.Fail(Strings.SaveBlockNoCommand);
                    e.Library.AddProfile(h, req.Name, DateTime.Now);
                    e.Library.Save();
                    return Ok();
                }
                case "manual.add":
                {
                    var m = new ManualServer { Name = req.Name ?? "", Url = req.Arg ?? "", Log = req.Arg2, Kind = req.Get("kind") };
                    if (string.IsNullOrWhiteSpace(m.Url)) return ActionResult.Fail("url missing");
                    e.AddManualServer(m);
                    return Ok(m.Url);
                }
                case "manual.remove":
                {
                    var s = FindServer(e, req.Arg);
                    if (s == null) return ActionResult.Fail("server not found");
                    e.RemoveManualServer(s);
                    return Ok();
                }

                // ── Proxy ──
                case "proxy.toggle":
                {
                    bool ok = e.Proxies.Toggle(out var err);
                    return ok ? Ok(e.Settings.ProxyEnabled ? Strings.ProxyOn(e.Proxies.Port) : Strings.ProxyOff)
                              : ActionResult.Fail(err ?? Strings.ProxyFailed);
                }
                case "proxy.set":
                {
                    // Ausdrücklich ein oder aus (die TUI kennt keinen zweiten Knopf zum Umkippen)
                    if (e.Proxies.Running == req.Flag) return Ok(req.Flag ? Strings.ProxyOn(e.Proxies.Port) : Strings.ProxyOff);
                    bool ok = e.Proxies.Toggle(out var err);
                    return ok || !req.Flag ? Ok(e.Settings.ProxyEnabled ? Strings.ProxyOn(e.Proxies.Port) : Strings.ProxyOff)
                                           : ActionResult.Fail(err ?? Strings.ProxyFailed);
                }
                case "proxy.lan":
                    e.Proxies.SetBindLan(req.Flag);
                    return Ok(req.Flag ? Strings.ProxyLanOn : Strings.ProxyLanOff);
                case "proxy.target":
                    e.Proxies.SetChoiceValue(req.Arg ?? "");
                    e.Settings.Save();
                    return Ok(e.Proxies.TargetName());
                case "proxy.vision.describe":
                    e.Proxies.SetVisionDescribe(req.Flag);
                    return Ok(req.Flag ? Strings.ProxyVisionDescribeOn : Strings.ProxyVisionDescribeOff);
                case "proxy.vision":
                    e.Proxies.SetVisionValue(req.Arg ?? "");
                    return Ok(e.Proxies.VisionValue().Length == 0 ? Strings.ClientAutoSame : Strings.ProxyVisionSet);
                // Ersatzziel: Number = Platz (0, 1), Arg = Auswahlwert, leer = Platz frei
                case "proxy.fallback":
                    e.Proxies.SetFallbackValue(req.Number, req.Arg ?? "");
                    return Ok((req.Arg ?? "").Trim().Length == 0 ? Strings.ProxyFallbackCleared : Strings.ProxyFallbackSet);
                case "proxy.restartwait":
                    e.Proxies.SetRestartWait(req.Flag);
                    return Ok(req.Flag ? Strings.ProxyRestartWaitOn : Strings.ProxyRestartWaitOff);
                case "proxy.classifier":
                    e.Proxies.SetClassifierValue(req.Arg ?? "");
                    return Ok(e.Proxies.ClassifierValue().Length == 0 ? Strings.ClientAutoSame : Strings.ClientAutoSet);
                // Modelltest der Sicherheitsprüfung: Arg = Basis-URL eines eingetragenen Anbieters, Flag = „Retry unavailable“
                case "classifier.test.start":
                    return e.StartClassifierTest(req.Arg ?? "", req.Flag, out var cterr)
                        ? Ok(Strings.ClassifierTestStarted)
                        : ActionResult.Fail(cterr ?? Strings.ClassifierTestFailed);
                case "classifier.test.stop":
                    return e.StopClassifierTest() ? Ok(Strings.ClassifierTestStopping) : Ok(Strings.ClassifierTestNotRunning);
                // Bildtest („Test vision models“): Arg = Basis-URL eines eingetragenen Anbieters, Flag = „Retry unavailable“.
                // Abbrechen geht über classifier.test.stop – es läuft ohnehin nur ein Modelltest zur Zeit.
                case "vision.test.start":
                    return e.StartVisionTest(req.Arg ?? "", req.Flag, out var vterr)
                        ? Ok(Strings.VisionTestStarted)
                        : ActionResult.Fail(vterr ?? Strings.ClassifierTestFailed);
                case "proxy.debug":
                    e.Settings.ProxyDebug = req.Flag;
                    e.Settings.Save();
                    return Ok(req.Flag ? Strings.ProxyDebugOn : Strings.ProxyDebugOff);
                case "proxy.port":
                {
                    int port = req.GetInt("port", e.Proxies.Port);
                    if (port is < 1024 or > 65535) return ActionResult.Fail("port must be 1024…65535");
                    e.Settings.ProxyPort = port;
                    e.Settings.Save();
                    e.Proxies.Restart();
                    return Ok(port.ToString(Strings.Inv));
                }
                // ── Proxy-Clients (Claude Desktop, Claude Code): über den Stykker-Proxy schalten, schließen, starten ──
                // claude.set / claude.close sind die alten Namen für den Claude-Client und bleiben erhalten.
                case "client.set":
                case "claude.set":
                {
                    var client = e.Clients.Get(req.Action == "claude.set" ? ClaudeClient.ClientId : req.Arg);
                    if (client == null) return ActionResult.Fail(Strings.ClientUnknown(req.Arg ?? ""));
                    var msg = req.Flag ? client.Enable(out var cerr) : client.Disable(out cerr);
                    return cerr == null ? Ok(msg) : ActionResult.Fail(cerr);
                }
                case "client.close":
                case "claude.close":
                {
                    var client = e.Clients.Get(req.Action == "claude.close" ? ClaudeClient.ClientId : req.Arg);
                    if (client == null) return ActionResult.Fail(Strings.ClientUnknown(req.Arg ?? ""));
                    int closed = client.CloseRunning(out var cerr);
                    return cerr == null ? Ok(closed == 0 ? Strings.ClaudeNoneClosed : Strings.ClaudeClosed(closed)) : ActionResult.Fail(cerr);
                }
                case "client.launch":
                {
                    var client = e.Clients.Get(req.Arg);
                    if (client == null) return ActionResult.Fail(Strings.ClientUnknown(req.Arg ?? ""));
                    var install = client.Installs.FirstOrDefault(i => i.Key == req.Arg2);
                    if (install == null) return ActionResult.Fail(Strings.ClientUnknownVariant(req.Arg2 ?? ""));
                    var msg = client.Launch(install, out var lerr);
                    return lerr == null ? Ok(msg) : ActionResult.Fail(lerr);
                }

                // ── Andere Rechner und Cloud-Anbieter ──
                case "remote.add":
                    e.Proxies.AddRemote(req.Get("name") ?? "", req.Get("url") ?? "");
                    return Ok(req.Get("name") ?? req.Get("url") ?? "");
                case "remote.remove":
                    e.Proxies.RemoveRemote(req.Arg ?? "");
                    return Ok();
                // ── Cloud-Anbieter (Nr. 46): Opt-in je Anbieter, der Schlüssel kommt im Feld „secret" und bleibt dort ──
                case "provider.add":
                {
                    e.Proxies.AddProvider(req.Get("name") ?? "", req.Get("url") ?? "", req.Secret ?? "", out var perr);
                    return perr == null ? Ok(Strings.ProxyProviderAdded) : ActionResult.Fail(perr);
                }
                case "provider.key":
                {
                    e.Proxies.SetProviderKey(req.Arg ?? "", req.Secret ?? "", out var kerr);
                    return kerr == null ? Ok(Strings.ProxyProviderKeySet) : ActionResult.Fail(kerr);
                }
                case "provider.remove":
                {
                    e.Proxies.RemoveProvider(req.Arg ?? "");
                    return Ok(Strings.ProxyProviderRemoved);
                }
                // Die gewählten Modelle eines Anbieters, eines je Zeile im Feld „models" (leer = keines)
                case "provider.models":
                {
                    var chosen = (req.Get("models") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    e.Proxies.SetProviderModels(req.Arg ?? "", chosen, out var merr);
                    return merr == null ? Ok(Strings.ProxyProviderModelsSaved) : ActionResult.Fail(merr);
                }

                // ── Aufnahmen ──
                case "record.start":
                {
                    if (req.Arg is "all" or null or "")
                    {
                        var all = await e.StartRecordingAllAsync();
                        return all == null ? ActionResult.Fail(Strings.NothingToRecord) : Ok(all.Id);
                    }
                    var rec = FindServer(e, req.Arg);
                    if (rec == null) return ActionResult.Fail($"server '{req.Arg}' not found");
                    var session = e.StartRecording(rec, out var problem);
                    return session == null ? ActionResult.Fail(problem ?? Strings.RecordingFailed) : Ok(session.Id);
                }
                case "record.stop":
                {
                    var sessions = e.Recorder.Sessions.ToList();
                    if (req.Arg is "all" or null or "")
                    {
                        int n = 0;
                        foreach (var one in sessions) { await e.StopRecordingAsync(one, quiet: true); n++; }
                        return Ok(n.ToString(Strings.Inv));
                    }
                    var target = sessions.FirstOrDefault(x => x.Target == req.Arg || x.Id == req.Arg);
                    if (target == null) return ActionResult.Fail("no recording for this server");
                    var sum = await e.StopRecordingAsync(target);
                    return Ok(sum?.Id ?? "");
                }
                case "record.delete":
                    return DeleteRecording(e.Paths, req.Arg ?? "");
                // Markierung in alle laufenden Aufnahmen (Arg = Text), z. B. von einem Testskript: „Pi-Lauf qwen4 Start“
                case "record.mark":
                {
                    var text = req.Arg ?? req.Get("text") ?? "";
                    if (string.IsNullOrWhiteSpace(text)) return ActionResult.Fail("text is missing");
                    int n = e.MarkRecording(text);
                    return n == 0 ? ActionResult.Fail(Strings.NoActiveRecording) : Ok(n.ToString(Strings.Inv));
                }

                // ── Benchmark ──
                case "bench.delete":
                {
                    if (!Guid.TryParse(req.Arg, out var bid) || !e.Library.RemoveBenchmark(bid)) return ActionResult.Fail("benchmark not found");
                    e.Library.Save();
                    return Ok(Strings.BenchDeleted);
                }
                case "bench.cancel":
                    ctx.Benchmarks?.Cancel();
                    return Ok();
                case "bench.run":
                {
                    if (ctx.Benchmarks == null) return ActionResult.Fail("benchmarks are not available here");
                    var options = new BenchOptions
                    {
                        Chat = req.GetBool("chat"),
                        Tool = req.GetBool("tool"),
                        Parallel = req.GetBool("parallel"),
                        Repeats = Math.Clamp(req.GetInt("repeats", 1), 1, 10),
                        GenTokens = Math.Clamp(req.GetInt("genTokens", 128), 16, 4096),
                        ContextSizes = req.GetInts("contextSizes"),
                        ContextPerSlot = Math.Clamp(req.GetInt("contextPerSlot", 0), 0, 1 << 20),
                        Slots = Math.Clamp(req.GetInt("slots", 1), 1, 64),
                        Seed = req.GetInt("seed", 42),
                        StopAfter = req.GetBool("stopAfter"),
                    };
                    if (!options.Chat && options.ContextSizes.Length == 0 && !options.Tool && !options.Parallel)
                        return ActionResult.Fail(Strings.BenchNothingSelected);
                    var result = await ctx.Benchmarks.RunAsync(e, ctx.Launcher, req.Arg ?? "", options, ct);
                    return result == null ? ActionResult.Fail(ctx.Benchmarks.Status) : Ok(result.Title, result.Id.ToString("N"));
                }

                // ── Modelltests (Eval) ──
                case "eval.enqueue":
                {
                    var q = ctx.Queue;
                    if (q == null) return ActionResult.Fail("model tests are not available here");
                    if (req.Flag) q.AllowCode = true;
                    var suites = (req.Get("suites") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var models = q.Models.Where(m => req.Ids.Count == 0 || req.Ids.Contains(m.Id)).Where(m => m.Enabled).ToList();
                    if (models.Count == 0) return ActionResult.Fail(Strings.EvalNoModels);
                    if (suites.Length == 0) return ActionResult.Fail(Strings.EvalPickSuite);
                    q.Enqueue(models, suites, Math.Clamp(req.Number > 0 ? req.Number : 1, 1, 20));
                    q.Start();
                    return Ok(models.Count.ToString(Strings.Inv));
                }
                case "eval.try":
                {
                    var q = ctx.Queue;
                    if (q == null) return ActionResult.Fail("model tests are not available here");
                    var model = q.Models.FirstOrDefault(m => m.Id == req.Arg);
                    if (model == null) return ActionResult.Fail("model not found");
                    var suite = EvalSuites.BuiltInNames.Contains(req.Arg2 ?? "", StringComparer.OrdinalIgnoreCase) ? EvalSuites.BuiltIn(req.Arg2!) : EvalSuites.Load(req.Arg2 ?? "");
                    if (suite == null) return ActionResult.Fail($"suite '{req.Arg2}' not found");
                    q.EnqueueInline(model, suite);
                    q.Start();
                    return Ok(suite.Name);
                }
                case "eval.stop":
                    ctx.Queue?.Stop();
                    return Ok();
                case "eval.job.remove":
                    if (!Guid.TryParse(req.Arg, out var jobId)) return ActionResult.Fail("job id missing");
                    ctx.Queue?.Remove(jobId);
                    return Ok();
                case "eval.clear":
                    ctx.Queue?.ClearFinished();
                    return Ok();
                case "eval.discover":
                {
                    var q = ctx.Queue;
                    if (q == null) return ActionResult.Fail("model tests are not available here");
                    int found = q.Discover(e.Library, q.Settings.ModelRoots.ToArray(), q.Settings.LlamaServer);
                    q.SaveModels();
                    return Ok(found.ToString(Strings.Inv), found.ToString(Strings.Inv));
                }
                case "eval.allowcode":
                    if (ctx.Queue == null) return ActionResult.Fail("not available");
                    ctx.Queue.AllowCode = req.Flag;
                    return Ok(ctx.Queue.AllowCode ? Strings.On : Strings.Off);
                case "eval.model.remove":
                {
                    var q = ctx.Queue;
                    if (q == null) return ActionResult.Fail("not available");
                    q.Models.RemoveAll(m => m.Id == req.Arg);
                    q.SaveModels();
                    return Ok();
                }
                case "eval.model.upsert":
                {
                    var q = ctx.Queue;
                    if (q == null) return ActionResult.Fail("not available");
                    var m = q.Models.FirstOrDefault(x => x.Id == req.Arg);
                    if (m == null)
                    {
                        m = new EvalModelDef();
                        q.Models.Add(m);
                    }
                    if (req.Name != null) m.Name = req.Name;
                    if (req.Get("exe") is { } exe) m.Exe = exe;
                    if (req.Get("args") is { } args) m.Args = args;
                    if (req.Get("modelFile") is { } file) { m.ModelFile = file; m.SizeGb = EvalQueue.Size(file); }
                    if (req.Get("port") is { } port && int.TryParse(port, out var pn)) m.Port = pn;
                    if (req.Get("enabled") is { } en) m.Enabled = en is "1" or "true" or "yes" or "on";
                    q.SaveModels();
                    return Ok(m.Id);
                }

                // ── Agent-Läufe (externe Agenten wie Pi; Ordner unter agent-runs) ──
                case "agent.start":
                {
                    var q = ctx.AgentRuns;
                    if (q == null) return ActionResult.Fail("agent runs are not available here");
                    var (id, message) = q.Start(req.Arg ?? "", req.Arg2 ?? "");
                    return id == null ? ActionResult.Fail(message) : Ok(message.Length > 0 ? message : "ok", id);
                }
                case "agent.import":
                {
                    var folder = req.Arg ?? req.Get("folder") ?? "";
                    var imp = AgentRunImport.Import(e.Paths, folder);
                    return imp.Message.StartsWith("folder not found", StringComparison.Ordinal) ? ActionResult.Fail(imp.Message)
                        : Ok(Strings.AgentRunsImported(imp.Imported, imp.Skipped));
                }
                case "agent.delete":
                {
                    if (ctx.AgentRuns?.Current is { } running && running.Id == req.Arg)
                        return ActionResult.Fail(Strings.AgentRunBusy);
                    return AgentRunStore.Delete(e.Paths, req.Arg) ? Ok() : ActionResult.Fail("run not found");
                }
                case "agent.rate":
                {
                    var rec = AgentRunStore.Read(e.Paths, req.Arg);
                    if (rec == null) return ActionResult.Fail("run not found");
                    rec.Stars = Math.Clamp(req.Number, 0, 5);
                    if (req.Values.TryGetValue("note", out var note)) rec.Review = note.Trim();
                    AgentRunStore.Write(e.Paths, rec);
                    ctx.AgentRuns?.NotifyChanged();
                    return Ok();
                }

                // ── Einstellungen ──
                case "theme.set":
                    e.Settings.Theme = ThemeCatalog.Normalize(req.Arg ?? e.Settings.Theme);
                    e.Settings.Save();
                    return Ok(e.Settings.Theme);
                case "settings.set":
                {
                    if (req.Get("intervalMs") is { } iv && int.TryParse(iv, out var ivn)) e.Settings.IntervalMs = Math.Clamp(ivn, 250, 60_000);
                    if (req.Get("maxRecordings") is { } mr && int.TryParse(mr, out var mrn)) e.Settings.MaxRecordings = Math.Clamp(mrn, 0, 10_000);
                    if (req.Get("maxRecordingsMb") is { } mm && int.TryParse(mm, out var mmn)) e.Settings.MaxRecordingsMb = Math.Clamp(mmn, 10, 100_000);
                    if (req.Get("maxRecordingMb") is { } mb && int.TryParse(mb, out var mbn)) e.Settings.MaxRecordingMb = Math.Clamp(mbn, 1, 100_000);
                    if (req.Get("maxLogFiles") is { } lf && int.TryParse(lf, out var lfn)) e.Settings.MaxLogFiles = Math.Clamp(lfn, 1, 1000);
                    if (req.Get("maxLogsMb") is { } lm && int.TryParse(lm, out var lmn)) e.Settings.MaxLogsMb = Math.Clamp(lmn, 1, 100_000);
                    if (req.Get("maxCsvMb") is { } cm && int.TryParse(cm, out var cmn)) e.Settings.MaxCsvMb = Math.Clamp(cmn, 1, 100_000);
                    if (req.Get("startTimeoutMin") is { } st && int.TryParse(st, out var stn)) e.Settings.StartTimeoutMin = Math.Clamp(stn, 1, 120);
                    if (req.Get("gpuTopCount") is { } gt && int.TryParse(gt, out var gtn)) e.Settings.GpuTopCount = Math.Clamp(gtn, 0, 32);
                    // 0 schaltet die Regressions-Meldung ab, 100 meldet jeden Rückgang
                    if (req.Get("benchRegressionPct") is { } br && int.TryParse(br, out var brn)) e.Settings.BenchRegressionPct = Math.Clamp(brn, 0, 100);
                    if (req.Get("keepServer") is { } ks && bool.TryParse(ks, out var ksb)) e.Settings.KeepServerRunning = ksb;
                    if (req.Get("autoRecord") is { } ar && bool.TryParse(ar, out var arb)) e.Settings.AutoRecord = arb;
                    if (req.Get("setupDismissed") is { } sd && bool.TryParse(sd, out var sdb)) e.Settings.SetupDismissed = sdb;
                    e.Settings.Save();
                    return Ok();
                }

                // ── Model-Hosts ──
                case "host.code":
                    if (ctx.Hosts == null) return ActionResult.Fail("not available");
                    ctx.Hosts.Pairing.Rotate();
                    return Ok();
                // Befehle an einen Host (Arg = Host-Id): Modelldateien, Server starten/stoppen, Modell entladen
                case "host.models" or "host.start" or "host.stop" or "host.unload":
                {
                    if (ctx.Hosts == null) return ActionResult.Fail("not available");
                    var args = new System.Text.Json.Nodes.JsonObject();
                    switch (req.Action)
                    {
                        case "host.start":
                            args["name"] = req.Get("name") ?? "";
                            args["program"] = req.Get("program") ?? "";
                            args["workingDir"] = req.Get("workingDir") ?? "";
                            args["args"] = System.Text.Json.Nodes.JsonNode.Parse(req.Get("args") is { Length: > 0 } a ? a : "[]");
                            args["model"] = req.Get("model") ?? "";
                            break;
                        case "host.stop":
                            args["key"] = req.Arg2 ?? "";
                            break;
                        case "host.unload":
                            args["key"] = req.Arg2 ?? "";
                            args["model"] = req.Get("model") ?? "";
                            break;
                    }
                    var reply = await ctx.Hosts.CommandAsync(req.Arg ?? "", req.Action[5..], args,
                        req.Action == "host.models" ? TimeSpan.FromMinutes(2) : TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
                    return reply.Ok ? Ok(reply.Message, reply.Data?.GetRawText()) : ActionResult.Fail(reply.Message);
                }
                case "host.remove":
                    if (ctx.Hosts == null) return ActionResult.Fail("not available");
                    return await ctx.Hosts.RemoveAsync(req.Arg ?? "").ConfigureAwait(false) ? Ok() : ActionResult.Fail(Strings.HostNotFound);

                // ── Fehlerbericht: Zip im Datenordner, Daten = Pfad und GitHub-Adresse (durch Zeilenumbruch getrennt) ──
                case "bugreport.create":
                {
                    if (string.IsNullOrWhiteSpace(req.Arg)) return ActionResult.Fail(Strings.BugReportEmpty);
                    var state = StateJson.WriteText(e, ctx.Access, ctx.Queue, ctx.ServerPort, DateTimeOffset.Now, withHistory: false, withCode: false);
                    var report = BugReport.Create(e.Paths, req.Arg, state, DateTime.Now, gpu: e.Gpu?.Name);
                    AppLog.Write($"bug report: {report.ZipPath}");
                    return Ok(report.Summary, report.ZipPath + "\n" + report.IssueUrl + "\n" + string.Join("|", report.Entries));
                }

                // ── Heimnetz und Geräte ──
                case "remote.set":
                {
                    if (ctx.Access == null) return ActionResult.Fail("not available");
                    ctx.Access.SetRemote(req.Flag);
                    return Ok(ctx.Access.RemoteEnabled ? Strings.RemoteOn : Strings.RemoteOff);
                }
                case "code.rotate":
                {
                    if (ctx.Access == null) return ActionResult.Fail("not available");
                    var code = ctx.Access.RotateCode();
                    return Ok(code, NetInfo.PairUrl(ctx.ServerPort, code));
                }
                case "pair.approve":
                {
                    // Die Ziffern, die das neue Gerät zeigt (Netflix-Weg); Arg2 = gewünschte Rolle für einen Browser
                    if (ctx.Access == null) return ActionResult.Fail("not available");
                    var r = ctx.Access.Approve(req.Arg, string.IsNullOrWhiteSpace(req.Arg2) ? null : req.Arg2!.Trim().ToLowerInvariant());
                    return r == null ? ActionResult.Fail(Strings.PairApproveUnknown) : Ok(Strings.PairApproved(r.Name));
                }
                case "pair.deny":
                {
                    if (ctx.Access == null) return ActionResult.Fail("not available");
                    return ctx.Access.Deny(req.Arg) ? Ok() : ActionResult.Fail(Strings.PairApproveUnknown);
                }

                case "device.remove":
                {
                    if (ctx.Access == null) return ActionResult.Fail("not available");
                    return ctx.Access.RemoveDevice(req.Arg ?? "") ? Ok() : ActionResult.Fail("device not found");
                }
                case "device.role":
                {
                    if (ctx.Access == null) return ActionResult.Fail("not available");
                    var want = (req.Arg2 ?? "").Trim().ToLowerInvariant();
                    if (!AccessRole.IsValid(want)) return ActionResult.Fail(Strings.RoleUnknown(want));
                    return ctx.Access.SetRole(req.Arg ?? "", want)
                        ? Ok(want == AccessRole.Viewer ? Strings.RoleViewer : Strings.RoleAdmin)
                        : ActionResult.Fail("device not found");
                }

                // ── Server ──
                case "shutdown":
                    if (ctx.Shutdown == null) return ActionResult.Fail("not available");
                    _ = Task.Run(async () => { await Task.Delay(200); await ctx.Shutdown(); });
                    return Ok(Strings.ServerStopping);
                // ── Ton- und Videomodelle (Media/) ──
                case "media.find":
                {
                    if (ctx.Media == null) return ActionResult.Fail("not available");
                    var (added, completed, timedOut) = await ctx.Media.FindAsync(MediaDiscovery.DefaultRoots(ctx.Queue?.Settings.ModelRoots ?? new()), ct);
                    return Ok(Strings.MediaFindResult(added, completed, timedOut));
                }
                // „json“ = der ganze Eintrag (MediaModel)
                case "media.save":
                {
                    var m = req.Get("json") is { } text ? JsonSerializer.Deserialize<MediaModel>(text, MediaJson.Options) : null;
                    if (ctx.Media == null || m == null || m.Id.Length == 0) return ActionResult.Fail("model missing");
                    ctx.Media.SaveModel(m);
                    return Ok(m.Name);
                }
                case "media.remove":
                    return ctx.Media?.RemoveModel(req.Arg ?? "") == true ? Ok() : ActionResult.Fail(Strings.MediaGone);
                // „json“ = der Auftrag (MediaRequest); Data = Id des Ergebnisses
                case "media.run":
                {
                    var q = req.Get("json") is { } text ? JsonSerializer.Deserialize<MediaRequest>(text, MediaJson.Options) : null;
                    if (ctx.Media == null || q == null) return ActionResult.Fail("request missing");
                    // „queue“: läuft schon etwas, stellt sich der Auftrag an, statt abgelehnt zu werden
                    if (req.Get("queue") == "true")
                    {
                        var (qid, text2, queued) = ctx.Media.Submit(q);
                        return qid == null ? ActionResult.Fail(text2) : Ok(queued ? text2 : "", qid);
                    }
                    var (id, message) = ctx.Media.Start(q);
                    return id == null ? ActionResult.Fail(message) : Ok("ok", id);
                }
                case "media.queue.remove":   // ohne Arg: alle wartenden
                    return ctx.Media?.RemoveQueued(req.Arg ?? "") == true ? Ok() : ActionResult.Fail(Strings.MediaQueueGone);
                case "media.queue.anyway":
                    return ctx.Media?.QueuedAnyway(req.Arg ?? "") == true ? Ok() : ActionResult.Fail(Strings.MediaQueueGone);
                case "media.rename":
                    return ctx.Media?.Rename(req.Arg ?? "", req.Get("name") ?? "") == true ? Ok() : ActionResult.Fail("result not found");
                case "media.keep":
                    return ctx.Media?.KeepOnly(req.Arg ?? "", req.Get("file") ?? "") == true ? Ok() : ActionResult.Fail("result not found");
                // Arg = Id eines Sprachergebnisses, oder ohne Arg „upload“ und „text“ einer hochgeladenen Probe
                case "media.voice.save":
                {
                    if (ctx.Media == null) return ActionResult.Fail("not available");
                    var name = req.Get("name") ?? "";
                    var (id, message) = req.Arg is { Length: > 0 } from ? ctx.Media.SaveVoiceFrom(from, name) : ctx.Media.SaveVoiceUpload(req.Get("upload") ?? "", name, req.Get("text") ?? "");
                    return id == null ? ActionResult.Fail(message) : Ok(message, id);
                }
                case "media.voice.remove":
                    return ctx.Media?.RemoveVoice(req.Arg ?? "") == true ? Ok() : ActionResult.Fail(Strings.MediaVoiceGone);
                // Arg = Id des Modells: bleibt bis media.unload geladen; „anyway“ = auch bei zu wenig freiem Speicher
                case "media.load":
                {
                    if (ctx.Media == null) return ActionResult.Fail("not available");
                    var (ok, message) = ctx.Media.Load(req.Arg ?? "", req.Get("anyway") == "true");
                    return ok ? Ok() : ActionResult.Fail(message);
                }
                case "media.unload":
                    return ctx.Media?.Unload() == true ? Ok() : ActionResult.Fail(ctx.Media?.Running == true ? Strings.MediaBusy : Strings.MediaNotLoaded);
                case "media.stop":
                    return ctx.Media?.Stop() == true ? Ok() : ActionResult.Fail("nothing is running");
                // Mit „file“ nur diese eine von mehreren Fassungen
                case "media.delete":
                    if (req.Get("file") is { Length: > 0 } version) return ctx.Media?.DeleteVersion(req.Arg ?? "", version) == true ? Ok() : ActionResult.Fail("result not found");
                    try { return ctx.Media?.Delete(req.Arg ?? "") == true ? Ok() : ActionResult.Fail("result not found"); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ActionResult.Fail(Strings.MediaInUse); }
                case "notice":
                    StateJson.Notice(req.Arg ?? "");
                    return Ok();
                case "notice.dismiss":
                    // Der anhaltende Hinweis verschwindet erst, wenn ihn jemand wegklickt (alle Oberflächen)
                    if (e.CurrentNotice == null) return ActionResult.Fail("no notice");
                    e.DismissNotice();
                    return Ok();
                default:
                    return ActionResult.Fail($"unknown action '{req.Action}'");
            }
        }
        catch (Exception ex)
        {
            return ActionResult.Fail(ex.Message);
        }
        finally
        {
            if (prompt is RemotePrompt rp && rp.Messages.Count > 0) StateJson.Notice(rp.Messages[^1]);
        }
    }

    private static ServerWatcher? FindServer(MonitorEngine e, string? key) =>
        string.IsNullOrEmpty(key) ? null : e.Servers.FirstOrDefault(s => s.Key == key || s.Name == key || NetAddr.Key(s.Info.Host, s.Info.Port) == key);

    private static bool TryProfile(Library lib, string? idOrName, out Profile? profile)
    {
        profile = null;
        if (string.IsNullOrEmpty(idOrName)) return false;
        profile = lib.Profiles.FirstOrDefault(p => p.Id.ToString("N") == idOrName || p.Id.ToString() == idOrName)
            ?? lib.Profiles.FirstOrDefault(p => string.Equals(p.Name, idOrName, StringComparison.OrdinalIgnoreCase));
        return profile != null;
    }

    private static Profile? FindProfile(Library lib, string? idOrName) =>
        TryProfile(lib, idOrName, out var p) ? p : null;

    // Aufnahmen löschen: nur Dateien im Aufnahmeordner (eine Telefon-Anfrage darf nichts außerhalb löschen)
    private static ActionResult DeleteRecording(AppPaths paths, string file)
    {
        try
        {
            var root = Path.GetFullPath(paths.RecordingsDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(file);
            if (!full.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return ActionResult.Fail("not a recording of this monitor");
            var summary = RecordingStore.SummaryPath(full);
            var existed = File.Exists(full) || File.Exists(summary);
            Try(() => File.Delete(full));
            Try(() => File.Delete(summary));
            Try(() => File.Delete(Path.ChangeExtension(full, ".txt")));
            return existed ? ActionResult.Done(Strings.RecordingDeleted) : ActionResult.Fail("file not found");
        }
        catch (Exception ex)
        {
            return ActionResult.Fail(ex.Message);
        }

        static void Try(Action a) { try { a(); } catch { } }
    }
}
