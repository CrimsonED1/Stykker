using Stykker.Shared.Hardware;

namespace Stykker.Shared.Tests;

// Der gestapelte Balken: welcher Teil eines Werts des PCs auf einzelne Verbraucher entfällt (ShareBar)
public class ShareBarTests
{
    [Fact]
    public void ColorsFollowOrder_NotListOrder()
    {
        var a = ShareBar.Colors([("b", 18091), ("a", 18090)]);
        var b = ShareBar.Colors([("a", 18090), ("b", 18091), ("c", 18092)]);
        Assert.Equal(ShareBar.Palette[0], a["a"]);
        Assert.Equal(ShareBar.Palette[1], a["b"]);
        Assert.Equal(a["a"], b["a"]);
        Assert.Equal(a["b"], b["b"]);
        Assert.Equal(ShareBar.Palette[2], b["c"]);
    }

    [Fact]
    public void ColorsWrapAfterPalette()
    {
        var map = ShareBar.Colors(Enumerable.Range(0, ShareBar.Palette.Count + 1).Select(i => ($"k{i}", 18000 + i)));
        Assert.Equal(ShareBar.Palette[0], map[$"k{ShareBar.Palette.Count}"]);
    }

    [Fact]
    public void Split_PartsAndRest()
    {
        var bar = ShareBar.Split(47, 100, [("qwen", "#1", 22), ("gemma", "#2", 9)])!;
        Assert.Equal(2, bar.Parts.Count);
        Assert.Equal(31, bar.PartSum, 9);
        Assert.Equal(16, bar.Rest, 9);
        Assert.Equal(47, bar.Width(47), 9);
    }

    [Fact]
    public void PartsMeasuringMoreThanPc_AreCutToPc()
    {
        // zwei Zähler zu zwei Zeitpunkten: die Stücke melden zusammen 60 %, der PC nur 40 %
        var bar = ShareBar.Split(40, 100, [("a", "#1", 40), ("b", "#2", 20)])!;
        Assert.Equal(40, bar.PartSum, 9);
        Assert.Equal(0, bar.Rest);
        Assert.Equal(2.0, bar.Parts[0].Value / bar.Parts[1].Value, 9);
    }

    [Fact]
    public void NoMeasuredPart_NoBar()
    {
        Assert.Null(ShareBar.Split(8, 16, [("a", "#1", (double?)null)]));
        Assert.Null(ShareBar.Split(8, 16, Array.Empty<(string, string, double?)>()));
        Assert.Null(ShareBar.Split(8, 16, [("a", "#1", -1)]));
    }

    [Fact]
    public void ZeroPart_StaysInBar()
    {
        // ein Verbraucher, der gerade nichts tut: „0 %“ und der ganze Wert als Rest
        var bar = ShareBar.Split(17, 100, [("a", "#1", 0)])!;
        Assert.Equal(0, bar.PartSum);
        Assert.Equal(17, bar.Rest, 9);
        Assert.NotNull(ShareBar.Split(0, 100, [("a", "#1", 0)]));
    }

    [Fact]
    public void Width_RelativeToMax_Clamped()
    {
        var bar = ShareBar.Split(8, 16, [("a", "#1", 4)])!;
        Assert.Equal(25, bar.Width(bar.Parts[0].Value), 9);
        Assert.Equal(25, bar.Width(bar.Rest), 9);
        Assert.Equal(100, bar.Width(99), 9);
        Assert.Equal(0, new ShareBar.Bar([], 0, 0).Width(5));
    }
}
