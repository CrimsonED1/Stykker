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
}
