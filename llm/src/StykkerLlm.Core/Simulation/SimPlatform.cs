using Stykker.Shared.Net;
using Stykker.Shared.Disk;

namespace StykkerLlm.Core;

// Die Plattform der Simulation: lauschende Ports, Prozesse, GPU- und Systemwerte kommen aus der SimWorld.
// Beenden wirkt nur auf die Simulation. GPU- und Systemwerte lassen sich im Simulator abschalten (dann "nicht verfügbar").
public sealed class SimPlatform : IPlatform
{
    private readonly SimWorld _w;
    private readonly DateTime _t0 = DateTime.Now;
    private readonly Random _noise = new(7);

    // Eine Sprachausgabe als Python-Skript ohne Port (GpuModels.cs): Starter der venv und der Prozess, der rechnet
    private const int TtsLauncherPid = 40050, TtsPid = 40051;
    private const double TtsGb = 0.9;

    private const int ExplorerPid = 40001, ClientBase = 40100;
    private static readonly (string Exe, string Cmd)[] Clients =
    {
        (@"C:\sim\clients\opencode.exe", ""), (@"C:\sim\clients\aider.exe", ""), (@"C:\sim\clients\node.exe", ""),
    };

    public SimPlatform(SimWorld world) => _w = world;

    public int ProcessorCount => 16;
    public string? GpuDriver => _w.ShowGpu ? "sim-1.0" : null;

    private double Elapsed => (DateTime.Now - _t0).TotalSeconds;

    // ── Netz ──

    public IReadOnlyList<ListenerInfo> ReadListeners()
    {
        var list = new List<ListenerInfo>();
        foreach (var s in _w.Servers)
        {
            list.Add(new ListenerInfo("127.0.0.1", s.Port, s.Pid));
            if (s.Spec.Kind == BackendKind.LmStudio) list.Add(new ListenerInfo("127.0.0.1", s.EnginePort, s.EnginePid));
        }
        return list;
    }

    // Verbindungen simulierter Clients zu Servern, die gerade arbeiten oder vor Kurzem gearbeitet haben
    public IReadOnlyList<ConnectionInfo> ReadConnections()
    {
        var list = new List<ConnectionInfo>();
        int i = 0;
        foreach (var s in _w.Servers)
        {
            if (!s.HasEngine) { i++; continue; }
            bool recent = s.BusySlots > 0 || (DateTime.Now - s.LastActivity).TotalSeconds < 20;
            if (!recent) { i++; continue; }
            int port = s.Spec.Kind == BackendKind.LmStudio ? s.Port : s.Port;
            list.Add(new ConnectionInfo("127.0.0.1", 52000 + i, "127.0.0.1", port, ClientBase + i % Clients.Length));
            if (i % 2 == 0) list.Add(new ConnectionInfo("127.0.0.1", 53000 + i, "127.0.0.1", port, ClientBase + (i + 1) % Clients.Length));
            i++;
        }
        return list;
    }

    // ── Prozesse ──

    private SimWorld.Server? ByPid(int pid, out bool engine)
    {
        engine = false;
        foreach (var s in _w.Servers)
        {
            if (s.Pid == pid) return s;
            if (s.EnginePid == pid && pid != 0) { engine = true; return s; }
        }
        return null;
    }

    public long? ProcessStartTicks(int pid)
    {
        if (pid is ExplorerPid) return 500;
        if (pid is TtsLauncherPid or TtsPid) return _t0.ToFileTime();
        if (pid >= ClientBase && pid < ClientBase + Clients.Length) return 600 + pid;
        var s = ByPid(pid, out bool eng);
        return s == null ? null : eng ? s.StartTicks + 1 : s.StartTicks;
    }

    public ProcessDetails? ReadProcessBasic(int pid) =>
        ReadProcess(pid) is { } d ? d with { CommandLine = null, WorkingDir = null, Environment = new Dictionary<string, string>() } : null;

