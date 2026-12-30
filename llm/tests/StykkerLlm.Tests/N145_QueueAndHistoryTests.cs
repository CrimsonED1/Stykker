using System.Collections.Concurrent;
using System.Threading.Channels;
using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// Warteschlange der Bilder, Töne und Videos (MediaStudio.Queue) und die früheren Prompts (PromptHistory)
[TestClass]
public class N145_QueueAndHistoryTests
{
    private string _dir = "";
    private readonly ConcurrentQueue<string> _ran = new();      // Texte in der Reihenfolge, in der sie gerechnet wurden
    private readonly SemaphoreSlim _go = new(0);                // jeder Auftrag wartet auf ein Zeichen
    private int _loads;

    [TestInitialize] public void Init() => _dir = Directory.CreateTempSubdirectory("queue").FullName;
    [TestCleanup] public void Cleanup() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private AppPaths Paths => new(Path.Combine(_dir, "data"));

    private MediaModel Model(string name)
    {
        File.WriteAllText(Path.Combine(_dir, "py.exe"), "x");
        return new() { Id = name, Name = name, Family = MediaFamily.ZImage, NeedGb = 10, Python = Path.Combine(_dir, "py.exe"), ModelPath = Directory.CreateDirectory(Path.Combine(_dir, "m")).FullName };
    }

