namespace StykkerLlm.Core;

// Startsequenz (UI-Top-10, Platz 4): in welcher Phase ein frisch gestarteter llama-server steht – aus seinen Logzeilen –
// und wie lange es nach dem letzten Start dieses Profils noch dauert. Reine Rechnung, ohne Prozesse.
public enum StartPhase { Process, Weights, Context, Warmup, Ready }

public sealed record StartView(StartPhase Phase, double Elapsed, double? LastSeconds, double? LongestSeconds = null)
{
    public static readonly StartPhase[] Steps = [StartPhase.Process, StartPhase.Weights, StartPhase.Context, StartPhase.Warmup, StartPhase.Ready];

    // Fortschritt 0–100: aus der Zeit des letzten Starts (höchstens 95, bis „Ready“ wirklich kommt); ohne letzten Start aus der Phase
    public double Pct => Phase == StartPhase.Ready ? 100
        : LastSeconds is double l && l > 0 ? Math.Clamp(Elapsed / l * 100, PhaseFloor, 95)
        : PhaseFloor;

    private double PhaseFloor => (int)Phase * 20.0;

    // „about 12 s left · last start 21 s · longest 53 s“, danach „longer than last time (21 s) · longest 53 s“, nach dem
    // längsten Start „taking longer than ever (53 s)“; ohne letzten Start „first start: no estimate yet“
    public string Eta => Phase == StartPhase.Ready ? Strings.SeqReady
        : LastSeconds is not double l || l <= 0 ? Strings.SeqNoEta
        : Elapsed < l ? Strings.SeqLeft((int)Math.Ceiling(l - Elapsed), (int)Math.Round(l)) + Longest(l)
        : LongestSeconds is double m && Elapsed >= m && Longest(l).Length > 0 ? Strings.SeqLongest(m)
        : Strings.SeqLonger((int)Math.Round(l)) + Longest(l);

    // Der längste Start nur, wenn er sich vom letzten unterscheidet
    private string Longest(double last) =>
        LongestSeconds is double m && Math.Round(m) > Math.Round(last) ? Strings.SeqLongestPart(m) : "";

    public static string Name(StartPhase p) => p switch
    {
        StartPhase.Process => Strings.SeqProcess,
        StartPhase.Weights => Strings.SeqWeights,
        StartPhase.Context => Strings.SeqContext,
        StartPhase.Warmup => Strings.SeqWarmup,
        _ => Strings.SeqReady,
    };
}

public static class StartSequence
{
    // Merkmale der Phasen im llama.cpp-Log (spätere Phase gewinnt)
    private static readonly (StartPhase Phase, string[] Marks)[] Marks =
    [
        (StartPhase.Weights, ["llama_model_loader", "load_tensors", "llm_load_", "loading model"]),
        (StartPhase.Context, ["llama_context", "llama_kv_cache", "llama_new_context", "KV self size"]),
        (StartPhase.Warmup, ["warming up", "warmup"]),
        (StartPhase.Ready, ["all slots are idle", "model loaded"]),
    ];

    public static StartPhase PhaseOf(IEnumerable<string> lines, bool ready)
    {
        if (ready) return StartPhase.Ready;
        var phase = StartPhase.Process;
        foreach (var line in lines)
            foreach (var (p, marks) in Marks)
                if (p > phase && marks.Any(m => line.Contains(m, StringComparison.OrdinalIgnoreCase))) phase = p;
        // „Ready“ nur, wenn der Server es selbst sagt (Slots antworten); die Logzeile allein reicht nicht
        return phase == StartPhase.Ready ? StartPhase.Warmup : phase;
    }

    public static StartView Of(IEnumerable<string> lines, bool ready, double elapsed, double? lastSeconds, double? longestSeconds = null) =>
        new(PhaseOf(lines, ready), Math.Max(0, elapsed), lastSeconds, longestSeconds);

    // Aus dem Log des Starts (letzte 60 Zeilen)
    public static StartView Read(string? log, bool ready, DateTime started, double? lastSeconds, double? longestSeconds = null) =>
        Of(string.IsNullOrEmpty(log) ? Array.Empty<string>() : LogTailReader.Tail(log, 60), ready, (DateTime.Now - started).TotalSeconds, lastSeconds, longestSeconds);
}
