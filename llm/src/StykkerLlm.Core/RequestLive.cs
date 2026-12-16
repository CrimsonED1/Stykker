using System.Globalization;

namespace StykkerLlm.Core;

// Laufende Anfragen und Wasserfall (UI-Top-10, Platz 6): Phasenband einer laufenden Anfrage, Wasserfall einer fertigen Zeile
// (wait, prompt mit wiederverwendetem Anteil, generate) und das Ergebniswort. Reine Rechnung.
public sealed record BandPart(ProxyLivePhase Phase, double Left, double Width, string? Tool, double Seconds);

public sealed record FallPart(string Kind, double Left, double Width, double Seconds, string Text);

public static class RequestLive
{
    // Phasen von Started bis now in Prozent der bisherigen Dauer; die laufende Phase zuletzt
    public static List<BandPart> Band(ProxyLiveRequest r, DateTime now)
    {
        double total = Math.Max(0.001, (now - r.Started).TotalSeconds);
        var segs = (r.Past ?? Array.Empty<LiveSegment>()).Append(new LiveSegment(r.Phase, r.PhaseSince, now, r.Tool));
        var list = new List<BandPart>();
        foreach (var s in segs)
        {
            double from = Math.Clamp((s.From - r.Started).TotalSeconds, 0, total), to = Math.Clamp((s.To - r.Started).TotalSeconds, 0, total);
            if (to <= from) continue;
            list.Add(new BandPart(s.Phase, from / total * 100, (to - from) / total * 100, s.Tool, to - from));
        }
        // Lücke am Anfang (vor der ersten bekannten Phase) = warten
        if (list.Count == 0 || list[0].Left > 0.5)
            list.Insert(0, new BandPart(ProxyLivePhase.Waiting, 0, list.Count == 0 ? 100 : list[0].Left, null, (list.Count == 0 ? 100 : list[0].Left) * total / 100));
        return list;
    }

    public static string PhaseWord(ProxyLivePhase p) => p switch
    {
        ProxyLivePhase.Waiting => Strings.LiveWaiting, ProxyLivePhase.Thinking => Strings.LiveThinking,
        ProxyLivePhase.Answering => Strings.LiveAnswering, _ => Strings.LiveTool,
    };

    private static string S(double s) => s < 10 ? s.ToString("0.0", CultureInfo.InvariantCulture) + " s" : s.ToString("0", CultureInfo.InvariantCulture) + " s";

    // Wasserfall einer fertigen Anfrage: prompt = gelesene (nicht wiederverwendete) Token / Prompt-t/s, generate = Token / t/s,
    // wait = der Rest der Gesamtdauer davor. Ohne Geschwindigkeiten keine Teile (die Zeile zeigt dann „–“).
    public static List<FallPart> Waterfall(RequestRow r)
    {
        var list = new List<FallPart>();
        double total = r.Seconds;
        if (total <= 0) return list;
        int fresh = r.PromptReused > 0 ? Math.Max(0, r.PromptRead - r.PromptReused) : r.PromptRead;
        double prompt = r.PromptTps > 0 && fresh > 0 ? fresh / r.PromptTps : 0;
        double gen = r.GenTps > 0 && r.GenTokens > 0 ? r.GenTokens / r.GenTps : 0;
        if (prompt + gen <= 0) return list;
        if (prompt + gen > total) { double k = total / (prompt + gen); prompt *= k; gen *= k; }
        double wait = Math.Max(0, total - prompt - gen);
        double x = 0;
        void Add(string kind, double sec, string text) { if (sec <= 0) return; list.Add(new FallPart(kind, x / total * 100, sec / total * 100, sec, text)); x += sec; }
        Add("wait", wait, Strings.FallWait(S(wait)));
        if (r.PromptReused > 0 && r.PromptRead > 0)
            list.Add(new FallPart("reused", x / total * 100, 0, 0, Strings.FallReused(r.PromptReused, r.PromptRead)));
        Add("prompt", prompt, Strings.FallPrompt(S(prompt), fresh));
        Add("gen", gen, Strings.FallGen(S(gen), r.GenTokens));
        return list;
    }

    // Ergebniswort der Zeile: ok, cancelled, ctx full, timeout, error
    public static string ResultWord(RequestRow r) =>
        r.HttpStatus is 408 or 504 ? Strings.ResTimeout
        : r.Result switch { "full" => Strings.ResCtxFull, "abort" => Strings.ResCancelled, "err" => Strings.ResError, _ => Strings.ResOk };
}
