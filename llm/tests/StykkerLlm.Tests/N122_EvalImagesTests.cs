using System.Net;
using StykkerLlm.Core.Eval;

namespace StykkerLlm.Tests;

// N122 – Bilder in Eval-Aufgaben: relative Dateien als data:-URL, Pfade nur im Suite-Ordner, ohne Bildeingabe übersprungen
[TestClass]
public class N122_EvalImagesTests
{
    private static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "n122-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(d, "s.files"));
        File.WriteAllBytes(Path.Combine(d, "s.files", "a.png"), new byte[] { 137, 80, 78, 71 });
        return d;
    }

    private static EvalSuite Suite(string dir, params string[] images) => new()
    {
        Name = "img", BaseDir = dir,
        Tasks = { new EvalTask { Id = "t1", Category = "vision", Prompt = "what?", Images = images.ToList(), Check = new EvalCheck { Type = "contains", Expected = { "square" } } } },
    };

    private static (FakeHandler H, List<string> Bodies) Server()
    {
        var bodies = new List<string>();
        var h = new FakeHandler();
        h.Responder = (key, body) =>
        {
            if (!key.EndsWith("/v1/chat/completions")) return null;
            bodies.Add(body ?? "");
            return (HttpStatusCode.OK, "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"a red square\"}}]}");
        };
        return (h, bodies);
    }

    [TestMethod]
    public async Task Relative_images_are_sent_as_data_urls()
    {
        var dir = TempDir();
        try
        {
            var (h, bodies) = Server();
            var run = await EvalRunner.RunAsync(new HttpClient(h), "http://127.0.0.1:9", Suite(dir, "s.files/a.png"), new EvalOptions(), default);
            Assert.AreEqual(1, bodies.Count);
            StringAssert.Contains(bodies[0], "\"type\":\"image_url\"");
            StringAssert.Contains(bodies[0], "data:image/png;base64,iVBORw==");
            StringAssert.Contains(bodies[0], "\"text\":\"what?\"");
            Assert.AreEqual(1.0, run.Tasks[0].Score);
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public async Task Paths_outside_the_suite_folder_are_skipped()
    {
        var dir = TempDir();
        try
        {
            foreach (var bad in new[] { "../x.png", Path.Combine(dir, "s.files", "a.png"), "s.files/missing.png" })
            {
                var (h, bodies) = Server();
                var run = await EvalRunner.RunAsync(new HttpClient(h), "http://127.0.0.1:9", Suite(dir, bad), new EvalOptions(), default);
                Assert.AreEqual(0, bodies.Count, bad);
                Assert.IsTrue(run.Tasks[0].Skipped, bad);
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public async Task Targets_without_image_input_skip_image_tasks_unknown_ones_get_them()
    {
        var dir = TempDir();
        try
        {
            var (h, bodies) = Server();
            var run = await EvalRunner.RunAsync(new HttpClient(h), "http://127.0.0.1:9", Suite(dir, "s.files/a.png"), new EvalOptions { TargetVision = false }, default);
            Assert.IsTrue(run.Tasks[0].Skipped);
            StringAssert.Contains(run.Tasks[0].Note, "no image input");
            run = await EvalRunner.RunAsync(new HttpClient(h), "http://127.0.0.1:9", Suite(dir, "s.files/a.png"), new EvalOptions { TargetVision = null }, default);
            Assert.IsFalse(run.Tasks[0].Skipped);
            Assert.AreEqual(1, bodies.Count);
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void Loaded_suites_know_their_folder_and_built_in_ones_still_load()
    {
        var dir = TempDir();
        try
        {
            var f = Path.Combine(dir, "mine.json");
            File.WriteAllText(f, "{\"role\":\"vision\",\"tasks\":[{\"id\":\"x\",\"level\":3,\"images\":[\"s.files/a.png\"],\"prompt\":\"p\",\"check\":{\"type\":\"pytests\",\"input\":\"json\"}}]}");
            var s = EvalSuites.Load(f);
            Assert.AreEqual(Path.GetFullPath(dir), s.BaseDir);
            Assert.AreEqual("vision", s.Role);
            Assert.AreEqual(3, s.Tasks[0].Level);
            Assert.AreEqual("json", s.Tasks[0].Check.Input);
            Assert.AreEqual(1, s.Tasks[0].Images.Count);
            foreach (var n in EvalSuites.BuiltInNames) Assert.IsTrue(EvalSuites.BuiltIn(n).Tasks.Count > 0, n);
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public async Task Answers_cut_at_the_token_limit_are_marked()
    {
        var h = new FakeHandler();
        h.Responder = (key, body) => key.EndsWith("/v1/chat/completions")
            ? (HttpStatusCode.OK, "{\"choices\":[{\"finish_reason\":\"length\",\"message\":{\"content\":\"a red squ\"}}]}") : null;
        var suite = new EvalSuite { Name = "c", Tasks = { new EvalTask { Id = "t", Prompt = "p", Check = new EvalCheck { Type = "contains", Expected = { "square" } } } } };
        var run = await EvalRunner.RunAsync(new HttpClient(h), "http://127.0.0.1:9", suite, new EvalOptions(), default);
        Assert.IsTrue(run.Tasks[0].Cut);
    }
}