    public ProcessDetails? ReadProcess(int pid)
    {
        if (pid == ExplorerPid) return new ProcessDetails(pid, 500, 4, @"C:\Windows\explorer.exe", null, null, new Dictionary<string, string>());
        if (pid >= ClientBase && pid < ClientBase + Clients.Length)
            return new ProcessDetails(pid, 600 + pid, ExplorerPid, Clients[pid - ClientBase].Exe, "\"" + Clients[pid - ClientBase].Exe + "\"", @"C:\sim", new Dictionary<string, string>());
        if (pid is TtsLauncherPid or TtsPid)
            return new ProcessDetails(pid, _t0.ToFileTime(), pid == TtsPid ? TtsLauncherPid : ExplorerPid,
                pid == TtsPid ? @"C:\sim\python312\python.exe" : @"C:\sim\demo-tts\venv\Scripts\python.exe",
                "\"C:\\sim\\demo-tts\\venv\\Scripts\\python.exe\" speak.py", @"C:\sim\demo-tts", new Dictionary<string, string>());
        var s = ByPid(pid, out bool eng);
        if (s == null) return null;
        var spec = s.Spec;
        if (spec.Strata)
            return eng
                ? new ProcessDetails(pid, s.StartTicks + 1, s.Pid, @"C:\sim\strata\engine\strata.exe", "\"C:\\sim\\strata\\engine\\strata.exe\" --max-context " + spec.Context, @"C:\sim\strata", new Dictionary<string, string>())
                : new ProcessDetails(pid, s.StartTicks, ExplorerPid, @"C:\sim\strata\.venv\Scripts\python.exe",
                    "\"C:\\sim\\strata\\.venv\\Scripts\\python.exe\" \"C:\\sim\\strata\\serve\\server.py\" --engine strata --config \"C:\\sim\\strata\\strata-" + spec.Model + ".json\" --port " + s.Port,
                    @"C:\sim\strata", new Dictionary<string, string>());
        switch (spec.Kind)
        {
            case BackendKind.Ollama:
                return new ProcessDetails(pid, s.StartTicks, ExplorerPid, @"C:\sim\ollama\ollama.exe", "\"C:\\sim\\ollama\\ollama.exe\" serve", @"C:\sim\ollama", new Dictionary<string, string>());
            case BackendKind.Vllm:
                // Wie ein echter vLLM: ein Python-Prozess mit „-m vllm…“ – genau der Fall, für den die Erkennung
                // eine Ausnahme hat (ServerDiscovery.IsExcludedFromProbe)
                return new ProcessDetails(pid, s.StartTicks, ExplorerPid, @"C:\sim\vllm\.venv\Scripts\python.exe",
                    "\"C:\\sim\\vllm\\.venv\\Scripts\\python.exe\" -m vllm.entrypoints.openai.api_server --model " + spec.Model +
                    " --served-model-name " + spec.Model + " --port " + s.Port + " --max-model-len " + spec.Context,
                    @"C:\sim\vllm", new Dictionary<string, string>());
            case BackendKind.LmStudio when !eng:
                return new ProcessDetails(pid, s.StartTicks, ExplorerPid, @"C:\sim\LM Studio\LM Studio.exe", null, @"C:\sim\LM Studio", new Dictionary<string, string>());
            case BackendKind.LmStudio:
            {
                string cmd = "\"C:\\sim\\lmstudio\\llama-server.exe\" --model " + ModelArg(s) + " --host 127.0.0.1 --port " + s.EnginePort +
                             " --api-key " + s.ApiKey + " --ctx-size " + spec.Context + " --parallel " + spec.Slots;
                return new ProcessDetails(pid, s.StartTicks + 1, s.Pid, @"C:\sim\lmstudio\llama-server.exe", cmd, @"C:\sim\lmstudio", new Dictionary<string, string>());
            }
            default:
            {
                string cmd = "\"C:\\sim\\llama\\llama-server.exe\" -m " + ModelArg(s) + " --port " + s.Port + " --alias " + CmdLine.Quote(spec.Name.Length > 0 ? spec.Name : spec.Model) +
                             " -ngl 99 -c " + spec.Context + " -np " + spec.Slots + " --jinja" + (spec.ExtraArgs.Length > 0 ? " " + spec.ExtraArgs : "") +
                             (s.LogPath != null ? " --log-file " + CmdLine.Quote(s.LogPath) : "");
                return new ProcessDetails(pid, s.StartTicks, ExplorerPid, @"C:\sim\llama\llama-server.exe", cmd, @"C:\sim\llama",
                    new Dictionary<string, string> { ["LLAMA_ARG_CTX_SIZE"] = spec.Context.ToString() });
            }
        }
    }