    private async Task Job(string dir, Action<string> onLine, CancellationToken ct)
    {
        using var job = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir, "job.json"), CancellationToken.None));
        _ran.Enqueue(job.RootElement.GetProperty("request").GetProperty("text").GetString()!);
        await _go.WaitAsync(ct);
        await File.WriteAllTextAsync(Path.Combine(dir, "result.png"), "PNG", CancellationToken.None);
        onLine("{\"file\":\"result.png\"}");
    }

    private double _vram = 15;
    private MediaStudio Studio() => new(Paths, () => (_vram, 30, 50), async (_, _, dir, _, onLine, ct) =>
    {
        try { await Job(dir, onLine, ct); } catch (OperationCanceledException) { }
        return new AgentProcessOutcome(0, false, false, "");
    })
    {
        QueueCheck = TimeSpan.FromMilliseconds(20), StuckAfter = TimeSpan.Zero, KeepCheck = TimeSpan.FromMilliseconds(20), StopGrace = TimeSpan.FromMilliseconds(200),
        Keep = async (_, _, _, jobs, onLine, ct) =>
        {
            Interlocked.Increment(ref _loads);
            onLine("{\"loaded\":true}");
            try
            {
                await foreach (var file in jobs.ReadAllAsync(ct)) { await Job(Path.GetDirectoryName(file)!, onLine, ct); onLine("{\"done\":true}"); }
            }
            catch (OperationCanceledException) { }
            return new AgentProcessOutcome(0, false, false, "");
        },
    };

    private static async Task Until(Func<bool> done, string what)
    {
        for (int i = 0; i < 250 && !done(); i++) await Task.Delay(20);
        Assert.IsTrue(done(), what);
    }

    private static MediaRequest Ask(string model, string text, int count = 1) => new() { ModelId = model, Text = text, Count = count };

    [TestMethod]
    public async Task Jobs_WaitInLine_AndTheSameModelStaysLoadedBetweenThem()
    {
        var s = Studio();
        s.SaveModel(Model("a"));
        s.SaveModel(Model("b"));
        int settled = 0, finished = 0;
        s.Settled += () => Interlocked.Increment(ref settled);
        s.Finished += _ => Interlocked.Increment(ref finished);

        var first = s.Submit(Ask("a", "1"));
        Assert.IsFalse(first.Queued, "nichts läuft: sofort");
        var ids = new[] { ("a", "2"), ("a", "3"), ("a", "4"), ("b", "5"), ("a", "weg") }.Select(x => s.Submit(Ask(x.Item1, x.Item2, 3))).ToList();
        Assert.IsTrue(ids.All(x => x.Queued && x.Id != null));
        Assert.AreEqual("Added to the queue as number 5.", ids[4].Message);
        Assert.IsTrue(s.RemoveQueued(ids[4].Id!));
        Assert.IsFalse(s.RemoveQueued(ids[4].Id!));
        Assert.AreEqual(4, s.Queue.Count);

        _go.Release(10);
        await Until(() => settled == 1 && s.Loaded == null, "alles fertig, nichts bleibt geladen");
        CollectionAssert.AreEqual(new[] { "1", "2", "3", "4", "5" }, _ran.ToArray());
        Assert.AreEqual(1, _loads, "2, 3 und 4 teilen sich ein geladenes Modell");
        Assert.AreEqual(5, finished);
        Assert.AreEqual("done", s.Results.Single(r => r.Id == ids[0].Id).Status, "die Nummer in der Schlange ist die des Ergebnisses");
        Assert.AreEqual(3, s.Results.Single(r => r.Id == ids[3].Id).Request.Count);
    }

    [TestMethod]
    public async Task Queue_SurvivesARestart_WithTheJobThatWasRunning()
    {
        var s = Studio();
        s.SaveModel(Model("a"));
        s.Submit(Ask("a", "running"));
        s.Submit(Ask("a", "next"));
        await Until(() => _ran.Count == 1, "der erste rechnet");
        await s.StopAndWaitAsync(TimeSpan.FromSeconds(5));
        CollectionAssert.AreEqual(new[] { "running", "next" }, s.Queue.Select(q => q.Request.Text).ToArray());

        _ran.Clear();
        var again = Studio();
        Assert.AreEqual(2, again.Queue.Count);
        Assert.IsFalse(again.Running, "erst mit StartQueue");
        _go.Release(5);
        again.StartQueue();
        await Until(() => again.Queue.Count == 0 && !again.Running, "geht weiter");
        CollectionAssert.AreEqual(new[] { "running", "next" }, _ran.ToArray());
    }

    [TestMethod]
    public async Task Stop_EndsOnlyTheRunningJob()
    {
        var s = Studio();
        s.SaveModel(Model("a"));
        s.Submit(Ask("a", "1"));
        s.Submit(Ask("a", "2"));
        await Until(() => _ran.Count == 1, "läuft");
        s.Stop();
        await Until(() => _ran.Count == 2, "der nächste");
        _go.Release();
        await Until(() => !s.Running, "fertig");
        Assert.AreEqual("done", s.Results[0].Status);
        Assert.AreEqual("stopped", s.Results[1].Status);
    }

    [TestMethod]
    public async Task Queue_WaitsForMemory_SaysSo_AndCanStartAnyway()
    {
        var s = Studio();
        s.SaveModel(Model("a"));
        var stuck = new ConcurrentQueue<string>();
        s.Stuck += stuck.Enqueue;
        s.Submit(Ask("a", "1"));
        var (id, _, _) = s.Submit(Ask("a", "2"));
        await Until(() => _ran.Count == 1, "läuft");
        _vram = 3;
        _go.Release(2);
        await Until(() => s.QueueWaiting.Length > 0 && s.QueueOnlyMemoryMissing && stuck.Count > 0, "wartet auf Speicher");
        await Task.Delay(100);
        Assert.AreEqual(1, stuck.Count, "einmal gesagt genügt");
        Assert.AreEqual(1, s.Queue.Count, "nicht verworfen");
        Assert.IsTrue(s.QueuedAnyway(id!));
        await Until(() => s.Results.Any(r => r.Id == id && r.Status == "done"), "trotzdem gerechnet");
    }

    [TestMethod]
    public async Task AQueuedJobWhoseModelIsGone_FailsVisibly_AndTheNextOneRuns()
    {
        var s = Studio();
        s.SaveModel(Model("a"));
        s.SaveModel(Model("b"));
        s.Submit(Ask("a", "1"));
        var (gone, _, _) = s.Submit(Ask("b", "2"));
        s.Submit(Ask("a", "3"));
        s.RemoveModel("b");
        _go.Release(5);
        await Until(() => _ran.Count == 2 && !s.Running, "1 und 3");
        var r = s.Results.Single(x => x.Id == gone);
        Assert.AreEqual(("error", Strings.MediaGone), (r.Status, r.Error));
        Assert.AreEqual("error", Studio().Results.Single(x => x.Id == gone).Status, "auch nach einem Neustart");
    }

    [TestMethod]
    public void Submit_RefusesWhatCanNeverRun()
    {
        var s = Studio();
        s.SaveModel(Model("a"));
        s.Submit(Ask("a", "1"));
        Assert.IsNull(s.Submit(Ask("a", " ")).Id);
        Assert.IsNull(s.Submit(Ask("nope", "x")).Id);
        for (int i = 0; i < MediaStudio.MaxQueue; i++) Assert.IsNotNull(s.Submit(Ask("a", "x" + i)).Id);
        Assert.AreEqual(Strings.MediaQueueFull(MediaStudio.MaxQueue), s.Submit(Ask("a", "zu viel")).Message);
        s.StopAll();
    }

    // ── Frühere Prompts ──

    [TestMethod]
    public void History_KeepsPromptModelAndSettings_AfterARestart()
    {
        var h = new PromptHistory(Paths);
        h.Add(new PromptEntry { Target = "127.0.0.1:8080", TargetName = "qwen", Text = "hello", System = "short", Temperature = 0.2, MaxTokens = 99, When = DateTime.Now });
        h.Add(new PromptEntry { Target = "media:a", TargetName = "Z", Text = "a cat", Kind = MediaKind.Image, Media = new MediaRequest { Width = 1024, Height = 768, Count = 4 }, ResultId = "r1" });
        h.SetLast(new PromptLast { Target = "media:a", System = "short", Temperature = 0.2, MaxTokens = 99 });

        var again = new PromptHistory(Paths);
        CollectionAssert.AreEqual(new[] { "a cat", "hello" }, again.Entries.Select(e => e.Text).ToArray());
        Assert.AreEqual((1024, 768, 4, MediaKind.Image, "r1"), (again.Entries[0].Media!.Width, again.Entries[0].Media!.Height, again.Entries[0].Media!.Count, again.Entries[0].Kind, again.Entries[0].ResultId));
        Assert.AreEqual(("short", 0.2, 99), (again.Entries[1].System, again.Entries[1].Temperature, again.Entries[1].MaxTokens));
        Assert.AreEqual(("media:a", "short", 99), (again.Last.Target, again.Last.System, again.Last.MaxTokens));
        again.Remove(again.Entries[0].Id);
        Assert.AreEqual("hello", new PromptHistory(Paths).Entries.Single().Text);
    }

    [TestMethod]
    public void History_ShowsTheSamePromptOnce_ForgetsTheOldest_AndSurvivesABrokenFile()
    {
        var h = new PromptHistory(Paths);
        h.Add(new PromptEntry { Text = " " });
        Assert.AreEqual(0, h.Entries.Count);
        h.Add(new PromptEntry { Text = "a" });
        h.Add(new PromptEntry { Text = "b" });
        h.Add(new PromptEntry { Text = "a" });
        CollectionAssert.AreEqual(new[] { "a", "b" }, h.Entries.Select(e => e.Text).ToArray());
        h.Add(new PromptEntry { Text = "a", Temperature = 1 });
        Assert.AreEqual(3, h.Entries.Count, "andere Einstellungen, anderer Eintrag");
        for (int i = 0; i < PromptHistory.MaxEntries; i++) h.Add(new PromptEntry { Text = "n" + i });
        Assert.AreEqual(PromptHistory.MaxEntries, h.Entries.Count);
        Assert.IsFalse(h.Entries.Any(e => e.Text == "a"));

        var file = Path.Combine(Paths.Root, "prompt-history.json");
        File.WriteAllText(file, "{ kaputt");
        Assert.AreEqual(0, new PromptHistory(Paths).Entries.Count);
        Assert.IsTrue(File.Exists(file + ".bad"));
    }
}
