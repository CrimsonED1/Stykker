namespace StykkerLlm.Core;

// Texte der UI-Top-10 (Speicherbilanz, Startrechner, Fehlstart, Neustart, Startsequenz, Befund, Live-Anfragen, Benchmark-Urteil)
public static partial class Strings
{
    // ── Platz 2: Speicher- und Kontextbilanz ──
    public static string MemBudgetText(double w, double kv, double buf) => $"weights {N1(w)} · kv {N1(kv)} · buf {N1(buf)} G";
    public const string MemAtModelMax = "model max ctx", MemNoHeadroom = "no headroom";
    public static string MemCtxWouldFit(string k) => $"+{k} ctx would fit";
    public static string MemBudgetTip(double total, bool measured) =>
        (measured ? $"{N1(total)} GB VRAM measured" : $"about {N1(total)} GB VRAM (estimate)")
        + ": weights from the load log (else the GGUF header), KV cache estimated for the set context, buffers = the rest";
    public const string MemHeadroomTip = "More context that would fit into the VRAM free now (KV cache per token from the GGUF header)";
    public const string MemWeights = "weights", MemKv = "KV cache", MemBuf = "buffers";
    public static string SlotBarTip(int id, int cached, int prompt, int gen, string text) =>
        $"Slot {id}: {text} · prompt from cache {cached} % · prompt read {prompt} % · generated {gen} %";
    public const string SlotNearLimit = "near limit", SlotWord = "slot";

    // ── Platz 9: Kurve der Serverkarte ──
    public static string ChartAvg(double v) => $"avg {N1(v)}";
    public static string ChartAgoSec(int s) => $"−{s} s";
    public const string ChartPeakTip = "Highest t/s in the visible time", ChartAvgTip = "Average t/s while generating", ChartLane = "Requests";
    public static string ChartReqTip(string client, int prompt, int gen, double tps, double sec, ReqStatus st) =>
        (client.Length > 0 ? client + " · " : "")
        + string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{prompt:N0} prompt · {gen:N0} generated · {N1(tps)} t/s · {N1(sec)} s")
        + (st == ReqStatus.Done ? "" : st == ReqStatus.Cancelled ? " · cancelled" : " · cut off");
    public static string ChartReqRunning(int slot, double sec) => $"Running on slot {slot} for {sec:0} s";

    // ── Platz 1: Passt-Rechner im Start-Dialog ──
    public const string FitTitle = "Start with…", FitBtn = "Start with…", FitTip = "Start with other context, GPU layers or KV cache type and see first what fits";
    public static string FitLeft(double gb) => $"Fits, {N1(gb)} GB left";
    public static string FitOver(double gb) => $"Over by {N1(gb)} GB";
    public static string FitNeeds(double gb) => $"about {N1(gb)} GB VRAM";
    public static string FitFreeNow(double gb) => $"free now {N1(gb)} G";
    public const string FitEstimate = "Estimate from the GGUF header; the measured value after a start is more exact.";
    public const string FitCtx = "Context", FitNgl = "GPU layers (-ngl)", FitCpuMoe = "Experts on CPU (--n-cpu-moe)", FitKv = "KV cache type";
    public const string FitMaxCtxBtn = "Max context that fits";
    public static string FitMaxCtxMark(string k) => $"fits up to {k}";
    public const string FitNoGguf = "The GGUF header of the model file could not be read, so nothing can be calculated. The checks below still apply.";
    public const string FitCmd = "Command line", FitStart = "Start", FitSaveStart = "Save to profile and start", FitChecks = "Pre-check";
    public static string FitRam(double gb) => $"RAM on the CPU side about {N1(gb)} G";
    public static string FitGhost(string verdict) => $"With the VRAM free now: {verdict}";
    public const string PfcOk = "ok", PfcWarn = "tight", PfcFail = "blocked", PfcUnknown = "unknown";
    public const string PfcFile = "File", PfcPort = "Port", PfcVram = "VRAM", PfcRam = "RAM";
    public const string PfcFileOk = "Program and model file found", PfcPortOk = "Port is free";
    public const string PfcVramUnknown = "No free VRAM reported", PfcRamUnknown = "No system RAM reported";
    public static string PfcUsePort(int port) => $"Use port {port}";
    public static string PfcRamOk(double need, double free) => $"needs about {N1(need)} GB, {N1(free)} GB free";
    public static string PfcRamTight(double need, double free) => $"needs about {N1(need)} GB on the CPU side, only {N1(free)} GB free";

    // ── Platz 3: Fehlstart und Absturz mit Lösungsknöpfen ──
    public static string CrashAllocFailed(double gb, string cause) => $"Could not get another {N1(gb)} GB. {cause}";
    public static string CrashRetryCtx(string k) => $"Retry with {k} context";
    public static string CrashRetryMoe(int n) => $"Retry with experts on CPU ({n} layers)";
    public static string CrashRetryNgl(int n) => $"Retry with fewer GPU layers ({n})";
    public static string CrashRetryPort(int port) => $"Retry on port {port}";
    public const string CrashRetryTip = "Starts the profile once with this change; the saved profile stays as it is";
    public static string LostMore(int n) => $"+{n} more";
    public const string LostCouldNotStart = "Could not start";

