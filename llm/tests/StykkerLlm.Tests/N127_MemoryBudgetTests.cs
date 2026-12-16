using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// UI-Top-10 Platz 2: Speicherbilanz einer Serverkarte und Kontextbalken je Slot
[TestClass]
public class N127_MemoryBudgetTests
{
    // 32 Schichten, 8 KV-Köpfe, Kopf 128, f16: 128 KiB je Token, also 8192 Token = 1 GiB
    private static GgufInfo Info(long ctxMax = 131072) => new()
    {
        Architecture = "a", FileSize = 4L << 30,
        Meta = new Dictionary<string, object>
        {
            ["a.block_count"] = 32L, ["a.embedding_length"] = 4096L, ["a.context_length"] = ctxMax,
            ["a.attention.head_count"] = 32L, ["a.attention.head_count_kv"] = 8L,
        },
    };

    [TestMethod]
    public void WeightsFromLoadLogKvFromGgufRestIsBuffer()
    {
        var b = MemoryBudget.Of(Info(), null, [new ModelBuffer("CUDA0", 3 * 1024), new ModelBuffer("CPU_Mapped", 500)], 8192, 5.0, null)!;
        Assert.AreEqual(3.0, b.WeightsGb, 1e-6);
        Assert.AreEqual(1.0, b.KvGb, 1e-6);
        Assert.AreEqual(1.0, b.BufGb, 1e-6);
        Assert.IsTrue(b.Measured);
        Assert.IsNull(b.ExtraCtx, "no free VRAM given");
        Assert.AreEqual((60, 20, 20), b.Percents);
        Assert.AreEqual("weights 3.0 · kv 1.0 · buf 1.0 G", b.Text);
    }

    [TestMethod]
    public void WithoutMeasurementBufferIsTheFlatComputeBuffer()
    {
        var b = MemoryBudget.Of(Info(), null, [], 8192, null, null)!;
        Assert.AreEqual(4.0, b.WeightsGb, 1e-6);
        Assert.AreEqual(VramEstimate.ComputeBufferGb, b.BufGb, 1e-6);
        Assert.IsFalse(b.Measured);
    }

    [TestMethod]
    public void HeadroomInContextTokens()
    {
        var b = MemoryBudget.Of(Info(), null, [], 8192, 5.6, 1.5)!;   // 1.5 GiB frei = 12288 Token
        Assert.AreEqual(12288, b.ExtraCtx);
        Assert.AreEqual("+12.3k ctx would fit", b.Headroom);
        Assert.AreEqual("no headroom", MemoryBudget.Of(Info(), null, [], 8192, 5.6, 0.05)!.Headroom);
    }

    [TestMethod]
    public void HeadroomStopsAtModelMaximum()
    {
        var b = MemoryBudget.Of(Info(ctxMax: 16384), null, [], 16384, 6, 10)!;
        Assert.AreEqual(0, b.ExtraCtx);
        Assert.IsTrue(b.AtModelMax);
        Assert.AreEqual("model max ctx", b.Headroom);
    }

    [TestMethod]
    public void PartialOffloadKeepsOnlyGpuShareOfKv()
    {
        var args = LlamaServerArgs.Parse(["-ngl", "16"]);
        var b = MemoryBudget.Of(Info(), args, [], 8192, null, null)!;
        Assert.AreEqual(16.0 / 33, b.KvGb, 1e-6);
    }

    [TestMethod]
    public void NothingKnownGivesNull() =>
        Assert.IsNull(MemoryBudget.Of(null, null, [], 8192, 3, 2));

    [TestMethod]
    public void SlotBarSplitsCachePromptGenerated()
    {
        var s = SlotBar.Of(ctxUsed: 4000, ctxMax: 8000, generated: 1000, cached: 2000, busy: true);
        Assert.AreEqual(25, s.CachedPct);
        Assert.AreEqual(12, s.PromptPct);
        Assert.AreEqual(13, s.GenPct);
        Assert.AreEqual(50, s.FreePct);
        Assert.AreEqual("4k / 8k", s.Text);
        Assert.IsFalse(s.NearLimit);
    }

    [TestMethod]
    public void SlotBarNearLimitOnlyWhileBusy()
    {
        Assert.IsTrue(SlotBar.Of(7400, 8000, 100, -1, busy: true).NearLimit);
        Assert.IsFalse(SlotBar.Of(7400, 8000, 100, -1, busy: false).NearLimit);
        Assert.AreEqual(0, SlotBar.Of(7400, 8000, 100, -1, busy: true).CachedPct, "unknown cache counts as read");
    }

    [TestMethod]
    public void SlotBarWithoutContextIsUnknown()
    {
        var s = SlotBar.Of(10, 0, 0, -1, true);
        Assert.IsFalse(s.Known);
        Assert.AreEqual("–", s.Text);
    }
}
