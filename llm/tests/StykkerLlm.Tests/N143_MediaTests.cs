using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// Ton- und Videomodelle (Media/): Erkennung, gespeicherte Liste, Aufträge und Ergebnisse, ohne echtes Python
[TestClass]
public class N143_MediaTests
{
    private string _dir = "";

    [TestInitialize] public void Init() => _dir = Directory.CreateTempSubdirectory("media").FullName;
    [TestCleanup] public void Cleanup() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string Touch(params string[] parts)
    {
        var p = Path.Combine(new[] { _dir }.Concat(parts).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, "x");
        return p;
    }

    private string Env(string[] at, params string[] packages)
    {
        Touch(at.Append("pyvenv.cfg").ToArray());
        foreach (var k in packages) Touch(at.Concat(new[] { "Lib", "site-packages", k, "__init__.py" }).ToArray());
        return OperatingSystem.IsWindows() ? Touch(at.Concat(new[] { "Scripts", "python.exe" }).ToArray()) : Touch(at.Concat(new[] { "bin", "python" }).ToArray());
    }

    private IReadOnlyList<MediaModel> Find() => MediaDiscovery.Find(new[] { Path.Combine(_dir, "disk") }, TimeSpan.FromSeconds(30));

    [TestMethod]
    public void Find_Speech_PicksThePythonThatHasThePackage()
    {
        Env(new[] { "disk", "tools", "tts", "other" }, "torch");
        var py = Env(new[] { "disk", "tools", "tts", "venv" }, "torch", "qwen_tts");
        foreach (var n in new[] { "Qwen3-TTS-12Hz-1.7B-VoiceDesign", "Qwen3-TTS-12Hz-1.7B-Base", "Qwen3-TTS-Tokenizer-12Hz" })
            Touch("disk", "tools", "tts", "models", n, "config.json");
        var found = Find();
        CollectionAssert.AreEquivalent(new[] { MediaFamily.QwenDesign, MediaFamily.QwenClone }, found.Select(m => m.Family).ToArray());
        Assert.IsTrue(found.All(m => m.Python == py && m.Problem() == null && m.Kind == MediaKind.Speech));
    }

    [TestMethod]
    public void Find_Speech_LooksInsideAProjectFolderNamedLikeTheModel()
    {
        var py = Env(new[] { "disk", "tools", "qwen3-tts", "venv" }, "torch", "qwen_tts");
        Touch("disk", "tools", "qwen3-tts", "messung-1.json");
        foreach (var n in new[] { "Qwen3-TTS-12Hz-1.7B-VoiceDesign", "Qwen3-TTS-12Hz-1.7B-Base" })
            Touch("disk", "tools", "qwen3-tts", "models", n, "config.json");
        var found = Find();
        Assert.AreEqual(2, found.Count);
        Assert.IsTrue(found.All(m => m.Python == py && m.Problem() == null));
    }

    [TestMethod]
    public void Find_Sound_KnowsTheModelByItsDecoder_AndTheCodeBesideIt()
    {
        var py = Env(new[] { "disk", "x", "audio", "env" }, "torch");
        Touch("disk", "x", "audio", "modell", "transformer", "a.safetensors");
        Touch("disk", "x", "audio", "modell", "vae", "vae_128d_48k.pth");
        Touch("disk", "x", "audio", "moss", "moss_soundeffect_v2", "__init__.py");
        Touch("disk", "x", "audio", "stub", "s.py");
        var m = Find().Single();
        Assert.AreEqual(MediaFamily.MossSound, m.Family);
        Assert.AreEqual("MOSS-SoundEffect v2", m.Name);
        Assert.AreEqual(py, m.Python);
        Assert.AreEqual(Path.Combine(_dir, "disk", "x", "audio", "stub") + ";" + Path.Combine(_dir, "disk", "x", "audio", "moss"), m.ImportPaths);
        Assert.IsNull(m.Problem());
    }

