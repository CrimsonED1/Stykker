namespace StykkerLlm.Core;

// Passt-Rechner für den Start-Dialog (UI-Top-10, Platz 1): aus GGUF-Kopf und den Reglern Kontext, GPU-Schichten (-ngl),
// Experten auf der CPU (--n-cpu-moe) und KV-Cache-Typ der VRAM-Bedarf als Stapel (Gewichte, KV-Cache, Puffer) gegen den
// freien Grafikspeicher, der CPU-seitige RAM, der größte Kontext, der passt, und die Kommandozeile mit den Werten.
// Nur Schätzung (VramEstimate): die Oberfläche nennt sie so.
// KvTypeV: Typ der V-Hälfte, wenn das Profil dort einen anderen setzt als bei K; null = wie KvType
public sealed record FitInput(int Ctx, int Ngl, int NCpuMoe, string KvType, string? KvTypeV = null)
{
    public string TypeV => KvTypeV ?? KvType;
}

public sealed record FitResult(double WeightsGb, double KvGb, double BufGb, double CpuRamGb, double? FreeVramGb, double? FreeRamGb, int? MaxCtx)
{
    public double TotalGb => WeightsGb + KvGb + BufGb;
    // Rest bis zum freien VRAM (negativ = zu viel); null ohne Messung
    public double? LeftGb => FreeVramGb is double f ? f - TotalGb : null;
    public bool? Fits => LeftGb is double l ? l >= 0 : null;
    public bool? RamFits => FreeRamGb is double r ? CpuRamGb <= r - 1.0 : null;   // 1 GB für das System, wie ServerLauncher.RamWarning

    // „Fits, 3.1 GB left“ / „Over by 2.4 GB“ / „about 9.3 GB VRAM“
    public string Verdict => LeftGb is double l
        ? (l >= 0 ? Strings.FitLeft(l) : Strings.FitOver(-l))
        : Strings.FitNeeds(TotalGb);

    // Anteile für den Balken: Skala ist das größere von Bedarf und freiem VRAM
    public double Scale => Math.Max(TotalGb, FreeVramGb ?? 0) is var s and > 0 ? s : 1;
    public double Pct(double gb) => Math.Clamp(gb / Scale * 100, 0, 100);
}

public static class FitCalc
{
    public static readonly string[] KvTypes = ["f16", "q8_0", "q5_1", "q4_0"];

