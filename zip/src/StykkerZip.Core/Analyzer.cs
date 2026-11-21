using System.Text.RegularExpressions;

namespace StykkerZip.Core;

public enum PartState { Ok, Affected, Suspect }

public sealed record PartResult(string Name, long Size, int BrokenFiles, PartState State, string Note);
public sealed record BrokenFile(string Path, string Error, IReadOnlyList<string> Parts);

public sealed record Report(
    string Summary,
    bool AllOk,
    IReadOnlyList<PartResult> Parts,
    IReadOnlyList<BrokenFile> Files,
    string Log);

/// Prüft ein geteiltes ZIP mit 7-Zip und ordnet die defekten Dateien den Teilen zu.
public static partial class Analyzer
{
    [GeneratedRegex(@"^\.z(\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex PartExt();

    [GeneratedRegex(@"^(?:ERROR:\s*)?(CRC Failed|Data Error|Unexpected end of data|Headers Error|Unavailable data)[^:\r\n]*:\s*(.+?)\s*$",
        RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex ErrorLine();

    /// Sucht zu einem beliebigen Teil alle Teile: .z01, .z02, … in Zahlenfolge, dann .zip.
    public static (List<FileInfo> Parts, string? MainMissing) FindParts(string picked)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(picked))!);
        var baseName = Path.GetFileNameWithoutExtension(picked);
        var parts = dir.GetFiles(baseName + ".*")
            .Where(f => Path.GetFileNameWithoutExtension(f.Name) == baseName && PartExt().IsMatch(f.Extension))
            .OrderBy(PartNo).ToList();
        var main = new FileInfo(Path.Combine(dir.FullName, baseName + ".zip"));
        if (!main.Exists)
        {
            main = dir.GetFiles(baseName + ".*").FirstOrDefault(f => f.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)) ?? main;
            if (!main.Exists) return (parts, main.Name);
        }
        parts.Add(main);
        return (parts, null);
    }

    static int PartNo(FileInfo f) => int.Parse(PartExt().Match(f.Extension).Groups[1].Value);

    public static async Task<Report> AnalyzeAsync(string picked, string sevenZip, CancellationToken ct = default)
    {
        var (parts, mainMissing) = FindParts(picked);
        if (mainMissing != null)
            return new Report($"The last part {mainMissing} is missing. It holds the table of contents and is needed for the check.",
                false, parts.Select(p => new PartResult(p.Name, p.Length, 0, PartState.Ok, "")).ToList(), [], "");

        var missing = MissingParts(parts);

        var test = await SevenZip.RunAsync(sevenZip, ["t", parts[^1].FullName, "-y", "-p-"], ct);

        var starts = new long[parts.Count];
        long acc = 0;
        for (int i = 0; i < parts.Count; i++) { starts[i] = acc; acc += parts[i].Length; }

        Dictionary<string, (long Start, long Length)> items;
        string log = test;
        try { items = ZipDirectory.Read(parts, starts); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or OverflowException or ArgumentException)
        {
            items = [];
            log = "Table of contents: " + ex.Message + Environment.NewLine + Environment.NewLine + test;
        }

        var bad = ErrorLine().Matches(test)
            .Select(m => (Path: ZipDirectory.Normalize(m.Groups[2].Value), Error: m.Groups[1].Value))
            .Where(b => !b.Path.Equals(ZipDirectory.Normalize(parts[^1].FullName), StringComparison.OrdinalIgnoreCase))
            .DistinctBy(b => b.Path, StringComparer.OrdinalIgnoreCase).ToList();

        var counts = new int[parts.Count];
        var files = new List<BrokenFile>();
        foreach (var (path, error) in bad)
        {
            var hit = new List<string>();
            var key = items.Keys.FirstOrDefault(k => k.Equals(path, StringComparison.OrdinalIgnoreCase))
                   ?? items.Keys.FirstOrDefault(k => path.EndsWith("/" + k, StringComparison.OrdinalIgnoreCase));
            if (key != null)
            {
                var (o, len) = items[key];
                for (int i = 0; i < parts.Count; i++)
                    if (o < starts[i] + parts[i].Length && o + Math.Max(len, 1) > starts[i]) { hit.Add(parts[i].Name); counts[i]++; }
            }
            files.Add(new BrokenFile(path, error, hit));
        }

        // Alle .zNN-Teile sind gleich groß; ein kleinerer ist meist ein abgebrochener Download.
        long normal = parts.Count > 1 ? parts.Take(parts.Count - 1).Max(f => f.Length) : 0;
        bool anyShort = parts.Take(parts.Count - 1).Any(f => f.Length < normal);
        int maxBad = counts.DefaultIfEmpty(0).Max();
        bool tie = counts.Count(c => c == maxBad && c > 0) > 1;
        var rows = parts.Select((f, i) =>
        {
            if (i < parts.Count - 1 && f.Length < normal)
                return new PartResult(f.Name, f.Length, counts[i], PartState.Suspect, "Smaller than the other parts – probably an incomplete download");
            if (counts[i] > 0 && !anyShort && counts[i] == maxBad)
                return new PartResult(f.Name, f.Length, counts[i], PartState.Suspect,
                    tie ? "Maybe – the broken data could also be in another part" : "Holds the most broken files");
            if (counts[i] > 0)
                return new PartResult(f.Name, f.Length, counts[i], PartState.Affected, "Holds broken files");
            return new PartResult(f.Name, f.Length, 0, PartState.Ok, "");
        }).ToList();

        bool ok = missing.Count == 0 && files.Count == 0 && test.Contains("Everything is Ok");
        var suspects = rows.Where(p => p.State == PartState.Suspect).Select(p => p.Name).ToList();
        string summary =
            missing.Count > 0 ? "Missing part: " + string.Join(", ", missing) :
            items.Count == 0 ? "The table of contents cannot be read – the last part (.zip) is probably broken." :
            ok ? "Everything is OK." :
            files.Count == 0 ? "7-Zip reports errors, but no file could be matched – see the 7-Zip output." :
            suspects.Count == 1 ? $"{files.Count} broken file(s). Download {suspects[0]} again." :
            suspects.Count > 1 ? $"{files.Count} broken file(s). Cannot tell which part is broken: {string.Join(" or ", suspects)}." :
            $"{files.Count} broken file(s).";
        return new Report(summary, ok, rows, files, log);
    }

    static List<string> MissingParts(List<FileInfo> parts)
    {
        var have = parts.Take(parts.Count - 1).Select(PartNo).ToHashSet();
        int expected = Math.Max(ZipDirectory.ExpectedParts(parts[^1]), have.Count == 0 ? 1 : have.Max() + 1);
        var baseName = Path.GetFileNameWithoutExtension(parts[^1].Name);
        return Enumerable.Range(1, expected - 1).Where(i => !have.Contains(i)).Select(i => $"{baseName}.z{i:00}").ToList();
    }
}
