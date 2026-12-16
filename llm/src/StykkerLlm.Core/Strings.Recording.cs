namespace StykkerLlm.Core;

// Texte der Aufnahme-Detailseite, der Abschnitte und der Engpass-Einschätzung (English, wie alle Oberflächentexte)
public static partial class Strings
{
    private static string P(double v) => v < 0 ? "–" : v.ToString("0", Inv) + " %";
    private static string G(double v) => v.ToString("0.0", Inv);

    public const string BottleneckIdle = "Idle: no tokens generated in this segment";
    public static string BottleneckGpu(double gpu, double srvCpu) => $"GPU-bound: GPU avg {P(gpu)}, server CPU avg {P(srvCpu)}";
    public static string BottleneckCpu(double gpu, double srvCpu, double sysCpu) => $"CPU-bound: GPU avg {P(gpu)}, server CPU avg {P(srvCpu)}, system CPU avg {P(sysCpu)}";
    public static string BottleneckRam(double ram, double total, double gpu) => $"RAM-bound: system RAM {G(ram)} of {G(total)} GB, GPU avg {P(gpu)}";
    public static string BottleneckMixed(double gpu, double srvCpu) => $"No clear limit: GPU avg {P(gpu)}, server CPU avg {P(srvCpu)}";
    public static string BottleneckNoGpu(double srvCpu) => $"No GPU values: server CPU avg {P(srvCpu)}";
    public static string NoteRamFull(double ram, double total) => $"System RAM nearly full: {G(ram)} of {G(total)} GB";
    public static string NoteVramFull(double vram, double total) => $"VRAM nearly full: {G(vram)} of {G(total)} GB";
    public static string NotePcieHost(int genMax, int widthMax, int gpuMax) =>
        $"PCIe limited by the board or slot: Gen {genMax}{(widthMax > 0 ? " x" + widthMax : "")}, the GPU supports Gen {gpuMax}";
    public static string NotePcieBelowMax(int gen, int width, int genMax) => $"PCIe ran at Gen {gen}{(width > 0 ? " x" + width : "")} under load, Gen {genMax} is possible";
    public static string NotePcieNarrow(int width, int widthMax) => $"PCIe link is x{width}, x{widthMax} is possible";

    public const string RecDetailTitle = "Recording", RecSegmentsTitle = "Segments", RecMarksTitle = "Marks", RecChartsTitle = "Over time",
        RecRequestsTitle = "Requests", RecOpen = "Open", RecBack = "All recordings", RecNotFound = "This recording was not found. It may have been deleted.",
        RecColModel = "Model file", RecColPort = "Port", RecColFrom = "From", RecColTo = "To", RecColDuration = "Duration", RecColTps = "Avg t/s",
        RecColGpu = "GPU avg", RecColSrvCpu = "Server CPU", RecColPcie = "PCIe", RecColAssessment = "Assessment", RecColMark = "Mark",
        RecSegmentsNone = "No segments: no server was seen during this recording.",
        RecEstimated = "estimated", RecEstimatedTip = "Clients talked to the server directly (not through the proxy) and there is no server log: requests, tokens and time to first token are estimated from /slots and /metrics, to about one second.",
        RecChartHint = "Shaded bands are segments (one model on one server), dashed lines are marks. Hover for details.",
        RecRunningNow = "still running", RecMarksNone = "No marks. Scripts add them with the action record.mark.",
        RecColSegments = "Segments";

    // Diagramme der Detailseite
    public const string ChartTps = "Tokens/s", ChartGpuUtil = "GPU load", ChartGpuPower = "GPU power", ChartCpu = "CPU", ChartRam = "RAM",
        ChartVram = "VRAM", ChartCtx = "Context used", ChartPcie = "PCIe throughput", ChartClock = "GPU clock",
        SeriesSystem = "System", SeriesGpu = "GPU", SeriesRx = "to GPU (RX)", SeriesTx = "from GPU (TX)", SeriesMemUtil = "memory controller";

    public static string RecSegmentTip(string model, int port, string from, string to) => $"{model} on port {port}, {from}–{to}";

    // Auto-Aufnahme (Einstellungen)
    public const string AutoRecordLabel = "Record automatically when a server generates tokens",
        AutoRecordHint = "Starts a recording of all servers as soon as one generates tokens, and stops it after 10 minutes without work. A recording started by hand or by a script is left alone.";
    public const string RecordingAutoStarted = "A server is generating tokens: recording all servers.";
}