    // Kontext als „16k“ (Vielfache von 1024) oder „12.5k“
    public static string CtxText(int n) =>
        n % 1024 == 0 ? (n / 1024).ToString(System.Globalization.CultureInfo.InvariantCulture) + "k"
        : (n / 1024.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "k";

    // Startwerte aus den Argumenten des Profils (ohne -c: Modellmaximum bis 32k, ohne -ngl: alle Schichten)
    public static FitInput From(LlamaServerArgs a, GgufInfo g)
    {
        int layers = g.BlockCount ?? 0;
        int ctx = a.Ctx is > 0 ? a.Ctx.Value : (int)Math.Min(g.ContextLength ?? 4096, 32768);
        int ngl = a.Ngl is int n ? Math.Clamp(n, 0, layers + 1) : layers + 1;
        int cpuMoe = a.CpuMoe ? layers : a.NCpuMoe ?? 0;
        return new FitInput(ctx, ngl, Math.Clamp(cpuMoe, 0, layers), a.CacheTypeK ?? "f16",
            (a.CacheTypeV ?? "f16").Equals(a.CacheTypeK ?? "f16", StringComparison.OrdinalIgnoreCase) ? null : a.CacheTypeV ?? "f16");
    }

    // expertShare: Anteil der Expertengewichte an allen Parametern (ModelAnatomy), 0 bei dichten Modellen
    public static FitResult Of(GgufInfo g, FitInput i, double? freeVramGb, double? freeRamGb, double expertShare = 0)
    {
        int layers = Math.Max(1, g.BlockCount ?? 1);
        var est = VramEstimate.Estimate(g, i.Ctx, i.KvType, i.TypeV, i.Ngl);
        double fileGb = g.FileSize / 1073741824.0;
        // --n-cpu-moe meint die ersten n Schichten, -ngl legt die letzten auf die GPU: die GPU verlassen nur die Experten der
        // Schichten, die sonst dort lägen
        double gpuLayers = Math.Clamp(i.Ngl, 0, layers + 1);
        double movedLayers = Math.Max(0, i.NCpuMoe - (layers + 1 - gpuLayers));
        double moved = expertShare > 0 ? fileGb * expertShare * movedLayers / (layers + 1) : 0;
        double weights = Math.Max(0, est.ModelGb - moved);
        double cpu = VramEstimate.CpuRamGb(g, i.Ctx, i.KvType, i.TypeV, i.Ngl) + moved;
        int? maxCtx = freeVramGb is double f ? MaxCtx(g, i, f, expertShare) : null;
        // Der KV-Cache liegt je Schicht dort, wo die Schicht liegt (wie MaxCtx und CpuRamGb)
        return new FitResult(weights, est.KvCacheGb * gpuLayers / (layers + 1), est.ComputeGb, cpu, freeVramGb, freeRamGb, maxCtx);
    }

    // Größter Kontext (auf 1k abgerundet, höchstens das Modellmaximum), bei dem der Rest der Einstellung passt; 0 = keiner
    public static int MaxCtx(GgufInfo g, FitInput i, double freeVramGb, double expertShare = 0)
    {
        var without = Of(g, i with { Ctx = 0 }, null, null, expertShare);
        double room = freeVramGb - without.WeightsGb - without.BufGb;
        var perToken = ContextFit.KvBytesPerToken(g, i.KvType, i.TypeV);
        if (room <= 0 || perToken is not > 0) return 0;
        int layers = Math.Max(1, g.BlockCount ?? 1);
        double gpuShare = Math.Clamp((double)i.Ngl / (layers + 1), 0, 1);
        if (gpuShare <= 0) return 0;
        double tokens = room * 1073741824.0 / (perToken.Value * gpuShare);
        if (g.ContextLength is > 0 and var max) tokens = Math.Min(tokens, max);
        return (int)(Math.Floor(Math.Min(tokens, 10_000_000) / ContextFit.Step) * ContextFit.Step);
    }

    // Die Argumente des Profils mit den Reglerwerten (-c, -ngl, --n-cpu-moe, -ctk/-ctv); andere Optionen bleiben, wie sie sind.
    // keepNgl: Startwert des Reglers, wenn das Profil -ngl als Wort setzt („auto“, „all“); unverändert bleibt das Wort stehen
    public static List<string> Args(IReadOnlyList<string> args, FitInput i, int? keepNgl = null)
    {
        var a = LlamaServerArgs.WithValue(args, "ctx", i.Ctx.ToString(System.Globalization.CultureInfo.InvariantCulture), "-c");
        if (keepNgl != i.Ngl) a = LlamaServerArgs.WithValue(a, "ngl", i.Ngl.ToString(System.Globalization.CultureInfo.InvariantCulture), "-ngl");
        a = LlamaServerArgs.Without(a, "cpu-moe");
        a = LlamaServerArgs.WithValue(a, "n-cpu-moe", i.NCpuMoe > 0 ? i.NCpuMoe.ToString(System.Globalization.CultureInfo.InvariantCulture) : null, "--n-cpu-moe");
        static string? Kv(string t) => t.Equals("f16", StringComparison.OrdinalIgnoreCase) ? null : t;
        a = LlamaServerArgs.WithValue(a, "ctk", Kv(i.KvType), "-ctk");
        a = LlamaServerArgs.WithValue(a, "ctv", Kv(i.TypeV), "-ctv");
        return a;
    }
}
