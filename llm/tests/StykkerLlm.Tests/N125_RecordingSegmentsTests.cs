using System.Net;
using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// Daueraufnahme: Abschnitte über Server-Neustarts, Markierungen (record.mark), Engpass-Einschätzung, Anfragen ohne Proxy
[TestClass]
public class N125_RecordingSegmentsTests
{
    private static string TempDir() => Path.Combine(Path.GetTempPath(), "slm-seg-" + Guid.NewGuid().ToString("N"));

    // Ein Server, der nach einer Abfrage online ist (FakeHandler antwortet auf /slots und /v1/models)
    private static async Task<ServerWatcher> Online(int port, int pid, string name, string model)
    {
        var h = new FakeHandler();
        h.Routes[$"127.0.0.1:{port}/slots"] = (HttpStatusCode.OK, "[]");
        h.Routes[$"127.0.0.1:{port}/v1/models"] = (HttpStatusCode.OK, "{\"data\":[{\"id\":\"" + model + "\"}]}");
        var info = new ServerInfo { Key = $"127.0.0.1:{port}", Port = port, Pid = pid, Manual = true, ManualName = name };
        var w = new ServerWatcher(info, new HttpClient(h), new FakePlatform(), () => NetSnapshot.Empty, new ClientNamer(new FakePlatform()));
        await w.PollAsync();
        Assert.IsTrue(w.Online);
        return w;
    }

