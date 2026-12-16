using System.Globalization;

namespace StykkerLlm.Core;

// Wo hakt es? Die Einschätzung eines Abschnitts aus den Messpunkten, in denen der Server gearbeitet hat
public enum Bottleneck { Idle, Gpu, Cpu, Ram, Mixed }

// Auswertung eines Abschnitts. Mittelwerte über die Messpunkte mit Arbeit (sonst über alle); -1 = nicht gemessen.
// PcieGen/PcieWidth = höchster Link unter Last (im Leerlauf fällt er ab), PcieGenMax = GPU und Hauptplatine zusammen,
// PcieGpuGenMax = GPU allein.
public sealed record SegmentReport(RecSegment Segment, int Samples, int BusySamples, double AvgTps, double GpuAvg, double SrvCpuAvg, double SysCpuAvg,
    double RamMaxGb, double RamTotalGb, double VramMaxGb, double VramTotalGb, int PcieGen, int PcieWidth, int PcieGenMax, int PcieGpuGenMax,
    double PcieRxAvg, Bottleneck Kind, string Text, IReadOnlyList<string> Notes)
{
    public double DurationSec(double recordingEnd) => Math.Max(0, (Segment.EndT ?? recordingEnd) - Segment.StartT);
}

// Auswertungen einer Aufnahme ohne Oberfläche: Abschnitte mit Engpass-Einschätzung, aus /slots geschätzte Anfragen,
// Token aus den /metrics-Zählern. UI-frei, damit testbar.
public static class RecordingAnalysis
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // Grenzen der Einschätzung. Server-CPU ist auf alle Kerne bezogen (8 von 16 Kernen voll = 50 %).
    public const double GpuBoundPct = 85, GpuLowPct = 50, SrvCpuBusyPct = 25, SysCpuBusyPct = 60, RamFullFrac = 0.92, VramFullFrac = 0.95;

    // Abstand zweier Messpunkte (Median), mindestens 0,2 s; ohne Messpunkte 1 s
    public static double Interval(RecordingData d)
    {
        if (d.Samples.Count < 2) return 1;
        var gaps = new List<double>();
        for (int i = 1; i < d.Samples.Count; i++) gaps.Add(d.Samples[i].T - d.Samples[i - 1].T);
        gaps.Sort();
        return Math.Max(0.2, gaps[gaps.Count / 2]);
    }

    // Alle Server-Schlüssel der Aufnahme: Kopfzeile, Abschnitte, Messpunkte (später dazugekommene Server zählen mit)
    public static List<string> Keys(RecordingData d)
    {
        var keys = new List<string>();
        void Add(string k) { if (k.Length > 0 && !keys.Contains(k)) keys.Add(k); }
        foreach (var k in d.Meta.ServerKeys) Add(k);
        foreach (var g in d.Segments) Add(g.Key);
        foreach (var s in d.Samples) foreach (var v in s.Servers) Add(v.Key);
        return keys;
    }

    // Anzeigename eines Servers: Kopfzeile, sonst der letzte Abschnitt, sonst der Schlüssel
    public static string NameOf(RecordingData d, string key)
    {
        for (int i = 0; i < d.Meta.ServerKeys.Length && i < d.Meta.ServerNames.Length; i++)
            if (d.Meta.ServerKeys[i] == key) return d.Meta.ServerNames[i];
        return d.Segments.LastOrDefault(g => g.Key == key)?.Name ?? key;
    }

    private static bool Busy(ServerSampleRec v) => v.Tps > 0.05 || v.Slots.Any(x => x.Busy);

    // ── Anfragen ohne Proxy und Log ──

    // Für Server ohne ein einziges beobachtetes Anfrage-Ereignis: jede Strecke, in der ein Slot arbeitet (neue id_task = neue
    // Anfrage), wird eine geschätzte Anfrage. Zeiten auf einen halben Messabstand genau; Zeit bis zum ersten Token = erster
    // Messpunkt mit erzeugten Token minus Beginn. Prompt-Token bleiben unbekannt (-1).
    public static List<RequestEvent> SlotRequests(RecordingData d)
    {
        var result = new List<RequestEvent>();
        if (d.Samples.Count == 0) return result;
        var seen = d.Requests.Select(r => r.ServerKey).ToHashSet();
        double dt = Interval(d);
        foreach (var key in Keys(d).Where(k => !seen.Contains(k)))
        {
            string name = NameOf(d, key);
            var open = new Dictionary<int, (double Start, long Task, int MaxGen, double FirstGen, double Last)>();
            void Close(int slot)
            {
                var r = open[slot]; open.Remove(slot);
                double start = Math.Max(0, r.Start - dt / 2), end = r.Last + dt / 2;
                double ttft = r.FirstGen >= 0 ? Math.Max(0, r.FirstGen - r.Start) : -1;
                double genSec = Math.Max(0.001, end - start - Math.Max(0, ttft));
                var model = d.Segments.LastOrDefault(g => g.Key == key && g.StartT <= r.Start + 0.01)?.ModelFile ?? "";
                result.Add(new RequestEvent
                {
                    ServerKey = key, ServerName = name, Model = model, Slot = slot, Task = r.Task >= 0 && r.Task <= int.MaxValue ? (int)r.Task : 0,
                    Start = d.Meta.Started.AddSeconds(start), End = d.Meta.Started.AddSeconds(end),
                    PromptSec = Math.Max(0, ttft), AnswerSec = genSec, TtftSec = ttft,
                    GenTokens = r.MaxGen > 0 ? r.MaxGen : -1, GenTps = r.MaxGen > 0 ? r.MaxGen / genSec : 0,
                    Derived = true,
                });
            }
            foreach (var s in d.Samples)
            {
                var v = s.Servers.FirstOrDefault(x => x.Key == key);
                foreach (var slot in open.Keys.ToList())
                {
                    var now = v?.Slots.FirstOrDefault(x => x.Id == slot);
                    if (now == null || !now.Busy || (now.Task >= 0 && open[slot].Task >= 0 && now.Task != open[slot].Task)) Close(slot);
                }
                if (v == null) continue;
                foreach (var sl in v.Slots.Where(x => x.Busy))
                {
                    if (!open.TryGetValue(sl.Id, out var r)) r = (s.T, sl.Task, 0, -1, s.T);
                    if (sl.Generated > 0 && r.FirstGen < 0) r.FirstGen = s.T;
                    open[sl.Id] = (r.Start, r.Task < 0 ? sl.Task : r.Task, Math.Max(r.MaxGen, sl.Generated), r.FirstGen, s.T);
                }
            }
            foreach (var slot in open.Keys.ToList()) Close(slot);
        }
        return result;
    }

    // Token rein/raus je Server aus den /metrics-Zählern (Summe der Zuwächse; ein kleinerer Wert heißt Neustart, dann zählt er von 0).
    // Nur für die genannten Server, nur wenn mindestens zwei Werte da sind.
    public static Dictionary<string, (long In, long Out)> CounterTokens(RecordingData d, IEnumerable<string> keys)
    {
        var result = new Dictionary<string, (long, long)>();
        foreach (var key in keys)
        {
            double? lastIn = null, lastOut = null;
            double sumIn = 0, sumOut = 0;
            int n = 0;
            foreach (var s in d.Samples)
            {
                var v = s.Servers.FirstOrDefault(x => x.Key == key);
                if (v?.PromptTotal is not double pin || v.PredictedTotal is not double pout) continue;
                n++;
                if (lastIn is double li) sumIn += pin >= li ? pin - li : pin;
                if (lastOut is double lo) sumOut += pout >= lo ? pout - lo : pout;
                lastIn = pin; lastOut = pout;
            }
            if (n >= 2) result[key] = ((long)Math.Round(sumIn), (long)Math.Round(sumOut));
        }
        return result;
    }

    // ── Abschnitte und Engpass ──

    // Abschnitte der Aufnahme; ältere Aufnahmen ohne Abschnittszeilen bekommen je Server einen über seine Messpunkte
    public static List<RecSegment> SegmentsOf(RecordingData d)
    {
        if (d.Segments.Count > 0) return d.Segments.OrderBy(g => g.StartT).ToList();
        var list = new List<RecSegment>();
        foreach (var key in Keys(d))
        {
            var ts = d.Samples.Where(s => s.Servers.Any(v => v.Key == key)).Select(s => s.T).ToList();
            if (ts.Count == 0) continue;
            list.Add(new RecSegment { Key = key, Name = NameOf(d, key), ModelFile = d.Meta.Model, StartT = ts[0], EndT = ts[^1] });
        }
        return list;
    }

    public static List<SegmentReport> Segments(RecordingData d)
    {
        double end = d.DurationSec;
        return SegmentsOf(d).Select(g => Analyze(d, g, end)).ToList();
    }

    public static SegmentReport Analyze(RecordingData d, RecSegment g, double recordingEnd)
    {
        double to = g.EndT ?? recordingEnd;
        var inSeg = d.Samples.Where(s => s.T >= g.StartT - 0.01 && s.T <= to + 0.01)
            .Select(s => (S: s, V: s.Servers.FirstOrDefault(v => v.Key == g.Key))).Where(x => x.V != null).ToList();
        var busy = inSeg.Where(x => Busy(x.V!)).ToList();
        var use = busy.Count > 0 ? busy : inSeg;
        static double Avg(IEnumerable<double> xs) { var l = xs.ToList(); return l.Count > 0 ? l.Average() : -1; }
        static double Max(IEnumerable<double> xs) { var l = xs.ToList(); return l.Count > 0 ? l.Max() : -1; }
        double avgTps = busy.Count > 0 ? busy.Average(x => x.V!.Tps) : 0;
        double gpu = Avg(use.Where(x => x.S.Gpu != null).Select(x => x.S.Gpu!.Util));
        double srvCpu = Avg(use.Where(x => x.V!.CpuPct != null).Select(x => x.V!.CpuPct!.Value));
        double sysCpu = Avg(use.Where(x => x.S.Sys != null).Select(x => x.S.Sys!.CpuPct));
        double ramMax = Max(inSeg.Where(x => x.S.Sys != null).Select(x => x.S.Sys!.RamUsedGb));
        double ramTotal = Max(inSeg.Where(x => x.S.Sys is { RamTotalGb: > 0 }).Select(x => x.S.Sys!.RamTotalGb));
        double vramMax = Max(inSeg.Where(x => x.S.Gpu != null).Select(x => x.S.Gpu!.MemUsedGb));
        double vramTotal = Max(inSeg.Where(x => x.S.Gpu is { MemTotalGb: > 0 }).Select(x => x.S.Gpu!.MemTotalGb));
        var pcie = use.Where(x => x.S.Gpu is { PcieGen: > 0 }).Select(x => x.S.Gpu!).ToList();
        int gen = pcie.Count > 0 ? pcie.Max(p => p.PcieGen) : -1;
        int width = pcie.Count > 0 ? pcie.Max(p => p.PcieWidth) : -1;
        int genMax = inSeg.Where(x => x.S.Gpu is { PcieGenMax: > 0 }).Select(x => x.S.Gpu!.PcieGenMax).DefaultIfEmpty(-1).Max();
        int widthMax = inSeg.Where(x => x.S.Gpu is { PcieWidthMax: > 0 }).Select(x => x.S.Gpu!.PcieWidthMax).DefaultIfEmpty(-1).Max();
        int gpuMax = inSeg.Where(x => x.S.Gpu is { PcieGpuGenMax: > 0 }).Select(x => x.S.Gpu!.PcieGpuGenMax).DefaultIfEmpty(-1).Max();
        double rx = Avg(use.Where(x => x.S.Gpu is { PcieRxMBs: >= 0 }).Select(x => x.S.Gpu!.PcieRxMBs));

        bool ramFull = ramTotal > 0 && ramMax >= ramTotal * RamFullFrac;
        Bottleneck kind;
        string text;
        if (busy.Count == 0) { kind = Bottleneck.Idle; text = Strings.BottleneckIdle; }
        else if (gpu < 0) { kind = Bottleneck.Mixed; text = Strings.BottleneckNoGpu(srvCpu); }
        else if (gpu >= GpuBoundPct) { kind = Bottleneck.Gpu; text = Strings.BottleneckGpu(gpu, srvCpu); }
        else if (gpu < GpuLowPct && (srvCpu >= SrvCpuBusyPct || sysCpu >= SysCpuBusyPct)) { kind = Bottleneck.Cpu; text = Strings.BottleneckCpu(gpu, srvCpu, sysCpu); }
        else if (ramFull) { kind = Bottleneck.Ram; text = Strings.BottleneckRam(ramMax, ramTotal, gpu); }
        else { kind = Bottleneck.Mixed; text = Strings.BottleneckMixed(gpu, srvCpu); }

        var notes = new List<string>();
        if (ramFull && kind != Bottleneck.Ram) notes.Add(Strings.NoteRamFull(ramMax, ramTotal));
        if (vramTotal > 0 && vramMax >= vramTotal * VramFullFrac) notes.Add(Strings.NoteVramFull(vramMax, vramTotal));
        if (genMax > 0 && gpuMax > genMax) notes.Add(Strings.NotePcieHost(genMax, widthMax, gpuMax));
        else if (gen > 0 && genMax > 0 && gen < genMax && busy.Count > 0) notes.Add(Strings.NotePcieBelowMax(gen, width, genMax));
        if (widthMax > 0 && width > 0 && width < widthMax && busy.Count > 0) notes.Add(Strings.NotePcieNarrow(width, widthMax));
        return new SegmentReport(g, inSeg.Count, busy.Count, avgTps, gpu, srvCpu, sysCpu, ramMax, ramTotal, vramMax, vramTotal, gen, width, genMax, gpuMax, rx,
            kind, text, notes);
    }

    // PCIe-Link als kurzer Text: „Gen 4 x16 (max Gen 4 x16)“; ohne Werte „–“
    public static string PcieText(SegmentReport r)
    {
        if (r.PcieGen <= 0 && r.PcieGenMax <= 0) return "–";
        string Link(int gen, int width) => (gen > 0 ? "Gen " + gen.ToString(Inv) : "Gen ?") + (width > 0 ? " x" + width.ToString(Inv) : "");
        var now = r.PcieGen > 0 ? Link(r.PcieGen, r.PcieWidth) : "–";
        return r.PcieGenMax > 0 ? now + " (max " + Link(r.PcieGenMax, -1) + (r.PcieGpuGenMax > r.PcieGenMax ? ", GPU Gen " + r.PcieGpuGenMax.ToString(Inv) : "") + ")" : now;
    }
}
