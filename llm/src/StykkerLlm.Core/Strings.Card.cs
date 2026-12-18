namespace StykkerLlm.Core;

// Texte der Serverkarte (docs/plan-ui-redesign.md, U4). Auf der Karte stehen Symbole; diese Wörter sind ihre Tooltips
// und Screenreader-Texte.
public static partial class Strings
{
    public const string CardVram = "GPU VRAM", CardRam = "RAM of the server process", CardCpu = "CPU", CardFile = "Model file";
    public const string CardCtx = "Context per slot", CardSlots = "Busy slots / slots", CardModels = "Loaded models";
    public const string CardQueue = "Waiting requests (queue)", CardPeak = "Peak t/s", CardAvg = "Average t/s while active";
    public const string CardSum = "Tokens generated", CardDraft = "Draft acceptance (speculative decoding)", CardClients = "Clients";
    public static string CardCpuSystem(int cores, double? server) =>
        $"CPU load of the whole PC ({LogicalCores(cores)})" + (server is double p ? $" · model server {Math.Round(p):0} %" : "");
    public const string CardNone = "none";
    public const string CardLocal = "local", CardLocalTip = "Runs on this machine";
    public static string CardEngineTip(string engine, string? build) =>
        $"Engine that holds the model: {engine}" + (string.IsNullOrWhiteSpace(build) ? "" : $" · build {build}");
    public static string CardHostTip(string host) => $"Runs on model host {host}";
    public const string CardServed = "Served by the proxy as \"stykker\"", CardServe = "Serve via the proxy as \"stykker\"";
    public const string CardRecord = "Record requests", CardStopRecord = "Stop recording", CardRecording = "Recording requests";
    public const string CardSave = "Save as profile", CardDetails = "Details", CardStop = "Stop", CardOpenHost = "Open on the Hosts page";
    public static string CardPort(int port) => $"Port {port}";
    // Tooltip des Namens, wenn die Karte den Namen des passenden Profils zeigt: dazu Alias und Modell des Servers
    public static string CardProfileTip(string profile, string alias, string model) =>
        $"Saved profile \"{profile}\" · {alias}" + (model.Length > 0 && model != alias && model != "–" ? $" · {model}" : "");
    public static string CardSpill(double gb) => $"{N1(gb)} GB spill into shared RAM – slower than it could be";
    public const string CardStateIdle = "idle", CardStateRead = "reading prompt", CardStateGen = "generating", CardStateLoad = "loading", CardStateOff = "offline";
    public const string CardModelCol = "loaded model", CardOnGpu = "on GPU", CardCtxCol = "ctx", CardUnloads = "unloads";
    public static string CardSlotTip(int id, string state, double tps, long gen, int used, int max) =>
        $"Slot {id}: {state}" + (state == CardStateIdle ? "" : $" · {N1(tps)} t/s · {gen:N0} tokens") + (max > 0 ? $" · ctx {used:N0} / {max:N0}" : "");
    public static string CardSparkAgo(int minutes) => $"−{minutes} min";
    // Lesen des Prompts (Prefill): kurz im Kartenkopf neben dem Zustand, ausführlich im Tooltip
    public static string CardReading(PromptReading r) =>
        $"{(r.Frac * 100).ToString("0", Inv)} %" + (r.SecondsLeft is double s && s >= 1 ? $" · {Fmt(s)}" : "");
    public static string CardReadingTip(PromptReading r) =>
        $"Reading the prompt: {N0(r.Done)} of {N0(r.ToRead)} new tokens" + (r.Cached > 0 ? $" ({N0(r.Cached)} from the cache)" : "") +
        (r.Tps > 0 ? $" · {N0(r.Tps)} t/s" : "") + (r.SecondsLeft is double s && s >= 1 ? $" · about {Fmt(s)} left" : "");
    // Hardware-Karte (U5)
    public const string SectionHardware = "Hardware", HwDetails = "details";
    public static string HwFree(double gb) => $"{N1(gb)} free";
    // Anteil der Modelle in der Hardware-Leiste (ModelShares, Mockup llm/docs/design/mockup-model-share.html)
    public const string HwModels = "Highlight models", HwModelsTip = "Colour the part of each value that the running model servers use; the rest of the PC is striped grey";
    public const string HwRest = "rest", HwRestOfPc = "rest of the PC";
    public static string HwShareTip(string what, IEnumerable<(string Name, string Value)> models, string rest) =>
        what + ": " + string.Join(" · ", models.Select(m => $"{m.Name} {m.Value}")) + $" · {HwRestOfPc} {rest}";
    // Profil-Kacheln (U6)
    public const string PfNgl = "GPU layers (-ngl)", PfIdle = "Unload when idle", PfDraft = "Draft model", PfRestart = "Restart after a crash";
    public const string PfDraftOn = "Speculative decoding with a draft model", PfDraftOff = "No draft model";
    public const string PfRestartOn = "Restarts after a crash", PfRestartOff = "No restart after a crash";
    public const string PfOn = "on", PfOff = "off", PfCmdLine = "command line", PfSave = "Save";
    // Die Balken: „needs 10.3 · 14.6 free“. needs = höchster Wert aus früheren Läufen (sonst Schätzung), free = jetzt frei
    public const string PfNeeds = "needs", PfFree = "free", PfForecastDef = "needs = highest use seen in earlier runs (or estimate from the model file); free = free right now";
    public static string PfNeedsFree(double need, double free) => $"{PfNeeds} {N1(need)} · {N1(free)} {PfFree}";
    public static string PfForecastTip(double need, double free, bool measured) =>
        $"{PfForecastDef}. VRAM needs about {N1(need)} GB ({(measured ? "measured last run" : "estimated from the model file")}), {N1(free)} GB free now" +
        (need > free ? " – it may not fit, or spill into shared RAM." : ".");
    public static string PfRamForecastTip(double need, double free) =>
        $"needs = highest RAM use seen (with child processes) in earlier runs; free = free RAM right now. RAM needs about {N1(need)} GB, {N1(free)} GB free now" +
        (need > free ? " – it may not fit." : ".");
    // Warnung vor dem Start, wenn der gemerkte RAM-Bedarf größer ist als der freie RAM (+ 1 GB Puffer): nur eine Warnung
    public static string RamNeedWarn(double need, double free) =>
        $"Needs about {N1(need)} GB RAM (highest seen in an earlier run, with child processes), {N1(free)} GB free.";
    public static string HistRam(double gb) => $"{N1(gb)} GB RAM";
    // Proxy-Panel (U9)
    public const string PxTitle = "Stykker-Proxy", PxOn = "on", PxOff = "off", PxCopy = "Copy address", PxCopied = "Copied";
    public const string PxDefaultRule = "Requests for \"stykker\", \"claude-stykker\" or an unknown model go here.";
    public const string PxDefault = "Default model", PxDefaultTip = "Requests without a known model name, and those for \"stykker\" or \"claude-stykker\", go to this model.",
        PxLan = "Reachable in the network", PxLanOn = "LAN", PxLanOff = "this PC only";
    // Reiter des Proxy-Dialogs (Sources heißt wie der Abschnitt PxSources)
    public const string PxTabGeneral = "General", PxTabRouting = "Routing", PxTabTests = "Tests", PxStartTest = "Start test";
    // Zeile „Routed“ der Proxy-Karte: Zähler seit Serverstart je Weg
    public const string PxRouted = "Routed", PxRoutedTip = "Requests since the server started, by route. auto: safety check of Claude Code, image: request with an image, cloud: sent to a cloud provider. A safety check sent to the cloud counts twice.";
    public static string PxRoutedText(int auto, int image, int cloud) =>
        $"{ReqRouteAuto} {auto.ToString(Inv)} · {ReqRouteImage} {image.ToString(Inv)} · {ReqCloud} {cloud.ToString(Inv)}";
    public const string PxSources = "Sources", PxThisPc = "This PC", PxMachines = "Other Stykker machines", PxCloud = "Cloud providers";
    public static string PxModels(int n) => n == 1 ? "1 model" : $"{n} models";
    public const string PxAdd = "Add", PxCancel = "Cancel", PxSetKey = "Set key", PxRemove = "Remove", PxKeyStored = "key stored", PxKeyMissing = "no key";
    public const string PxReachable = "reachable", PxUnreachable = "not reachable", PxNoMachines = "none attached", PxNoCloud = "none added";
    public static string PxModelList(int n) => $"{n} models under /v1/models";
    public const string PxRunning = "running", PxStopped = "stopped";
    // Proxy-Karte (nur Information) und Proxy-Dialog (alles Bedienbare)
    public const string PxSettings = "Settings", PxOpenDialog = "Open the Stykker-Proxy settings", PxSwitch = "Run the Stykker-Proxy",
        PxTarget = "Target", PxClassifier = "Safety check model";
    public static string PxSourceCounts(int machines, int cloud) =>
        (machines == 1 ? "1 machine" : $"{machines} machines") + " · " + (cloud == 1 ? "1 cloud provider" : $"{cloud} cloud providers");
    // Claude Desktop als Client des Proxys (3P-Konfiguration der App, Schalter neben dem Proxy)
    public const string ClaudeTitle = "Claude Desktop via the Stykker-Proxy";
    public const string ClaudeOffHint = "Point Claude Desktop at the Stykker-Proxy. The app reads its configuration at start, so restart it afterwards.";
    public const string ClaudeOnHint = "Claude Desktop does not talk to Anthropic directly (the Stykker-Proxy or another gateway) – click to switch back to Anthropic.";
    public const string ClaudeUnsupported = "Only available on Windows with Claude Desktop installed";
    public static string ClaudeEnabled(string url) => $"Claude Desktop → {url}";
    public const string ClaudeDisabled = "Claude Desktop back on Anthropic";
    public static string ClaudeFailed(string message) => $"Claude Desktop could not be switched: {message}";
    public static string ClaudeAsk(int n) => n == 1
        ? "Claude Desktop is running. Close it so the change takes effect?"
        : $"{n} Claude Desktop processes are running. Close them so the change takes effect?";
    public const string ClaudeCloseNow = "Close now", ClaudeLater = "Later";
    public static string ClaudeClosed(int n) => n == 1 ? "Claude Desktop closed" : $"{n} Claude Desktop processes closed";
    public const string ClaudeNoneClosed = "No running Claude Desktop found";
    public const string ClaudeCloseFailed = "Claude Desktop could not be closed";
    // Letzte Anfragen (U7)
    public const string ReqModel = "model", ReqHost = "host", ReqTime = "time", ReqPrompt = "prompt t/s", ReqTokens = "tok";
    public const string ReqTools = "tools", ReqThink = "think", ReqResult = "result", ReqAgo = "ago";
    public const string ReqSpeedScale = "tokens/s colour: slow to fast", ReqClientUnknown = "client unknown";
    public const string ReqNoProxy = "only known for requests through the Stykker-Proxy";
    public static string ReqToolsTip(int n) => n == 1 ? "1 tool call" : $"{n} tool calls";
    public static string ReqThinkTip(int n) => n == 0 ? "no thinking tokens" : $"{n:N0} thinking tokens";
    // Spalte „cache“: wie viel des Prompts aus dem Prompt-Cache kam (Wiederverwendung spart die Lesezeit)
    public const string ReqCache = "cache", ReqCacheNone = "whole prompt read, nothing reused", ReqCacheUnknown = "not known for this request";
    public const string ReqCacheEstimated = "estimated from Strata's progress lines";
    public static string ReqCacheTip(int reused, int read) => reused < 0 ? ReqCacheUnknown : reused == 0 ? ReqCacheNone
        : $"{Math.Round(100.0 * reused / Math.Max(1, reused + read))}% of the prompt reused: {reused:N0} tokens, {read:N0} read";
    // Lesephase in der Kurve der Serverkarte (Tooltip des farbigen Abschnitts)
    public static string ReadPhaseTip(int tokens, double seconds, int reused) =>
        reused < 0 ? $"read {tokens:N0} tokens in {seconds:0.0} s" : $"read {tokens:N0} tokens in {seconds:0.0} s ({reused:N0} reused)";
    public static string ReqResultText(string r) => r switch
    {
        "full" => "stopped at the length or context limit", "abort" => "cancelled by the client", "err" => "error answer", _ => "done",
    };
    // Weg der Anfrage (ProxyRoutes): Etikett neben dem Modellnamen, Host einer Cloud-Anfrage
    public const string ReqRouteAuto = "auto", ReqRouteImage = "image", ReqCloud = "cloud";
    public const string ReqRouteAutoTip = "Claude Code's safety check (auto mode)", ReqRouteImageTip = "request with an image";
    // History (U8)
    public const string HistFilter = "Filter", HistAll = "All", HistRunning = "running", HistCrashed = "crashed";
    public const string HistToday = "Today", HistYesterday = "Yesterday", HistOlder = "Older";
    public const string HistEmptyTitle = "No runs yet", HistEmptyHint = "Every llama-server you start – here, in a terminal or by a script – appears here with its settings and speed.";
    public const string HistNoMatch = "Nothing matches", HistNoMatchHint = "Clear the search or pick All.";
    public const string HistTpsTip = "Average t/s while generating / peak", HistTokensTip = "Tokens generated in the last run";
    public static string HistRunTip(double avg, double total) => $"Average run {Fmt(avg)} · all runs {Fmt(total)}";
    public static string HistForgotten(string name) => $"Forgot \"{name}\"";
    public const string ToastUndo = "Undo";
    public static string HistEndText(string end, DateTime? at) => end switch
    {
        "live" => "running now",
        "clean" => "stopped by StykkerLLM" + At(at),
        "crashed" => "crashed" + At(at),
        "outside" => "ended outside StykkerLLM (closed or killed)" + At(at),
        "lost" => "ended unexpectedly – cause unknown, see the log" + At(at),
        _ => "end not recorded",
    };
    private static string At(DateTime? t) => t is DateTime d ? $" · {d:g}" : "";
    private static string Fmt(double sec) => sec < 60 ? $"{(int)sec} s" : sec < 3600 ? $"{(int)(sec / 60)} min" : $"{sec / 3600:0.#} h";
    // Befehlsfenster und Rahmen (U10)
    public const string CmdTitle = "Commands", CmdSearch = "Search or run …", CmdPlaceholder = "Page, profile, server or action …", CmdNone = "Nothing found";
    public const string CmdPage = "page", CmdAction = "action", CmdProfile = "profile", CmdServer = "server";
    public const string CmdProxyOn = "Turn the proxy on", CmdProxyOff = "Turn the proxy off";
    public static string CmdTheme(string t) => $"Theme: {t}";
    public static string CmdStart(string name) => $"Start {name}";
    public static string CmdStop(string name) => $"Stop {name}";
    public const string LostLogTail = "last log lines";
    public static string CardSlower(int pct) => $"{pct} % slower than this server's usual average – another program on the GPU, a hotter card or a bigger context?";
    public const string ThemeHint = "System follows the light or dark setting of this device: light → Spacepunk Titan, dark → Dark.";
    public static string HwMemTip(int modules, double totalGb, int channels) =>
        $"{modules} module(s), {N1(totalGb)} GB. Bandwidth is theoretical: speed × 8 bytes × {channels} channel(s) (channels estimated from the modules).";
    // Nach der Endprüfung (Feature-Bericht)
    public static string CardCtxFull(int slots) => slots == 1 ? "ctx full" : $"ctx full ×{slots}";
    public const string PfStartFailed = "start failed", PfCancelStart = "Cancel the start";
    public static string PfStartingFor(int sec) => $"starting … {sec} s";
    public const string PfRestartTurnOn = "Restart after a crash: turn on", PfRestartTurnOff = "Restart after a crash: turn off";
    public const string PxPort = "Port", PxPortTip = "Port of the proxy on this PC (1024–65535). Clients then use the new address.";
    public const string PxPortInvalid = "Enter a port from 1024 to 65535.";
    // Rückfragen im Proxy-Dialog: LAN einschalten, eine Quelle entfernen (beim Anbieter mit dem gespeicherten Schlüssel)
    public const string PxLanConfirm = "Anyone in your network can then use the models through this proxy, without a code.",
        PxLanConfirmYes = "Make reachable", PxRemoveConfirmYes = "Remove";
    public static string PxRemoveMachineAsk(string name) => $"Remove {name}?";
    public static string PxRemoveProviderAsk(string name) => $"Remove {name} and its stored key?";
    // Reiter Tests: Umschalter zwischen den beiden Modelltests
    public const string PxTestsSafety = "Safety check", PxTestsImages = "Images";
    // Markierung in den Auswahllisten (Routing): das Modell hat den passenden Test bestanden
    public const string PxPassedMark = " ✓";
    public const string CmdHistory = "history";
    public static string CmdDetails(string name) => $"Details: {name}";
    public static string CmdRecord(string name) => $"Record {name}";
    public static string CmdRecordStop(string name) => $"Stop recording {name}";
    public static string CmdSave(string name) => $"Save {name} as profile";
    public static string CmdStartAgain(string name) => $"Start again: {name}";
    public const string NoticeDismissed = "Notice hidden";
    public const string HostRemoveTitle = "Remove host";
    public static string HostRemoveConfirm(string name) => $"Remove the host \"{name}\"? It has to be paired again with a new code.";
    // Kurzwort unter der Slot-Nummer (die Kachel ist 38 px breit, ein Tooltip fehlt am Handy)
    public static string SlotShort(string state) => state switch
    {
        "gen" => "write", "read" => "read", "load" => "load", "off" => "off", _ => "idle",
    };
    public static string StateText(string state) => state switch
    {
        "gen" => CardStateGen, "read" => CardStateRead, "load" => CardStateLoad, "off" => CardStateOff, _ => CardStateIdle,
    };
}
