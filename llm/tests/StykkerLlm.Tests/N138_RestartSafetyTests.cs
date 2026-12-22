using System.Net;
using StykkerLlm.Core;
using StykkerLlm.Core.Eval;

namespace StykkerLlm.Tests;

// N138 – Neustart und Swap prüfen und fragen vor dem Stopp; „Ready“ und Absturz gelten dem neuen Prozess; dazu Passt-Rechner
// bei teilweisem Offload, Varianten von Varianten, Profilvergleich und die Spalte „Cut off“
[TestClass]
public class N138_RestartSafetyTests
{
    private const int Port = 18460;

    private sealed class Prompt : IUserPrompt
    {
        public List<string> Log { get; } = new();
        public bool Yes = true;
        public string? Secret;
        public Func<int> Stops = () => 0;
        public int StopsWhenAsked = -1;
        public Task<bool> ConfirmAsync(string title, string text, bool warning = false) { Log.Add(text); StopsWhenAsked = Stops(); return Task.FromResult(Yes); }
        public Task<string?> AskSecretAsync(string title, string text) { Log.Add("secret"); StopsWhenAsked = Stops(); return Task.FromResult(Secret); }
        public Task InformAsync(string title, string text, bool warning = false) { Log.Add(text); return Task.CompletedTask; }
    }

    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Directory.CreateTempSubdirectory("n138").FullName;
        public readonly FakePlatform Platform = new();
        public readonly Prompt Prompt = new();
        public readonly MonitorEngine Engine;
        public readonly LaunchCoordinator Launcher;
        public readonly string Exe, Model;

