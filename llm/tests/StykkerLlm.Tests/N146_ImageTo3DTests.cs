using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// Bild zu 3D (TRELLIS.2): Suche, Prüfung, Fortschritt, Auftrag und Aufräumen, ohne das echte Programm
[TestClass]
public class N146_ImageTo3DTests
{
    private string _dir = "";

    [TestInitialize] public void Init() => _dir = Directory.CreateTempSubdirectory("to3d").FullName;
    [TestCleanup] public void Cleanup() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private AppPaths Paths => new(Path.Combine(_dir, "data"));

    private string Touch(params string[] parts)
    {
        var p = Path.Combine(parts.Prepend(_dir).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, "x");
        return p;
    }

    private MediaModel Model()
    {
        foreach (var f in MediaStudio.TrellisFiles) Touch("disk", "t", "models-q8", f);
        return new() { Id = "t", Name = "TRELLIS.2", Family = MediaFamily.Trellis, NeedGb = 6, Program = Touch("disk", "t", "bin", "trellis-cli.exe"), ModelPath = Path.Combine(_dir, "disk", "t", "models-q8") };
    }

    private static async Task Until(Func<bool> done, string what)
    {
        for (int i = 0; i < 250 && !done(); i++) await Task.Delay(20);
        Assert.IsTrue(done(), what);
    }

    private MediaStudio Studio(MediaStudio.Runner run)
    {
        var s = new MediaStudio(Paths, () => (15, 30, 50), run) { QueueCheck = TimeSpan.FromMilliseconds(20) };
        s.SaveModel(Model());
        return s;
    }

    private static Task<string?> Picture(MediaStudio s) => s.SaveUploadAsync(new MemoryStream(new byte[] { 1, 2, 3 }), "ship.png", audio: false);

    // Was das echte Programm hinterlässt
    private static void Leave(string dir, bool glb)
    {
        if (glb) File.WriteAllText(Path.Combine(dir, "result.glb"), "glTF");
        File.WriteAllText(Path.Combine(dir, "result.ply"), "ply");
        File.WriteAllText(Path.Combine(dir, "result_base.png"), "png");
    }

    [TestMethod]
    public void Find_PairsTheWeightsWithTheProgram_AndSaysWhatIsMissing()
    {
        var want = Model();
        var m = MediaDiscovery.Find(new[] { Path.Combine(_dir, "disk") }, TimeSpan.FromSeconds(30)).Single();
        Assert.AreEqual(("TRELLIS.2", want.ModelPath, want.Program, MediaKind.Model), (m.Name, m.ModelPath, m.Program, m.Kind));
        Assert.IsNull(m.Problem(), "ohne Python startklar");
        Assert.IsFalse(MediaFamily.CanKeep(m.Family));
        File.Delete(Path.Combine(m.ModelPath, "tex_dec.gguf"));
        StringAssert.Contains(m.Problem()!, "tex_dec.gguf");
        m.Program = "";
        Assert.AreEqual("Program is not set.", m.Problem());
        Assert.AreEqual(want.Program, m.FilledFrom(want)?.Program, "die nächste Suche ergänzt es");
    }

    [TestMethod]
    public void The_progress_reads_the_changing_number_of_stages_and_never_goes_back()
    {
        var p = new MediaStudio.TrellisProgress();
        Assert.IsNull(p.Read("      [flow] [#...................]  1/12    3.4s"), "vor dem ersten Abschnitt");
        Assert.AreEqual(0, p.Read("[1/6] preprocess picture.png (BiRefNet bg removal, 512)"));
        Assert.AreEqual(16, p.Read("[2/6] DINOv3 conditioning"));
        Assert.AreEqual(33, p.Read("[3/6] sparse-structure flow + decode"));
        Assert.IsNull(p.Read("      [flow] [....................]  0/12    0.0s  starting    "));
        Assert.AreEqual(41, p.Read("      [flow] [##########..........]  6/12    8.8s  ~9s left    "));
        Assert.AreEqual(50, p.Read("      [flow] [####################] 12/12   13.4s  ~0s left    "));
        Assert.IsNull(p.Read("      [flow] 12 steps, 22 forwards, 13.4s"));
        Assert.IsNull(p.Read("[4/7] shape SLAT flow (512)"), "43 % wäre ein Rückschritt");
        Assert.AreEqual(57, p.Read("[5/7] FlexiDualGrid shape decode -> mesh @res512"));
        Assert.IsNull(p.Read("      [stats] slat (res32) n=94880 mean=-0.3288"));
        Assert.AreEqual(85, p.Read("[7/7] bake"));
        Assert.AreEqual(99, p.Read("      [flow] [####################] 12/12    1.0s"), "100 erst, wenn die Datei da ist");
    }

