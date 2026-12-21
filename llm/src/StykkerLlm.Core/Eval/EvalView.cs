using System.Globalization;

namespace StykkerLlm.Core.Eval;

// Anzeige-Logik der Ergebnisseite (/results): Ränge mit Gleichstand, Farbstufen und die Punkte der Diagramme
// „Note je Modell mit Fehlerbalken“ und „Note gegen Minuten je Aufgabe“. Die Seite rechnet nichts selbst.
public static class EvalView
{
    // Steht überall derselbe Rechner, sagt eine eigene Spalte nichts: sein Name (für die Zeile über der Tabelle), sonst null
    public static string? OnlyMachine(IEnumerable<string> machines) =>
        machines.Distinct().Take(2).ToList() is [{ Length: > 0 } one] ? one : null;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // Farbstufe einer Note (CSS-Klassen good/warn/bad wie bisher in der Rangliste)
    public static string Tone(double percent) => percent >= 90 ? "good" : percent >= 70 ? "warn" : "bad";

    // Ränge: Ist ein Modell nicht belastbar schlechter als das darüber (beide mit Standardfehler), teilt es dessen Rang
    public static int[] Ranks(IReadOnlyList<EvalRankRow> rows)
    {
        var r = new int[rows.Count];
        for (int i = 0; i < rows.Count; i++)
            r[i] = i > 0 && rows[i].Se > 0 && rows[i - 1].Se > 0 && EvalStats.Compare(rows[i - 1].Total, rows[i - 1].Se, rows[i].Total, rows[i].Se) == 0
                ? r[i - 1] : i + 1;
        return r;
    }

    // Diagramme nummerieren die Zeilen fortlaufend (Pos, wie die Balken von oben); der Rang mit Gleichstand steht
    // in der Tabelle und im Tooltip.

    // Halbe Breite des 95-%-Intervalls einer Note (0 = unbekannt)
    public static double Ci(EvalRankRow row) => EvalStats.Z95 * row.Se;

    public sealed record Tick(double Pos, string Label);

    // ---- Balken: je Modell ein Balken mit der Note, dazu der 95-%-Bereich als Strich ----
    public const double BarW = 520, BarRow = 22, BarLeft = 190, BarRight = 40, BarTop = 4, BarBottom = 18;

    public sealed record Bar(int Pos, int Rank, string Label, string Sub, double Width, double Lo, double Hi, double Y, string Value, string Tone, string Tip);
    public sealed record BarChart(IReadOnlyList<Bar> Bars, IReadOnlyList<Tick> Ticks, double Height)
    {
        public bool Empty => Bars.Count == 0;
    }

    public static BarChart ScoreBars(IReadOnlyList<EvalRankRow> rows)
    {
        double span = BarW - BarLeft - BarRight;
        double X(double p) => BarLeft + Math.Clamp(p, 0, 100) / 100 * span;
        var ranks = Ranks(rows);
        var bars = rows.Select((r, i) =>
        {
            double ci = Ci(r);
            string sub = string.Join(" · ", new[] { r.Engine, r.Machine, r.Options }.Where(s => s.Length > 0));
            string tip = $"#{ranks[i]} {r.Model}{(sub.Length > 0 ? " · " + sub : "")}: {r.Total.ToString("0.0", Inv)}" + (ci > 0 ? $" ± {ci.ToString("0.0", Inv)} (95 %)" : "");
            return new Bar(i + 1, ranks[i], r.Model, sub, Math.Round(X(r.Total) - BarLeft, 1), Math.Round(X(r.Total - ci), 1), Math.Round(X(r.Total + ci), 1),
                Math.Round(BarTop + i * BarRow, 1), r.Total.ToString("0", Inv), Tone(r.Total), tip);
        }).ToList();
        var ticks = new[] { 0, 25, 50, 75, 100 }.Select(v => new Tick(Math.Round(X(v), 1), v.ToString(Inv))).ToList();
        return new BarChart(bars, ticks, BarTop + rows.Count * BarRow + BarBottom);
    }

