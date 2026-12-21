using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// UI-Top-10 Platz 5: Restart, Restart with, Swap an der Karte
[TestClass]
public class N131_RestartTests
{
    [TestMethod]
    public void RestartWithChangesOnlyContextAndSlots()
    {
        var a = RestartPlan.With(["-m", "x.gguf", "-c", "8192", "--port", "8081"], 32768, 2);
        CollectionAssert.AreEqual(new[] { "-m", "x.gguf", "-c", "32768", "--port", "8081", "-np", "2" }, a);
        CollectionAssert.AreEqual(new[] { "-m", "x.gguf" }, RestartPlan.With(["-m", "x.gguf"], null, null));
    }

    [TestMethod]
    public void SwapKeepsThePortSoTheProxyKeepsItsTarget()
    {
        var a = RestartPlan.Swap(["-m", "other.gguf", "--port", "8090", "-c", "4096"], 8081);
        CollectionAssert.AreEqual(new[] { "-m", "other.gguf", "--port", "8081", "-c", "4096" }, a);
        CollectionAssert.AreEqual(new[] { "-m", "x", "--port", "8080" }, RestartPlan.KeepPort(["-m", "x"], 8080), "default port written down");
        CollectionAssert.AreEqual(new[] { "-m", "x", "--port", "8081" }, RestartPlan.KeepPort(["-m", "x", "--port", "8081"], 8081));
    }

    [TestMethod]
    public void BandShowsPhasesAndForgetsDoneOnes()
    {
        var b = new RestartBoard();
        b.Set("k", "qwen", RestartPhase.Stopping);
        Assert.IsTrue(b.Busy("k"));
        Assert.AreEqual("Stopping", b.Get("k", DateTime.Now)!.Text(DateTime.Now));
        b.Set("k", "qwen", RestartPhase.Loading);
        var s = b.Get("k", DateTime.Now)!;
        Assert.AreEqual("Loading · 12 s", s.Text(s.Since.AddSeconds(12)));
        b.Set("k", "qwen", RestartPhase.Ready);
        Assert.IsFalse(b.Busy("k"));
        Assert.IsNotNull(b.Get("k", DateTime.Now));
        Assert.IsNull(b.Get("k", DateTime.Now + RestartBoard.ShowDone + TimeSpan.FromSeconds(1)), "ready disappears after a while");
        b.Set("j", "x", RestartPhase.Failed, "could not stop the process");
        Assert.AreEqual("Restart failed: could not stop the process", b.Get("j", DateTime.Now)!.Text(DateTime.Now));
    }
}
