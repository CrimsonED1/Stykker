using System.Globalization;
using System.Text;

namespace StykkerLlm.Core;

// Ein Diagramm der Aufnahme-Detailseite als fertige SVG-Geometrie (die Seite zeichnet nur noch). Parts: Teilstrecken
// einer Linie (eine Lücke im Server, z. B. beim Neustart, unterbricht sie); Color = Index der Serienfarbe.
public sealed record ChartLine(string Name, IReadOnlyList<string> Parts, int Color);
public sealed record ChartTick(double Pos, string Label);
public sealed record ChartBand(double X, double W, string Label, bool Alt);
public sealed record ChartMark(double X, string Label);
public sealed record ChartView(string Id, string Title, string Unit, IReadOnlyList<ChartLine> Lines, IReadOnlyList<ChartTick> YTicks,
    IReadOnlyList<ChartTick> XTicks, IReadOnlyList<ChartBand> Bands, IReadOnlyList<ChartMark> Marks)
{
    public bool Empty => Lines.Count == 0;
}

public static class RecordingChart
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public const double W = 640, H = 150, Left = 42, Right = 8, Top = 8, Bottom = 18;
    public const int MaxPoints = 500;

    private sealed record Series(string Name, List<(double T, double Y)> Points);

    // Alle Diagramme in fester Reihenfolge; leere fallen weg
    public static List<ChartView> All(RecordingData d) => new[]
    {
        Build(d, "tps", Strings.ChartTps, "t/s", null),
        Build(d, "gpu_util", Strings.ChartGpuUtil, "%", 100),
        Build(d, "gpu_power", Strings.ChartGpuPower, "W", null),
        Build(d, "cpu", Strings.ChartCpu, "%", 100),
        Build(d, "ram", Strings.ChartRam, "GB", null),
        Build(d, "vram", Strings.ChartVram, "GB", null),
        Build(d, "ctx", Strings.ChartCtx, "tokens", null),
        Build(d, "pcie", Strings.ChartPcie, "MB/s", null),
        Build(d, "clock", Strings.ChartClock, "MHz", null),
    }.Where(c => !c.Empty).ToList();

    private static List<Series> SeriesOf(RecordingData d, string id)
    {
        var result = new List<Series>();
        Series One(string name, Func<RecSample, double?> f)
        {
            var pts = new List<(double, double)>();
            foreach (var s in d.Samples) if (f(s) is double v && !double.IsNaN(v)) pts.Add((s.T, v));
            return new Series(name, pts);
        }
        var keys = RecordingAnalysis.Keys(d);
        ServerSampleRec? V(RecSample s, string k) => s.Servers.FirstOrDefault(v => v.Key == k);
        void PerServer(Func<ServerSampleRec, double?> f, string suffix = "")
        {
            foreach (var k in keys) result.Add(One(RecordingAnalysis.NameOf(d, k) + suffix, s => V(s, k) is { } v ? f(v) : null));
        }
        switch (id)
        {
            case "tps": PerServer(v => v.Tps); break;
            case "gpu_util":
                result.Add(One(Strings.SeriesGpu, s => s.Gpu?.Util));
                result.Add(One(Strings.SeriesMemUtil, s => s.Gpu is { MemUtil: >= 0 } g ? g.MemUtil : null));
                break;
            case "gpu_power": result.Add(One(Strings.SeriesGpu, s => s.Gpu?.PowerW)); break;
            case "cpu":
                result.Add(One(Strings.SeriesSystem, s => s.Sys?.CpuPct));
                PerServer(v => v.CpuPct);
                break;
            case "ram":
                result.Add(One(Strings.SeriesSystem, s => s.Sys?.RamUsedGb));
                PerServer(v => v.RamGb);
                break;
            case "vram":
                result.Add(One(Strings.SeriesGpu, s => s.Gpu?.MemUsedGb));
                PerServer(v => v.VramGb);
                break;
            case "ctx": PerServer(v => v.CtxUsed > 0 || v.CtxMax > 0 ? v.CtxUsed : null); break;
            case "pcie":
                result.Add(One(Strings.SeriesRx, s => s.Gpu is { PcieRxMBs: >= 0 } g ? g.PcieRxMBs : null));
                result.Add(One(Strings.SeriesTx, s => s.Gpu is { PcieTxMBs: >= 0 } g ? g.PcieTxMBs : null));
                break;
            case "clock": result.Add(One(Strings.SeriesGpu, s => s.Gpu is { GfxMhz: > 0 } g ? g.GfxMhz : null)); break;
        }
        return result.Where(r => r.Points.Count > 0).ToList();
    }

    public static ChartView Build(RecordingData d, string id, string title, string unit, double? fixedMax)
    {
        var series = SeriesOf(d, id);
        double tMax = Math.Max(1, d.DurationSec);
        double plotW = W - Left - Right, plotH = H - Top - Bottom;
        double X(double t) => Left + Math.Clamp(t / tMax, 0, 1) * plotW;
        // Kein Wert über 0 (z. B. eine Aufnahme ohne Last): keine Linie zeichnen, die nichts sagt
        if (series.All(s => s.Points.All(p => p.Y <= 0)) && id != "gpu_util" && id != "cpu") series.Clear();
        double yMax = fixedMax ?? Nice(series.SelectMany(s => s.Points).Select(p => p.Y).DefaultIfEmpty(1).Max());
        double Y(double v) => Top + plotH - Math.Clamp(v / yMax, 0, 1) * plotH;
        double gap = RecordingAnalysis.Interval(d) * 3.5;

        var lines = new List<ChartLine>();
        for (int i = 0; i < series.Count; i++)
        {
            var pts = Thin(series[i].Points, MaxPoints);
            var parts = new List<string>();
            var sb = new StringBuilder();
            double? last = null;
            foreach (var (t, v) in pts)
            {
                if (last is double lt && t - lt > gap && sb.Length > 0) { parts.Add(sb.ToString()); sb.Clear(); }
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(F(X(t))).Append(',').Append(F(Y(v)));
                last = t;
            }
            if (sb.Length > 0) parts.Add(sb.ToString());
            lines.Add(new ChartLine(series[i].Name, parts, i));
        }

        var yTicks = new[] { 0, 0.5, 1 }.Select(f => new ChartTick(Y(yMax * f), Num(yMax * f))).ToList();
        var xTicks = new List<ChartTick>();
        double step = TimeStep(tMax);
        for (double t = 0; t <= tMax + 0.001; t += step)
            xTicks.Add(new ChartTick(X(t), d.Meta.Started.AddSeconds(t).ToString(step < 60 ? "HH:mm:ss" : "HH:mm", Inv)));

        var bands = new List<ChartBand>();
        // Ein Abschnitt über die ganze Aufnahme sagt nichts (und mehrere parallele Server würden sich nur übermalen):
        // Bänder nur für Abschnitte, die später beginnen oder früher enden (Neustart, Modellwechsel, neuer Server)
        double edge = RecordingAnalysis.Interval(d) * 1.5;
        var segs = d.Segments.Where(g => g.StartT > edge || (g.EndT ?? tMax) < tMax - edge).OrderBy(g => g.StartT).ToList();
        for (int i = 0; i < segs.Count; i++)
        {
            var g = segs[i];
            double x0 = X(g.StartT), x1 = X(g.EndT ?? tMax);
            string from = d.Meta.Started.AddSeconds(g.StartT).ToString("HH:mm:ss", Inv), to = d.Meta.Started.AddSeconds(g.EndT ?? tMax).ToString("HH:mm:ss", Inv);
            bands.Add(new ChartBand(x0, Math.Max(1, x1 - x0), Strings.RecSegmentTip(g.ModelFile.Length > 0 ? g.ModelFile : g.Name, g.Port, from, to), i % 2 == 1));
        }
        var marks = d.Marks.Select(m => new ChartMark(X(m.T), d.Meta.Started.AddSeconds(m.T).ToString("HH:mm:ss", Inv) + "  " + m.Text)).ToList();
        return new ChartView(id, title, unit, lines, yTicks, xTicks, bands, marks);
    }

    // Auf höchstens n Punkte ausdünnen: je Gruppe Minimum und Maximum, damit Spitzen und Einbrüche bleiben
    private static List<(double T, double Y)> Thin(List<(double T, double Y)> pts, int n)
    {
        if (pts.Count <= n) return pts;
        var result = new List<(double, double)>();
        int groups = n / 2;
        double step = (double)pts.Count / groups;
        for (int i = 0; i < groups; i++)
        {
            int a = (int)(i * step), b = Math.Min(pts.Count, Math.Max(a + 1, (int)((i + 1) * step)));
            int lo = a, hi = a;
            for (int j = a; j < b; j++) { if (pts[j].Y < pts[lo].Y) lo = j; if (pts[j].Y > pts[hi].Y) hi = j; }
            if (lo == hi) result.Add(pts[lo]);
            else if (lo < hi) { result.Add(pts[lo]); result.Add(pts[hi]); }
            else { result.Add(pts[hi]); result.Add(pts[lo]); }
        }
        return result;
    }

    // Runde Obergrenze der Achse (1, 2, 2.5, 5 mal Zehnerpotenz)
    public static double Nice(double max)
    {
        if (max <= 0 || double.IsNaN(max)) return 1;
        double p = Math.Pow(10, Math.Floor(Math.Log10(max)));
        foreach (var m in new[] { 1, 2, 2.5, 5, 10 }) if (m * p >= max) return m * p;
        return 10 * p;
    }

    // Abstand der Zeitmarken: etwa sechs über die ganze Aufnahme
    public static double TimeStep(double total)
    {
        foreach (var s in new double[] { 1, 2, 5, 10, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 14400 }) if (total / s <= 7) return s;
        return 28800;
    }

    private static string Num(double v) => v >= 1000 ? (v / 1000).ToString("0.#", Inv) + "k" : v.ToString(v < 10 && v != Math.Floor(v) ? "0.#" : "0", Inv);
    private static string F(double v) => v.ToString("0.#", Inv);
}
