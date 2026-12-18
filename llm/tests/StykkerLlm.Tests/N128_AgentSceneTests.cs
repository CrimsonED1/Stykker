using System.Text;
using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// Szenen-Auslieferung eines Agent-Laufs: Köpfe (Sandbox, CORS, kein Cache, kein Cookie), Pfadgrenzen, Wurzelpfade
[TestClass]
public class N128_AgentSceneTests
{
    private const string Id = "20261218-220000_test";
    private string _data = "";
    private string _work = "";
    private AppPaths _paths = null!;

    [TestInitialize]
    public void Setup()
    {
        _data = Path.Combine(Path.GetTempPath(), "slm-scene-" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_data);
        _work = Path.Combine(_paths.AgentRunsDir, Id, "work");
        Directory.CreateDirectory(Path.Combine(_work, "models"));
        Directory.CreateDirectory(Path.Combine(_work, "node_modules", "three"));
        File.WriteAllText(Path.Combine(_work, "index.html"),
            "<script type=\"module\" src=\"/main.js\"></script><img src='/models/x.glb'><a href=\"//cdn.example.org/a.js\">x</a>");
        File.WriteAllText(Path.Combine(_work, "main.js"),
            "import { T } from '/node_modules/three/three.js';\nfetch(`/data.json`);\nconst s = \"/\";\n");
        File.WriteAllText(Path.Combine(_work, "node_modules", "three", "three.js"), "const a = \"/x\";");
        File.WriteAllBytes(Path.Combine(_work, "models", "x.glb"), new byte[] { 0x67, 0x6C, 0x54, 0x46, 0, 1, 2 });
        File.WriteAllText(Path.Combine(_work, "data.json"), "{}");
    }

    [TestCleanup]
    public void Teardown()
    {
        try { if (Directory.Exists(_data)) Directory.Delete(_data, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Headers_SandboxCorsNoCacheNoCookie()
    {
        var r = AgentScene.Serve(_paths, Id, "index.html");
        Assert.AreEqual(200, r.Status);
        Assert.AreEqual("sandbox allow-scripts allow-pointer-lock", r.Headers["Content-Security-Policy"]);
        Assert.IsFalse(r.Headers["Content-Security-Policy"].Contains("allow-same-origin", StringComparison.Ordinal));
        Assert.AreEqual("*", r.Headers["Access-Control-Allow-Origin"]);
        Assert.AreEqual("no-store", r.Headers["Cache-Control"]);
        Assert.IsFalse(r.Headers.Keys.Any(k => k.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)), "kein Cookie");
        Assert.AreEqual("text/html; charset=utf-8", r.ContentType);
    }

    [TestMethod]
    public void EmptyPath_ServesIndex()
    {
        var r = AgentScene.Serve(_paths, Id, "");
        Assert.AreEqual(200, r.Status);
        StringAssert.Contains(Encoding.UTF8.GetString(r.Body), "/agent-scene/" + Id + "/main.js");
    }

    [TestMethod]
    public void DotDot_IsForbidden()
    {
        Assert.AreEqual(403, AgentScene.Serve(_paths, Id, "../work/index.html").Status);
        Assert.AreEqual(403, AgentScene.Serve(_paths, Id, "models/../../x").Status);
        Assert.AreEqual(403, AgentScene.Serve(_paths, Id, "..\\..\\secret.txt").Status);
        // Ein Nachbarordner mit gleichem Anfang bleibt draußen
        Assert.AreEqual(404, AgentScene.Serve(_paths, "..", "index.html").Status, "ungültige Kennung");
    }

    [TestMethod]
    public void MissingFile_IsNotFound()
    {
        Assert.AreEqual(404, AgentScene.Serve(_paths, Id, "nichtda.js").Status);
        Assert.AreEqual(404, AgentScene.Serve(_paths, "20261218-000000_fehlt", "index.html").Status);
    }

    [TestMethod]
    public void RootPaths_AreRewrittenOutsideNodeModules()
    {
        var main = AgentScene.Serve(_paths, Id, "main.js");
        var text = Encoding.UTF8.GetString(main.Body);
        Assert.AreEqual("text/javascript; charset=utf-8", main.ContentType);
        StringAssert.Contains(text, "'/agent-scene/" + Id + "/node_modules/three/three.js'");
        StringAssert.Contains(text, "`/agent-scene/" + Id + "/data.json`");
        StringAssert.Contains(text, "\"/\"", "ein einzelner Schrägstrich bleibt");
        Assert.IsFalse(text.Contains("\"/agent-scene/" + Id + "/\"", StringComparison.Ordinal));

        var html = Encoding.UTF8.GetString(AgentScene.Serve(_paths, Id, "index.html").Body);
        StringAssert.Contains(html, "\"/agent-scene/" + Id + "/main.js\"");
        StringAssert.Contains(html, "'/agent-scene/" + Id + "/models/x.glb'");
        StringAssert.Contains(html, "\"//cdn.example.org/a.js\"", "Protokoll-relative Adressen bleiben");
    }

    [TestMethod]
    public void NodeModules_AreServedUnchanged()
    {
        var r = AgentScene.Serve(_paths, Id, "node_modules/three/three.js");
        Assert.AreEqual(200, r.Status);
        Assert.AreEqual("const a = \"/x\";", Encoding.UTF8.GetString(r.Body));
    }

    [TestMethod]
    public void Glb_IsServedBytesUnchanged()
    {
        var r = AgentScene.Serve(_paths, Id, "models/x.glb");
        Assert.AreEqual(200, r.Status);
        Assert.AreEqual("model/gltf-binary", r.ContentType);
        CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(_work, "models", "x.glb")), r.Body);
    }

    [TestMethod]
    public void RewriteRootPaths_OnlyOneSlashWithLetter()
    {
        var text = AgentScene.RewriteRootPaths("a('/x') b(\"/y.js\") c(`/z`) d('//host') e(\"/\") f('/ ')", "ID");
        Assert.AreEqual("a('/agent-scene/ID/x') b(\"/agent-scene/ID/y.js\") c(`/agent-scene/ID/z`) d('//host') e(\"/\") f('/ ')", text);
    }

    [TestMethod]
    public void Csp_IsTheSandboxHeaderOnEveryReply()
    {
        foreach (var rest in new[] { "index.html", "missing.js", "../x" })
            Assert.AreEqual(AgentScene.Csp, AgentScene.Serve(_paths, Id, rest).Headers["Content-Security-Policy"]);
    }
}
