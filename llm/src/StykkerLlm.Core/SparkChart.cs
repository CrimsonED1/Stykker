using System.Globalization;

namespace StykkerLlm.Core;

// Kurve der Serverkarte als volles Instrument (UI-Top-10, Platz 9): die Zeitachse skaliert auf die vorhandenen Proben
// (mindestens MinSamples, damit ein frischer Server nicht eine Zacke über die ganze Breite zeichnet), eine Skala mit drei
// Werten, die Durchschnittslinie (nur aktive Proben, wie „avg“ der Kennzahlen), eine Marke am Spitzenwert und darunter
// eine Anfragespur. Koordinaten im Rahmen Width × Height (SVG-Einheiten), oben 10 % Luft.
public sealed record ChartSpan(double X, double W, bool Running, bool Problem, string Tip);

public sealed class SparkChart
{
    public const double Width = 300, Height = 70;
    // eine Probe je Sekunde: so viele Proben zeigt die Kurve mindestens über die volle Breite
    public const int MinSamples = 60;

    private readonly double[] _h;
    public int Count => _h.Length;
    // Anzahl Proben, die die volle Breite bedeutet
    public int Span { get; }
    public double Max { get; }
    public double Avg { get; }
    public int PeakIndex { get; }
    public double Peak => PeakIndex >= 0 ? _h[PeakIndex] : 0;

    public SparkChart(IReadOnlyList<double> history, double avg = 0)
    {
        _h = history.ToArray();
        Span = Math.Max(MinSamples, _h.Length);
        PeakIndex = -1;
        for (int i = 0; i < _h.Length; i++) if (_h[i] > 0 && (PeakIndex < 0 || _h[i] > _h[PeakIndex])) PeakIndex = i;
        Max = NiceMax(Math.Max(Peak, Math.Max(avg, 0)));
        Avg = avg;
    }

    // Obergrenze der Skala: 10, 20, 50, 100, 150, 200 … (glatte Werte, damit die Mitte auch glatt ist)
    public static double NiceMax(double v)
    {
        if (v <= 10) return 10;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var f in new[] { 1, 1.5, 2, 3, 4, 5, 6, 8, 10 })
            if (v <= f * mag) return f * mag;
        return 10 * mag;
    }

    // X der Probe i (0 = älteste) und Y eines Wertes
    public double X(int i) => Width * (Span - _h.Length + i) / Math.Max(1, Span - 1);
    public double Y(double v) => Height - 2 - (Height - 6) * Math.Clamp(v, 0, Max) / Max;

    public string Points()
    {
        if (_h.Length < 2) return "";
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < _h.Length; i++) sb.Append(F(X(i))).Append(',').Append(F(Y(_h[i]))).Append(' ');
        return sb.ToString();
    }

    public string Area() => _h.Length < 2 ? "" : $"{F(X(0))},{F(Height)} {Points()}{F(Width)},{F(Height)}";

    // Skala oben, Mitte, null als Text („150“, „75“, „0“)
    public (string Top, string Mid, string Zero) Scale => (N(Max), N(Max / 2), "0");
    public string MidY => F(Y(Max / 2));
    public double MidTopPct => Y(Max / 2) / Height * 100;

    // Durchschnittslinie: Y in Prozent der Höhe; null, solange nichts lief
    public double? AvgTopPct => Avg > 0 && _h.Length >= 2 ? Y(Avg) / Height * 100 : null;
    public string AvgLabel => Strings.ChartAvg(Avg);

    // Spitzenmarke: Lage in Prozent (links, oben) und Zahl; null ohne Ausschlag
    public (double LeftPct, double TopPct, string Text)? PeakMark =>
        PeakIndex >= 0 && _h.Length >= 2 && Peak > 0 ? (X(PeakIndex) / Width * 100, Y(Peak) / Height * 100, Peak.ToString("0.0", CultureInfo.InvariantCulture)) : null;

    // Endpunkt in Prozent der Höhe
    public double? TipTopPct => _h.Length < 2 ? null : Y(_h[^1]) / Height * 100;

    // Wie weit die linke Kante zurückliegt („−45 s“, „−5 min“)
    public string Ago => Span < 120 ? Strings.ChartAgoSec(Span) : Strings.CardSparkAgo((int)Math.Round(Span / 60.0));

    // Anfragen als Spur in Prozent der Breite; From/To sind Probenindizes wie in der Kurve
    public IEnumerable<ChartSpan> Spans(IEnumerable<RequestSpan> spans)
    {
        if (_h.Length < 2) yield break;
        foreach (var s in spans)
        {
            if (s.From < 0 || s.From >= _h.Length || s.To < s.From) continue;
            int to = Math.Min(s.To, _h.Length - 1);
            double x0 = X(s.From) / Width * 100, x1 = X(to) / Width * 100;
            yield return new ChartSpan(x0, Math.Max(0.8, x1 - x0), s.Running, s.Problem, s.Tip);
        }
    }

    private static string N(double v) => v.ToString(v >= 10 ? "0" : "0.#", CultureInfo.InvariantCulture);
    private static string F(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
}

// Eine Anfrage als Bereich der Kurve (Probenindizes), laufend oder fertig; Problem = abgebrochen, Fehler oder Kontext voll
public sealed record RequestSpan(int From, int To, bool Running, bool Problem, string Tip);
