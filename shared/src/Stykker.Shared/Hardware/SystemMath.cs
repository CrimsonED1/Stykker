namespace Stykker.Shared.Hardware;

// Die Umrechnung der Prozessor- und Speicherwerte ohne Windows-Aufrufe (testbar mit Testdaten).
public static class SystemMath
{
    public const double Gib = 1024.0 * 1024 * 1024;

    // Auslastung in Prozent aus zwei Abtastungen der Gesamtzeiten (GetSystemTimes). Die Kernelzeit enthält die
    // Leerlaufzeit, deshalb zählt die Summe aus Kernel und User als Gesamtzeit. null, wenn seit der letzten
    // Abtastung keine Zeit vergangen ist (dann bleibt der letzte Wert stehen, statt auf null zu springen).
    public static double? CpuPercent(long idle, long kernel, long user, long prevIdle, long prevKernel, long prevUser)
    {
        long dIdle = idle - prevIdle, dTotal = (kernel - prevKernel) + (user - prevUser);
        if (dTotal <= 0) return null;
        return Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
    }

    // „Prozessor-Nutzung“ wie im Task-Manager aus den Instanzen von \Processor Information(*)\% Processor Utility:
    // "_Total" ist die Gesamtlast, "Gruppe,Kern" (etwa "0,3") je logischem Kern, "0,_Total" (Summe einer Gruppe) fällt weg.
    // Anders als die reine Prozessorzeit rechnet Utility den Takt ein (Turbo über, Stromsparen unter Nennfrequenz) –
    // deshalb steht der Task-Manager unter Last oft deutlich höher. Werte auf 0–100 begrenzt, wie im Task-Manager.
    public static (double? Total, double[]? Cores) Utility(IEnumerable<(string Name, double Value)> instances)
    {
        double? total = null;
        var cores = new List<(int Group, int Core, double Load)>();
        foreach (var (name, value) in instances)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) continue;
            var load = Math.Clamp(value, 0, 100);
            if (name == "_Total") { total = load; continue; }
            var parts = name.Split(',');
            if (parts.Length == 2 && int.TryParse(parts[0], out int g) && int.TryParse(parts[1], out int c)) cores.Add((g, c, load));
        }
        return (total, cores.Count == 0 ? null : cores.OrderBy(x => x.Group).ThenBy(x => x.Core).Select(x => x.Load).ToArray());
    }

    // Auslastung eines Kerns aus den Zeiten je Kern (Leerlauf und Gesamt, Gesamt enthält den Leerlauf).
    public static double CoreLoad(long totalDelta, long idleDelta) =>
        totalDelta > 0 ? Math.Clamp(100.0 * (totalDelta - idleDelta) / totalDelta, 0, 100) : 0;

    // Die größten Programme nach Arbeitsspeicher (Working Set). Gleichnamige Prozesse werden zusammengefasst, Prozesse
    // mit PID 4 und darunter (System und Dienste des Kerns) bleiben weg. Ergebnis in GB, größte zuerst.
    public static List<(string Name, double Gb)> TopPrograms(IEnumerable<(int Pid, string Name, long WorkingSetBytes)> processes, int count)
    {
        var sums = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var (pid, name, bytes) in processes)
        {
            if (pid <= 4 || string.IsNullOrEmpty(name)) continue;
            sums[name] = sums.GetValueOrDefault(name) + bytes;
        }
        return sums.OrderByDescending(kv => kv.Value).Take(Math.Max(0, count))
                   .Select(kv => (kv.Key, kv.Value / Gib)).ToList();
    }
}