    // ---- Streudiagramm: Note (oben besser) gegen Minuten je Aufgabe (links besser), Fehlerbalken = 95 % ----
    public const double W = 520, H = 260, Left = 40, Right = 16, Top = 10, Bottom = 30;

    public sealed record Dot(int Pos, int Rank, double X, double Y, double YLo, double YHi, string Tone, string Tip);
    public sealed record Scatter(IReadOnlyList<Dot> Dots, IReadOnlyList<Tick> XTicks, IReadOnlyList<Tick> YTicks)
    {
        public bool Empty => Dots.Count < 2;
    }

    public static Scatter ScoreVsTime(IReadOnlyList<EvalRankRow> rows)
    {
        var ranks = Ranks(rows);
        var pts = rows.Select((r, i) => (Row: r, Rank: ranks[i], Pos: i + 1)).Where(p => p.Row.MinutesPerTask > 0).ToList();
        if (pts.Count == 0) return new Scatter(Array.Empty<Dot>(), Array.Empty<Tick>(), Array.Empty<Tick>());
        double yMin = Math.Max(0, Math.Floor(pts.Min(p => p.Row.Total - Ci(p.Row)) / 10) * 10);
        if (yMin > 90) yMin = 90;
        double xMax = NiceCeil(pts.Max(p => p.Row.MinutesPerTask) * 1.1);
        double X(double m) => Left + m / xMax * (W - Left - Right);
        double Y(double p) => Top + (100 - Math.Clamp(p, yMin, 100)) / (100 - yMin) * (H - Top - Bottom);
        var dots = pts.Select(p =>
        {
            double ci = Ci(p.Row);
            string tip = $"#{p.Rank} {p.Row.Model}{(p.Row.Engine.Length > 0 ? " · " + p.Row.Engine : "")}: {p.Row.Total.ToString("0.0", Inv)}" +
                         (ci > 0 ? $" ± {ci.ToString("0.0", Inv)}" : "") + $" · {p.Row.MinutesPerTask.ToString("0.00", Inv)} min/task";
            return new Dot(p.Pos, p.Rank, Math.Round(X(p.Row.MinutesPerTask), 1), Math.Round(Y(p.Row.Total), 1),
                Math.Round(Y(p.Row.Total - ci), 1), Math.Round(Y(p.Row.Total + ci), 1), Tone(p.Row.Total), tip);
        }).ToList();
        var xt = Steps(0, xMax).Select(v => new Tick(Math.Round(X(v), 1), v.ToString(v < 10 ? "0.##" : "0", Inv))).ToList();
        var yt = Steps(yMin, 100).Select(v => new Tick(Math.Round(Y(v), 1), v.ToString("0", Inv))).ToList();
        return new Scatter(dots, xt, yt);
    }

    // „Schöne“ Obergrenze (1, 2, 2.5, 5 × 10^k)
    internal static double NiceCeil(double v)
    {
        if (v <= 0) return 1;
        double p = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var m in new[] { 1, 2, 2.5, 5, 10 })
            if (m * p >= v - 1e-12) return m * p;
        return 10 * p;
    }

    // 3–6 Teilstriche zwischen lo und hi (beide eingeschlossen, wenn sie auf dem Raster liegen)
    internal static List<double> Steps(double lo, double hi)
    {
        double step = NiceCeil((hi - lo) / 5);
        var list = new List<double>();
        for (double v = Math.Ceiling(lo / step - 1e-9) * step; v <= hi + 1e-9; v += step) list.Add(Math.Round(v, 6) + 0.0);   // + 0.0: aus −0 wird 0 (Achse zeigte „-0“)
        return list;
    }

    // Zelle der Aufgaben-Matrix: Note in Prozent als Text („✓“ voll, Zahl bei Teilpunkten) und Kennzeichen
    public static string CellText(EvalTaskResult? t) => t == null ? Strings.EvalMarkNone : t.Skipped ? Strings.EvalMarkSkip : t.Error ? Strings.EvalMarkErr
        : t.Passed ? Strings.EvalMarkPass : (100 * t.Score).ToString("0", Inv);
}
