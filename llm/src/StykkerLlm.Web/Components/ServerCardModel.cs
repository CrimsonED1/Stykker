using System.Globalization;
using StykkerLlm.Core;

namespace StykkerLlm.Server.Components;

// Was eine Serverkarte zeigt (docs/plan-ui-redesign.md, U4), gleich für Server auf diesem PC (ServerWatcher) und auf
// einem Model-Host (RemoteServer aus dem Stand des Hosts). Ein Wert, den das Backend nicht meldet, bleibt null – die
// Karte zeigt dann ein gedämpftes „–“ an seinem festen Platz.
// Reading: Fortschritt beim Lesen des Prompts, solange der Slot liest und der Server den Cache meldet (sonst null)
public sealed record CardSlot(int Id, string State, double Frac, double Tps, long Generated, int CtxUsed, int CtxMax, bool Full = false,
    PromptReading? Reading = null, int Cached = -1)
{
    // Kontextbalken des Slots mit Cache-Anteil (Platz 2), Rechnung in Core (SlotBar)
    public SlotBar Bar => SlotBar.Of(CtxUsed, CtxMax, (int)Math.Min(int.MaxValue, Generated), Cached, State != "idle");

    // Kontext-Balken des Slots (Stufe, Anteil, Tooltip); die Rechnung steht in Core (SlotContextFill)
    public CtxFill Ctx => SlotContextFill.Of(CtxUsed, CtxMax);
}

// Neustart aus dem Kartenmenü (Platz 5): Restart with (Kontext, Slots) oder Swap (Profil-ID); alles null = gleiche Argumente
public sealed record RestartRequest(int? Ctx, int? Slots, string? ProfileId);

// Ein Abschnitt der Lesephase in der Kurve: X und Breite (SVG-Einheiten) und der Tooltip
public sealed record ReadBand(string X, string W, string Tip);

