using System.Text;
using StykkerScan.Module;

namespace StykkerScan.Tests;

public class ScanTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "stykker-scan-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    // Ein kleinstes "JPEG": SOI, SOF0 mit n Kanälen, EOI. Für das PDF zählt nur, dass es unverändert eingebettet wird.
    private static byte[] Jpeg(int channels) =>
        [0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x00, 0x02, 0x00, 0x02, (byte)channels, 0x01, 0x11, 0x00, 0xFF, 0xD9];

    private static ScannedPage Page(int channels = 3) => new(Jpeg(channels), 2480, 3508, 300, Jpeg(channels));

    [Fact]
    public void The_pdf_has_one_page_per_scan_in_a4_size_and_a_valid_cross_reference()
    {
        var pdf = PdfBuilder.Build([Page(), Page(1)]);
        string text = Encoding.Latin1.GetString(pdf);

        Assert.StartsWith("%PDF-1.4", text);
        Assert.EndsWith("%%EOF\n", text);
        Assert.Contains("/Count 2", text);
        Assert.Contains("/MediaBox [0 0 595.2 841.92]", text);   // 2480 × 3508 Pixel bei 300 dpi = A4
        Assert.Contains("/ColorSpace /DeviceRGB", text);
        Assert.Contains("/ColorSpace /DeviceGray", text);

        // Jeder Eintrag der Tabelle zeigt auf "n 0 obj"
        int xref = int.Parse(text[(text.LastIndexOf("startxref\n", StringComparison.Ordinal) + 10)..].Split('\n')[0]);
        var lines = text[xref..].Split('\n');
        int count = int.Parse(lines[1].Split(' ')[1]);
        for (int n = 1; n < count; n++)
        {
            int offset = int.Parse(lines[2 + n][..10]);
            Assert.StartsWith($"{n} 0 obj", text[offset..]);
        }
    }

    [Fact]
    public async Task Pages_are_collected_until_finish_and_then_saved_as_one_pdf()
    {
        int scans = 0;
        var session = new ScanSession(() => { scans++; return Page(); }, _folder, () => new DateTime(2026, 12, 3, 10, 15, 0));

        await session.ScanAsync();
        await session.ScanAsync();
        Assert.Equal(2, session.Pages.Count);

        string file = session.Finish(null);

        Assert.Equal("Scan 2026-12-03 10-15.pdf", file);
        Assert.Empty(session.Pages);
        Assert.Contains("/Count 2", Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(_folder, file))));
        Assert.Equal(file, Assert.Single(session.Recent()).Name);
        Assert.Equal(2, scans);
    }

    [Fact]
    public async Task A_page_can_be_removed_and_a_scanner_error_is_shown_without_a_page()
    {
        bool fail = false;
        var session = new ScanSession(() => fail ? throw new ScanException("The scanner is busy.") : Page(), _folder);
        await session.ScanAsync();
        await session.ScanAsync();

        Assert.True(session.Remove(1));
        Assert.False(session.Remove(5));
        fail = true;
        await session.ScanAsync();

        Assert.Single(session.Pages);
        Assert.Equal("The scanner is busy.", session.Error);
    }

    [Fact]
    public void Finishing_without_pages_is_refused()
    {
        var session = new ScanSession(() => Page(), _folder);
        Assert.Throws<ScanException>(() => session.Finish("x"));
    }

    [Theory]
    [InlineData("Steuer 2026", "Steuer 2026.pdf")]
    [InlineData("  Brief: Bank?  ", "Brief Bank.pdf")]
    [InlineData("Rechnung.pdf", "Rechnung.pdf")]
    [InlineData("../../evil", "evil.pdf")]
    [InlineData("", "Scan 2026-12-03 10-15.pdf")]
    [InlineData(null, "Scan 2026-12-03 10-15.pdf")]
    public void The_file_name_is_cleaned(string? name, string expected) =>
        Assert.Equal(expected, ScanSession.FileName(name, new DateTime(2026, 12, 3, 10, 15, 0)));

    [Fact]
    public async Task A_page_scanned_while_saving_stays_for_the_next_pdf()
    {
        ScanSession? session = null;
        bool scannedDuringSave = false;
        // Die Uhr fragt Finish erst nach dem Kopieren der Seiten: genau dann scannt ein zweites Gerät eine Seite
        session = new ScanSession(() => Page(), _folder, () =>
        {
            if (!scannedDuringSave) { scannedDuringSave = true; session!.ScanAsync().GetAwaiter().GetResult(); }
            return new DateTime(2026, 12, 3, 10, 15, 0);
        });
        await session.ScanAsync();
        await session.ScanAsync();
        session.Finish(null);
        Assert.True(scannedDuringSave);
        Assert.Single(session.Pages);   // vorher: 0, die neue Seite war ungespeichert weg
    }

    [Fact]
    public void Recent_files_of_a_missing_folder_are_empty() =>
        Assert.Empty(new ScanSession(() => Page(), Path.Combine(_folder, "gone")).Recent());

    [Fact]
    public void An_existing_name_gets_a_number()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "Brief.pdf"), "");
        Assert.Equal("Brief (2).pdf", ScanSession.FreeName(_folder, "Brief.pdf"));
    }

    [Theory]
    [InlineData("..\\secret.pdf")]
    [InlineData("sub/a.pdf")]
    [InlineData("a.txt")]
    [InlineData("missing.pdf")]
    public void Only_a_bare_pdf_name_in_the_folder_can_be_downloaded(string name)
    {
        var session = new ScanSession(() => Page(), _folder);
        Assert.Null(session.PathOf(name));
    }
}