    // ── Platz 5: Restart, Restart with, Swap model ──
    public const string RestartTitle = "Restart", RestartMenu = "Restart or swap model", BtnRestart = "Restart", BtnRestartWith = "Restart with…", BtnSwap = "Swap model…";
    public const string RestartTip = "Stop and start again with the same arguments on the same port (the proxy keeps its target)";
    public const string RestartWithTip = "Restart with another context or number of slots";
    public const string SwapTip = "Load another saved profile on this port: the proxy keeps its target";
    public const string RestartNotOurs = "This server was not started with a known command line, so it cannot be restarted from here.";
    public static string RestartConfirm(string name, string clients) => $"Restart {name}? Running requests are cut off." + (clients.Length > 0 ? " " + clients : "");
    public static string SwapConfirm(string name, string profile) => $"Stop {name} and load {profile} on the same port?";
    public const string RestartStopping = "Stopping", RestartReady = "Ready", RestartLoadingWord = "Loading";
    public static string RestartLoading(int s) => $"Loading · {s} s";
    public static string CardRestartFailed(string? why) => "Restart failed" + (string.IsNullOrEmpty(why) ? "" : ": " + why);
    public const string RestartStopFailed = "could not stop the process", RestartStartFailed = "the new start did not come up", RestartTimeout = "not ready after 10 minutes";
    public static string RestartPortBusy(int port) => $"port {port} is still in use";
    public static string RestartKept(string name) => $"Not restarted. {name} was not stopped.";
    public const string RestartCtx = "Context", RestartSlots = "Slots", RestartGo = "Restart", SwapTo = "Profile", SwapGo = "Swap", SwapNone = "No other saved llama.cpp profile";

    // ── Platz 4: Startsequenz ──
    public const string SeqProcess = "Process", SeqWeights = "Weights", SeqContext = "Context", SeqWarmup = "Warm-up", SeqReady = "Ready";
    public const string SeqNoEta = "first start: no estimate yet", SeqTip = "Start phases read from the server log; the estimate comes from the last start of this profile";
    public static string SeqLeft(int s, int last) => $"about {Core.Fmt.Dur(s)} left · last start {Core.Fmt.Dur(last)}";
    public static string SeqLonger(int last) => $"longer than last time ({Core.Fmt.Dur(last)})";
    public static string SeqElapsed(int s) => $"loading for {Core.Fmt.Dur(s)} · ";
    public static string SeqLongestPart(double s) => $" · longest {Core.Fmt.Dur(s)}";
    public static string SeqLongest(double s) => $"longer than any recent start ({Core.Fmt.Dur(s)})";
    public static string SeqTook(int s) => $"ready in {Core.Fmt.Dur(s)}";
    // Ladezeit nach dem Start: Karte, Profilkachel, Verlauf
    public const string LblLoadTime = "load", RowLoadLast = "Load time, last start", RowLoadLongest = "Load time, longest of the last starts";
    public static string LoadTime(double last, double? longest) =>
        "load " + Core.Fmt.Dur(last) + (longest is double m && Math.Round(m) > Math.Round(last) ? SeqLongestPart(m) : "");
    public static string LoadTimeTip(double last, double? longest) =>
        $"Load time: from process start until the server answers. Last start {Core.Fmt.Dur(last)}, longest of the last {HistoryEntry.MaxReadyTimes} starts {Core.Fmt.Dur(Math.Max(last, longest ?? last))}";

    // ── Platz 10: Save mit Diff, Varianten, Favoriten ──
    public const string KeyFavorite = "Monitor: start (or jump to) favorite profile 1 to 9";
    public const string SaveTitle = "Save profile", SaveChanged = "Changed against", SaveNoChange = "Same arguments as";
    public const string SaveUpdate = "Update profile", SaveAsNew = "Save as new profile", SaveAsVariant = "Save as variant";
    public const string SaveVariantTip = "A variant is grouped under its profile; the suggestion comes from what changed";
    public const string SaveName = "Name", SaveSuggested = "suggested";
    public static string SaveUpdateTip(string name) => $"Write these arguments into {name}";
    public const string FavOn = "Mark as favorite (key 1 to 9 on the Monitor)", FavOff = "Remove from favorites", FavFull = "Nine favorites already";
    public const string FavRow = "Favorites";
    public static string FavTip(int n, string name, bool running) => running ? $"{n}: jump to {name}" : $"{n}: start {name}";
    public static string VariantOfText(string name) => $"variant of {name}";

