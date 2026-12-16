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
        (client.Length > 0 ? client + " · " : "") + $"{prompt:N0} prompt · {gen:N0} generated · {N1(tps)} t/s · {N1(sec)} s"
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
}
