using Stykker.Shared.Windows;
using StykkerHub.Core;

namespace StykkerHub.Platform.Windows;

// CPU (Prozessor-Nutzung wie im Task-Manager, gesamt und je Kern), RAM und Commit: dieselbe Messung wie SYS und LLM
// (Stykker.Shared, SystemCounters), damit alle Kacheln und Karten dieselbe Zahl zeigen.
public sealed class SysInfo
{
    private readonly SystemCounters _counters = new();

    public static readonly int Cores = SystemCounters.Cores;

    // Nach einer Pause (niemand hat zugesehen): Differenzen wären über die ganze Pause gemittelt – neu anfangen.
    public void Reset() => _counters.Reset();

    public SystemSample? Read() =>
        _counters.Read() is { } l
            ? new SystemSample(l.CpuPercent, l.Cores, l.RamUsedGb, l.RamTotalGb, l.CommitUsedGb, l.CommitLimitGb, l.CoreLoads)
            : null;
}
