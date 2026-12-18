using Stykker.Shared.Disk;
using Stykker.Shared.Hardware;

namespace StykkerLlm.Core;

// Welcher Teil eines Hardware-Werts auf die laufenden Modell-Server entfällt – für die Leiste „Hardware“ (Variante A aus
// llm/docs/design/mockup-model-share.html). Jeder Wert zeigt weiter den ganzen PC; die Modelle stehen darin in ihrer
// Farbe, der Rest des PCs grau gestreift. Die Rechnung und die Farben sind die gemeinsamen (Stykker.Shared ShareBar);
// hier steht nur, welche Prozesse ein Modell sind. Die Farbe hängt am Port.
public static class ModelShares
{
    // Ein laufender Modell-Server mit seiner Farbe und dem, was er gerade verbraucht (null = nicht gemessen)
    public sealed record Model(string Key, string Name, int Port, string Color, IReadOnlyList<int> Pids, string? ModelPath,
        double? CpuPercent, double? RamGb, double? VramGb);

    // Die laufenden Server dieses PCs (online, mit Prozess) mit Farbe und Verbrauch
    public static IReadOnlyList<Model> Of(IEnumerable<ServerWatcher> servers)
    {
        var running = servers.Where(s => s.Online && s.Pid != null).ToList();
        var colors = ShareBar.Colors(running.Select(s => (s.Key, s.Info.Port)));
        var io = DiskHints.ServersOf(running);
        return running.Select((s, i) => new Model(s.Key, s.Name, s.Info.Port, colors[s.Key], io[i].Pids, io[i].ModelPath,
            s.CpuPercent, s.RamGb, s.VramGb)).OrderBy(m => m.Port).ToList();
    }

    public static ShareBar.Bar? Cpu(IReadOnlyList<Model> models, double systemPercent) =>
        ShareBar.Split(systemPercent, 100, models.Select(m => (m.Name, m.Color, m.CpuPercent)));

    public static ShareBar.Bar? Ram(IReadOnlyList<Model> models, double usedGb, double totalGb) =>
        ShareBar.Split(usedGb, totalGb, models.Select(m => (m.Name, m.Color, m.RamGb)));

    public static ShareBar.Bar? Vram(IReadOnlyList<Model> models, double usedGb, double totalGb) =>
        ShareBar.Split(usedGb, totalGb, models.Select(m => (m.Name, m.Color, m.VramGb)));

    // Lesen von einem Laufwerk: die Modelle, deren Datei dort liegt, mit der Lesemenge ihrer Prozesse. Das Ganze ist die
    // Lesemenge des Laufwerks – der Balken zeigt, wer davon liest, nicht wie voll die Platte ist.
    public static ShareBar.Bar? DiskRead(IReadOnlyList<Model> models, IReadOnlyList<ProcessIoRow> processes, string letter, double? volumeReadBps)
    {
        if (volumeReadBps is not double total || total <= 0) return null;
        var readByPid = new Dictionary<int, double>();
        foreach (var p in processes) readByPid[p.Pid] = readByPid.GetValueOrDefault(p.Pid) + p.ReadBytesPerSec;
        var onDrive = models.Where(m => string.Equals(DiskHints.DriveOf(m.ModelPath), letter.TrimEnd(':'), StringComparison.OrdinalIgnoreCase));
        return ShareBar.Split(total, total, onDrive.Select(m => (m.Name, m.Color, (double?)m.Pids.Distinct().Sum(pid => readByPid.GetValueOrDefault(pid)))));
    }
}
