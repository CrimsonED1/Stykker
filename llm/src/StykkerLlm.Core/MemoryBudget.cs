namespace StykkerLlm.Core;

// Speicher- und Kontextbilanz eines laufenden llama.cpp-Servers (UI-Top-10, Platz 2): woraus sein VRAM besteht
// (Gewichte, KV-Cache, Puffer) und wie viel Kontext zusätzlich in den freien Grafikspeicher passen würde.
// Gewichte: aus dem Ladelog (Modellpuffer auf Grafikgeräten), sonst aus dem GGUF-Kopf geschätzt.
// KV-Cache: aus dem GGUF-Kopf für den eingestellten Gesamtkontext (VramEstimate, nur der GPU-Anteil bei -ngl < alle).
// Puffer: der Rest bis zum gemessenen VRAM des Prozesses, ohne Messung der pauschale Compute-Puffer.
// Measured = der VRAM des Prozesses ist gemessen (sonst ist die Summe eine Schätzung).
public sealed record MemBudget(double WeightsGb, double KvGb, double BufGb, double TotalGb, bool Measured, int? ExtraCtx, bool AtModelMax)
{
    // Anteile in Prozent der Summe für die Leiste (zusammen 100, ganzzahlig)
    public (int Weights, int Kv, int Buf) Percents
    {
        get
        {
            double sum = WeightsGb + KvGb + BufGb;
            if (sum <= 0) return (0, 0, 0);
            int w = (int)Math.Round(WeightsGb / sum * 100), k = (int)Math.Round(KvGb / sum * 100);
            return (w, k, Math.Max(0, 100 - w - k));
        }
    }

    // „weights 4.2 · kv 1.1 · buf 0.6 G“
    public string Text => Strings.MemBudgetText(WeightsGb, KvGb, BufGb);

    // „+12k ctx would fit“, „no headroom“, „model max ctx“; null = unbekannt (kein freier VRAM gemeldet oder GGUF fehlt)
    public string? Headroom => ExtraCtx switch
    {
        null => null,
        0 when AtModelMax => Strings.MemAtModelMax,
        < ContextFit.Step => Strings.MemNoHeadroom,
        int n => Strings.MemCtxWouldFit(SlotContextFill.K(n)),
    };
}

public static class MemoryBudget
{
    private const double GiB = 1024.0 * 1024 * 1024;

    // ctxTotal: Kontext aller Slots zusammen (n_ctx); vramGb: gemessener VRAM des Prozesses; freeGpuGb: jetzt frei auf der GPU.
    // null, wenn weder Puffer noch GGUF etwas über die Gewichte sagen.
    public static MemBudget? Of(GgufInfo? g, LlamaServerArgs? args, IReadOnlyList<ModelBuffer> buffers, int ctxTotal,
        double? vramGb, double? freeGpuGb)
    {
        double deviceGb = buffers.Where(b => !b.Host).Sum(b => b.Gb);
        VramEstimateResult? est = g is { FileSize: > 0 } ? VramEstimate.Estimate(g, Math.Max(0, ctxTotal), args?.CacheTypeK, args?.CacheTypeV, args?.Ngl) : null;
        if (deviceGb <= 0 && est == null) return null;

        double weights = deviceGb > 0 ? deviceGb : est!.ModelGb;
        double kv = est?.KvCacheGb ?? 0;
        if (g?.BlockCount is int layers and > 0 && args?.Ngl is int ngl && ngl < layers + 1)
            kv *= Math.Clamp((double)ngl / (layers + 1), 0, 1);   // KV der Schichten auf der CPU liegt im RAM

        bool measured = vramGb is > 0;
        double buf = measured ? Math.Max(0, vramGb!.Value - weights - kv) : VramEstimate.ComputeBufferGb;
        double total = measured ? Math.Max(vramGb!.Value, weights + kv) : weights + kv + buf;

        int? extra = null;
        bool atMax = false;
        if (g != null && freeGpuGb is double free && ContextFit.KvBytesPerToken(g, args?.CacheTypeK, args?.CacheTypeV) is double perToken and > 0)
        {
            double tokens = Math.Max(0, free) * GiB / perToken;
            if (g.ContextLength is > 0 and var max)
            {
                double left = Math.Max(0, max - ctxTotal);
                if (tokens >= left) { tokens = left; atMax = true; }
            }
            extra = (int)(Math.Floor(Math.Min(tokens, 10_000_000) / ContextFit.Step) * ContextFit.Step);
        }
        return new MemBudget(weights, kv, buf, total, measured, extra, atMax);
    }
}

// Ein Slot als Kontextbalken (Platz 2, ersetzt die Slot-Kacheln): Prompt aus dem Cache (schraffiert), neu gelesener Prompt,
// erzeugt, frei (Kontur); rechts „3.1k / 8k“; „near limit“ ab derselben Schwelle wie überall (CtxPressure.NearlyFull).
// Cached = -1: der Server meldet keinen Cache-Anteil, dann zählt der ganze Prompt als gelesen.
public sealed record SlotBar(int CachedPct, int PromptPct, int GenPct, string Text, bool NearLimit, bool Known)
{
    public int FreePct => Math.Max(0, 100 - CachedPct - PromptPct - GenPct);

    public static SlotBar Of(int ctxUsed, int ctxMax, int generated, int cached, bool busy)
    {
        if (ctxMax <= 0) return new SlotBar(0, 0, 0, "–", false, false);
        int used = Math.Clamp(ctxUsed, 0, ctxMax);
        int gen = Math.Clamp(generated, 0, used);
        int prompt = used - gen;
        int fromCache = cached >= 0 ? Math.Min(cached, prompt) : 0;
        int c = Pct(fromCache, ctxMax), g = Pct(gen, ctxMax);
        int p = Math.Max(0, Pct(used, ctxMax) - c - g);
        bool near = busy && (double)used / ctxMax >= CtxPressure.NearlyFull;
        return new SlotBar(c, p, g, $"{SlotContextFill.K(used)} / {SlotContextFill.K(ctxMax)}", near, true);
    }

    public string Tip(int id) => Strings.SlotBarTip(id, CachedPct, PromptPct, GenPct, Text) + (NearLimit ? " · " + Strings.CtxAlmostFull : "");

    private static int Pct(long n, long of) => (int)Math.Clamp(Math.Round(n * 100.0 / of, MidpointRounding.AwayFromZero), 0, 100);
}