    [TestMethod]
    public void Find_Video_CollectsAllParts_AndSaysWhatIsMissing()
    {
        string[] w = { "disk", "models", "wan2.2" };
        Touch(w.Concat(new[] { "diffusion_models", "wan2.2_i2v_high_noise_14B_fp8_scaled.safetensors" }).ToArray());
        Touch(w.Concat(new[] { "diffusion_models", "wan2.2_i2v_low_noise_14B_fp8_scaled.safetensors" }).ToArray());
        Touch(w.Concat(new[] { "loras", "wan2.2_i2v_lightx2v_4steps_lora_v1_high_noise.safetensors" }).ToArray());
        Touch(w.Concat(new[] { "loras", "wan2.2_i2v_lightx2v_4steps_lora_v1_low_noise.safetensors" }).ToArray());
        Touch(w.Concat(new[] { "vae", "wan_2.1_vae.safetensors" }).ToArray());
        Env(new[] { "disk", "img", "work", "env" }, "torch");
        var py = Env(new[] { "disk", "img", "work", "env-comfy" }, "torch");
        Touch("disk", "img", "work", "ComfyUI", "main.py");
        Touch("disk", "img", "work", "ComfyUI", "nodes.py");
        Touch("disk", "img", "work", "ComfyUI", "comfy", "a.py");
        var m = Find().Single();
        Assert.AreEqual(py, m.Python);
        StringAssert.Contains(m.LowNoise, "low_noise_14B");
        StringAssert.Contains(m.LoraHigh, "lora_v1_high");
        StringAssert.Contains(m.LoraLow, "lora_v1_low");
        Assert.AreEqual("Text encoder is not set.", m.Problem());
        m.TextEncoder = Touch(w.Concat(new[] { "text_encoders", "umt5_xxl_fp8.safetensors" }).ToArray());
        Assert.IsNull(m.Problem());
        m.LoraLow = "";
        Assert.AreEqual("LoRA low noise is not set.", m.Problem(), "nur als Paar");
        m.LoraHigh = "";
        Assert.IsNull(m.Problem(), "ohne LoRAs geht es auch");
    }

    [TestMethod]
    public async Task FindAgain_CompletesWhatWasMissing_AndKeepsTheRest()
    {
        Touch("disk", "tts", "models", "Qwen3-TTS-X-Base", "config.json");
        var disk = new[] { Path.Combine(_dir, "disk") };
        var s = Studio(Makes());
        Assert.AreEqual((1, 0, false), await s.FindAsync(disk));
        var m = s.Models.Single().Copy();
        Assert.IsNotNull(m.Problem());
        m.Name = "My voice";
        s.SaveModel(m);
        var py = Env(new[] { "disk", "tts", "venv" }, "torch", "qwen_tts");
        Assert.AreEqual((0, 1, false), await s.FindAsync(disk));
        Assert.AreEqual(("My voice", py, m.Id), (s.Models.Single().Name, s.Models.Single().Python, s.Models.Single().Id));
        Assert.AreEqual((0, 0, false), await s.FindAsync(disk));
    }

