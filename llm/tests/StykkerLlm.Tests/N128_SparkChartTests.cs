using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// UI-Top-10 Platz 9: Kurve der Serverkarte als Instrument
[TestClass]
public class N128_SparkChartTests
{
    [TestMethod]
    public void TimeAxisScalesToDataWithMinimum()
    {
        var shortRun = new SparkChart(Enumerable.Repeat(10.0, 30).ToArray());
        Assert.AreEqual(60, shortRun.Span, "at least 60 samples");
        Assert.AreEqual(300.0 * 30 / 59, shortRun.X(0), 1e-9, "30 of 60 samples: starts about in the middle");
        var longRun = new SparkChart(Enumerable.Repeat(10.0, 200).ToArray());
        Assert.AreEqual(0, longRun.X(0), 1e-9, "200 samples fill the full width");
        Assert.AreEqual(SparkChart.Width, longRun.X(199), 1e-9);
        Assert.AreEqual("−3 min", longRun.Ago);
        Assert.AreEqual("−60 s", shortRun.Ago);
    }

    [TestMethod]
    public void NiceScaleAndMiddle()
    {
        Assert.AreEqual(10, SparkChart.NiceMax(3));
        Assert.AreEqual(150, SparkChart.NiceMax(148.7));
        Assert.AreEqual(50, SparkChart.NiceMax(47));
        var c = new SparkChart([0, 148.7, 20]);
        Assert.AreEqual(("150", "75", "0"), c.Scale);
    }

    [TestMethod]
    public void PeakMarkSitsOnHighestSample()
    {
        var c = new SparkChart([0, 40, 148.7, 20], avg: 84.4);
        Assert.AreEqual(2, c.PeakIndex);
        Assert.AreEqual("148.7", c.PeakMark!.Value.Text);
        Assert.AreEqual("avg 84.4", c.AvgLabel);
        Assert.IsTrue(c.AvgTopPct > c.PeakMark.Value.TopPct, "avg lies below the peak");
    }

    [TestMethod]
    public void NoPeakWithoutWork()
    {
        var c = new SparkChart([0, 0, 0]);
        Assert.IsNull(c.PeakMark);
        Assert.IsNull(c.AvgTopPct);
    }

    [TestMethod]
    public void RequestSpansMapToPercent()
    {
        var c = new SparkChart(new double[120]);
        var spans = c.Spans([new RequestSpan(0, 119, false, false, "a"), new RequestSpan(60, 500, true, false, "b"), new RequestSpan(-1, 3, false, false, "x")]).ToList();
        Assert.AreEqual(2, spans.Count);
        Assert.AreEqual(0, spans[0].X, 1e-9);
        Assert.AreEqual(100, spans[0].W, 1e-9);
        Assert.IsTrue(spans[1].Running);
        Assert.AreEqual(100, spans[1].X + spans[1].W, 1e-9, "a running request reaches the right edge");
    }
}
