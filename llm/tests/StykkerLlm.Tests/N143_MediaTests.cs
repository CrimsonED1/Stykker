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
    [DataRow(0, 4, 0, 0, 0)]
    [DataRow(15, 4, 0, 0, 60)]
    [DataRow(65, 4, 2, 2, 60)]
    [DataRow(65, 4, 0, 2, 60)]    // Z-Image schreibt alle Dateien erst am Ende
    [DataRow(99, 4, 0, 3, 96)]
    [DataRow(25, 4, 1, 1, 0)]     // Ming und Qwen melden nur zwischen den Bildern
    [DataRow(33, 3, 1, 1, 0)]
    [DataRow(99, 4, 4, 3, 96)]
    [DataRow(40, 1, 0, 0, 40)]
    public void The_progress_of_a_job_is_split_into_its_images(int percent, int count, int ready, int at, int part) =>
        Assert.AreEqual((at, part), MediaStudio.Progress(percent, count, ready));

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
    public void Find_Images_KnowsZImageByItsIndex_AndMingByItsFiles()
    {
        string[] img = { "disk", "x", "bilder" };
        string At(params string[] p) => Touch(img.Concat(p).ToArray());
        var py = Env(img.Append("env").ToArray(), "torch", "diffusers");
        var comfyPy = Env(img.Append("env-comfy").ToArray(), "torch");
        File.WriteAllText(At("modell", "model_index.json"), "{\"_class_name\":\"ZImagePipeline\"}");
        File.WriteAllText(At("Z-Image", "model_index.json"), "{\"_class_name\":\"ZImagePipeline\"}");   // das große Modell: andere Einstellungen
        File.WriteAllText(At("flux", "model_index.json"), "{\"_class_name\":\"FluxPipeline\"}");
        foreach (var f in new[] { "main.py", "nodes.py" }) At("ComfyUI", f);
        At("ComfyUI", "comfy", "a.py");
        var design = At("ComfyUI", "models", "diffusion_models", "ming_image_0.2_design_bf16.safetensors");
        var text = At("ComfyUI", "models", "text_encoders", "ming_image_0.2_ling_mini_2.0_int8_convrot.safetensors");
        var vae = At("ComfyUI", "models", "vae", "ming_image_vae_bf16.safetensors");

        var found = Find();
        Assert.AreEqual(2, found.Count, string.Join(", ", found.Select(m => m.Name)));
        var z = found.Single(m => m.Family == MediaFamily.ZImage);
        Assert.AreEqual(("Z-Image-Turbo", py, MediaKind.Image), (z.Name, z.Python, z.Kind));
        Assert.IsNull(z.Problem());
        var ming = found.Single(m => m.Family == MediaFamily.Ming);
        Assert.AreEqual(("Ming-Image Design", comfyPy, design, text, vae), (ming.Name, ming.Python, ming.ModelPath, ming.TextEncoder, ming.Vae));
        Assert.IsNull(ming.Problem());
        ming.Vae = "";
        Assert.AreEqual("VAE is not set.", ming.Problem());
    }

    [TestMethod]
    public void Find_QwenImage_OnAnotherDriveThanComfyUi()
    {
        var py = Env(new[] { "disk", "c", "bilder", "env-comfy" }, "torch");
        foreach (var f in new[] { "main.py", "nodes.py" }) Touch("disk", "c", "bilder", "ComfyUI", f);
        Touch("disk", "c", "bilder", "ComfyUI", "comfy", "a.py");
        string At(string kind, string file) => Touch("disk", "e", "qwen-image-2.1", kind, file);
        var unet = At("diffusion_models", "qwen_image_2.1_turbo_int8_convrot.safetensors");
        At("diffusion_models", "qwen_image_2.1_int8_convrot.safetensors");
        At("loras", "qwen_image_2.1_turbo_lora_avg_rank_178_bf16.safetensors");
        var text = At("text_encoders", "qwen3vl_8b_int8_convrot.safetensors");
        var vae = At("vae", "qwen_image_2.1_vae_bf16.safetensors");
        var m = Find().Single();
        Assert.AreEqual(("Qwen-Image 2.1 Turbo", MediaFamily.QwenImage, py, unet, text, vae), (m.Name, m.Family, m.Python, m.ModelPath, m.TextEncoder, m.Vae));
        Assert.IsNull(m.Problem());
        Assert.AreEqual((MediaKind.Image, true, true), (m.Kind, m.TakesTemplate, MediaFamily.CanKeep(m.Family)));
    }

    [TestMethod]
    public async Task QwenImage_TakesASecondImageAndTransparency_OthersDoNot()
    {
        var s = Studio(Makes());
        var q = Sound();
        (q.Family, q.ModelPath, q.TextEncoder, q.Vae, q.ComfyDir) = (MediaFamily.QwenImage, Touch("unet"), Touch("te"), Touch("vae"), Path.GetDirectoryName(Touch("comfy", "main.py"))!);
        var z = Sound();
        z.Family = MediaFamily.ZImage;
        s.SaveModel(q);
        s.SaveModel(z);
        async Task<string> Up() => (await s.SaveUploadAsync(new MemoryStream(new byte[] { 1 }), "t.png", audio: false))!;
        async Task<MediaRequest> Run(MediaModel m, bool first) =>
            (await Finish(s, new MediaRequest { ModelId = m.Id, Text = "x", Image = first ? await Up() : "", EndImage = await Up(), Transparent = true })).Request;
        var r = await Run(q, true);
        Assert.AreEqual(("start.png", "end.png", true), (r.Image, r.EndImage, r.Transparent));
        r = await Run(q, false);
        Assert.AreEqual(("", ""), (r.Image, r.EndImage), "ohne das erste Bild zählt das zweite nicht");
        r = await Run(z, true);
        Assert.AreEqual(("start.png", "", false), (r.Image, r.EndImage, r.Transparent));
    }

    [TestMethod]
    public async Task Images_KeepLargeSizes_AndTakeATemplateOnlyWhereItWorks()
    {
        var s = Studio(Versions());
        var z = Sound();
        z.Family = MediaFamily.ZImage;
        s.SaveModel(z);
        var up = (await s.SaveUploadAsync(new MemoryStream(new byte[] { 1 }), "t.jpg", audio: false))!;
        var r = await Finish(s, new MediaRequest { ModelId = z.Id, Text = "a cat", Image = up, Strength = 3, Width = 2048, Height = 9000, Count = 2 });
        Assert.AreEqual(("done", 2, "start.jpg", 0.95), (r.Status, r.Files.Count, r.Request.Image, r.Request.Strength));
        Assert.AreEqual((2048, 2560), (r.Request.Width, r.Request.Height));
        r = await Finish(s, new MediaRequest { ModelId = z.Id, Text = "ohne Vorlage", Count = 2 });
        Assert.AreEqual(("done", ""), (r.Status, r.Request.Image));

        // Die Vorlage eines Ergebnisses lässt sich wieder als Eingabe nehmen (Bild → Video)
        Assert.IsTrue(s.TakeBack(r, r.File).Length > 0);
        Assert.AreEqual(70, MediaStudio.TimeLimit(z, new MediaRequest { Count = 4 }).TotalMinutes, "vier große Bilder");
        Assert.AreEqual("image/png", MediaStudio.ContentType("result.png"));
    }

    // Ohne Arbeitsspeicher und Auslagerungsdatei stürzen auch fremde Programme ab: lieber vorher fragen
    [TestMethod]
    [DataRow(MediaFamily.ZImage, 13.0, 50.0, "14 GB of free RAM,")]
    [DataRow(MediaFamily.ZImage, 20.0, 21.0, "22 GB of free RAM and page file")]
    [DataRow(MediaFamily.Ming, 20.0, 31.0, "32 GB of free RAM and page file")]
    [DataRow(MediaFamily.QwenImage, 20.0, 38.0, "39 GB of free RAM and page file")]
    public void Images_NeedFreeRamAndPageFile(string family, double ram, double commit, string message)
    {
        var s = Studio(Makes(), ram: ram, commit: commit);
        var m = Sound();
        m.Family = family;
        if (MediaFamily.UsesComfy(family)) { m.ModelPath = Touch("design"); m.TextEncoder = Touch("te"); m.Vae = Touch("vae"); Touch("comfy", "main.py"); m.ComfyDir = Path.Combine(_dir, "comfy"); }
        s.SaveModel(m);
        var q = new MediaRequest { ModelId = m.Id, Text = "x" };
        var (id, text) = s.Start(q);
        Assert.IsNull(id);
        StringAssert.Contains(text, message);
        Assert.IsTrue(s.OnlyMemoryMissing(q), "„Start anyway“ bleibt möglich");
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
        var s = new MediaStudio(new AppPaths(Path.Combine(_dir, "data")), () => (15, 30, 50), Makes()) { SearchTime = TimeSpan.Zero };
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

    private MediaStudio Studio(MediaStudio.Runner run, double? vram = 15, double? ram = 30, double? commit = 50) => new(new AppPaths(Path.Combine(_dir, "data")), () => (vram, ram, commit), run);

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

        // Die Vorschau einer Vorlage: nur hochgeladene Dateien, nichts daneben
        var up = (await again.SaveUploadAsync(new MemoryStream(new byte[] { 1 }), "t.jpg", audio: false))!;
        Assert.AreEqual("/media/uploads/" + up, MediaStudio.UploadUrl(up));
        Assert.IsNotNull(again.FileOf("uploads", up));
        Assert.IsTrue(again.HasUpload(up) && !again.HasUpload("") && !again.HasUpload("../m.jpg"));
        Assert.AreEqual("image/jpeg", MediaStudio.ContentType(up));
        Assert.IsNull(again.FileOf("uploads", "../" + r.Id + "/result.wav"));
        Assert.IsNull(again.FileOf("uploads", null));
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

    // PyTorch lädt unter Windows nicht ohne Benutzernamen (getpass.getuser)
    [TestMethod]
    public async Task ModelPython_GetsAUserName()
    {
        if (!OperatingSystem.IsWindows()) Assert.Inconclusive("nur unter Windows");
        var m = Sound();
        m.Python = Path.Combine(_dir, "python.cmd");
        File.WriteAllText(m.Python, "@echo off\r\necho [%USERNAME%]>result.wav\r\necho {\"file\":\"result.wav\"}\r\n");
        var s = new MediaStudio(new AppPaths(Path.Combine(_dir, "data")), () => (null, null, null));
        s.SaveModel(m);
        var r = await Finish(s, new MediaRequest { ModelId = m.Id, Text = "x" });
        Assert.AreEqual("done", r.Status, r.Error);
        Assert.AreEqual("[stykker]", File.ReadAllText(s.FileOf(r.Id, r.File)!).Trim());
    }

    // Rechnet so viele Fassungen, wie der Auftrag will, höchstens max; danach Fehler
    private static MediaStudio.Runner Versions(int max = 9) => async (_, _, dir, _, onLine, ct) =>
    {
        var q = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "job.json"))).RootElement.GetProperty("request");
        int count = q.GetProperty("count").GetInt32();
        long seed = q.GetProperty("seed").GetInt64();
        for (int i = 1; i <= Math.Min(count, max); i++)
        {
            await File.WriteAllTextAsync(Path.Combine(dir, $"result-{i}.wav"), "RIFF" + i, ct);
            onLine($"{{\"file\":\"result-{i}.wav\",\"seed\":{seed + i - 1}}}");
        }
        return new AgentProcessOutcome(count > max ? 1 : 0, false, false, "");
    };

    [TestMethod]
    public async Task Versions_AreAllSaved_AndOneCanBeKept()
    {
        var s = Studio(Versions());
        var m = Sound();
        s.SaveModel(m);
        var r = await Finish(s, new MediaRequest { ModelId = m.Id, Text = "x", Seed = 7, Count = 9 });
        Assert.AreEqual((MediaStudio.MaxCount, "result-1.wav", "done"), (r.Files.Count, r.File, r.Status));
        CollectionAssert.AreEqual(new long[] { 7, 8, 9, 10, 11, 12, 13, 14 }, r.Files.Select(v => v.Seed).ToArray());
        Assert.IsTrue(s.Rename(r.Id, "  Tür:  auf "));
        Assert.AreEqual("Tür- auf-3.wav", s.DownloadName(r.Id, "result-3.wav"));

        Assert.IsFalse(s.KeepOnly(r.Id, "job.json"));
        Assert.IsTrue(s.KeepOnly(r.Id, "result-3.wav"));
        var again = Studio(Versions());
        var kept = again.Results.Single();
        Assert.AreEqual((1, "result-3.wav", 9L, "Tür: auf"), (kept.Files.Count, kept.File, kept.Request.Seed, kept.Name));
        Assert.IsNotNull(again.FileOf(r.Id, "result-3.wav"));
        Assert.IsNull(again.FileOf(r.Id, "result-1.wav"));
        Assert.AreEqual("Tür- auf.wav", again.DownloadName(r.Id, "result-3.wav"));
        Assert.AreEqual(1, Directory.GetFiles(Path.Combine(_dir, "data", "media", r.Id), "*.wav").Length);
    }

    [TestMethod]
    public async Task One_of_several_versions_can_be_deleted_with_its_preview()
    {
        var s = Studio(Versions());
        var m = Sound();
        s.SaveModel(m);
        var r = await Finish(s, new MediaRequest { ModelId = m.Id, Text = "x", Seed = 7, Count = 3 });
        var dir = Path.Combine(_dir, "data", "media", r.Id);
        File.WriteAllText(Path.Combine(dir, "result-1.thumb.webp"), "klein");
        Assert.AreEqual("result-1.thumb.webp", Path.GetFileName(s.ThumbOf(r.Id, "result-1.wav")));
        Assert.AreEqual("result-2.wav", Path.GetFileName(s.ThumbOf(r.Id, "result-2.wav")), "ohne Vorschau die Datei selbst");
        Assert.IsNull(s.ThumbOf(r.Id, "result-1.thumb.webp"));

        Assert.IsFalse(s.DeleteVersion(r.Id, "job.json"));
        Assert.IsTrue(s.DeleteVersion(r.Id, "result-1.wav"));
        Assert.IsFalse(File.Exists(Path.Combine(dir, "result-1.wav")) || File.Exists(Path.Combine(dir, "result-1.thumb.webp")));
        var again = Studio(Versions()).Results.Single();
        Assert.AreEqual((2, "result-2.wav"), (again.Files.Count, again.File));

        Assert.IsTrue(s.DeleteVersion(r.Id, "result-3.wav"));
        again = Studio(Versions()).Results.Single();
        Assert.AreEqual((1, "result-2.wav", 8L, 3), (again.Files.Count, again.File, again.Request.Seed, again.Request.Count));
        Assert.IsFalse(s.DeleteVersion(r.Id, "result-2.wav"), "die letzte geht mit dem ganzen Ergebnis");
    }

    [TestMethod]
    public async Task Versions_FinishedBeforeAnError_Stay()
    {
        var s = Studio(Versions(max: 2));
        var m = Sound();
        s.SaveModel(m);
        var r = await Finish(s, new MediaRequest { ModelId = m.Id, Text = "x", Count = 3 });
        Assert.AreEqual(("done", 2), (r.Status, r.Files.Count));
        Assert.IsTrue(r.Error.Length > 0, "der Grund steht dabei");
    }

    [TestMethod]
    public async Task Voice_FromAResult_SpeaksWithACopyingModel()
    {
        var s = Studio(Makes());
        var design = Sound();
        design.Family = MediaFamily.QwenDesign;
        var clone = Sound();
        clone.Family = MediaFamily.QwenClone;
        s.SaveModel(design);
        s.SaveModel(clone);
        var r = await Finish(s, new MediaRequest { ModelId = design.Id, Text = "Guten Morgen", Voice = "warm" });
        Assert.IsNull(s.SaveVoiceFrom(r.Id, "  ").Id);
        var (id, message) = s.SaveVoiceFrom(r.Id, "Anna");
        Assert.IsNotNull(id, message);
        Assert.IsNull(s.SaveVoiceFrom(r.Id, "anna").Id, "der Name ist vergeben");
        s.Delete(r.Id);

        var again = Studio(Makes());
        var v = again.Voices.Single();
        Assert.AreEqual(("Anna", "Guten Morgen"), (v.Name, v.Text));
        Assert.IsNotNull(again.FileOf(MediaStudio.VoicesDir, v.File));
        Assert.IsNull(again.FileOf(MediaStudio.VoicesDir, "voices.json"));
        var spoken = await Finish(again, new MediaRequest { ModelId = clone.Id, Text = "Gute Nacht", VoiceId = v.Id });
        Assert.AreEqual(("done", "voice.wav", "Guten Morgen"), (spoken.Status, spoken.Request.RefAudio, spoken.Request.RefText));
        Assert.IsTrue(again.RemoveVoice(v.Id));
        Assert.AreEqual(Strings.MediaVoiceGone, again.Start(new MediaRequest { ModelId = clone.Id, Text = "x", VoiceId = v.Id }).Message);
    }

    [TestMethod]
    public async Task Voice_FromAnUpload_NeedsItsWords()
    {
        var s = Studio(Makes());
        var up = (await s.SaveUploadAsync(new MemoryStream(new byte[] { 1 }), "me.mp3", audio: true))!;
        Assert.IsNull(s.SaveVoiceUpload(up, "Me", " ").Id);
        Assert.IsNull(s.SaveVoiceUpload("../../m", "Me", "hi").Id);
        Assert.IsNotNull(s.SaveVoiceUpload(up, "Me", "hi").Id);
        Assert.IsTrue(s.Voices.Single().File.EndsWith(".mp3"));
    }

    [TestMethod]
    public async Task Loop_EndsOnTheStartImage()
    {
        string[] f = { "low", "te", "vae" };
        var m = new MediaModel { Name = "Wan", Family = MediaFamily.WanImage, Python = Touch("py.exe"), ModelPath = Touch("high"), LowNoise = Touch(f[0]), TextEncoder = Touch(f[1]), Vae = Touch(f[2]) };
        Touch("comfy", "main.py");
        m.ComfyDir = Path.Combine(_dir, "comfy");
        var s = Studio(Makes());
        s.SaveModel(m);
        MediaResult? told = null;
        s.Finished += r => told = r;
        var up = (await s.SaveUploadAsync(new MemoryStream(new byte[] { 1 }), "a.png", audio: false))!;
        var r = await Finish(s, new MediaRequest { ModelId = m.Id, Text = "x", Image = up, Loop = true });
        Assert.AreEqual(("start.png", "start.png"), (r.Request.Image, r.Request.EndImage));
        for (int i = 0; i < 50 && told == null; i++) await Task.Delay(20);
        Assert.AreSame(r, told);
    }

    [TestMethod]
    public void DoneMessage_OnlyForVideosAndLongJobs()
    {
        var done = new DoneEvents();
        var now = new DateTime(2026, 1, 1);
        done.Media(new MediaResult { Family = MediaFamily.MossSound, Status = "done", TookSeconds = 20 }, now);
        Assert.IsNull(done.Last);
        done.Media(new MediaResult { Family = MediaFamily.WanImage, Status = "done", TookSeconds = 354, Request = new() { Text = "A cat" } }, now);
        Assert.AreEqual(("Stykker LLM: video finished", "A cat · took 5 min 54 s"), (done.Last!.Title, done.Last.Body));
        done.Media(new MediaResult { Family = MediaFamily.WanImage, Status = "error", Error = "out of memory", TookSeconds = 9 }, now);
        Assert.AreEqual("Stykker LLM: video failed", done.Last.Title);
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
        var again = Studio(Makes());
        Assert.AreEqual("x", again.Queue.Single().Request.Text, "er stellt sich wieder an");
        Assert.AreEqual(0, again.Results.Count, "und steht nicht auch noch als abgebrochen da");
    }

    // ── Geladen lassen ──

    // Ein Modell, das geladen bleibt: Zeile hinein (job.json), Datei heraus. „fail“ und „hang“ im Text steuern den Ausgang.
    private sealed class Kept
    {
        public int Loads, Jobs;
        public string? LoadProblem;

        public async Task<AgentProcessOutcome> Run(MediaModel m, string script, string dir, System.Threading.Channels.ChannelReader<string> jobs, Action<string> onLine, CancellationToken ct)
        {
            Loads++;
            Assert.IsTrue(File.Exists(script) && File.Exists(Path.Combine(dir, "load.json")));
            onLine("{\"stage\":\"loading\"}");
            if (LoadProblem != null) { onLine($"{{\"error\":\"{LoadProblem}\"}}"); return new AgentProcessOutcome(1, false, false, ""); }
            onLine("{\"loaded\":true}");
            try
            {
                await foreach (var file in jobs.ReadAllAsync(ct))
                {
                    Jobs++;
                    var to = Path.GetDirectoryName(file)!;
                    var text = File.ReadAllText(file);
                    onLine("{\"stage\":\"generating\"}");
                    if (text.Contains("hang")) await Task.Delay(Timeout.Infinite, ct);
                    while (text.Contains("slow") && !File.Exists(Path.Combine(to, "stop"))) await Task.Delay(10, ct);
                    if (text.Contains("slow")) { onLine("{\"done\":true}"); continue; }
                    if (text.Contains("fail")) { onLine("{\"done\":true,\"error\":\"no idea\"}"); continue; }
                    File.WriteAllText(Path.Combine(to, "result.wav"), "RIFF");
                    onLine("{\"file\":\"result.wav\"}");
                    onLine("{\"done\":true}");
                }
            }
            catch (OperationCanceledException) { }
            return new AgentProcessOutcome(null, false, false, "");
        }
    }

    private MediaStudio KeepStudio(Kept kept, TimeSpan? time = null, double vram = 15) =>
        new(new AppPaths(Path.Combine(_dir, "data")), () => (vram, 30, 50), (_, _, _, _, _, _) => throw new InvalidOperationException("nicht einzeln starten"))
        { Keep = kept.Run, KeepTime = time ?? TimeSpan.FromHours(1), KeepCheck = TimeSpan.FromMilliseconds(20), StopGrace = TimeSpan.FromMilliseconds(300) };

    private static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 250 && !done(); i++) await Task.Delay(20);
        Assert.IsTrue(done());
    }

    [TestMethod]
    public async Task Loaded_DoesManyJobs_StopAndErrorsLeaveItLoaded_UnloadFreesTheCard()
    {
        var kept = new Kept();
        var s = KeepStudio(kept);
        var m = Sound();
        m.BusyFile = Path.Combine(_dir, "RUNNING");
        var other = Sound();
        s.SaveModel(m);
        s.SaveModel(other);
        Assert.AreEqual((true, ""), s.Load(m.Id, false));
        await Until(() => s.Loaded?.Ready == true);
        Assert.IsTrue(File.Exists(m.BusyFile), "andere Programme sehen, dass die Karte belegt ist");

        Assert.AreEqual("done", (await Finish(s, new MediaRequest { ModelId = m.Id, Text = "one" })).Status);
        var failed = await Finish(s, new MediaRequest { ModelId = m.Id, Text = "fail" });
        Assert.AreEqual(("error", "no idea"), (failed.Status, failed.Error));
        Assert.IsNotNull(s.Start(new MediaRequest { ModelId = m.Id, Text = "slow" }).Id);
        await Until(() => kept.Jobs == 3);
        Assert.IsFalse(s.Unload(), "erst Stop, dann entladen");
        s.Stop();
        await Until(() => !s.Running);
        Assert.AreEqual("stopped", s.Results[0].Status);
        Assert.AreEqual("done", (await Finish(s, new MediaRequest { ModelId = m.Id, Text = "two" })).Status);
        Assert.AreEqual((1, 4), (kept.Loads, kept.Jobs));
        Assert.IsNotNull(s.TypicalSeconds(m.Id, kept: true));
        Assert.IsNull(s.TypicalSeconds(m.Id), "Zeiten mit und ohne Laden mischen sich nicht");

        // Derselbe Auftrag noch einmal ist sofort fertig und sagt nichts über die übliche Dauer
        foreach (var x in s.Results) x.TookSeconds = 50;
        for (int i = 0; i < 3; i++) (await Finish(s, new MediaRequest { ModelId = m.Id, Text = "same", Seed = 7 })).TookSeconds = i == 0 ? 50 : 1;
        Assert.AreEqual(50, s.TypicalSeconds(m.Id, kept: true));

        Assert.AreEqual(Strings.MediaOtherLoaded(m.Name), s.Start(new MediaRequest { ModelId = other.Id, Text = "x" }).Message);
        Assert.IsTrue(await s.UnloadAsync(TimeSpan.FromSeconds(5)));
        Assert.IsNull(s.Loaded);
        Assert.AreEqual("", s.LoadError(m.Id));
        Assert.IsFalse(File.Exists(m.BusyFile));
    }

    [TestMethod]
    public async Task Loaded_StopUnloadsAModelThatDoesNotAnswer()
    {
        var kept = new Kept();
        var s = KeepStudio(kept);
        var m = Sound();
        s.SaveModel(m);
        s.Load(m.Id, false);
        Assert.IsNotNull(s.Start(new MediaRequest { ModelId = m.Id, Text = "hang" }).Id);
        await Until(() => kept.Jobs == 1);
        s.Stop();
        await Until(() => !s.Running && s.Loaded == null);
        Assert.AreEqual("stopped", s.Results[0].Status);
    }

    [TestMethod]
    public async Task Loaded_UnloadsItself_AfterAPauseOrForAnotherProgram()
    {
        var s = KeepStudio(new Kept(), TimeSpan.FromMilliseconds(50));
        var m = Sound();
        s.SaveModel(m);
        s.Load(m.Id, false);
        await Until(() => s.Loaded == null);

        s = KeepStudio(new Kept());
        m.BusyFile = Path.Combine(_dir, "MINE") + ";" + Path.Combine(_dir, "OTHER");
        s.SaveModel(m);
        s.Load(m.Id, false);
        await Until(() => s.Loaded?.Ready == true);
        await Task.Delay(100);
        Assert.IsNotNull(s.Loaded, "die eigene Hinweisdatei zählt nicht");
        Touch("OTHER");
        await Until(() => s.Loaded == null);
        Assert.IsTrue(File.Exists(Path.Combine(_dir, "OTHER")));
    }

    [TestMethod]
    public async Task Load_SaysWhyItFailed_AndChecksTheMemory()
    {
        var s = KeepStudio(new Kept { LoadProblem = "out of memory" });
        var m = Sound();
        var video = Sound();
        video.Family = MediaFamily.WanImage;
        s.SaveModel(m);
        s.SaveModel(video);
        Assert.AreEqual((false, Strings.MediaCannotKeep), s.Load(video.Id, false));
        Assert.IsTrue(s.Load(m.Id, false).Ok);
        await Until(() => s.Loaded == null);
        Assert.AreEqual("out of memory", s.LoadError(m.Id));

        s = KeepStudio(new Kept(), vram: 3);
        Assert.AreEqual((false, Strings.MediaNoMemory(10, 3)), s.Load(m.Id, false));
        Assert.IsTrue(s.OnlyMemoryMissingToLoad(m.Id));
        Assert.IsTrue(s.Load(m.Id, true).Ok);
        await Until(() => s.Loaded?.Ready == true);
        await s.StopAndWaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsNull(s.Loaded);
    }

    [TestMethod]
    public void AfterACrashWithALoadedModel_TheBusyFileIsRemoved()
    {
        var busy = Path.Combine(_dir, "RUNNING");
        File.WriteAllText(busy, "StykkerLLM loaded");
        Directory.CreateDirectory(Path.Combine(_dir, "data", "media"));
        File.WriteAllText(Path.Combine(_dir, "data", "media", "loaded.json"), System.Text.Json.JsonSerializer.Serialize(busy));
        Studio(Makes());
        Assert.IsFalse(File.Exists(busy));
    }

    // Das echte Starten: jede Zeile kommt gleich an, am Ende schließt die Eingabe
    [TestMethod]
    public async Task Process_GetsItsJobsAsLines()
    {
        if (!OperatingSystem.IsWindows()) Assert.Inconclusive("nur mit cmd");
        var jobs = System.Threading.Channels.Channel.CreateUnbounded<string>();
        var got = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var run = AgentProcess.RunAsync("powershell.exe", new[] { "-NoProfile", "-Command", "while (($l = [Console]::In.ReadLine()) -ne $null) { \"got $l\" }" }, _dir,
            Path.Combine(_dir, "o"), Path.Combine(_dir, "e"), Timeout.InfiniteTimeSpan, got.Enqueue, CancellationToken.None, null, jobs.Reader);
        jobs.Writer.TryWrite("one");
        for (int i = 0; i < 1000 && got.IsEmpty; i++) await Task.Delay(20);
        CollectionAssert.AreEqual(new[] { "got one" }, got.ToArray());
        jobs.Writer.TryWrite("two");
        jobs.Writer.Complete();
        Assert.AreEqual(0, (await run).ExitCode);
        CollectionAssert.AreEqual(new[] { "got one", "got two" }, got.ToArray());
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
    [DataRow("Z-Image-Turbo", GpuModelKind.Image)]
    [DataRow("Ming-Image Design", GpuModelKind.Image)]
    [DataRow("docker image", GpuModelKind.Unknown)]
    public void Kinds_OnTheCard(string name, GpuModelKind kind) => Assert.AreEqual(kind, GpuModelWatch.KindOf(name));

    [TestMethod]
    public void ComfyUi_WithAVideoModel_CountsAsVideo()
    {
        var d = new ProcessDetails(1, 1, 0, @"C:\Python312\python.exe", @"python D:\ComfyUI\main.py --extra-model-paths-config E:\wan2.2\paths.yaml", @"D:\", new Dictionary<string, string>());
        Assert.AreEqual(GpuModelKind.Video, GpuModelWatch.Describe(d, null, "python").Kind);
    }
}