    [TestMethod]
    public async Task Segments_FollowRestartsModelChangesAndNewServers()
    {
        var dir = TempDir();
        try
        {
            var now = new DateTime(2026, 12, 11, 9, 0, 0);
            var a = await Online(8095, 100, "alpha", "alpha.gguf");
            var b = await Online(8095, 200, "beta", "beta.gguf");     // Neustart auf demselben Port mit anderem Modell
            var c = await Online(8096, 300, "gamma", "gamma.gguf");   // neuer Server auf anderem Port
            var session = new RecordingSession(dir, "all", new[] { a }, "g", false, () => now);
            void Tick(params ServerWatcher[] list) { now = now.AddSeconds(1); session.Sample(list, null, null); }
            Tick(a); Tick(a); Tick(a);
            Tick(); Tick();                // Server beendet: Lücke
            Tick(b); Tick(b);
            Tick(b, c); Tick(b, c);
            session.Mark("Pi run qwen Start\u0007");
            Assert.AreEqual(3, session.Segments);
            var sum = session.Stop()!;
            Assert.AreEqual(3, sum.Segments);
            Assert.AreEqual(1, sum.Marks);

            var d = RecordingStore.Load(session.File)!;
            Assert.AreEqual(3, d.Segments.Count);
            var s1 = d.Segments[0];
            Assert.AreEqual("127.0.0.1:8095", s1.Key);
            Assert.AreEqual(100, s1.Pid);
            Assert.AreEqual(8095, s1.Port);
            Assert.AreEqual(1, s1.StartT, 0.01);
            Assert.AreEqual(3, s1.EndT!.Value, 0.01);              // endet beim letzten Messpunkt, an dem er da war
            var s2 = d.Segments.Single(x => x.Pid == 200);
            Assert.AreEqual(6, s2.StartT, 0.01);
            Assert.AreEqual(9, s2.EndT!.Value, 0.01);              // beim Ende der Aufnahme geschlossen
            var s3 = d.Segments.Single(x => x.Key == "127.0.0.1:8096");
            Assert.AreEqual(8, s3.StartT, 0.01);
            Assert.IsFalse(s1.ModelFile.Contains('\\') || s1.ModelFile.Contains('/'));
            // der neue Server zählt für Diagramme und Auswertung mit, obwohl er nicht in der Kopfzeile steht
            CollectionAssert.Contains(RecordingAnalysis.Keys(d), "127.0.0.1:8096");
            Assert.AreEqual("gamma", RecordingAnalysis.NameOf(d, "127.0.0.1:8096"));
            Assert.AreEqual(1, d.Marks.Count);
            Assert.AreEqual("Pi run qwen Start", d.Marks[0].Text);   // Steuerzeichen entfernt
            Assert.AreEqual(9, d.Marks[0].T, 0.01);
            Assert.AreEqual(3, RecordingAnalysis.Segments(d).Count);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [TestMethod]
    public async Task RecordAll_StartsWithoutServers_AndMarkActionWritesIntoIt()
    {
        var dir = TempDir();
        try
        {
            var paths = new AppPaths(dir);
            using var engine = new MonitorEngine(new FakePlatform(), paths, new AppSettings(), new HttpClient(new FakeHandler()));
            var ctx = new ActionContext { Engine = engine, Launcher = null! };
            // ohne laufende Aufnahme: Fehler
            var none = await ActionApi.ExecuteAsync(new ActionRequest { Action = "record.mark", Arg = "x" }, ctx, null!);
            Assert.IsFalse(none.Ok);
            // „all“ darf ohne Server beginnen (Server kommen später dazu)
            var start = await ActionApi.ExecuteAsync(new ActionRequest { Action = "record.start", Arg = "all" }, ctx, null!);
            Assert.IsTrue(start.Ok, start.Message);
            var empty = await ActionApi.ExecuteAsync(new ActionRequest { Action = "record.mark", Arg = "  " }, ctx, null!);
            Assert.IsFalse(empty.Ok);
            var mark = await ActionApi.ExecuteAsync(new ActionRequest { Action = "record.mark", Arg = "Pi run qwen4-iq4xs Start" }, ctx, null!);
            Assert.IsTrue(mark.Ok, mark.Message);
            // ein Viewer darf nicht markieren
            var viewer = await ActionApi.ExecuteAsync(new ActionRequest { Action = "record.mark", Arg = "v" }, ctx, null!, role: AccessRole.Viewer);
            Assert.IsFalse(viewer.Ok);
            var file = engine.Recorder.Sessions.Single().File;
            await ActionApi.ExecuteAsync(new ActionRequest { Action = "record.stop", Arg = "all" }, ctx, null!);
            var d = RecordingStore.Load(file)!;
            Assert.AreEqual("Pi run qwen4-iq4xs Start", d.Marks.Single().Text);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // ── Engpass-Einschätzung ──

    private static RecordingData Synthetic(double gpu, double srvCpu, double sysCpu, double ramUsed, double ramTotal, int gen = -1, int genMax = -1, int gpuMax = -1,
        double tps = 20)
    {
        var d = new RecordingData { Meta = new RecMeta("x", new DateTime(2026, 12, 11, 9, 0, 0), "all", new[] { "k:1" }, new[] { "model" }, "all", "RTX", false) };
        d.Segments.Add(new RecSegment { Key = "k:1", Name = "model", ModelFile = "m.gguf", Port = 1, StartT = 0, EndT = 20 });
        for (int i = 0; i <= 20; i++)
        {
            var g = new GpuSampleRec(gpu, 15.0, 16, 120, 60, 2500, 13000, 20, gen, 16, genMax, 16, gpuMax, 300, 40);
            var sys = new SysSampleRec(sysCpu, ramUsed, ramTotal, 16);
            var sv = new ServerSampleRec("k:1", tps, 10, 20, srvCpu, new[] { new SlotSampleRec(0, tps > 0, tps, 1000, i * 20, 7) }, Array.Empty<string>(), 1000, 8192);
            d.Samples.Add(new RecSample(i, g, sys, new[] { sv }));
        }
        return d;
    }

    [TestMethod]
    public void Bottleneck_CpuBound_MoeExpertsInRam()
    {
        // wie am 11.12. gemessen: GPU 22 %, llama-server 8 von 16 Kernen voll, RAM 29,7 von 32 GB, PCIe Gen 3 bei einer Gen-5-Karte
        var r = RecordingAnalysis.Segments(Synthetic(gpu: 22, srvCpu: 50, sysCpu: 55, ramUsed: 29.7, ramTotal: 32, gen: 3, genMax: 3, gpuMax: 5)).Single();
        Assert.AreEqual(Bottleneck.Cpu, r.Kind);
        StringAssert.StartsWith(r.Text, "CPU-bound: GPU avg 22 %, server CPU avg 50 %");
        Assert.IsTrue(r.Notes.Any(n => n.Contains("RAM nearly full")), string.Join("|", r.Notes));
        Assert.IsTrue(r.Notes.Any(n => n.Contains("PCIe limited") && n.Contains("Gen 3") && n.Contains("Gen 5")), string.Join("|", r.Notes));
        Assert.AreEqual(3, r.PcieGen);
        StringAssert.Contains(RecordingAnalysis.PcieText(r), "GPU Gen 5");
    }

    [TestMethod]
    public void Bottleneck_GpuBound_RamBound_Mixed_Idle()
    {
        Assert.AreEqual(Bottleneck.Gpu, RecordingAnalysis.Segments(Synthetic(95, 6, 10, 12, 32)).Single().Kind);
        Assert.AreEqual(Bottleneck.Ram, RecordingAnalysis.Segments(Synthetic(60, 10, 20, 31.5, 32)).Single().Kind);
        Assert.AreEqual(Bottleneck.Mixed, RecordingAnalysis.Segments(Synthetic(65, 10, 20, 12, 32)).Single().Kind);
        var idle = RecordingAnalysis.Segments(Synthetic(3, 1, 5, 12, 32, tps: 0)).Single();
        Assert.AreEqual(Bottleneck.Idle, idle.Kind);
        Assert.AreEqual(0, idle.BusySamples);
        // die Zusammenfassung nennt die Einschätzung des Abschnitts mit der meisten Arbeit
        StringAssert.StartsWith(RecordingStore.Summarize(Synthetic(95, 6, 10, 12, 32)).Bottleneck, "GPU-bound");
    }

    [TestMethod]
    public void OldRecordingWithoutSegmentLines_GetsOneSegmentPerServer()
    {
        var d = Synthetic(95, 6, 10, 12, 32);
        d.Segments.Clear();
        var segs = RecordingAnalysis.SegmentsOf(d);
        Assert.AreEqual(1, segs.Count);
        Assert.AreEqual(20, segs[0].EndT!.Value, 0.01);
    }

    // ── Anfragen ohne Proxy und ohne Log ──

    [TestMethod]
    public void DirectClient_RequestsTokensBusyAndTtftFromSlotsAndMetrics()
    {
        var d = new RecordingData { Meta = new RecMeta("x", new DateTime(2026, 12, 11, 9, 0, 0), "all", new[] { "k:1" }, new[] { "model" }, "all", "RTX", false) };
        // 0–1 frei, 2–5 Anfrage (Task 10, Token ab 3), 6–7 Anfrage (Task 11, sofort Token), 8–9 frei
        double pt = 5000, tp = 100;
        for (int i = 0; i < 10; i++)
        {
            bool busy = i is >= 2 and <= 7;
            long task = i <= 5 ? 10 : 11;
            int gen = i switch { 2 => 0, 3 => 30, 4 => 60, 5 => 90, 6 => 25, 7 => 50, _ => 0 };
            if (i == 3) pt += 1200;
            if (busy) tp += 30;
            var sv = new ServerSampleRec("k:1", busy && gen > 0 ? 30 : 0, null, null, null, new[] { new SlotSampleRec(0, busy, 30, 1200, gen, busy ? task : -1) },
                Array.Empty<string>(), 1200, 8192, pt, tp);
            d.Samples.Add(new RecSample(i, null, null, new[] { sv }));
        }
        var est = RecordingAnalysis.SlotRequests(d);
        Assert.AreEqual(2, est.Count);                            // neue id_task ohne Pause = neue Anfrage
        Assert.IsTrue(est.All(r => r.Derived));
        Assert.AreEqual(90, est[0].GenTokens);
        Assert.AreEqual(1, est[0].TtftSec, 0.01);
        Assert.AreEqual(0, est[1].TtftSec, 0.01);

        var s = RecordingStore.Summarize(d);
        Assert.AreEqual(2, s.Requests);
        Assert.IsTrue(s.RequestsEstimated);
        Assert.AreEqual(1200, s.TokensIn);                       // Zuwachs von prompt_tokens_total
        Assert.AreEqual(180, s.TokensOut);                       // Zuwachs von tokens_predicted_total (6 × 30)
        Assert.IsTrue(s.BusyPct > 40 && s.BusyPct < 80, s.BusyPct.ToString());
        Assert.AreEqual(2, s.TtftSamples);

        // Mit echten (Log-/Proxy-)Anfragen wird nichts geschätzt
        d.Requests.Add(new RequestEvent { ServerKey = "k:1", Start = d.Meta.Started, End = d.Meta.Started.AddSeconds(1), GenTokens = 5 });
        Assert.AreEqual(0, RecordingAnalysis.SlotRequests(d).Count);
        Assert.IsFalse(RecordingStore.Summarize(d).RequestsEstimated);
    }

    [TestMethod]
    public void CounterTokens_HandleServerRestart()
    {
        var d = new RecordingData { Meta = new RecMeta("x", DateTime.Now, "all", new[] { "k:1" }, new[] { "m" }, "all", "", false) };
        double[] pins = { 100, 300, 50, 80 };   // nach 300 neu gestartet: 50 seit dem Neustart
        for (int i = 0; i < pins.Length; i++)
            d.Samples.Add(new RecSample(i, null, null, new[] { new ServerSampleRec("k:1", 0, null, null, null, Array.Empty<SlotSampleRec>(), Array.Empty<string>(), 0, 0, pins[i], pins[i] / 10) }));
        var t = RecordingAnalysis.CounterTokens(d, new[] { "k:1" })["k:1"];
        Assert.AreEqual(200 + 50 + 30, t.In);
    }

    [TestMethod]
    public void MetricsParser_ReadsTokenCounters()
    {
        var m = LlamaMetricsApi.Parse("# HELP x\nllamacpp:prompt_tokens_total 123456\nllamacpp:tokens_predicted_total 7.89e3\nllamacpp:requests_processing 1\nllamacpp:requests_deferred 0\n");
        Assert.AreEqual(123456, m.PromptTokens);
        Assert.AreEqual(7890, m.PredictedTokens);
        Assert.AreEqual(1, m.Processing);
        Assert.IsNull(LlamaMetricsApi.Parse("llamacpp:requests_processing 0").PromptTokens);
    }

    [TestMethod]
    public void NewSampleFields_RoundTrip_AndCharts()
    {
        var dir = TempDir();
        try
        {
            var now = new DateTime(2026, 1, 1, 12, 0, 0);
            var info = new ServerInfo { Key = "127.0.0.1:8095", Port = 8095, Manual = true, ManualName = "m" };
            var w = new ServerWatcher(info, new HttpClient(new FakeHandler()), new FakePlatform(), () => NetSnapshot.Empty, new ClientNamer(new FakePlatform()));
            var gpu = new GpuSample("RTX", 30, 6.0, 16, 200, 300, 60, 40, 2500, 3000, 13000, 14000, 0, new PcieInfo(3, 16, 3, 16, 5, 812.5, 64));
            var sys = new SystemSample(55, 16, 29.7, 32, 30, 40);
            var session = new RecordingSession(dir, "all", new[] { w }, "RTX", false, () => now);
            for (int i = 0; i < 5; i++) { now = now.AddSeconds(1); session.Sample(new[] { w }, gpu, sys); }
            session.Stop();
            var d = RecordingStore.Load(session.File)!;
            var g = d.Samples[0].Gpu!;
            Assert.AreEqual(40, g.MemUtil);
            Assert.AreEqual(3, g.PcieGen); Assert.AreEqual(16, g.PcieWidth); Assert.AreEqual(3, g.PcieGenMax); Assert.AreEqual(5, g.PcieGpuGenMax);
            Assert.AreEqual(812.5, g.PcieRxMBs); Assert.AreEqual(64, g.PcieTxMBs);
            Assert.AreEqual(32, d.Samples[0].Sys!.RamTotalGb); Assert.AreEqual(16, d.Samples[0].Sys!.Cores);
            StringAssert.Contains(RecordingStore.ToCsv(d).Split("\r\n")[0], "PcieGen");

            var charts = RecordingChart.All(d);
            Assert.IsTrue(charts.Any(c => c.Id == "pcie" && c.Lines.Count == 2));
            Assert.IsTrue(charts.Any(c => c.Id == "cpu"));
            Assert.IsFalse(charts.Any(c => c.Id == "tps"));            // ohne Token keine leere Linie
            Assert.IsTrue(charts.All(c => c.XTicks.Count >= 2));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void Chart_BreaksLinesAtGaps_AndDrawsBandsAndMarks()
    {
        var d = new RecordingData { Meta = new RecMeta("x", new DateTime(2026, 12, 11, 9, 0, 0), "all", new[] { "k:1" }, new[] { "m" }, "all", "", false) };
        foreach (var t in new double[] { 0, 1, 2, 3, 20, 21, 22 })
            d.Samples.Add(new RecSample(t, null, null, new[] { new ServerSampleRec("k:1", 10, null, null, null, Array.Empty<SlotSampleRec>(), Array.Empty<string>(), 0, 0) }));
        d.Segments.Add(new RecSegment { Key = "k:1", Name = "m", ModelFile = "a.gguf", StartT = 0, EndT = 3 });
        d.Segments.Add(new RecSegment { Key = "k:1", Name = "m", ModelFile = "b.gguf", StartT = 20 });
        d.Marks.Add(new RecMark(20, "start"));
        var c = RecordingChart.Build(d, "tps", "t", "t/s", null);
        Assert.AreEqual(2, c.Lines.Single().Parts.Count);
        Assert.AreEqual(2, c.Bands.Count);
        StringAssert.Contains(c.Bands[1].Label, "b.gguf");
        Assert.AreEqual(1, c.Marks.Count);
        Assert.AreEqual(10, RecordingChart.Nice(9.2));
        Assert.AreEqual(250, RecordingChart.Nice(201));
    }

    [TestMethod]
    public async Task AutoRecord_StartsWhenTokensFlow_AndOnlyWhenSwitchedOn()
    {
        foreach (var on in new[] { false, true })
        {
            var dir = TempDir();
            var p = new FakePlatform();
            p.AddServer(30, "C:\\llama\\llama-server.exe", "llama-server -m a.gguf --port 18135", 18135, "127.0.0.1");
            int n = 0;
            var h = new FakeHandler
            {
                // ein Slot erzeugt laufend Token (n_decoded wächst mit jeder Abfrage)
                Responder = (key, _) => key.EndsWith("/slots")
                    ? (HttpStatusCode.OK, "[{\"id\":0,\"id_task\":5,\"n_ctx\":8192,\"is_processing\":true,\"n_prompt_tokens\":100,\"next_token\":{\"n_decoded\":" + (Interlocked.Increment(ref n) * 40) + ",\"n_remain\":-1}}]")
                    : key.EndsWith("/v1/models") ? (HttpStatusCode.OK, "{\"data\":[{\"id\":\"a.gguf\"}]}") : null,
            };
            using var engine = new MonitorEngine(p, new AppPaths(dir), new AppSettings { AutoRecord = on }, new HttpClient(h));
            try
            {
                for (int i = 0; i < 8 && !engine.Recorder.Active; i++) { await engine.TickAsync(); await Task.Delay(250); }
                Assert.IsTrue(engine.Servers.Count == 1 && engine.Servers[0].Current > 0, "Server erzeugt Token");
                await Task.Delay(200);
                Assert.AreEqual(on, engine.Recorder.Active, "Aufnahme läuft nur mit der Einstellung");
                if (on) Assert.IsTrue(engine.Recorder.Sessions.Single().Auto);
            }
            finally { engine.Dispose(); try { Directory.Delete(dir, true); } catch { } }
        }
    }
}
