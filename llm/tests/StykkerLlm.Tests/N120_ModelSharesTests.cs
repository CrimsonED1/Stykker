using Stykker.Shared.Disk;
using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// Hardware-Leiste: welcher Teil eines Werts auf die Modell-Server entfällt (ModelShares). Die Rechnung selbst und die
// Farben prüft shared/tests (ShareBarTests); hier nur, welche Werte der Modelle in den Balken gehen.
[TestClass]
public class N120_ModelSharesTests
{
    private static ModelShares.Model M(string name, int port, string color, double? cpu = null, double? ram = null, double? vram = null,
        string? path = null, params int[] pids) =>
        new($"127.0.0.1:{port}", name, port, color, pids, path, cpu, ram, vram);

    [TestMethod]
    public void Cpu_ModelsAndRest()
    {
        var bar = ModelShares.Cpu(new[] { M("qwen", 18090, "#1", cpu: 22), M("gemma", 18091, "#2", cpu: 9) }, 47)!;
        Assert.AreEqual(2, bar.Parts.Count);
        Assert.AreEqual(31, bar.PartSum, 1e-9);
        Assert.AreEqual(16, bar.Rest, 1e-9);
        Assert.AreEqual(100, bar.Max);
    }

    [TestMethod]
    public void NoModelValue_NoBar()
    {
        Assert.IsNull(ModelShares.Ram(new[] { M("a", 1, "#1") }, 8, 16));
        Assert.IsNull(ModelShares.Ram(Array.Empty<ModelShares.Model>(), 8, 16));
    }

    [TestMethod]
    public void IdleModel_StaysInBarWithZero()
    {
        var bar = ModelShares.Cpu(new[] { M("a", 1, "#1", cpu: 0) }, 17)!;
        Assert.AreEqual(0, bar.PartSum);
        Assert.AreEqual(17, bar.Rest, 1e-9);
    }

    [TestMethod]
    public void RamAndVram_UseTheirOwnValues()
    {
        var models = new[] { M("a", 1, "#1", ram: 4, vram: 6) };
        var ram = ModelShares.Ram(models, 8, 16)!;
        var vram = ModelShares.Vram(models, 7, 24)!;
        Assert.AreEqual(4, ram.Parts[0].Value, 1e-9);
        Assert.AreEqual(25, ram.Width(ram.Parts[0].Value), 1e-9);
        Assert.AreEqual(6, vram.Parts[0].Value, 1e-9);
        Assert.AreEqual(1, vram.Rest, 1e-9);
        Assert.AreEqual(24, vram.Max);
    }

    [TestMethod]
    public void DiskRead_OnlyModelsOnThatDrive()
    {
        var models = new[]
        {
            M("on-s", 1, "#1", path: @"S:\models\a.gguf", pids: new[] { 10, 11 }),
            M("on-c", 2, "#2", path: @"C:\models\b.gguf", pids: new[] { 20 }),
        };
        var procs = new[] { new ProcessIoRow(10, "llama-server", 300, 0), new ProcessIoRow(11, "engine", 100, 0), new ProcessIoRow(20, "llama-server", 50, 0) };
        var bar = ModelShares.DiskRead(models, procs, "S", 412)!;
        Assert.AreEqual(1, bar.Parts.Count);
        Assert.AreEqual("on-s", bar.Parts[0].Name);
        Assert.AreEqual(400, bar.Parts[0].Value, 1e-9);
        Assert.AreEqual(12, bar.Rest, 1e-9);
        Assert.IsNull(ModelShares.DiskRead(models, procs, "S", 0));
        Assert.IsNull(ModelShares.DiskRead(models, procs, "D", 100));
    }
}