    // ── Platz 8: Gesundheitsbefund ──
    public const string HealthOk = "OK", HealthWarn = "Check", HealthBad = "Problem", HealthTitle = "Health";
    public static string HealthMore(int n) => $"+{n} more";
    public static string HealthLost(string name, string? cause) => $"{name} stopped" + (string.IsNullOrEmpty(cause) ? "." : $": {cause}");
    public static string HealthSpill(string name, string gb) => $"{name} spills {gb} GB into shared memory, so it runs slower.";
    public static string HealthVramFull(string free, string model) => $"VRAM is full ({free} GB free) and Ollama keeps {model} loaded.";
    public static string HealthPaging(string name) => $"{name} reads its model from disk while it generates (paging).";
    public static string HealthCtx(string name, int slot, int pct) => $"{name} slot {slot}: context {pct} % full, the server will cut the prompt or the answer.";
    public static string HealthSlower(string name, int pct) => $"{name} is {pct} % slower than usual.";
    public static string HealthAllGood(int servers, string? free) => $"All good: {servers} server{(servers == 1 ? "" : "s")} online" + (free != null ? $", {free} GB VRAM free." : ".");
    public static string HealthUnload(string gb) => $"Unload Ollama ({gb} GB)";

    // ── Platz 6: laufende Anfragen, Wasserfall, Ergebniswort ──
    public const string LiveTitle = "Live", LiveNone = "No request running right now.";
    public const string LiveWaiting = "waiting", LiveThinking = "thinking", LiveAnswering = "answering", LiveTool = "tool";
    public const string LiveTip = "Phases of the running request (dashed = thinking, full = answering, box = tool call, frame = waiting)";
    public static string LiveTokens(int n) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{n:N0} tok");
    public const string ResOk = "ok", ResCancelled = "cancelled", ResCtxFull = "ctx full", ResTimeout = "timeout", ResError = "error";
    public const string ReqClientCol = "Client", FallTitle = "Waterfall", FallNone = "No speeds for this request, so no waterfall.";
    public static string FallWait(string s) => $"wait {s}";
    public static string FallPrompt(string s, int tokens) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"prompt {s} ({tokens:N0} tokens)");
    public static string FallGen(string s, int tokens) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"generate {s} ({tokens:N0} tokens)");
    public static string FallReused(int reused, int read) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{reused:N0} of {read:N0} prompt tokens reused");

    // ── Platz 7: Benchmark-Urteil ──
    public const string VerdictFast = "Fast enough for chat.", VerdictUsable = "Usable for chat, slow for long answers.", VerdictSlow = "Too slow for chat.";
    public static string VerdictPrompt(string tps) => $"prompt {tps} t/s";
    public static string VerdictLimitCtx(string from, string to) => $"limit: long context ({from} → {to} t/s)";
    public const string VerdictLimitPrompt = "limit: reading the prompt";
    public const string VerdictTip = "Median of the single-request tests; the limit is named only when the results show it";
    public const string BenchGen = "gen", BenchPrompt = "prompt", BenchDeltaTip = "Average change against the previous run of the same setup (gen = writing, prompt = reading)";
    public static string BenchSince(string gen, string prompt) => $"Since last edit: {gen}, {prompt}";
    public const string BenchSinceTip = "Latest benchmark after the last change of the arguments against the latest one before";
    public const string BenchCells = "Context sizes";

    // ── Platz 11: Verbindung an der Raute ──
    public const string ConnOff = "disconnected", ConnOnTip = "Bright = connected to StykkerLLM; dimmed with \"disconnected\" = the connection is lost";

    // ── Platz 13: Startkarte für den leeren Zustand ──
    public const string EmptyStartTitle = "Nothing running yet", StartHint = "Three ways to get a model on this page:";
    public const string StartFile = "Start a model from a file", StartFileHint = "A GGUF from your models folder; the fit calculator picks context and layers.";
    public const string StartFileBtn = "Start…", StartFileNone = "No GGUF found yet: set the models folder below.", StartFileNoProgram = "llama-server not found: set its path below.";
    public const string StartFileTip = "Saves a profile for this file and opens the fit calculator";
    public const string StartConnect = "Connect Ollama, LM Studio or vLLM", StartConnectHint = "Running elsewhere or on another port? Add it by address.", StartConnectBtn = "Add server";
    public const string StartAlready = "I already started one", StartAlreadyHint = "llama-server, Ollama and LM Studio on this PC show up by themselves.";
    public static string StartLooking(int s) => $"Looking for servers … last check {s} s ago";
    public static string SetupTitle(int n, int of) => $"Setup {n} of {of} ready";
    public const string SetupReady = "ready", SetupMissing = "missing", SetupDismiss = "Dismiss";
    public const string SetupGpu = "GPU", SetupGpuNone = "no GPU readings", SetupGpuBtn = "GPU page";
    public const string SetupLlama = "llama-server", SetupLlamaNone = "not found (path or PATH)", SetupSetPath = "Set path";
    public const string SetupModels = "Models folder", SetupModelsNone = "no GGUF found", SetupModelsLooking = "looking …", SetupSetFolder = "Set folder";
    public static string SetupModelsFound(int n) => $"{n} GGUF file{(n == 1 ? "" : "s")}";
    public const string SetupProxy = "Proxy", SetupProxyOn = "running", SetupProxyOff = "off", SetupProxyBtn = "Settings";
    public const string SetupPhone = "Phone", SetupPhoneOn = "a device is paired", SetupPhoneOff = "no device paired", SetupPhoneBtn = "Pair";
}
