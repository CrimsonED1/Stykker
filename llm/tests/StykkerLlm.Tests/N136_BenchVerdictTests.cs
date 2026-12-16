using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// UI-Top-10 Platz 7: Urteil in einem Satz, Delta gegen den vorigen Lauf, „Since last edit“
[TestClass]
public class N136_BenchVerdictTests
{
    private static BenchStep Ctx(int size, double prompt, double gen) =>
        new() { Kind = "context", Name = $"ctx {size}", TargetPromptTokens = size, PromptTps = prompt, GenTps = gen, Ok = true };

    private static BenchResult Run(DateTime at, string key, params BenchStep[] steps) => new() { Started = at, ProfileKey = key, Steps = steps.ToList() };

    [TestMethod]
    public void SentenceNamesSpeedAndLimit()
    {
        var b = Run(DateTime.Now, "k", Ctx(1024, 900, 52), Ctx(8192, 880, 40), Ctx(32768, 700, 24));
        Assert.AreEqual("Fast enough for chat. 40.0 t/s, prompt 880 t/s, limit: long context (52.0 → 24.0 t/s).", BenchVerdict.Sentence(b));
        Assert.AreEqual("Too slow for chat. 8.0 t/s, prompt 150 t/s, limit: reading the prompt.", BenchVerdict.Sentence(Run(DateTime.Now, "k", Ctx(1024, 150, 8))));
        Assert.IsNull(BenchVerdict.Sentence(Run(DateTime.Now, "k")));
    }

    [TestMethod]
    public void DeltaAndSinceLastEdit()
    {
        var before = Run(new DateTime(2026, 12, 1), "old", Ctx(1024, 1000, 50), Ctx(8192, 800, 40));
        var after = Run(new DateTime(2026, 12, 3), "new", Ctx(1024, 970, 54), Ctx(8192, 776, 43.2));
        var d = BenchVerdict.Delta(before, after)!;
        Assert.AreEqual(8, d.GenPct!.Value, 0.01);
        Assert.AreEqual(-3, d.PromptPct!.Value, 0.01);
        Assert.AreEqual("Since last edit: gen +8 %, prompt −3 %", d.Text);

        var p = new Profile { Name = "q", Program = "llama-server", Args = ["-m", "x"], ArgsChangedAt = new DateTime(2026, 12, 2), PreviousKey = "old" };
        var afterOwn = Run(new DateTime(2026, 12, 3), p.Key, after.Steps.ToArray());
        Assert.AreEqual(d.Text, BenchVerdict.SinceEdit(p, [before, afterOwn])!.Text);
        Assert.IsNull(BenchVerdict.SinceEdit(p, [before]), "no run after the edit yet");
    }
}
