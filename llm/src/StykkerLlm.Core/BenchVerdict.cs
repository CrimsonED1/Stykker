using System.Globalization;

namespace StykkerLlm.Core;

// Benchmark-Urteil (UI-Top-10, Platz 7): ein Satz über dem Ergebnis, Delta-Chips gegen den vorigen Lauf und
// „Since last edit“ am Profil. Reine Rechnung über gespeicherte Ergebnisse.
public sealed record BenchDelta(double? GenPct, double? PromptPct)
{
    public bool Any => GenPct != null || PromptPct != null;
    public static string Chip(string what, double? pct) => pct is double p ? $"{what} {p.ToString("+0;−0;0", CultureInfo.InvariantCulture)} %" : $"{what} –";
    public string Text => Strings.BenchSince(Chip(Strings.BenchGen, GenPct), Chip(Strings.BenchPrompt, PromptPct));
}

public static class BenchVerdict
{
    public const double ChatFast = 30, ChatUsable = 12, SlowPrompt = 200, ContextDrop = 0.6;

    private static double Median(IEnumerable<double> v)
    {
        var a = v.Where(x => x > 0).OrderBy(x => x).ToArray();
        return a.Length == 0 ? 0 : a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2;
    }

    private static IEnumerable<BenchStep> Single(BenchResult b) => b.Steps.Where(s => s.Ok && s.Kind is "chat" or "context");

    public static double GenTps(BenchResult b) => Median(Single(b).Select(s => s.GenTps));
    public static double PromptTps(BenchResult b) => Median(b.Steps.Where(s => s.Ok && s.Kind == "context").Select(s => s.PromptTps)) is var c and > 0 ? c : Median(Single(b).Select(s => s.PromptTps));

    // „Fast enough for chat. 38 t/s, prompt 900 t/s, limit: long context (52 → 24 t/s).“ – null ohne gültigen Schritt
    public static string? Sentence(BenchResult b)
    {
        double gen = GenTps(b), prompt = PromptTps(b);
        if (gen <= 0) return null;
        string head = gen >= ChatFast ? Strings.VerdictFast : gen >= ChatUsable ? Strings.VerdictUsable : Strings.VerdictSlow;
        string F(double v) => v.ToString(v >= 100 ? "0" : "0.0", CultureInfo.InvariantCulture);
        var parts = new List<string> { $"{F(gen)} t/s" };
        if (prompt > 0) parts.Add(Strings.VerdictPrompt(F(prompt)));
        var ctx = b.Steps.Where(s => s.Ok && s.Kind == "context" && s.GenTps > 0).OrderBy(s => s.TargetPromptTokens).ToList();
        if (ctx.Count >= 2 && ctx[^1].GenTps < ctx[0].GenTps * ContextDrop)
            parts.Add(Strings.VerdictLimitCtx(F(ctx[0].GenTps), F(ctx[^1].GenTps)));
        else if (prompt is > 0 and < SlowPrompt)
            parts.Add(Strings.VerdictLimitPrompt);
        return $"{head} {string.Join(", ", parts)}.";
    }

    // Mittel der Änderungen je vergleichbarem Schritt (wie die Spalte „vs last“)
    public static BenchDelta? Delta(BenchResult? previous, BenchResult b)
    {
        if (previous == null) return null;
        var ch = b.Steps.Where(s => s.Kind != "tool" && s.Kind != "parallel").Select(s => BenchCompare.Against(previous, s)).OfType<BenchChange>().ToList();
        if (ch.Count == 0) return null;
        double? Avg(IEnumerable<double?> v) { var a = v.OfType<double>().ToList(); return a.Count == 0 ? null : a.Average(); }
        var d = new BenchDelta(Avg(ch.Select(c => c.WritePct)), Avg(ch.Select(c => c.ReadPct)));
        return d.Any ? d : null;
    }

    // „Since last edit“: jüngster Lauf des Profils nach der letzten Änderung der Argumente gegen den jüngsten davor
    public static BenchDelta? SinceEdit(Profile p, IEnumerable<BenchResult> all)
    {
        if (p.ArgsChangedAt is not DateTime at) return null;
        var mine = all.Where(b => !b.Cancelled && (b.ProfileKey == p.Key || (p.PreviousKey != null && b.ProfileKey == p.PreviousKey)
                                                   || (b.ProfileKey.Length == 0 && b.ProfileName == p.Name))).ToList();
        var after = mine.Where(b => b.Started > at).OrderByDescending(b => b.Started).FirstOrDefault();
        var before = mine.Where(b => b.Started < at).OrderByDescending(b => b.Started).FirstOrDefault();
        return after == null || before == null ? null : Delta(before, after);
    }
}
