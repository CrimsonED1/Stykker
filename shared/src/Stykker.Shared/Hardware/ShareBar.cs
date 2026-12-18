namespace Stykker.Shared.Hardware;

// Ein Wert des ganzen PCs (CPU, RAM, VRAM, Lesen) und der Teil davon, der auf einzelne Verbraucher entfällt: ein Balken
// mit je einem Stück in deren Farbe und dem Rest des PCs (Markup und Stil: .hw-share in hardware.css). LLM zeigt so
// die Modell-Server; jede andere Gruppe von Prozessen geht genauso.
//
// Die Farben hängen an einer festen Ordnungszahl (bei LLM der Port), nicht an der Reihenfolge der Liste: ein Verbraucher
// behält seine Farbe, auch wenn ein anderer kommt oder geht. Cyan bleibt „ganzer PC“ und kommt in der Reihe nicht vor.
public static class ShareBar
{
    public static readonly IReadOnlyList<string> Palette = ["#a77bff", "#ffb35c", "#ff6fb5", "#6cffb0", "#7ab8ff", "#ffd86b"];

    // Ein Stück eines Balkens: Name und Farbe des Verbrauchers, Wert in der Einheit des Balkens (%, GB, Byte/s)
    public sealed record Part(string Name, string Color, double Value);

    // Ein Balken: die Stücke, der Rest des PCs (gemessen minus Stücke) und das Ganze (100 %, 16 GB …)
    public sealed record Bar(IReadOnlyList<Part> Parts, double Rest, double Max)
    {
        public double PartSum => Parts.Sum(m => m.Value);
        // Breite eines Stücks in Prozent der Balkenlänge
        public double Width(double value) => Max > 0 ? Math.Clamp(value / Max, 0, 1) * 100 : 0;
    }

    // Farbe je Schlüssel: Ordnungszahl aufsteigend, gleiche Zahlen nach Schlüssel; nach sechs Farben von vorn
    public static IReadOnlyDictionary<string, string> Colors(IEnumerable<(string Key, int Order)> items)
    {
        var map = new Dictionary<string, string>();
        int i = 0;
        foreach (var s in items.OrderBy(s => s.Order).ThenBy(s => s.Key, StringComparer.Ordinal))
            if (!map.ContainsKey(s.Key)) map[s.Key] = Palette[i++ % Palette.Count];
        return map;
    }

    // Ein Balken aus dem gemessenen Wert des PCs und den Werten der Verbraucher. Verbraucher ohne Messung (null) fehlen;
    // null, wenn keiner gemessen ist (dann bleibt der einfache Balken). Ein Wert 0 bleibt drin („0 %“), damit alle Werte
    // gleich aussehen. Messen die Stücke zusammen mehr als der PC (zwei Zähler, zwei Zeitpunkte), werden sie auf den Wert
    // des PCs gekürzt – der Rest ist dann 0, nie negativ.
    public static Bar? Split(double used, double max, IEnumerable<(string Name, string Color, double? Value)> parts)
    {
        var list = parts.Where(p => p.Value is >= 0).Select(p => new Part(p.Name, p.Color, p.Value!.Value)).ToList();
        if (list.Count == 0) return null;
        used = Math.Max(0, used);
        double sum = list.Sum(p => p.Value);
        if (sum > used && sum > 0)
        {
            double k = used / sum;
            list = list.Select(p => p with { Value = p.Value * k }).ToList();
            sum = used;
        }
        return new Bar(list, Math.Max(0, used - sum), max);
    }
}
