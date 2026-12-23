using Stykker.Shared.Gpu;

namespace Stykker.Shared.Windows;

// GPU-Auslastung in Prozent („GPU Engine", wie im Task-Manager) – je Prozess (ein Prozess hat mehrere Einträge:
// mehrere Engines, mehrere Grafikprozessoren) und je Engine-Art über alle Prozesse zusammen. Beides aus einem
// Durchgang, weil der Zähler eine Rate liefert und eine zweite Abtastung im selben Takt null ergäbe.
public sealed class GpuUtilQuery : IDisposable
{
    private readonly IntPtr _query, _counter;
    private readonly bool _ok;

    public GpuUtilQuery()
    {
        _ok = Pdh.Open(@"\GPU Engine(*)\Utilization Percentage", out _query, out _counter);
        if (_ok) Pdh.Collect(_query);   // Prozent-Zähler brauchen eine erste Abtastung
    }

    // null, wenn der Zähler fehlt: dann wäre „0 %" eine Behauptung, die niemand gemessen hat.
    public GpuUtilSample? Read()
    {
        if (!_ok || !Pdh.Collect(_query)) return null;
        var byPid = new Dictionary<int, double>();
        var byEngine = new Dictionary<string, double>();
        foreach (var (name, value) in Pdh.Values(_counter, Pdh.FmtDouble))
        {
            if (value <= 0) continue;
            int pid = Pdh.PidOf(name);
            if (pid != 0) byPid[pid] = byPid.GetValueOrDefault(pid) + value;
            var engine = Pdh.EngineOf(name);
            if (engine.Length > 0) byEngine[engine] = byEngine.GetValueOrDefault(engine) + value;
        }
        return new GpuUtilSample(
            byPid.Select(kv => new GpuProcRow(kv.Key, Math.Min(100.0, kv.Value))).ToArray(),
            byEngine.Select(kv => new GpuEngineRow(kv.Key, Math.Round(kv.Value, 1))).ToArray());
    }

    public void Dispose() => Pdh.Close(_query);
}

// Grafikspeicher je Prozess in MB (dediziert). Teuer: diese Abfrage zählt jeden Grafikprozess der Maschine auf
// einmal durch – der Taktgeber ruft sie deshalb nur alle paar Sekunden auf.
// Windows führt einen Prozess je Grafikadapter einzeln ("pid_<PID>_luid_<Adapter>_phys_<n>"): NVIDIA, interne
// Grafik, Basistreiber. Alle zu addieren zählte geteilte Speicherblöcke mehrfach (Stream Deck kam so auf 48 GB bei
// einer 24-GB-Karte). Gezählt wird deshalb nur der Adapter mit der größten Belegung – die Karte mit den Modellen.
public sealed class GpuProcessMemoryQuery : IDisposable
{
    private readonly IntPtr _query, _counter;
    private readonly bool _ok;

    public GpuProcessMemoryQuery() => _ok = Pdh.Open(@"\GPU Process Memory(*)\Dedicated Usage", out _query, out _counter);

    // null, wenn der Zähler fehlt (sonst stünde dort ein falsches „0 MB").
    // capMb: VRAM der Karte, wenn bekannt. Ein Prozess darüber ist ein Messfehler des Zählers (Microsoft KB 4490156)
    // und fällt weg, statt den Balken zu füllen.
    public IReadOnlyList<GpuProcRow>? Read(double? capMb = null)
    {
        if (!_ok || !Pdh.Collect(_query)) return null;
        return Combine(Pdh.Values(_counter, Pdh.FmtLarge), capMb);
    }

    // Rohwerte (Instanzname, Byte) → MB je Prozess, nur auf dem Adapter mit der größten Summe; über capMb weg
    public static IReadOnlyList<GpuProcRow> Combine(IEnumerable<(string Name, double Value)> values, double? capMb = null)
    {
        // erst je Adapter und Prozess zusammenfassen und Ausreißer verwerfen, dann den Adapter wählen – sonst gewänne ein
        // Ausreißer auf der internen Grafik die Wahl und die Modelle auf der NVIDIA verschwänden
        var rows = values.Where(v => v.Value > 0).Select(v => (Pid: Pdh.PidOf(v.Name), Luid: LuidOf(v.Name), Mb: v.Value / 1048576.0))
                         .Where(r => r.Pid != 0)
                         .GroupBy(r => (r.Luid, r.Pid)).Select(g => (g.Key.Luid, g.Key.Pid, Mb: g.Sum(r => r.Mb)))
                         .Where(r => capMb is not double cap || cap <= 0 || r.Mb <= cap).ToList();
        if (rows.Count == 0) return Array.Empty<GpuProcRow>();
        var main = rows.GroupBy(r => r.Luid).OrderByDescending(g => g.Sum(r => r.Mb)).First().Key;
        return rows.Where(r => r.Luid == main).Select(r => new GpuProcRow(r.Pid, r.Mb)).ToArray();
    }

    // "pid_42_luid_0x00000000_0x0000D1A3_phys_0" → "0x00000000_0x0000D1A3"; leer ohne Adapter im Namen
    public static string LuidOf(string instance)
    {
        int i = instance.IndexOf("_luid_", StringComparison.Ordinal);
        if (i < 0) return "";
        int start = i + 6, end = instance.IndexOf("_phys_", start, StringComparison.Ordinal);
        return end < 0 ? instance[start..] : instance[start..end];
    }

    public void Dispose() => Pdh.Close(_query);
}

// Grafikspeicher eines einzelnen Prozesses in GB: dediziert und geteilt (über die Instanz "pid_<PID>_…"). Für die
// Zeilen der Server in StykkerLLM. null, wenn der Zähler fehlt.
public sealed class GpuPidMemoryQuery : IDisposable
{
    private const double Gib = 1073741824.0;
    private readonly IntPtr _query, _dedicated, _shared;
    private readonly bool _ok;

    public GpuPidMemoryQuery(int pid)
    {
        _ok = Pdh.Open(new[]
        {
            $@"\GPU Process Memory(pid_{pid}_*)\Dedicated Usage",
            $@"\GPU Process Memory(pid_{pid}_*)\Shared Usage",
        }, out _query, out var counters);
        if (counters.Length == 2) { _dedicated = counters[0]; _shared = counters[1]; }
    }

    public (double DedicatedGb, double SharedGb)? Read()
    {
        if (!_ok || !Pdh.Collect(_query)) return null;
        return (Sum(_dedicated) / Gib, Sum(_shared) / Gib);
    }

    private static double Sum(IntPtr counter) => Pdh.Values(counter, Pdh.FmtLarge).Sum(v => v.Value);

    public void Dispose() => Pdh.Close(_query);
}