    [TestMethod]
    public async Task A_job_needs_only_a_picture_and_leaves_only_the_model()
    {
        string[] args = Array.Empty<string>();
        var s = Studio((m, _, dir, _, onLine, _) =>
        {
            args = MediaStudio.TrellisArgs(m, new MediaRequest { Image = "start.png", Seed = 7, Detail = 512 }, dir);
            Assert.IsFalse(File.Exists(Path.Combine(dir, "media_run.py")), "kein Python");
            Leave(dir, glb: true);
            onLine("{\"file\":\"result.glb\"}");
            return Task.FromResult(new AgentProcessOutcome(0, false, false, ""));
        });
        Assert.AreEqual(Strings.MediaNoPicture, s.Submit(new MediaRequest { ModelId = "t" }).Message);
        var webp = await s.SaveUploadAsync(new MemoryStream(new byte[] { 1 }), "ship.webp", audio: false);
        Assert.AreEqual(Strings.MediaNoWebp, s.Submit(new MediaRequest { ModelId = "t", Image = webp! }).Message);
        var (id, _, queued) = s.Submit(new MediaRequest { ModelId = "t", Image = (await Picture(s))!, Detail = 700, Count = 5, Loop = true });
        Assert.IsFalse(queued);
        await Until(() => !s.Running, "fertig");

        var r = s.Results.Single();
        Assert.AreEqual((id, "done", "result.glb", MediaKind.Model), (r.Id, r.Status, r.File, r.Kind), r.Error);
        Assert.AreEqual((Strings.MediaModelName, 1024, 1, "", false), (r.Request.Text, r.Request.Detail, r.Request.Count, r.Request.EndImage, r.Request.Loop));
        var dir = Path.Combine(Paths.Root, "media", r.Id);
        Assert.IsFalse(File.Exists(Path.Combine(dir, "result.ply")) || File.Exists(Path.Combine(dir, "result_base.png")), "die großen Zwischendateien sind weg");
        Assert.AreEqual(Path.Combine(dir, "start.png"), s.ThumbOf(r.Id, r.File), "die Kachel zeigt das Bild");
        Assert.AreEqual("model/gltf-binary", MediaStudio.ContentType(s.FileOf(r.Id, r.File)!));
        CollectionAssert.AreEqual(new[] { "--seed", "7", "--res", "512", "--require-gpu" }, args[4..]);
        Assert.IsNotNull(s.TypicalSeconds("t", detail: 1024));
        Assert.IsNull(s.TypicalSeconds("t", detail: 512), "die Vorschau dauert anders lang");
    }

    [TestMethod]
    public async Task A_stopped_or_failed_job_leaves_no_big_files_and_the_queue_goes_on()
    {
        int n = 0;
        var s = Studio(async (_, _, dir, _, _, ct) =>
        {
            Leave(dir, glb: false);
            if (Interlocked.Increment(ref n) > 1) return new AgentProcessOutcome(3, false, false, "");
            try { await Task.Delay(-1, ct); } catch (OperationCanceledException) { }
            return new AgentProcessOutcome(null, false, false, "");
        });
        var picture = (await Picture(s))!;
        s.Submit(new MediaRequest { ModelId = "t", Text = "a", Image = picture });
        Assert.IsTrue(s.Submit(new MediaRequest { ModelId = "t", Text = "b", Image = picture }).Queued);
        await Until(() => n == 1, "der erste rechnet");
        Assert.IsTrue(s.Stop());
        await Until(() => !s.Running && s.Queue.Count == 0 && s.Results.All(r => r.Status != "running") && s.Results.Count == 2, "beide zu Ende");
        CollectionAssert.AreEqual(new[] { "error", "stopped" }, s.Results.Select(r => r.Status).ToArray());
        Assert.IsNull(s.Loaded, "bleibt nie geladen");
        Assert.AreEqual(0, Directory.GetFiles(Path.Combine(Paths.Root, "media"), "*.ply", SearchOption.AllDirectories).Length);
    }
}
