using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// UI-Top-10 Platz 4: Startsequenz aus Logzeilen, Schätzung aus dem letzten Start
[TestClass]
public class N132_StartSequenceTests
{
    [TestMethod]
    public void PhaseComesFromTheLog()
    {
        Assert.AreEqual(StartPhase.Process, StartSequence.PhaseOf(["main: build = 6000"], false));
        Assert.AreEqual(StartPhase.Weights, StartSequence.PhaseOf(["llama_model_loader: loaded meta data", "load_tensors: offloaded 37/37 layers"], false));
        Assert.AreEqual(StartPhase.Context, StartSequence.PhaseOf(["load_tensors: x", "llama_context: n_ctx = 8192"], false));
        Assert.AreEqual(StartPhase.Warmup, StartSequence.PhaseOf(["llama_context: x", "common_init_from_params: warming up the model"], false));
        Assert.AreEqual(StartPhase.Warmup, StartSequence.PhaseOf(["srv update_slots: all slots are idle"], false), "ready only when the server answers");
        Assert.AreEqual(StartPhase.Ready, StartSequence.PhaseOf([], true));
    }

    [TestMethod]
    public void EstimateFromLastStart()
    {
        var v = StartSequence.Of(["load_tensors: x"], false, 10, 40);
        Assert.AreEqual("about 30 s left · last start 40 s", v.Eta);
        Assert.AreEqual(25, v.Pct, 0.01);
        var late = StartSequence.Of(["warming up"], false, 50, 40);
        Assert.AreEqual("taking longer than last time (40 s)", late.Eta);
        Assert.AreEqual(95, late.Pct, 0.01, "never full before ready");
        var first = StartSequence.Of(["llama_context: x"], false, 5, null);
        Assert.AreEqual("first start: no estimate yet", first.Eta);
        Assert.AreEqual(40, first.Pct, 0.01, "without a last start: by phase");
        Assert.AreEqual(100, StartSequence.Of([], true, 33, 40).Pct);
    }
}