        public Rig()
        {
            // ein harmloses Programm, das sich sofort beendet, unter dem Namen llama-server
            Exe = Path.Combine(Dir, "llama-server.exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), Exe);
            Model = Path.Combine(Dir, "m.gguf");
            File.WriteAllText(Model, "x");
            var http = new FakeHandler();
            http.Routes[$"127.0.0.1:{Port}/slots"] = (HttpStatusCode.OK, "[{\"id\":0,\"n_ctx\":4096,\"is_processing\":false}]");
            http.Routes[$"127.0.0.1:{Port}/props"] = (HttpStatusCode.OK, Samples.PropsJson);
            Engine = new MonitorEngine(Platform, new AppPaths(Dir), new AppSettings(), new HttpClient(http));
            Launcher = new LaunchCoordinator(Engine, Prompt);
            Prompt.Stops = () => Platform.Terminated.Count;
        }

        public async Task<ServerWatcher> Up(string extra = "", IReadOnlyDictionary<string, string>? env = null)
        {
            Listen(4242, 111, extra, env);
            await Engine.Registry.RefreshNowAsync();
            var w = Engine.Servers.Single();
            await w.PollAsync();
            Assert.IsTrue(w.Online);
            return w;
        }

        public void Listen(int pid, long start, string extra = "", IReadOnlyDictionary<string, string>? env = null) =>
            Platform.AddServer(pid, Exe, $"\"{Exe}\" -m {Model} --port {Port} {extra}", Port, "127.0.0.1", cwd: Dir, env: env, start: start);

        public RestartPhase? Phase(ServerWatcher w) => Engine.Restarts.Get(w.Key, DateTime.Now)?.Phase;

        public void Dispose()
        {
            Engine.Dispose();
            try { Directory.Delete(Dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    [TestMethod]
    public async Task Swap_to_a_missing_model_keeps_the_old_server()
    {
        using var r = new Rig();
        var w = await r.Up();
        var p = r.Engine.Library.AddProfile(new HistoryEntry { Program = r.Exe, Args = ["-m", Path.Combine(r.Dir, "gone.gguf")], Name = "Gone" }, null, DateTime.Now)!;
        Assert.AreEqual(RestartOutcome.NotStarted, await r.Launcher.RestartAsync(w, RestartPlan.Swap(p.Args, Port), p));
        Assert.AreEqual(0, r.Platform.Terminated.Count, "nichts gestoppt");
        Assert.IsTrue(r.Prompt.Log.Any(l => l.Contains("Model file not found")), "der Grund wird genannt");
        Assert.IsNull(r.Phase(w), "kein Band ohne Neustart");
    }

    [TestMethod]
    public async Task Swap_asks_before_the_stop_and_no_keeps_the_server()
    {
        using var r = new Rig();
        var w = await r.Up();
        var other = Path.Combine(r.Dir, "other.gguf");
        File.WriteAllText(other, "x");
        var p = r.Engine.Library.AddProfile(new HistoryEntry { Program = r.Exe, Args = ["-m", other], Name = "Other" }, null, DateTime.Now)!;
        r.Prompt.Yes = false;
        Assert.AreEqual(RestartOutcome.NotStarted, await r.Launcher.RestartAsync(w, RestartPlan.Swap(p.Args, Port), p));
        Assert.AreEqual(0, r.Platform.Terminated.Count);
    }

    [TestMethod]
    public async Task Secret_is_asked_before_the_stop()
    {
        using var r = new Rig();
        var w = await r.Up("--api-key geheim");
        Assert.AreEqual(RestartOutcome.NotStarted, await r.Launcher.RestartAsync(w, w.Info.Args, null));
        CollectionAssert.AreEqual(new[] { "secret" }, r.Prompt.Log);
        Assert.AreEqual(0, r.Platform.Terminated.Count, "ohne Geheimnis läuft der alte weiter");

        r.Prompt.Secret = "geheim";
        Assert.AreEqual(RestartOutcome.Started, await r.Launcher.RestartAsync(w, w.Info.Args, null));
        Assert.AreEqual(0, r.Prompt.StopsWhenAsked, "gefragt, bevor gestoppt wurde");
        Assert.AreEqual(1, r.Platform.Terminated.Count);
    }

    [TestMethod]
    public async Task Restart_action_asks_the_caller_for_the_secret()
    {
        using var r = new Rig();
        var w = await r.Up("--api-key geheim");
        var ctx = new ActionContext { Engine = r.Engine, Launcher = new LaunchCoordinator(r.Engine, new RemotePrompt()) };
        var req = new ActionRequest { Action = "restart", Arg = w.Key };
        var res = await ActionApi.ExecuteAsync(req, ctx, r.Prompt);
        Assert.IsFalse(res.Ok);
        Assert.AreEqual(Strings.RestartKept(w.Name), res.Message);
        Assert.AreEqual(0, r.Platform.Terminated.Count);
        r.Prompt.Secret = "geheim";
        Assert.IsTrue((await ActionApi.ExecuteAsync(req, ctx, r.Prompt)).Ok);
    }

    [TestMethod]
    public async Task Restart_keeps_the_environment_and_asks_nothing_more()
    {
        using var r = new Rig();
        var w = await r.Up(env: new Dictionary<string, string> { ["CUDA_VISIBLE_DEVICES"] = "1" });
        Assert.AreEqual(RestartOutcome.Started, await r.Launcher.RestartAsync(w, w.Info.Args, null));
        Assert.AreEqual(0, r.Prompt.Log.Count, "weder Port, gleiches Modell noch Kommandozeile: " + string.Join(" | ", r.Prompt.Log));
        var started = r.Engine.Registry.Launches.Single();
        Assert.AreEqual("1", started.Proc!.StartInfo.Environment["CUDA_VISIBLE_DEVICES"]);
    }

    [TestMethod]
    public async Task Failed_new_process_is_failed_not_ready()
    {
        using var r = new Rig();
        var w = await r.Up();
        Assert.AreEqual(RestartOutcome.Started, await r.Launcher.RestartAsync(w, w.Info.Args, null));
        // where.exe endet sofort: früher stand hier „Ready“, weil der alte Beobachter noch als online galt
        for (int i = 0; i < 50 && r.Phase(w) == RestartPhase.Loading; i++) await Task.Delay(100);
        Assert.AreEqual(RestartPhase.Failed, r.Phase(w));
    }

    [TestMethod]
    public async Task New_process_resets_the_watcher_and_its_crash_is_reported()
    {
        using var r = new Rig();
        var w = await r.Up();
        int lost = 0;
        r.Engine.Registry.ServerLost += _ => lost++;
        await r.Launcher.StopStartedAsync(w);
        r.Listen(5151, 222);
        await r.Engine.Registry.RefreshNowAsync();
        Assert.AreEqual(5151, w.Info.Pid);
        Assert.IsFalse(w.Online, "erst wieder online, wenn der neue Prozess antwortet");
        r.Platform.Processes.Remove(5151);
        r.Platform.Listeners.Clear();
        await r.Engine.Registry.RefreshNowAsync();
        await r.Engine.Registry.RefreshNowAsync();
        Assert.AreEqual(1, lost, "Absturz kurz nach dem Neustart");
    }

    private static GgufInfo Info(int layers = 32, long gb = 4) => new()
    {
        Architecture = "a", FileSize = gb << 30,
        Meta = new Dictionary<string, object>
        {
            ["a.block_count"] = (long)layers, ["a.embedding_length"] = 4096L, ["a.context_length"] = 131072L,
            ["a.attention.head_count"] = 32L, ["a.attention.head_count_kv"] = 8L,
        },
    };

    [TestMethod]
    public void Max_context_fits_with_partial_offload()
    {
        var i = new FitInput(8192, 16, 0, "f16");
        int max = FitCalc.MaxCtx(Info(), i, 4);
        Assert.IsTrue(max > 8192);
        Assert.AreEqual(true, FitCalc.Of(Info(), i with { Ctx = max }, 4, null).Fits, "was „Max context“ setzt, muss passen");
    }

    [TestMethod]
    public void Experts_of_layers_already_on_the_cpu_save_nothing()
    {
        var g = Info(48, 40);
        double W(int ngl, int moe) => FitCalc.Of(g, new FitInput(8192, ngl, moe, "f16"), null, null, 0.9).WeightsGb;
        Assert.AreEqual(W(24, 0), W(24, 24), 1e-9, "Schichten 0–24 liegen schon auf der CPU");
        Assert.AreEqual(40 * 0.9 * 5 / 49, W(24, 0) - W(24, 30), 1e-6);
        Assert.IsTrue(W(49, 24) < W(49, 0));
    }

    [TestMethod]
    public void Fit_dialog_keeps_mixed_cache_types_and_ngl_words()
    {
        string[] Round(params string[] args)
        {
            var p = LlamaServerArgs.Parse(args);
            var i = FitCalc.From(p, Info());
            return FitCalc.Args(args, i, p.Ngl == null ? i.Ngl : null).ToArray();
        }
        var mixed = new[] { "-m", "x", "-c", "4096", "-ngl", "auto", "-ctk", "q8_0", "-ctv", "q4_0" };
        CollectionAssert.AreEqual(mixed, Round(mixed));
        var onlyV = new[] { "-m", "x", "-c", "4096", "-ngl", "20", "-ctv", "q8_0" };
        CollectionAssert.AreEqual(onlyV, Round(onlyV));
    }

    [TestMethod]
    public void Crash_fix_offers_no_retry_without_effect()
    {
        string[] oom = ["ggml: failed to allocate CUDA0 buffer of size 6442450944"];
        string[] args = ["-m", "x", "-c", "2048", "--n-cpu-moe", "48"];
        var o = CrashFix.Options(oom, args, Info(48, 40), 10, [], 0.9);
        Assert.IsTrue(o.All(x => !x.Args.SequenceEqual(args)));
        Assert.AreEqual(1, o.Count, "statt der Experten weniger GPU-Schichten");
        StringAssert.Contains(string.Join(" ", o[0].Args), "-ngl");
    }

    [TestMethod]
    public void Diff_sees_repeated_options_and_inline_values()
    {
        Assert.AreEqual(1, ProfileDiff.Of(["--lora", "a", "--lora", "b"], ["--lora", "c", "--lora", "b"]).Count);
        Assert.AreEqual(0, ProfileDiff.Of(["--ctx-size=8192"], ["-c", "8192"]).Count);
        Assert.AreEqual(1, ProfileDiff.Of(["-c", "1", "-c", "2"], ["-c", "3"]).Count, "sonst zählt der letzte Wert");
    }

    [TestMethod]
    public void Variants_of_variants_stay_in_the_list()
    {
        Profile P(string name, Guid? of = null) => new() { Id = Guid.NewGuid(), Name = name, VariantOf = of };
        var a = P("a"); var b = P("b"); var a1 = P("a1", a.Id); var a2 = P("a2", a1.Id);
        CollectionAssert.AreEqual(new[] { "a", "a1", "a2", "b" }, ProfileDiff.Grouped([a, b, a2, a1]).Select(p => p.Name).ToArray());
        var x = P("x"); var y = P("y", x.Id); x.VariantOf = y.Id;
        Assert.AreEqual(2, ProfileDiff.Grouped([x, y]).Count, "Kreis: beide genau einmal");
    }

    [TestMethod]
    public void Cut_off_dashes_stay_last()
    {
        EvalRankRow R(string m, int cut) => new(m, "", "", 50, 0, 1, new Dictionary<string, double>(), 0, 0) { Cut = cut, Answers = 9 };
        var rows = new[] { R("a", 3), R("none", 0), R("c", 1) };
        foreach (var desc in new[] { false, true })
            Assert.AreEqual("none", rows[new EvalSort(EvalSort.Cut, desc).Order(rows, false).Last()].Model);
    }
}
