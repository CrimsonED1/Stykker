using System.Globalization;
using System.Text;

namespace StykkerScan.Module;

// Eine gescannte Seite: das Bild als JPEG, seine Größe in Pixeln und die Auflösung (für die Seitengröße im PDF).
// Preview: dasselbe Bild klein, für die Vorschau auf der Seite.
public sealed record ScannedPage(byte[] Jpeg, int Width, int Height, double Dpi, byte[] Preview);

// Baut aus JPEG-Seiten ein PDF (1.4): je Seite ein Bild-Objekt mit DCTDecode – das JPEG wird unverändert eingebettet,
// nichts wird neu gerechnet. Die Seite ist so groß wie der Scan (Pixel ÷ dpi × 72 Punkt).
public static class PdfBuilder
{
    public static byte[] Build(IReadOnlyList<ScannedPage> pages)
    {
        if (pages.Count == 0) throw new ArgumentException("No pages.", nameof(pages));
        using var pdf = new MemoryStream();
        var offsets = new List<long>();   // Objekt n steht bei offsets[n - 1]

        void Text(string s) { var b = Encoding.ASCII.GetBytes(s); pdf.Write(b); }
        void Begin(int number) { offsets.Add(pdf.Position); Text($"{number} 0 obj\n"); }
        static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        // Kopf; die zweite Zeile (vier Bytes über 127) kennzeichnet die Datei als binär
        Text("%PDF-1.4\n%");
        pdf.Write([0xE2, 0xE3, 0xCF, 0xD3]);
        Text("\n");
        // Objekte: 1 Katalog, 2 Seitenbaum, dann je Seite: Seite (3+3i), Inhalt (4+3i), Bild (5+3i)
        Begin(1); Text("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        var kids = string.Join(" ", Enumerable.Range(0, pages.Count).Select(i => $"{3 + 3 * i} 0 R"));
        Begin(2); Text($"<< /Type /Pages /Kids [{kids}] /Count {pages.Count} >>\nendobj\n");

        for (int i = 0; i < pages.Count; i++)
        {
            var p = pages[i];
            double dpi = p.Dpi > 0 ? p.Dpi : 300;
            double w = p.Width * 72.0 / dpi, h = p.Height * 72.0 / dpi;
            int page = 3 + 3 * i, content = page + 1, image = page + 2;

            Begin(page);
            Text($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(w)} {N(h)}] /Resources << /XObject << /Im0 {image} 0 R >> >> /Contents {content} 0 R >>\nendobj\n");

            var draw = $"q {N(w)} 0 0 {N(h)} 0 0 cm /Im0 Do Q\n";
            Begin(content);
            Text($"<< /Length {draw.Length} >>\nstream\n{draw}endstream\nendobj\n");

            Begin(image);
            Text($"<< /Type /XObject /Subtype /Image /Width {p.Width} /Height {p.Height} /ColorSpace /{ColorSpace(p.Jpeg)} /BitsPerComponent 8 /Filter /DCTDecode /Length {p.Jpeg.Length} >>\nstream\n");
            pdf.Write(p.Jpeg);
            Text("\nendstream\nendobj\n");
        }

        long xref = pdf.Position;
        Text($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) Text($"{o:D10} 00000 n \n");
        Text($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }

    // Graustufen-JPEG (1 Kanal) braucht DeviceGray, sonst DeviceRGB. Die Zahl der Kanäle steht im SOF-Abschnitt.
    internal static string ColorSpace(byte[] jpeg)
    {
        for (int i = 2; i + 9 < jpeg.Length;)
        {
            if (jpeg[i] != 0xFF) { i++; continue; }
            byte marker = jpeg[i + 1];
            if (marker == 0xFF) { i++; continue; }   // Füllbyte vor dem eigentlichen Marker
            if (marker is >= 0xC0 and <= 0xC3) return jpeg[i + 9] == 1 ? "DeviceGray" : "DeviceRGB";
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) { i += 2; continue; }
            i += 2 + (jpeg[i + 2] << 8 | jpeg[i + 3]);
        }
        return "DeviceRGB";
    }
}
