using Stykker.Shared.Net;
using Stykker.Shared.Disk;
using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// N124 – Hardware-Leiste rechts, Variante C: die eingeklappte Form (MiniBar.Compact) zeigt je Feld nur Wert oder Prozent.
[TestClass]
public class N124_HwRailCTests
{
    private const double Mb = 1024.0 * 1024.0;

    private static GpuSample Gpu(double util = 72, double used = 14.2, double total = 24, double temp = 58) =>
        new("Example GPU", util, used, total, 200, 300, temp, 40, 2000, 2900, 10000, 10500, 0);

    private static SystemSample Sys(double cpu = 35, double used = 25.9, double total = 32) => new(cpu, 16, used, total, 30, 40);

    private static DiskSample Disks(params VolumeRow[] volumes) =>
        new(new DateTime(2026, 12, 16, 12, 0, 0), new[]
        {
            new PhysicalDiskRow(0, DiskKind.Nvme, "A", 10 * Mb, 20 * Mb, 30, 0.1),
        }, volumes);

    private static VolumeRow Vol(string letter, double total, double free) => new(letter, "", "NTFS", total, free, 0, DiskKind.Nvme, 0, 0, 0, 0);

    private static MiniCell Cell(string key, IReadOnlyList<MiniCell> cells) => cells.Single(c => c.Key == key);

    [TestMethod]
    public void CompactShowsPercentForSharesAndDegreesForTheTemperature()
    {
        var cells = MiniBar.Build(Gpu(), Sys(), Disks(Vol("C", 1e12, 3e11)), new NetSample(2 * Mb, 12 * Mb, 1e9 / 8));
        Assert.AreEqual("59%", MiniBar.Compact(Cell("vram", cells)));    // 14.2 von 24 GB
        Assert.AreEqual("72%", MiniBar.Compact(Cell("gpu", cells)));
        Assert.AreEqual("35%", MiniBar.Compact(Cell("cpu", cells)));
        Assert.AreEqual("81%", MiniBar.Compact(Cell("ram", cells)));    // belegt 25.9 von 32 GB
        Assert.AreEqual("70%", MiniBar.Compact(Cell("disk", cells)));   // C: 70 % belegt
        Assert.AreEqual("58°", MiniBar.Compact(Cell("temp", cells)));
    }

    [TestMethod]
    public void MissingValuesStayADash()
    {
        var cells = MiniBar.Build(null, null, null, null);
        Assert.IsTrue(cells.All(c => MiniBar.Compact(c) == MiniBar.None));
    }

    [TestMethod]
    public void RatesWithoutAKnownLinkKeepTheirText()
    {
        // ohne Verbindungsgeschwindigkeit gibt es keinen Anteil: der Text bleibt (die Leiste kürzt ihn)
        var net = MiniBar.Network(new NetSample(2.1 * Mb, 12.5 * Mb, 0));
        Assert.AreEqual(net.Value, MiniBar.Compact(net));
        // mit bekannter Verbindung wird daraus ein Prozent
        var link = MiniBar.Network(new NetSample(0, 12.5 * Mb, 1e9 / 8));
        Assert.AreEqual("10%", MiniBar.Compact(link));   // 12.5 MB/s von 1 Gbit/s
    }

    [TestMethod]
    public void CompactNeverShowsMoreThanAHundredPercent()
    {
        var cells = MiniBar.Build(Gpu(used: 30, total: 24), null, null, null);   // mehr belegt als da ist
        Assert.AreEqual("100%", MiniBar.Compact(Cell("vram", cells)));
    }
}
