using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// UI-Top-10 Platz 3: Lösungsknöpfe nach Fehlstart oder Absturz
[TestClass]
public class N130_CrashFixTests
{
    private static GgufInfo Info() => new()
    {
        Architecture = "a", FileSize = 4L << 30,
        Meta = new Dictionary<string, object>
        {
            ["a.block_count"] = 32L, ["a.embedding_length"] = 4096L, ["a.context_length"] = 131072L,
            ["a.attention.head_count"] = 32L, ["a.attention.head_count_kv"] = 8L,
        },
    };

    private static readonly string[] Oom =
    [
        "llama_init_from_model: n_ctx = 65536",
        "ggml_backend_cuda_buffer_type_alloc_buffer: allocating 8192.00 MiB on device 0: cudaMalloc failed: out of memory",
        "alloc_tensor_range: failed to allocate CUDA0 buffer of size 8589934592",
    ];

    [TestMethod]
    public void MemoryCrashOffersSmallerContextFromTheCalculation()
    {
        var args = new[] { "-m", "x.gguf", "-c", "65536", "--port", "8081" };
        var o = CrashFix.Options(Oom, args, Info(), freeVramGb: 8, usedPorts: []);
        Assert.AreEqual("Retry with 27k context", o[0].Label);
        CollectionAssert.AreEqual(new[] { "-m", "x.gguf", "-c", "27648", "--port", "8081" }, o[0].Args.ToArray());
        Assert.AreEqual("Retry with fewer GPU layers (24)", o[1].Label, "dense model: fewer layers");
    }

    [TestMethod]
    public void MoeModelGetsExpertsOnCpu()
    {
        var o = CrashFix.Options(Oom, ["-m", "x.gguf", "-c", "32768"], Info(), null, [], expertShare: 0.9);
        Assert.AreEqual("Retry with 16k context", o[0].Label, "without free VRAM: half");
        Assert.AreEqual("Retry with experts on CPU (8 layers)", o[1].Label);
        CollectionAssert.Contains(o[1].Args.ToList(), "--n-cpu-moe");
    }

    [TestMethod]
    public void PortInUseOffersNextFreePort()
    {
        var o = CrashFix.Options(["start: couldn't bind HTTP server socket, hostname: 127.0.0.1, port: 8081"], ["-m", "x", "--port", "8081"], null, null, [8082]);
        Assert.AreEqual(1, o.Count);
        Assert.AreEqual("Retry on port 8083", o[0].Label);
    }

    [TestMethod]
    public void BrokenFileOffersNothing()
    {
        Assert.AreEqual(0, CrashFix.Options(["gguf_init_from_file: invalid magic characters"], ["-m", "x"], Info(), 8, []).Count);
        Assert.AreEqual(CrashKind.Other, CrashFix.KindOf(["gguf_init_from_file: invalid magic characters"]));
    }

    [TestMethod]
    public void SentenceNamesTheMissingBuffer()
    {
        Assert.AreEqual(8.0, CrashFix.FailedAllocGb(Oom)!.Value, 1e-9);
        StringAssert.StartsWith(CrashFix.Sentence(Oom, CrashAnalysis.Guess(Oom)), "Could not get another 8.0 GB.");
        Assert.IsNull(CrashFix.Sentence(["fine"], null));
    }
}
