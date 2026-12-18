namespace StykkerLlm.Core;

// Die CPU-Zahl der Serverkarte: die Last des ganzen PCs (dieselbe Messung wie SYS, SystemCounters), nicht nur die
// CPU-Zeit des Modell-Servers – sonst fehlt alles, was nebenher rechnet (etwa ein CUDA-Build), und die Karte zeigt
// 4 %, während alle Kerne voll sind. Der Anteil des Servers steht im Tooltip. Ohne Systemwert (alter Host) bleibt
// der Serverwert, mit dem bisherigen Tooltip.
public static class CardCpu
{
    public sealed record Shown(double Percent, string Tip);

    public static Shown? Of(SystemSample? system, double? serverPercent) =>
        system is { } s ? new(s.CpuPercent, Strings.CardCpuSystem(s.Cores, serverPercent))
        : serverPercent is double p ? new(p, Strings.CardCpu)
        : null;
}