    // Die Modelldatei auf der Kommandozeile: der GGUF-Kopf im ModelDir, sonst ein erfundener Pfad wie bisher
    private static string ModelArg(SimWorld.Server s) => s.ModelPath != null ? CmdLine.Quote(s.ModelPath) : "C:\\models\\" + s.Spec.Model + ".gguf";

    public string? ProcessName(int pid) => ReadProcess(pid) is { ImagePath: { } p } ? ProcPath.Stem(p) : null;

    public IReadOnlyList<(int Pid, string Name)> ChildProcesses(int pid)
    {
        var s = ByPid(pid, out bool eng);
        return s is { Spec.Strata: true } && !eng ? new[] { (s.EnginePid, "strata") } : Array.Empty<(int, string)>();
    }

    // Beenden wirkt nur auf die Simulation
    public StopOutcome Terminate(int pid, long expectedStartTicks, out string? error)
    {
        error = null;
        return _w.Terminate(pid, expectedStartTicks);
    }

    // ── Messwerte ──

    // Nachladen von der Platte: ein Modell mit Experten auf dem Prozessor (--n-cpu-moe, --cpu-moe) passt im Simulator nicht
    // ganz in den RAM – beim Schreiben holt es Seiten von der Platte, rund 70 % der Datei liegen im Arbeitsspeicher.
    // Alle anderen liegen ganz im Speicher und haben nur ein paar Seitenfehler.
    private readonly Dictionary<int, (double Faults, DateTime At)> _faults = new();

    private static bool Streams(SimWorld.Server s) => s.Spec.ExtraArgs.Contains("cpu-moe", StringComparison.Ordinal);

    public long? ReadHardFaults(int pid)
    {
        var s = ByPid(pid, out _);
        if (s == null) return null;
        var now = DateTime.Now;
        lock (_faults)
        {
            var (f, at) = _faults.TryGetValue(pid, out var v) ? v : (1200.0 + pid % 500, now);
            bool writing = s.Slots.Any(sl => sl.Busy && !sl.Prompting);
            double rate = Streams(s) && writing ? 2400 + _noise.NextDouble() * 900 : 1.5;
            f += rate * Math.Max(0, (now - at).TotalSeconds);
            _faults[pid] = (f, now);
            return (long)f;
        }
    }

    public MappedFileResidency? ReadMappedResidency(int pid, string filePath)
    {
        var s = ByPid(pid, out _);
        if (s?.ModelPath == null || !string.Equals(Path.GetFullPath(s.ModelPath), Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase)) return null;
        // Die ganze Datei ist eingeblendet; im Arbeitsspeicher liegt vom Teil, der eingeblendet bleibt (CPU_Mapped), rund 70 %
        long mapped = (long)(s.Spec.ModelGb * 1073741824.0);
        double frac = SimGguf.CpuShare(s.Spec) * (Streams(s) ? 0.66 + _noise.NextDouble() * 0.06 : 1.0);
        const int sampled = 65536;
        return new MappedFileResidency(mapped, (long)(mapped * frac), sampled, (int)(sampled * frac));
    }

    public ProcessUsage? ReadUsage(int pid)
    {
        var s = ByPid(pid, out bool eng);
        if (s == null) return null;
        bool mainOfLm = (s.Spec.Kind == BackendKind.LmStudio || s.Spec.Strata) && !eng;   // Programm bzw. Python-Server; die Arbeit macht die Engine
        double ws = mainOfLm ? 0.35 : 0.5 + s.Spec.ModelGb * 0.12;
        return new ProcessUsage(ws, ws * 1.1, TimeSpan.FromSeconds(mainOfLm ? Elapsed * 0.01 : s.CpuSeconds));
    }

    private sealed class Query : IGpuMemoryQuery
    {
        private readonly Func<(double, double)?> _read;
        public Query(int pid, Func<(double, double)?> read) { Pid = pid; _read = read; }
        public int Pid { get; }
        public (double DedicatedGb, double SharedGb)? Read() => _read();
        public void Dispose() { }
    }

    public IGpuMemoryQuery? OpenGpuMemory(int pid)
    {
        if (ByPid(pid, out bool eng) == null) return null;
        return new Query(pid, () =>
        {
            if (!_w.ShowGpu) return null;
            var s = ByPid(pid, out bool e2);
            if (s == null) return null;
            if (s.Spec.Kind == BackendKind.LmStudio && !e2) return (0.2, 0.0);
            if (s.Spec.Strata && !e2) return (0.0, 0.0);
            if (s.Spec.Kind == BackendKind.Ollama && !s.Loaded) return (0.0, 0.0);
            return (_w.ServerVramGb(s), 0.0);
        });
    }

