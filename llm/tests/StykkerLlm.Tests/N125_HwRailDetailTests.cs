using Stykker.Shared.Net;
using Stykker.Shared.Disk;
using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// N125 – Hardware-Leiste rechts, ausgeklappt: die zweite Zeile je Feld (MiniBar.Detail) und der Anteil je Programm (MiniBar.Percent)
[TestClass]
public class N125_HwRailDetailTests
{
    private const double Mb = 1024.0 * 1024.0;

    private static GpuSample Gpu(double power = 213, double limit = 300, double mhz = 2010, double temp = 64, ulong throttle = 0) =>
        new("Example GPU", 70, 18, 24, power, limit, temp, 40, mhz, 2900, 10000, 10500, throttle);

    private static SystemSample Sys(double[]? cores = null) => new(35, 16, 24, 64, 30, 60, cores);

    private static DiskSample Disks(double? busy) =>
        new(new DateTime(2026, 12, 16, 12, 0, 0), new[] { new PhysicalDiskRow(0, DiskKind.Nvme, "A", 10 * Mb, 20 * Mb, busy, 0.1) },
            new[]
            {
                new VolumeRow("C", "", "NTFS", 1e12, 6e11, 0, DiskKind.Nvme, 0, 0, 0, 0),
                new VolumeRow("D", "", "NTFS", 4e12, 1e12, 0, DiskKind.Hdd, 0, 0, 0, 0),
            });

    [TestMethod]
    public void VramShowsFreeAndShare()
    {
        Assert.AreEqual("6.0 GB free · 75%", MiniBar.Detail("vram", Gpu(), null, null, null));
    }

    [TestMethod]
    public void GpuShowsPowerAndClockAndLeavesOutWhatIsNotMeasured()
    {
        Assert.AreEqual("213 / 300 W · 2010 MHz", MiniBar.Detail("gpu", Gpu(), null, null, null));
        Assert.AreEqual("213 W", MiniBar.Detail("gpu", Gpu(limit: 0, mhz: 0), null, null, null));
        Assert.IsNull(MiniBar.Detail("gpu", Gpu(power: 0, mhz: 0), null, null, null));
    }

    [TestMethod]
    public void CpuAndRamShowCoresUsedAndCommit()
    {
        Assert.AreEqual("16 cores · busiest core 88%", MiniBar.Detail("cpu", null, Sys(new[] { 10.0, 88.0, 40.0 }), null, null));
        Assert.AreEqual("16 cores", MiniBar.Detail("cpu", null, Sys(), null, null));
        Assert.AreEqual("24.0 / 64 GB · 38% · commit 50%", MiniBar.Detail("ram", null, Sys(), null, null));
    }

    [TestMethod]
    public void DisksShowTheFullestDriveAndTheBusiestDisk()
    {
        // D: ist zu 75 % voll, C: zu 40 %
        StringAssert.StartsWith(MiniBar.Detail("disk", null, null, Disks(34), null), DiskFormat.Size(1e12) + " free of " + DiskFormat.Size(4e12));
        StringAssert.EndsWith(MiniBar.Detail("disk", null, null, Disks(34), null), "· 2 drives");
        Assert.AreEqual("read / write · busiest disk 34%", MiniBar.Detail("io", null, null, Disks(34), null));
        Assert.AreEqual("read / write", MiniBar.Detail("io", null, null, Disks(null), null));
    }

    [TestMethod]
    public void NetworkAndTemperature()
    {
        Assert.AreEqual("received / sent · 1 Gbit/s", MiniBar.Detail("net", null, null, null, new NetSample(Mb, Mb, 1e9 / 8)));
        Assert.AreEqual(Strings.GpuClocksFree, MiniBar.Detail("temp", Gpu(), null, null, null));
        StringAssert.StartsWith(MiniBar.Detail("temp", Gpu(throttle: 0x20), null, null, null), Strings.GpuClocksLimited);
    }

    [TestMethod]
    public void NothingMeasuredMeansNoDetail()
    {
        foreach (var key in new[] { "vram", "gpu", "cpu", "ram", "disk", "io", "net", "temp" })
            Assert.IsNull(MiniBar.Detail(key, null, null, null, null), key);
    }

    [TestMethod]
    public void PercentIsWholeAndNeverAboveAHundred()
    {
        Assert.AreEqual("76%", MiniBar.Percent(18.3 / 24));
        Assert.AreEqual("100%", MiniBar.Percent(1.4));
        Assert.AreEqual("0%", MiniBar.Percent(double.NaN));
    }
}