public sealed class ServerCardModel
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Model { get; init; } = "";
    // Name des gemerkten Profils, dessen Programm und Argumente genau zu diesem Server passen (Library.FindProfile:
    // derselbe Schlüssel wie für „läuft“ auf der Profil-Kachel), sonst null. Die Karte zeigt ihn statt des Alias.
    public string? ProfileName { get; init; }
    // Zeile 1 der Karte (groß): Profilname, sonst Alias/Modell; Zeile 2 (klein): Modelldatei und womit es läuft
    public string Title => ProfileName ?? Name;
    public string Subtitle { get; init; } = "";
    // Die Engine, die das Modell hält (llama.cpp, ein Fork, Basalt, Ollama …) als eigener Chip; der Tooltip nennt die Build-Kennung
    public string Engine { get; init; } = "";
    public string? EngineBuild { get; init; }
    // Den Chip nur zeigen, wenn er nicht dasselbe sagt wie der Name darüber (Karte „LM Studio“ mit Engine „LM Studio“)
    public bool ShowEngine => Engine.Length > 0 && !Engine.Equals(Title, StringComparison.OrdinalIgnoreCase);
    public BackendKind Kind { get; init; }
    public int Port { get; init; }
    public string Url { get; init; } = "";
    public string? HostId { get; init; }          // null = dieser PC
    public string? HostName { get; init; }
    public bool Online { get; init; }
    public bool Loading { get; init; }
    // Platz 4: Startsequenz während des Ladens (und kurz danach), einmaliges Aufleuchten bei „bereit“ und beim ersten Token
    public StartView? Start { get; init; }
    public bool JustReady { get; init; }
    public bool FirstToken { get; init; }
    public double? ReadySeconds { get; init; }
    // Ladezeit für die Kennzahl: dieser Start, sonst der letzte gemerkte; dazu der längste der letzten Starts
    public double? LoadSeconds { get; init; }
    public double? LongestLoadSeconds { get; init; }
    public bool Manual { get; init; }             // von Hand eingetragen: nicht von StykkerLLM gestartet
    public double Current { get; init; }
    public double Peak { get; init; }
    public double Avg { get; init; }
    public long GeneratedTotal { get; init; }
    public double? VramGb { get; init; }
    public double? RamGb { get; init; }
    public double? CpuPercent { get; init; }
    /// <summary>Was die Karte als CPU zeigt: Last des ganzen PCs, Server-Anteil im Tooltip (CardCpu).</summary>
    public CardCpu.Shown? Cpu { get; init; }
    public double? ModelFileGb { get; init; }
    public int? CtxPerSlot { get; init; }
    public int? Queue { get; init; }
    public double? DraftRate { get; init; }       // 0–1, null = kein spekulatives Decoding
    public string[] Clients { get; init; } = Array.Empty<string>();
    public IReadOnlyList<CardSlot> Slots { get; init; } = Array.Empty<CardSlot>();
    public IReadOnlyList<LoadedModel> Models { get; init; } = Array.Empty<LoadedModel>();
    public double[] History { get; init; } = Array.Empty<double>();   // tokens/s, älteste zuerst
    public IReadOnlyList<ReadPhase> ReadPhases { get; init; } = Array.Empty<ReadPhase>();   // Lesephasen (Indizes wie History)
    public bool Recording { get; init; }
    public DateTime? RecordingSince { get; init; }
    public double? SpillGb { get; init; }
    public int? SlowerPct { get; init; }          // „langsamer als sonst“ (U11), null = kein Hinweis
    public LatencyStats? Latency { get; init; }   // Median Prompt-t/s und Zeit bis zum ersten Token (ServerLatency), null = Host
    public IdleInfo? Idle { get; init; }
    // Speicher- und Kontextbilanz (Platz 2): Gewichte, KV, Puffer und „+Nk ctx would fit“; null = Host, kein llama.cpp, unbekannt
    public MemBudget? Memory { get; init; }          // Leerlauf und geplantes Entladen (IdleUnload), null = arbeitet, kurz still oder Host
    // Mixture of Experts aus dem GGUF-Kopf: (je Token aktiv, Experten, aktive Parameter als Text); null = dicht oder unbekannt
    public (int Used, int Count, string Active)? Moe { get; init; }

    public bool IsLocal => HostId == null;
    // Ollama und LM Studio führen mehrere Modelle in einem Server: Tabelle der geladenen Modelle statt Slots
    public bool MultiModel => Kind is BackendKind.Ollama or BackendKind.LmStudio;
    public string Backend => BackendProbes.DisplayName(Kind);
    public string BackendIcon => Kind switch
    {
        BackendKind.Ollama => "b-ollama", BackendKind.LmStudio => "b-lms", BackendKind.Vllm => "b-vllm", _ => "b-llama",
    };
    public string BackendVar => Kind switch
    {
        BackendKind.Ollama => "--b-ollama", BackendKind.LmStudio => "--b-lms", BackendKind.Vllm => "--b-vllm", _ => "--b-llama",
    };

    // Zustand der Karte: aus, lädt, schreibt, liest den Prompt, wartet
    public string State =>
        !Online ? (Loading ? "load" : "off")
        : Loading ? "load"
        : Slots.Any(s => s.State == "gen") || (Slots.Count == 0 && Current > 0) ? "gen"
        : Slots.Any(s => s.State == "read") ? "read"
        : "idle";

    // Länger still: die Karte schrumpft auf eine Zeile (CardFold)
    public bool Quiet => Online && CardFold.IsQuiet(History, State == "idle", QuietFor);
    public TimeSpan? QuietFor { get; init; }   // Zeit seit der letzten Arbeit, null = Model-Host
    public string QuietText => CardFold.Summary(MultiModel ? Models.Select(x => x.Name) : [], VramGb);

    public int SlotsBusy => Slots.Count(s => s.State != "idle");

    // Der Slot, der gerade den Prompt liest (der mit der längsten Restzeit, wenn es mehrere sind), für den Kartenkopf
    public PromptReading? Reading => Slots.Select(s => s.Reading).OfType<PromptReading>()
        .OrderByDescending(r => r.SecondsLeft ?? 0).FirstOrDefault();

    public static ServerCardModel From(ServerWatcher s, RecordingSession? rec, HistoryEntry? usual = null, Profile? profile = null,
        IEnumerable<ProxyRecord>? proxy = null, SystemSample? sys = null, double? freeGpuGb = null)
    {
        var slots = s.Slots.Select(Slot).ToList();
        var latency = ServerLatency.Of(s.Finished, proxy ?? Array.Empty<ProxyRecord>(), s.Key);
        var hist = new double[s.HistoryCount];
        for (int i = 0; i < hist.Length; i++) hist[i] = s.HistoryAt(i);
        string? profileName = profile?.Name is { Length: > 0 } pn ? pn : null;
        string? modelPath = s.Info.Params?.Model ?? s.Props?.ModelPath;
        return new ServerCardModel
        {
            Key = s.Key, Name = s.Name, Model = s.Model, ProfileName = profileName,
            Subtitle = ServerSubtitle.Of(profileName ?? s.Name, "", modelPath is { Length: > 0 } mp ? ServerInfo.ModelName(mp) : s.Model),
            Engine = ServerSubtitle.EngineOf(s.Info.Program, s.Kind, s.Props?.BuildInfo), EngineBuild = s.Props?.BuildInfo,
            Kind = s.Kind, Port = s.Info.Port, Url = s.Url,
            Online = s.Online, Loading = s.Loading, Manual = s.Info.Manual,
            Start = s.Kind == BackendKind.LlamaCpp && (s.Loading || s.ReadyAt is DateTime ra && DateTime.Now - ra < TimeSpan.FromSeconds(6))
                ? StartSequence.Read(s.Log ?? s.PlanLog, !s.Loading && s.Online,
                    s.StartedAt ?? DateTime.Now, usual?.ReadySeconds, usual?.LongestReadySeconds)
                : null,
            JustReady = s.ReadyAt is DateTime r1 && DateTime.Now - r1 < TimeSpan.FromSeconds(4),
            FirstToken = s.FirstTokenAt is DateTime f1 && DateTime.Now - f1 < TimeSpan.FromSeconds(3),
            ReadySeconds = s.ReadySeconds,
            LoadSeconds = s.Online ? s.ReadySeconds ?? usual?.ReadySeconds : null, LongestLoadSeconds = usual?.LongestReadySeconds,
            QuietFor = s.QuietFor, Current = s.Current, Peak = s.Peak, Avg = s.AverageActive(), GeneratedTotal = s.GeneratedTotal,
            VramGb = s.VramGb, RamGb = s.RamGb, CpuPercent = s.CpuPercent, Cpu = CardCpu.Of(sys, s.CpuPercent), ModelFileGb = s.ModelFileGb,
            CtxPerSlot = s.Slots.Count > 0 ? s.Slots.Max(v => v.CtxMax) : s.Props?.NCtx,
            Queue = s.QueueCount, DraftRate = s.SpecActive ? (double)s.Spec.Accepted / Math.Max(1, s.Spec.Drafted) : null,
            Clients = s.Clients, Slots = slots, Models = s.Models.ToList(), History = hist,
            ReadPhases = s.ReadPhases(), Requests = s.RequestSpans(),
            Recording = rec != null, RecordingSince = rec?.Started,
            SpillGb = ServerWatcher.SpillGb(s.Models, s.SharedGb, freeGpuGb),
            SlowerPct = usual == null ? null : SpeedHint.SlowerPercent(s.AverageActive(), hist.Count(v => v > 0), usual.MeanTps, usual.TpsCount),
            Latency = latency,
            Idle = IdleUnload.Idle(profile, s, DateTime.Now),
            Moe = MoeOf(s.Kind == BackendKind.LlamaCpp ? modelPath : null),
            Memory = s.Kind == BackendKind.LlamaCpp && s.Online && !s.Loading
                ? MemoryBudget.Of(Gguf.TryRead(modelPath), s.Info.Params, s.Buffers,
                    s.Slots.Count > 0 ? s.Slots.Sum(v => v.CtxMax) : s.Props?.NCtx ?? 0, s.VramGb, freeGpuGb)
                : null,
        };
    }

    // Gguf.TryRead merkt sich den Kopf je Datei (Größe und Änderungszeit): je Takt nur ein Blick auf die Datei
    private static (int, int, string)? MoeOf(string? modelPath) =>
        Gguf.TryRead(modelPath) is { IsMoe: true } g
            ? (g.ExpertUsedCount!.Value, g.ExpertCount!.Value, ModelAnatomyBuilder.ParamText(ModelAnatomyBuilder.Build(g, null).ActiveParameters))
            : null;

    public static ServerCardModel From(RemoteServer rs, string hostId, string hostName, SystemSample? sys = null)
    {
        var slots = rs.Slots.Select(Slot).ToList();
        int n = Math.Clamp(rs.HistoryCount, 0, rs.History.Length);
        return new ServerCardModel
        {
            Key = rs.Key, Name = rs.Name, Model = rs.Model, Kind = KindOf(rs.Backend), Port = rs.Port, Url = rs.Url,
            Subtitle = ServerSubtitle.Of(rs.Name, "", rs.Model),
            Engine = ServerSubtitle.EngineOf(null, KindOf(rs.Backend), rs.Props?.BuildInfo), EngineBuild = rs.Props?.BuildInfo,
            HostId = hostId, HostName = hostName,
            Online = rs.Online, Loading = rs.Loading, Manual = rs.Manual,
            Current = rs.Current, Peak = rs.Peak, Avg = rs.AverageActive, GeneratedTotal = rs.GeneratedTotal,
            VramGb = rs.VramGb, RamGb = rs.RamGb, CpuPercent = rs.CpuPercent, Cpu = CardCpu.Of(sys, rs.CpuPercent), ModelFileGb = rs.ModelFileGb,
            CtxPerSlot = rs.Slots.Count > 0 ? rs.Slots.Max(v => v.CtxMax) : rs.Props?.NCtx,
            Queue = rs.QueueCount,
            DraftRate = rs.SpecDrafted is int d && d > 0 && rs.SpecAccepted is int a ? (double)a / d : null,
            Clients = rs.Clients, Slots = slots, Models = rs.Models.ToList(), History = rs.History.Take(n).ToArray(),
            ReadPhases = rs.ReadPhases,
            Recording = rs.Recording,
        };
    }

    // Eine Slot-Kachel; Full = Kontext fast voll (dieselbe Regel wie überall: CtxPressure). Beim Lesen des Prompts füllt
    // sich die Kachel mit dem Lesefortschritt, sonst zeigt sie den belegten Kontext.
    private static CardSlot Slot(SlotView v)
    {
        var reading = PromptReading.Of(v);
        double frac = reading?.Frac ?? (v.Busy && v.CtxMax > 0 ? Math.Clamp((double)v.CtxUsed / v.CtxMax, 0, 1) : 0);
        return new(v.Id, SlotState(v.Busy, v.ReadingPrompt), frac, v.Tps, v.Generated, v.CtxUsed, v.CtxMax,
            v.Busy && CtxPressure.IsNearlyFull(v), reading, v.PromptCached);
    }

    public static string SlotState(bool busy, bool reading) => !busy ? "idle" : reading ? "read" : "gen";

    public static BackendKind KindOf(string backend) => (backend ?? "").ToLowerInvariant() switch
    {
        "ollama" => BackendKind.Ollama, "lmstudio" or "lm studio" => BackendKind.LmStudio, "vllm" => BackendKind.Vllm, _ => BackendKind.LlamaCpp,
    };

    // ── Kurve (Platz 9): Geometrie in Core (SparkChart), Zeitachse auf die vorhandenen Proben skaliert ──
    private SparkChart? _chart;
    public SparkChart Chart => _chart ??= new SparkChart(History, Avg);

    // Anfragen als Spur unter der Kurve (fertig und laufend), Probenindizes wie History
    public IReadOnlyList<RequestSpan> Requests { get; init; } = Array.Empty<RequestSpan>();

    // Lesephasen als farbige Bänder hinter der Kurve: Position und Breite im 300er-Rahmen, Tooltip je Band
    public IEnumerable<ReadBand> ReadBands()
    {
        int n = History.Length;
        if (n < 2) yield break;
        foreach (var p in ReadPhases)
        {
            if (p.From < 0 || p.To >= n || p.From > p.To) continue;
            double x0 = Chart.X(p.From), x1 = Chart.X(p.To);
            yield return new ReadBand(F(x0), F(Math.Max(2, x1 - x0 + 1.5)), Strings.ReadPhaseTip(p.Tokens, p.Seconds, p.Reused));
        }
    }

    private static string F(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
}