    // Zwei simulierte Laufwerke: eine NVMe mit dem Systemvolume und eine HDD mit einem Datenvolume. Die Last folgt den
    // Modellen (TotalLoad), damit die Karte und die Seite etwas zeigen. Namen und Größen sind erfunden.
    public DiskSample? ReadDisks()
    {
        double busy = _w.TotalLoad();
        double nvmeRead = 6e6 + busy * 1.1e9 * (0.8 + _noise.NextDouble() * 0.4);
        double nvmeWrite = 9e6 + busy * 35e6 * (0.5 + _noise.NextDouble());
        double hddRead = 1e6 + busy * 140e6 * (0.6 + _noise.NextDouble() * 0.8);
        double hddWrite = 0.2e6 + busy * 4e6;
        var disks = new List<PhysicalDiskRow>
        {
            new(0, DiskKind.Nvme, "Simulated NVMe 1 TB", nvmeRead, nvmeWrite, Math.Clamp(3 + busy * 70, 0, 100), 0.05 + busy * 0.8),
            new(1, DiskKind.Hdd, "Simulated HDD 4 TB", hddRead, hddWrite, Math.Clamp(1 + busy * 85, 0, 100), 0.1 + busy * 3),
        };
        var volumes = new List<VolumeRow>
        {
            new("C", "System", "NTFS", 1000e9, 412e9, 0, DiskKind.Nvme, nvmeRead * 0.9, nvmeWrite * 0.9, disks[0].BusyPercent, disks[0].QueueLength),
            new("D", "Data", "NTFS", 4000e9, 1510e9, 1, DiskKind.Hdd, hddRead, hddWrite, disks[1].BusyPercent, disks[1].QueueLength),
        };
        return new DiskSample(DateTime.Now, disks, volumes);
    }

    // Die Prozesse mit dem meisten Lesen: der Modellserver, der seine Gewichte nachlädt, wenn eines läuft
    public IReadOnlyList<ProcessIoRow>? ReadDiskProcesses(int count)
    {
        double busy = _w.TotalLoad();
        // Die PID eines geladenen Simulator-Servers, damit der Hinweis zur Karte passt (Zuordnung über die PID)
        var srv = _w.Servers.FirstOrDefault(s => s.HasEngine || s.Loaded);
        int serverPid = srv == null ? 40210 : srv.Spec.Kind == BackendKind.LmStudio || srv.Spec.Strata ? srv.EnginePid : srv.Pid;
        var rows = new List<ProcessIoRow>
        {
            new(serverPid, srv?.Spec.Kind == BackendKind.Ollama ? "ollama" : "llama-server", busy * 1.05e9 * (0.8 + _noise.NextDouble() * 0.4), busy * 2e6),
            new(40333, "browser", 1e6 + busy * 3e6, 0.4e6),
            new(40411, "backup-tool", 0, 0.2e6 + busy * 1e6),
        };
        return rows.Where(r => r.ReadBytesPerSec + r.WriteBytesPerSec > 0).OrderByDescending(r => r.ReadBytesPerSec + r.WriteBytesPerSec).Take(count).ToList();
    }

    public GpuSample? ReadGpu()
    {
        if (!_w.ShowGpu) return null;
        double busy = _w.TotalLoad();
        double util = Math.Clamp(3 + busy * 88 + (_noise.NextDouble() - 0.5) * 6, 0, 100);
        double used = Math.Min(_w.GpuTotalGb, _w.TotalVramGb());
        double power = 38 + util * 2.5;
        // PCIe: im Leerlauf fällt der Link wie bei echten Karten auf Gen 1 zurück; Durchsatz wächst mit der Last
        var pcie = new PcieInfo(busy > 0.05 ? 4 : 1, 16, 4, 16, 4, Math.Round(busy * 900 + _noise.NextDouble() * 20, 1), Math.Round(busy * 120 + _noise.NextDouble() * 5, 1));
        return new GpuSample(_w.GpuName, util, used, _w.GpuTotalGb, power, 300, 36 + util * 0.42, util * 0.55, 600 + util * 22, 2900, 13800, 14000, 0, pcie);
    }

