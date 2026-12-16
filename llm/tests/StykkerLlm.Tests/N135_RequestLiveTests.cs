using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// UI-Top-10 Platz 6: Phasenband, Wasserfall, Ergebniswort
[TestClass]
public class N135_RequestLiveTests
{
    [TestMethod]
    public void PhasesAreRememberedAndBanded()
    {
        var t0 = new DateTime(2026, 12, 16, 12, 0, 0);
        var s = ProxyLiveState.Initial(t0);
        s = ProxyLive.Next(s, ProxyLivePhase.Thinking, t0.AddSeconds(2));
        s = ProxyLive.Next(s, ProxyLivePhase.Answering, t0.AddSeconds(6));
        Assert.AreEqual(2, s.Past.Count);
        Assert.AreEqual(ProxyLivePhase.Thinking, s.Past[1].Phase);
        var r = new ProxyLiveRequest("k", "claude-cli", s.Phase, null, t0, s.Since, 40, 10, 0, s.Past);
        var b = RequestLive.Band(r, t0.AddSeconds(10));
        CollectionAssert.AreEqual(new[] { ProxyLivePhase.Waiting, ProxyLivePhase.Thinking, ProxyLivePhase.Answering }, b.Select(x => x.Phase).ToArray());
        Assert.AreEqual(20, b[0].Width, 0.01);
        Assert.AreEqual(40, b[1].Width, 0.01);
        Assert.AreEqual(60, b[2].Left, 0.01);
    }

    [TestMethod]
    public void WaterfallSplitsTheDuration()
    {
        var row = new RequestRow("q", "k", null, "q", DateTime.Now, 10, PromptTps: 500, GenTps: 50, GenTokens: 300, "", "cli", null, null, "ok",
            PromptRead: 2000, PromptReused: 1000);
        var f = RequestLive.Waterfall(row);
        CollectionAssert.AreEqual(new[] { "wait", "reused", "prompt", "gen" }, f.Select(x => x.Kind).ToArray());
        Assert.AreEqual(2, f.First(x => x.Kind == "prompt").Seconds, 0.001);
        Assert.AreEqual(6, f.First(x => x.Kind == "gen").Seconds, 0.001);
        Assert.AreEqual(2, f.First(x => x.Kind == "wait").Seconds, 0.001);
        Assert.AreEqual("1,000 of 2,000 prompt tokens reused", f.First(x => x.Kind == "reused").Text);
        Assert.AreEqual(0, RequestLive.Waterfall(row with { PromptTps = 0, GenTps = 0 }).Count, "no speeds, no waterfall");
    }

    [TestMethod]
    public void ResultWords()
    {
        var row = new RequestRow("q", "k", null, "q", null, 1, 0, 0, 0, "", "", null, null, "ok");
        Assert.AreEqual("ok", RequestLive.ResultWord(row));
        Assert.AreEqual("ctx full", RequestLive.ResultWord(row with { Result = "full" }));
        Assert.AreEqual("cancelled", RequestLive.ResultWord(row with { Result = "abort" }));
        Assert.AreEqual("timeout", RequestLive.ResultWord(row with { Result = "err", HttpStatus = 504 }));
    }
}