    [TestMethod]
    public async Task Find_SaysWhenTheTimeWasNotEnough()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "disk"));
        var s = new MediaStudio(new AppPaths(Path.Combine(_dir, "data")), () => (15, 30), Makes()) { SearchTime = TimeSpan.Zero };
        Assert.AreEqual((0, 0, true), await s.FindAsync(new[] { Path.Combine(_dir, "disk") }));
    }

    [TestMethod]
    public void Find_HuggingFaceCache_UsesTheRepositoryName() =>
        Assert.AreEqual("Qwen3-TTS-X-Base", MediaDiscovery.ModelFolderName(Path.Combine(_dir, "hub", "models--Qwen--Qwen3-TTS-X-Base", "snapshots", "abc123")));

    // ── Aufträge ──

    private MediaModel Sound() => new()
    {
        Name = "Sounds", Family = MediaFamily.MossSound, NeedGb = 10, Python = Touch("py.exe"), ModelPath = Directory.CreateDirectory(Path.Combine(_dir, "m")).FullName,
    };

    private static MediaStudio.Runner Makes(string line = "{\"file\":\"result.wav\"}", int code = 0) => async (_, _, dir, _, onLine, ct) =>
    {
        onLine("noise from a library");
        onLine("{\"stage\":\"generating\"}");
        onLine("{\"percent\":40}");
        await Task.Yield();
        if (code == 0) await File.WriteAllTextAsync(Path.Combine(dir, "result.wav"), "RIFF", ct);
        onLine(line);
        return new AgentProcessOutcome(code, false, false, "");
    };

    private MediaStudio Studio(MediaStudio.Runner run, double? vram = 15, double? ram = 30) => new(new AppPaths(Path.Combine(_dir, "data")), () => (vram, ram), run);

    private static async Task<MediaResult> Finish(MediaStudio s, MediaRequest q)
    {
        var (id, message) = s.Start(q);
        Assert.IsNotNull(id, message);
        for (int i = 0; i < 250 && s.Running; i++) await Task.Delay(20);
        Assert.IsFalse(s.Running);
        return s.Results.Single(r => r.Id == id);
    }

    [TestMethod]
    public async Task Job_IsSaved_AndStillThereAfterARestart()
    {
        var s = Studio(Makes());
        var m = Sound();
        s.SaveModel(m);
        var r = await Finish(s, new MediaRequest { ModelId = m.Id, Text = " a door ", Seconds = 99 });
        Assert.AreEqual(("done", "result.wav", "a door", 30.0), (r.Status, r.File, r.Request.Text, r.Request.Seconds));
        Assert.IsTrue(r.Request.Seed > 0, "ein zufälliger Startwert wird festgehalten");

        var again = Studio(Makes());
        Assert.AreEqual("Sounds", again.Models.Single().Name);
        Assert.IsNotNull(again.FileOf(r.Id, "result.wav"));
        Assert.IsNull(again.FileOf(r.Id, "result.json"));
        Assert.IsNull(again.FileOf(r.Id, "../" + r.Id + "/result.wav"));
        Assert.IsNull(again.FileOf("..", "media-models.json"));
        Assert.IsTrue(again.Delete(r.Id));
        Assert.IsFalse(Directory.Exists(Path.Combine(_dir, "data", "media", r.Id)));
        Assert.IsFalse(again.Delete("../../m"));
    }

    [TestMethod]
    public async Task Job_ThatFails_KeepsTheReason()
    {
        var s = Studio(Makes("{\"error\":\"out of memory\"}", code: 1));
        var m = Sound();
        s.SaveModel(m);
        var r = await Finish(s, new MediaRequest { ModelId = m.Id, Text = "x" });
        Assert.AreEqual(("error", "out of memory", ""), (r.Status, r.Error, r.File));
        Assert.IsNull(s.TypicalSeconds(m.Id));
    }

    [TestMethod]
    public async Task Job_CanBeStopped_OnlyOneAtATime_AndTheBusyFileGoesAway()
    {
        var s = Studio(async (_, _, _, _, _, ct) =>
        {
            try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
            return new AgentProcessOutcome(null, false, false, "");
        });
        var m = Sound();
        string own = Path.Combine(_dir, "RUNNING"), other = Path.Combine(_dir, "OTHER");
        m.BusyFile = own + "; " + other;
        s.SaveModel(m);
        File.WriteAllText(other, "");
        StringAssert.Contains(s.Start(new MediaRequest { ModelId = m.Id, Text = "x" }).Message, "OTHER");
        File.Delete(other);
        var (id, _) = s.Start(new MediaRequest { ModelId = m.Id, Text = "x" });
        Assert.AreEqual(Strings.MediaBusy, s.Start(new MediaRequest { ModelId = m.Id, Text = "y" }).Message);
        Assert.IsFalse(s.Delete(id!), "läuft noch");
        for (int i = 0; i < 100 && !File.Exists(own); i++) await Task.Delay(20);
        Assert.IsTrue(File.Exists(own));
        Assert.IsTrue(s.Stop());
        for (int i = 0; i < 250 && s.Running; i++) await Task.Delay(20);
        Assert.AreEqual("stopped", s.Results.Single().Status);
        Assert.IsFalse(File.Exists(own));
    }

    [TestMethod]
    public async Task ServerEnd_StopsTheJob_AndRemovesTheBusyFile()
    {
        var s = Studio(async (_, _, _, _, _, ct) =>
        {
            try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
            return new AgentProcessOutcome(null, false, false, "");
        });
        var m = Sound();
        m.BusyFile = Path.Combine(_dir, "RUNNING");
        s.SaveModel(m);
        Assert.IsNotNull(s.Start(new MediaRequest { ModelId = m.Id, Text = "x" }).Id);
        for (int i = 0; i < 100 && !File.Exists(m.BusyFile); i++) await Task.Delay(20);
        await s.StopAndWaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(File.Exists(m.BusyFile));
        Assert.AreEqual("stopped", Studio(Makes()).Results.Single().Status);
    }

    [TestMethod]
    [DataRow("StykkerLLM 20260101-120000-abcdef", false)]
    [DataRow("another program", true)]
    public void AfterACrash_OnlyTheOwnBusyFileIsRemoved(string content, bool stays)
    {
        var id = "20260101-120000-abcdef";
        var busy = Path.Combine(_dir, "RUNNING");
        File.WriteAllText(busy, content);
        MediaJson.Write(Path.Combine(_dir, "data", "media", id, "result.json"), new MediaResult { Id = id, Status = "running", BusyFile = busy });
        Assert.AreEqual("stopped", Studio(Makes()).Results.Single().Status);
        Assert.AreEqual(stays, File.Exists(busy));
    }

    [TestMethod]
    public async Task Delete_WhileTheFileIsBeingRead_LosesNothing()
    {
        if (!OperatingSystem.IsWindows()) return;   // nur Windows hält offene Dateien fest
        var s = Studio(Makes());
        var m = Sound();
        s.SaveModel(m);
        var r = await Finish(s, new MediaRequest { ModelId = m.Id, Text = "x" });
        using (File.OpenRead(s.FileOf(r.Id, r.File)!))
            Assert.ThrowsException<IOException>(() => s.Delete(r.Id));
        Assert.IsNotNull(s.FileOf(r.Id, r.File));
        Assert.IsTrue(s.Delete(r.Id));
        Assert.AreEqual(0, Directory.GetDirectories(Path.Combine(_dir, "data", "media")).Length);
    }

    [TestMethod]
    public async Task Memory_BlocksTheStart_UntilItIsIgnored()
    {
        var s = Studio(Makes(), vram: 3);
        var m = Sound();
        s.SaveModel(m);
        var q = new MediaRequest { ModelId = m.Id, Text = "x" };
        StringAssert.Contains(s.Start(q).Message, "3.0 GB are free");
        Assert.IsTrue(s.OnlyMemoryMissing(q));
        Assert.IsFalse(s.OnlyMemoryMissing(new MediaRequest { ModelId = m.Id }));
        q.IgnoreMemory = true;
        Assert.AreEqual("done", (await Finish(s, q)).Status);
    }

    [TestMethod]
    public async Task Uploads_AreCheckedCopiedAndTakenBack()
    {
        var s = Studio(Makes());
        var m = Sound();
        m.Family = MediaFamily.QwenClone;
        s.SaveModel(m);
        Assert.IsNull(await s.SaveUploadAsync(new MemoryStream(new byte[3]), "x.exe", audio: true));
        var up = (await s.SaveUploadAsync(new MemoryStream(new byte[] { 1, 2, 3 }), "me.wav", audio: true))!;
        Assert.AreEqual(Strings.MediaNoRef, s.Start(new MediaRequest { ModelId = m.Id, Text = "x", RefAudio = "../../py.exe", RefText = "hi" }).Message);
        var r = await Finish(s, new MediaRequest { ModelId = m.Id, Text = "x", RefAudio = up, RefText = "hi" });
        Assert.AreEqual("voice.wav", r.Request.RefAudio);
        Assert.IsTrue(s.TakeBack(r, r.Request.RefAudio).EndsWith(".wav"));
        Assert.AreEqual("", s.TakeBack(r, "../x.wav"));
    }

    [TestMethod]
    public void InterruptedJob_AndBrokenList_AreHandledAtTheStart()
    {
        var data = Path.Combine(_dir, "data");
        var id = "20260101-120000-abcdef";
        MediaJson.Write(Path.Combine(data, "media", id, "result.json"), new MediaResult { Id = id, Status = "running" });
        File.WriteAllText(Path.Combine(data, "media-models.json"), "{ broken");
        var s = Studio(Makes());
        Assert.AreEqual("stopped", s.Results.Single().Status);
        Assert.IsTrue(File.Exists(Path.Combine(data, "media-models.json.broken")));
    }

    [TestMethod]
    public async Task Actions_SaveRunAndRemove_ButNotForAViewer()
    {
        var paths = new AppPaths(Path.Combine(_dir, "data"));
        using var e = new MonitorEngine(new FakePlatform(), paths, new AppSettings(), new HttpClient(new FakeHandler()));
        var s = Studio(Makes());
        var ctx = new ActionContext { Engine = e, Launcher = new LaunchCoordinator(e, new RemotePrompt()), Media = s };
        var m = Sound();
        Assert.IsFalse((await ActionApi.ExecuteAsync(MediaStudio.SaveAction(m), ctx, new RemotePrompt(), role: AccessRole.Viewer)).Ok);
        Assert.IsTrue((await ActionApi.ExecuteAsync(MediaStudio.SaveAction(m), ctx, new RemotePrompt())).Ok);
        Assert.AreEqual(m.Python, s.Models.Single().Python);
        var run = await ActionApi.ExecuteAsync(MediaStudio.RunAction(new MediaRequest { ModelId = m.Id, Text = "x" }), ctx, new RemotePrompt());
        Assert.IsTrue(run.Ok, run.Message);
        for (int i = 0; i < 250 && s.Running; i++) await Task.Delay(20);
        Assert.AreEqual(run.Data, s.Results.Single().Id);
        Assert.IsTrue((await ActionApi.ExecuteAsync(new ActionRequest { Action = "media.remove", Arg = m.Id }, ctx, new RemotePrompt())).Ok);
        Assert.AreEqual(0, s.Models.Count);
    }

    [TestMethod]
    [DataRow("MOSS-SoundEffect-v2.0", GpuModelKind.Sound)]
    [DataRow("Wan 2.2 image to video", GpuModelKind.Video)]
    [DataRow("wander", GpuModelKind.Unknown)]
    public void Kinds_OnTheCard(string name, GpuModelKind kind) => Assert.AreEqual(kind, GpuModelWatch.KindOf(name));

    [TestMethod]
    public void ComfyUi_WithAVideoModel_CountsAsVideo()
    {
        var d = new ProcessDetails(1, 1, 0, @"C:\Python312\python.exe", @"python D:\ComfyUI\main.py --extra-model-paths-config E:\wan2.2\paths.yaml", @"D:\", new Dictionary<string, string>());
        Assert.AreEqual(GpuModelKind.Video, GpuModelWatch.Describe(d, null, "python").Kind);
    }
}
