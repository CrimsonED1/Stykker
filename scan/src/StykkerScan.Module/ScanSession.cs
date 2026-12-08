namespace StykkerScan.Module;

// Ein Scan-Vorgang: Seiten sammeln, bis jemand "fertig" sagt, dann ein PDF daraus. Es gibt nur einen Scanner, also
// höchstens einen Vorgang und einen Scan zur Zeit. Die Seiten liegen im Speicher (bei 300 dpi gut 1 MB je Seite).
// scan: holt eine Seite vom Scanner (in der Zentrale WiaScanner, in Tests ein Ersatz).
public sealed class ScanSession(Func<ScannedPage> scan, string folder, Func<DateTime>? now = null)
{
    private readonly object _gate = new();
    private readonly List<ScannedPage> _pages = [];
    private readonly Func<DateTime> _now = now ?? (() => DateTime.Now);

    public string Folder => folder;
    public bool Busy { get; private set; }
    public string? Error { get; private set; }

    public IReadOnlyList<ScannedPage> Pages { get { lock (_gate) return _pages.ToList(); } }

    // Eine Seite scannen und anhängen. false, wenn schon ein Scan läuft.
    public async Task<bool> ScanAsync()
    {
        lock (_gate)
        {
            if (Busy) return false;
            Busy = true;
            Error = null;
        }
        try
        {
            var page = await Task.Run(scan);
            lock (_gate) _pages.Add(page);
        }
        catch (ScanException ex) { Error = ex.Message; }
        catch (Exception ex) { Error = "The scan failed: " + ex.Message; }
        finally { lock (_gate) Busy = false; }
        return true;
    }

    // Seite n (ab 1) entfernen, z. B. schief aufgelegt
    public bool Remove(int number)
    {
        lock (_gate)
        {
            if (Busy || number < 1 || number > _pages.Count) return false;
            _pages.RemoveAt(number - 1);
            return true;
        }
    }

    public void Discard()
    {
        lock (_gate)
        {
            if (!Busy) _pages.Clear();
            Error = null;
        }
    }

    // Fertig: alle Seiten als ein PDF in den Ordner, der Vorgang ist danach leer. Gibt den Dateinamen zurück.
    public string Finish(string? name)
    {
        List<ScannedPage> pages;
        lock (_gate)
        {
            if (Busy) throw new ScanException("A page is still being scanned.");
            if (_pages.Count == 0) throw new ScanException("There are no pages to save.");
            pages = _pages.ToList();
        }
        var pdf = PdfBuilder.Build(pages);
        Directory.CreateDirectory(folder);
        string file = FreeName(folder, FileName(name, _now()));
        File.WriteAllBytes(Path.Combine(folder, file), pdf);
        // Nur die gespeicherten Seiten weg: eine Seite, die währenddessen dazukam (zweites Gerät), bleibt für das nächste PDF
        lock (_gate) _pages.RemoveAll(p => pages.Any(saved => ReferenceEquals(saved, p)));
        Error = null;
        return file;
    }

    // Die letzten PDFs im Ordner, neueste zuerst
    public IReadOnlyList<(string Name, long Bytes, DateTime Written)> Recent(int count = 10)
    {
        if (!Directory.Exists(folder)) return [];
        // Ordner gerade weg oder gesperrt: leere Liste statt eines Fehlers für die ganze Seite
        try
        {
            return new DirectoryInfo(folder).GetFiles("*.pdf")
                .OrderByDescending(f => f.LastWriteTime).Take(count)
                .Select(f => (f.Name, f.Length, f.LastWriteTime)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    // Der Pfad einer PDF im Ordner, nur für einen bloßen Dateinamen, den es dort gibt (kein "..", kein Unterordner)
    public string? PathOf(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name || !name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            return null;
        string path = Path.Combine(folder, name);
        return File.Exists(path) ? path : null;
    }

    // "Scan 2026-12-03 10-15.pdf"; ein eigener Name wird von Zeichen befreit, die in Dateinamen nicht gehen
    public static string FileName(string? name, DateTime at)
    {
        var bad = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        string clean = new string((name ?? "").Where(c => !bad.Contains(c) && !char.IsControl(c)).ToArray()).Trim().Trim('.');
        if (clean.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) clean = clean[..^4].TrimEnd();
        if (clean.Length > 80) clean = clean[..80].TrimEnd();
        if (clean.Length == 0) clean = $"Scan {at:yyyy-MM-dd HH-mm}";
        return clean + ".pdf";
    }

    // Gibt es den Namen schon, kommt " (2)", " (3)" … dazu
    public static string FreeName(string folder, string file)
    {
        string stem = Path.GetFileNameWithoutExtension(file);
        string candidate = file;
        for (int n = 2; File.Exists(Path.Combine(folder, candidate)); n++) candidate = $"{stem} ({n}).pdf";
        return candidate;
    }
}
