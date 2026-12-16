using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// UI-Top-10 Platz 8: Gesundheitsbefund aus den vorhandenen Hinweisen
[TestClass]
public class N134_HealthCheckTests
{
    private static readonly LoadedModel Llama32 = new("llama3.2:3b", 2L << 30, 2L << 30, null, 4096, "", "");

    [TestMethod]
    public void AllGoodWithoutHints()
    {
        var f = HealthCheck.All([new HealthServer("a", "qwen", BackendKind.LlamaCpp, true)], null, DateTime.Now, 10, 24);
        Assert.AreEqual(1, f.Count);
        Assert.AreEqual(HealthLevel.Ok, f[0].Level);
        Assert.AreEqual("All good: 1 server online, 10.0 GB VRAM free.", f[0].Text);
    }

    [TestMethod]
    public void FullVramOffersToUnloadAnIdleOllamaModel()
    {
        var f = HealthCheck.All([new HealthServer("q", "qwen", BackendKind.LlamaCpp, true),
            new HealthServer("o", "Ollama", BackendKind.Ollama, true, Models: [Llama32])], null, DateTime.Now, 0.3, 24);
        Assert.AreEqual(HealthLevel.Warn, f[0].Level);
        Assert.AreEqual("Unload Ollama (2.0 GB)", f[0].ActionLabel);
        Assert.AreEqual(("unload", "o", "llama3.2:3b"), (f[0].Action, f[0].Arg, f[0].Arg2));
        var busy = HealthCheck.All([new HealthServer("o", "Ollama", BackendKind.Ollama, true, Models: [Llama32], Busy: true)], null, DateTime.Now, 0.3, 24);
        Assert.IsNull(busy[0].Action, "a busy Ollama is not unloaded");
    }

    [TestMethod]
    public void WorstFirstAndCardsFlagged()
    {
        var lost = new ServerLost("old", "http://127.0.0.1:8083", 1, null, [], "CUDA error", DateTime.Now, "");
        var f = HealthCheck.All([new HealthServer("a", "qwen", BackendKind.LlamaCpp, true, SlowerPct: 23),
            new HealthServer("b", "gemma", BackendKind.LlamaCpp, true, CtxFraction: 0.93, CtxSlot: 1)], lost, DateTime.Now, 8, 24);
        Assert.AreEqual(HealthLevel.Bad, f[0].Level);
        Assert.AreEqual("old stopped: CUDA error", f[0].Text);
        Assert.IsTrue(f.Any(x => x.Text == "gemma slot 1: context 93 % full, the server will cut the prompt or the answer."));
        Assert.IsTrue(f.Any(x => x.Text == "qwen is 23 % slower than usual."));
        CollectionAssert.AreEquivalent(new[] { "a", "b" }, HealthCheck.Flagged(f).ToArray());
        Assert.AreEqual(1, HealthCheck.All([], lost, DateTime.Now.AddMinutes(11), 8, 24).Count(x => x.Level == HealthLevel.Ok), "old losses fade");
    }
}