    public SystemSample? ReadSystem()
    {
        if (!_w.ShowSystem) return null;
        double busy = _w.TotalLoad();
        var cores = Enumerable.Range(0, 16).Select(k => Math.Clamp((k % 4 == 0 ? 30 : 4) + busy * (k < 8 ? 40 : 12) + (_noise.NextDouble() - 0.5) * 8, 0, 100)).ToArray();
        return new SystemSample(Math.Clamp(6 + busy * 24 + (_noise.NextDouble() - 0.5) * 5, 0, 100), 16, 21.5 + busy * 2.0, 64, 30.2 + busy * 2.0, 78, cores);
    }

    public MemoryInfo? ReadMemoryInfo() => _w.ShowSystem ? new MemoryInfo("DDR5", 6000, 2, 64, 2) : null;

    // Netzwerk: etwas Grundrauschen, mehr, solange die Server rechnen (Anfragen kommen übers Netz); 2.5-Gbit-Adapter
    public NetSample? ReadNetwork()
    {
        if (!_w.ShowSystem) return null;
        double busy = _w.TotalLoad();
        double rx = (40 + busy * 900 + _noise.NextDouble() * 60) * 1024, tx = (12 + busy * 2600 + _noise.NextDouble() * 30) * 1024;
        return new NetSample(rx, tx, 2.5e9 / 8);
    }

    public IReadOnlyList<(string Name, double Gb)>? ReadGpuTop(int count)
    {
        if (!_w.ShowGpu) return null;
        var list = _w.Servers.Where(s => s.HasEngine || s.Loaded)
            .Select(s => ((s.Spec.Kind == BackendKind.Ollama ? "ollama" : s.Spec.Strata ? "strata" : "llama-server") + $" ({(s.Spec.Kind == BackendKind.LmStudio || s.Spec.Strata ? s.EnginePid : s.Pid)})", _w.ServerVramGb(s)))
            .ToList();
        list.Add(("dwm (900)", 0.4));
        list.Add(("python", TtsGb));
        return list.OrderByDescending(x => x.Item2).Take(count).ToList();
    }

    public IReadOnlyList<GpuProcessRow>? ReadGpuProcesses() =>
        _w.ShowGpu ? new[] { new GpuProcessRow(TtsPid, "python", TtsGb, 14 + _noise.NextDouble() * 6) } : null;

    // Auslastung je Prozess und Engine: die Server teilen die Last der GPU, 3D trägt den Großteil
    public GpuUtilReading? ReadGpuUtil()
    {
        if (!_w.ShowGpu) return null;
        double busy = _w.TotalLoad();
        double util = Math.Clamp(3 + busy * 88 + (_noise.NextDouble() - 0.5) * 6, 0, 100);
        var procs = _w.Servers.Where(s => s.HasEngine || s.Loaded)
            .Select(s => ((s.Spec.Kind == BackendKind.Ollama ? "ollama" : s.Spec.Strata ? "strata" : "llama-server"), Math.Clamp(util * (0.5 + _noise.NextDouble() * 0.5), 0, 100)))
            .ToList();
        procs.Add(("dwm", Math.Clamp(1 + busy * 3, 0, 100)));
        var engines = new List<(string Engine, double Percent)>
        {
            ("3D", Math.Clamp(util * 0.9, 0, 100)),
            ("Compute", Math.Clamp(util * 0.12, 0, 100)),
            ("Copy", Math.Clamp(busy * 4, 0, 100)),
            ("Video decode", 0),
        };
        return new GpuUtilReading(procs.OrderByDescending(p => p.Item2).ToList(), engines);
    }

    public IReadOnlyList<(string Name, double Gb)>? ReadRamTop(int count)
    {
        if (!_w.ShowSystem) return null;
        var list = _w.Servers.Select(s => (s.Spec.Kind == BackendKind.Ollama ? "ollama" : s.Spec.Strata ? "strata" : s.Spec.Kind == BackendKind.LmStudio ? "LM Studio" : "llama-server",
            0.5 + s.Spec.ModelGb * (s.Spec.Strata ? 0.9 : 0.12))).ToList();
        list.AddRange(new[] { ("msedge", 2.1), ("explorer", 0.4), ("Code", 1.6), ("svchost", 1.4), ("MsMpEng", 0.3) });
        return list.GroupBy(x => x.Item1).Select(gr => (gr.Key, gr.Sum(x => x.Item2))).OrderByDescending(x => x.Item2).Take(count).ToList();
    }

    public void Dispose() { }
}
