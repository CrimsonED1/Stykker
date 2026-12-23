using System.Net;
using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// UI-Top-10 Platz 4: Startsequenz aus Logzeilen, Schätzung aus dem letzten Start
[TestClass]
public class N132_StartSequenceTests
{
    [TestMethod]
    public void PhaseComesFromTheLog()
    {
        Assert.AreEqual(StartPhase.Process, StartSequence.PhaseOf(["main: build = 6000"], false));
        Assert.AreEqual(StartPhase.Weights, StartSequence.PhaseOf(["llama_model_loader: loaded meta data", "load_tensors: offloaded 37/37 layers"], false));
        Assert.AreEqual(StartPhase.Context, StartSequence.PhaseOf(["load_tensors: x", "llama_context: n_ctx = 8192"], false));
        Assert.AreEqual(StartPhase.Warmup, StartSequence.PhaseOf(["llama_context: x", "common_init_from_params: warming up the model"], false));
        Assert.AreEqual(StartPhase.Warmup, StartSequence.PhaseOf(["srv update_slots: all slots are idle"], false), "ready only when the server answers");
        Assert.AreEqual(StartPhase.Ready, StartSequence.PhaseOf([], true));
    }

    [TestMethod]
    public void EstimateFromLastStart()
    {
        var v = StartSequence.Of(["load_tensors: x"], false, 10, 40);
        Assert.AreEqual("about 30 s left · last start 40 s", v.Eta);
        Assert.AreEqual(25, v.Pct, 0.01);
        var late = StartSequence.Of(["warming up"], false, 50, 40);
        Assert.AreEqual("longer than last time (40 s)", late.Eta);
        Assert.AreEqual(95, late.Pct, 0.01, "never full before ready");
        var first = StartSequence.Of(["llama_context: x"], false, 5, null);
        Assert.AreEqual("first start: no estimate yet", first.Eta);
        Assert.AreEqual(40, first.Pct, 0.01, "without a last start: by phase");
        Assert.AreEqual(100, StartSequence.Of([], true, 33, 40).Pct);
    }

    [TestMethod]
    public void EstimateNamesTheLongestStart()
    {
        Assert.AreEqual("about 11 s left · last start 21 s · longest 53 s", StartSequence.Of([], false, 10, 21, 53).Eta);
        Assert.AreEqual("longer than last time (21 s) · longest 53 s", StartSequence.Of([], false, 30, 21, 53).Eta);
        Assert.AreEqual("longer than any recent start (53 s)", StartSequence.Of([], false, 60, 21, 53).Eta);
        Assert.AreEqual("about 43 s left · last start 53 s", StartSequence.Of([], false, 10, 53, 53).Eta, "the last start was the longest");
        Assert.AreEqual("longer than last time (1 min 10 s)", StartSequence.Of([], false, 80, 70, 70).Eta);
    }

    // ── Messung ──

    private static (ServerWatcher W, FakeHandler H) Watch(DateTime processStart, DateTime? watchedFrom, bool loading)
    {
        var h = new FakeHandler();
        Slots(h, loading);
        var w = new ServerWatcher(Info(100, processStart), new HttpClient(h), new FakePlatform(), () => NetSnapshot.Empty, new ClientNamer(new FakePlatform()))
        {
            WatchedFrom = watchedFrom,
        };
        return (w, h);
    }

    private static ServerInfo Info(int pid, DateTime start) => new()
    {
        Key = "127.0.0.1:8095", Port = 8095, Pid = pid, StartTicks = start.ToFileTime(), Program = "C:\\ai\\llama-server.exe", Args = ["-m", "x.gguf"], CommandLineReadable = true,
    };

    private static void Slots(FakeHandler h, bool loading) =>
        h.Routes["127.0.0.1:8095/slots"] = loading ? (HttpStatusCode.ServiceUnavailable, "{}") : (HttpStatusCode.OK, "[]");

    [TestMethod]
    public async Task LoadTime_WhenTheServerReportsLoading()
    {
        var (w, h) = Watch(DateTime.Now.AddSeconds(-21), null, loading: true);
        using (w)
        {
            await w.PollAsync();
            Assert.IsTrue(w.Loading);
            Assert.IsNull(w.ReadySeconds);
            Slots(h, false);
            await w.PollAsync();
            Assert.AreEqual(21, w.ReadySeconds!.Value, 2);
        }
    }

    [TestMethod]
    public async Task LoadTime_WhenTheServerListensOnlyAfterLoading()
    {
        var (w, _) = Watch(DateTime.Now.AddSeconds(-53), DateTime.Now.AddMinutes(-5), loading: false);
        using (w)
        {
            await w.PollAsync();
            Assert.AreEqual(53, w.ReadySeconds!.Value, 2);
        }
    }

    [TestMethod]
    public async Task NoLoadTime_ForAServerThatRanBefore()
    {
        var (w, _) = Watch(DateTime.Now.AddMinutes(-20), DateTime.Now.AddMinutes(-5), loading: false);
        using (w)
        {
            await w.PollAsync();
            await w.PollAsync();
            Assert.IsNull(w.ReadySeconds);
        }
    }

    // Neustart auf demselben Port: der neue Prozess lädt und ist bereit, bevor die Erkennung ihn meldet
    [TestMethod]
    public async Task LoadTime_OfAQuickRestart_CountsFromTheNewProcess()
    {
        var (w, h) = Watch(DateTime.Now.AddMinutes(-30), DateTime.Now.AddMinutes(-5), loading: false);
        using (w)
        {
            await w.PollAsync();
            Slots(h, true); await w.PollAsync();
            Slots(h, false); await w.PollAsync();
            Assert.IsTrue(w.ReadySeconds < 5, "not since the old process");
            Assert.IsTrue(w.ReadyProvisional, "not written to the history yet");
            w.UpdateInfo(Info(200, DateTime.Now.AddSeconds(-4)));
            Assert.IsFalse(w.ReadyProvisional);
            await w.PollAsync();
            Assert.AreEqual(4, w.ReadySeconds!.Value, 2);
        }
    }

    [TestMethod]
    public void HistoryKeepsLastAndLongest()
    {
        var lib = new Library();
        var info = Info(100, DateTime.Now);
        lib.Observe(info, new Observation(0, null, null), DateTime.Now);
        var h = lib.History.Single();
        Assert.IsNull(h.LongestReadySeconds);
        h.ReadySeconds = 60;   // von einer früheren Version, ohne Liste
        lib.RecordReady(info, 21.04);
        h = lib.History.Single();
        Assert.AreEqual(21.0, h.ReadySeconds);
        Assert.AreEqual(60.0, h.LongestReadySeconds);
        for (int i = 0; i < HistoryEntry.MaxReadyTimes; i++) lib.RecordReady(info, 15);
        h = lib.History.Single();
        Assert.AreEqual(HistoryEntry.MaxReadyTimes, h.ReadyTimes.Count);
        Assert.AreEqual(15.0, h.LongestReadySeconds, "old starts drop out");
        Assert.AreEqual("load 21 s · longest 53 s", Strings.LoadTime(21, 53));
        Assert.AreEqual("load 21 s", Strings.LoadTime(21, 21));
    }
}
