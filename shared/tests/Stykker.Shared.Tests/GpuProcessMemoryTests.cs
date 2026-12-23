using Stykker.Shared.Windows;

namespace Stykker.Shared.Tests;

// Grafikspeicher je Prozess: Windows führt jeden Prozess je Adapter einzeln; gezählt wird nur die Karte mit der größten
// Belegung, und ein Wert über dem VRAM der Karte ist ein Messfehler (Stream Deck mit 48 GB auf einer 24-GB-Karte)
public class GpuProcessMemoryTests
{
    private const double Mb = 1048576.0;
    private const string Nv = "luid_0x00000000_0x0000D1A3", Intel = "luid_0x00000000_0x0000B2C4", Basic = "luid_0x00000000_0x00010001";

    [Theory]
    [InlineData("pid_42_luid_0x00000000_0x0000D1A3_phys_0", "0x00000000_0x0000D1A3")]
    [InlineData("pid_42_luid_0x0_0x1", "0x0_0x1")]
    [InlineData("pid_42_0x0_0x1_phys_0", "")]
    public void TheAdapterIsTakenFromTheInstanceName(string instance, string expected) =>
        Assert.Equal(expected, GpuProcessMemoryQuery.LuidOf(instance));

    [Fact]
    public void OnlyTheBusiestAdapterCountsSoAProcessIsNotAddedUpOverAllAdapters()
    {
        var rows = GpuProcessMemoryQuery.Combine(new[]
        {
            ($"pid_10_{Nv}_phys_0", 18000 * Mb),     // llama-server auf der NVIDIA
            ($"pid_20_{Nv}_phys_0", 300 * Mb),       // Stream Deck auf der NVIDIA ...
            ($"pid_20_{Intel}_phys_0", 900 * Mb),    // ... und auf der internen Grafik
            ($"pid_20_{Basic}_phys_0", 900 * Mb),    // ... und auf dem Basistreiber
            ("_Total", 5 * Mb),
        });

        Assert.Equal(2, rows.Count);
        Assert.Equal(18000, rows.Single(r => r.Pid == 10).Value, 3);
        Assert.Equal(300, rows.Single(r => r.Pid == 20).Value, 3);
    }

    [Fact]
    public void AProcessAboveTheCardsVramIsDroppedAsAMeasuringError()
    {
        var rows = GpuProcessMemoryQuery.Combine(new[]
        {
            ($"pid_10_{Nv}_phys_0", 6000 * Mb),
            ($"pid_20_{Nv}_phys_0", 49900 * Mb),
        }, capMb: 24576);

        Assert.Equal(new[] { 10 }, rows.Select(r => r.Pid));
    }

    [Fact]
    public void AnOutlierOnAnotherAdapterDoesNotWinTheChoiceOfTheCard()
    {
        var rows = GpuProcessMemoryQuery.Combine(new[]
        {
            ($"pid_10_{Nv}_phys_0", 18000 * Mb),
            ($"pid_20_{Intel}_phys_0", 49900 * Mb),
        }, capMb: 24576);

        Assert.Equal(new[] { 10 }, rows.Select(r => r.Pid));
    }

    [Fact]
    public void WithoutAKnownCardSizeNothingIsDroppedAndAnEmptyCounterGivesNoRows()
    {
        Assert.Single(GpuProcessMemoryQuery.Combine(new[] { ($"pid_20_{Nv}_phys_0", 49900 * Mb) }));
        Assert.Empty(GpuProcessMemoryQuery.Combine(Array.Empty<(string, double)>(), 24576));
    }
}
