using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// UI-Top-10 Platz 1: Passt-Rechner, Argumente setzen, Vorabprüfung als Liste
[TestClass]
public class N129_FitCalcTests
{
    // 4 GiB Datei, 32 Schichten, 128 KiB KV je Token (f16): 8192 Token = 1 GiB
    private static GgufInfo Info() => new()
    {
        Architecture = "a", FileSize = 4L << 30,
        Meta = new Dictionary<string, object>
        {
            ["a.block_count"] = 32L, ["a.embedding_length"] = 4096L, ["a.context_length"] = 131072L,
            ["a.attention.head_count"] = 32L, ["a.attention.head_count_kv"] = 8L,
        },
    };

    [TestMethod]
    public void StackAgainstFreeVram()
    {
        var r = FitCalc.Of(Info(), new FitInput(8192, 33, 0, "f16"), freeVramGb: 8, freeRamGb: 16);
        Assert.AreEqual(4.0, r.WeightsGb, 1e-6);
        Assert.AreEqual(1.0, r.KvGb, 1e-6);
        Assert.AreEqual(VramEstimate.ComputeBufferGb, r.BufGb, 1e-6);
        Assert.AreEqual(true, r.Fits);
        Assert.AreEqual("Fits, 2.4 GB left", r.Verdict);
        Assert.AreEqual("Over by 1.6 GB", FitCalc.Of(Info(), new FitInput(8192, 33, 0, "f16"), 4, null).Verdict);
        Assert.AreEqual("about 5.6 GB VRAM", FitCalc.Of(Info(), new FitInput(8192, 33, 0, "f16"), null, null).Verdict);
    }

    [TestMethod]
    public void MaxContextFillsTheRoom()
    {
        // frei 8 GiB − 4 Gewichte − 0.6 Puffer = 3.4 GiB = 27852 Token → 27648 (auf 1k abgerundet)
        Assert.AreEqual(27648, FitCalc.MaxCtx(Info(), new FitInput(8192, 33, 0, "f16"), 8));
        int q8 = FitCalc.MaxCtx(Info(), new FitInput(8192, 33, 0, "q8_0"), 8);
        Assert.IsTrue(q8 > 50000, "q8_0 halves the KV cache: " + q8);
        Assert.AreEqual(0, FitCalc.MaxCtx(Info(), new FitInput(8192, 33, 0, "f16"), 4));
    }

    [TestMethod]
    public void FewerGpuLayersMoveWeightsToRam()
    {
        var all = FitCalc.Of(Info(), new FitInput(8192, 33, 0, "f16"), null, null);
        var half = FitCalc.Of(Info(), new FitInput(8192, 16, 0, "f16"), null, null);
        Assert.IsTrue(half.WeightsGb < all.WeightsGb);
        Assert.IsTrue(half.CpuRamGb > all.CpuRamGb);
    }

    [TestMethod]
    public void ExpertsOnCpuLeaveTheGpu()
    {
        var none = FitCalc.Of(Info(), new FitInput(8192, 33, 0, "f16"), null, null, expertShare: 0.9);
        var some = FitCalc.Of(Info(), new FitInput(8192, 33, 16, "f16"), null, null, expertShare: 0.9);
        Assert.AreEqual(4.0 * 0.9 * 16 / 33, none.WeightsGb - some.WeightsGb, 1e-6);
        Assert.IsTrue(some.CpuRamGb > none.CpuRamGb);
    }

    [TestMethod]
    public void StartValuesFromProfileArgs()
    {
        var i = FitCalc.From(LlamaServerArgs.Parse(["-m", "x.gguf", "-c", "16384", "-ngl", "20", "-ctk", "q8_0", "--cpu-moe"]), Info());
        Assert.AreEqual(new FitInput(16384, 20, 32, "q8_0", "f16"), i, "nur -ctk gesetzt: V bleibt f16");
        var d = FitCalc.From(LlamaServerArgs.Parse(["-m", "x.gguf"]), Info());
        Assert.AreEqual(new FitInput(32768, 33, 0, "f16"), d);
    }

    [TestMethod]
    public void ArgsKeepOrderAndSpelling()
    {
        var args = FitCalc.Args(["-m", "x.gguf", "--ctx-size", "4096", "-ctk", "q8_0", "--cpu-moe", "--port", "8081"], new FitInput(16384, 20, 4, "f16"));
        CollectionAssert.AreEqual(new[] { "-m", "x.gguf", "--ctx-size", "16384", "--port", "8081", "-ngl", "20", "--n-cpu-moe", "4" }, args);
    }

    [TestMethod]
    public void WithValueReplacesFirstAndDropsDuplicates()
    {
        var a = LlamaServerArgs.WithValue(["-c", "1", "-m", "x", "--ctx-size=2"], "ctx", "9", "-c");
        CollectionAssert.AreEqual(new[] { "-c", "9", "-m", "x" }, a);
        CollectionAssert.AreEqual(new[] { "-m", "x", "--port", "8082" }, LlamaServerArgs.WithValue(["-m", "x"], "port", "8082", "--port"));
        CollectionAssert.AreEqual(new[] { "-m", "x" }, LlamaServerArgs.WithValue(["-m", "x", "-ctv", "q4_0"], "ctv", null, "-ctv"));
    }

    [TestMethod]
    public void PreflightRowsWithRepairs()
    {
        var issues = new List<LaunchIssue> { new(LaunchSeverity.Error, "port", "Port 8080 is already in use (PID 1).") };
        var fit = FitCalc.Of(Info(), new FitInput(65536, 33, 0, "f16"), 8, 32);
        var rows = Preflight.Rows(issues, fit, nextPort: 8081, maxCtx: 27648);
        Assert.AreEqual(4, rows.Count);
        Assert.AreEqual(CheckState.Ok, rows[0].State);
        Assert.AreEqual(CheckState.Fail, rows[1].State);
        Assert.AreEqual("Use port 8081", rows[1].FixLabel);
        Assert.AreEqual(CheckState.Warn, rows[2].State, "64k does not fit into 8 GB");
        Assert.AreEqual("ctx", rows[2].Fix);
        Assert.AreEqual(CheckState.Ok, rows[3].State);
        Assert.AreEqual("ok", rows[3].Word);
    }

    [TestMethod]
    public void NextFreePortSkipsUsed() =>
        Assert.AreEqual(8083, Preflight.NextFreePort(8081, [8081, 8082, 9000]));
}
