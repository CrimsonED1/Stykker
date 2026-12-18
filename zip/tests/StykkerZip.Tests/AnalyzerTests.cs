using StykkerZip.Core;
using Xunit;

namespace StykkerZip.Tests;

public class ZipDirectoryTests
{
    [Fact]
    public void Finds_parts_in_order_from_any_part()
    {
        using var z = new SpannedZip();
        var (parts, missing) = Analyzer.FindParts(z.Part(2));
        Assert.Null(missing);
        Assert.Equal(["t.z01", "t.z02", "t.zip"], parts.Select(p => p.Name));
    }

    [Fact]
    public void Reads_global_positions_across_parts()
    {
        using var z = new SpannedZip();
        var (parts, _) = Analyzer.FindParts(z.Main);
        long[] starts = [0, 700_000, 1_400_000];
        var items = ZipDirectory.Read(parts, starts);
        Assert.Equal(6, items.Count);
        // f4 liegt im Strom bei ~900 000, also in z02 (nicht bei 200 000, wie 7-Zip es relativ angibt)
        Assert.InRange(items["f4.bin"].Start, 900_000, 900_200);
        Assert.Equal(3, ZipDirectory.ExpectedParts(parts[^1]));
    }
}

public class AnalyzerTests
{
    static string SevenZipOrSkip()
    {
        var exe = SevenZip.Find();
        Skip.If(exe == null, "7-Zip is not installed.");
        return exe!;
    }

    static PartResult Part(Report r, string name) => r.Parts.Single(p => p.Name == name);

    [SkippableFact]
    public async Task Intact_archive_is_ok()
    {
        var exe = SevenZipOrSkip();
        using var z = new SpannedZip();
        var r = await Analyzer.AnalyzeAsync(z.Part(1), exe);
        Assert.True(r.AllOk, r.Summary + "\n" + r.Log);
        Assert.Empty(r.Files);
    }

    [SkippableFact]
    public async Task Flipped_byte_in_middle_part_points_to_that_part()
    {
        var exe = SevenZipOrSkip();
        using var z = new SpannedZip();
        z.FlipByte(z.Part(2), 350_000); // mitten in f4, das nur in z02 liegt
        var r = await Analyzer.AnalyzeAsync(z.Main, exe);
        var f = Assert.Single(r.Files);
        Assert.Equal("f4.bin", f.Path);
        Assert.Equal(["t.z02"], f.Parts);
        Assert.Equal(PartState.Suspect, Part(r, "t.z02").State);
        Assert.Equal(PartState.Ok, Part(r, "t.z01").State);
    }

    [SkippableFact]
    public async Task Truncated_part_is_suspect()
    {
        var exe = SevenZipOrSkip();
        using var z = new SpannedZip();
        z.Truncate(z.Part(1), 500_000);
        var r = await Analyzer.AnalyzeAsync(z.Main, exe);
        Assert.False(r.AllOk);
        Assert.Equal(PartState.Suspect, Part(r, "t.z01").State);
        Assert.NotEqual(PartState.Suspect, Part(r, "t.z02").State);
    }

    [SkippableFact]
    public async Task Missing_part_is_named()
    {
        var exe = SevenZipOrSkip();
        using var z = new SpannedZip();
        File.Delete(z.Part(2));
        var r = await Analyzer.AnalyzeAsync(z.Part(1), exe);
        Assert.Contains("t.z02", r.Summary);
    }

    [SkippableFact]
    public async Task Broken_end_of_last_part_is_reported()
    {
        var exe = SevenZipOrSkip();
        using var z = new SpannedZip();
        z.Truncate(z.Main, 300_000);
        var r = await Analyzer.AnalyzeAsync(z.Main, exe);
        Assert.Contains("last part", r.Summary);
    }

    [Fact]
    public async Task Missing_last_part_is_reported_without_7zip()
    {
        using var z = new SpannedZip();
        File.Delete(z.Main);
        var r = await Analyzer.AnalyzeAsync(z.Part(1), "unused");
        Assert.Contains("t.zip", r.Summary);
        Assert.False(r.AllOk);
    }
}
