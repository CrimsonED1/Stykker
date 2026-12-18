using System.Diagnostics;
using System.Text;
using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// Agent-Läufe: Kennzahlen aus den Ereignissen, Endbild, Übernahme aus dem Pi-Format und der Ablauf mit einem Fake-Agenten
[TestClass]
public class N127_AgentRunTests
{
    private static string TempDir(string tag)
    {
        var d = Path.Combine(Path.GetTempPath(), "slm-agent-" + tag + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static void Cleanup(string dir)
    {
        for (int i = 0; i < 3; i++)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); return; }
            catch (IOException) { Thread.Sleep(300); }
        }
    }

    // Kleine synthetische Pi-Ereignisse: zwei Runden, ein Bild, ein Schreibzugriff innen, einer außen, ein Fehler, eine Kompaktierung
    private static string SyntheticEvents(string outsidePath) => string.Join('\n',
        """{"type":"session","version":3,"id":"x"}""",
        """{"type":"agent_start"}""",
        """{"type":"turn_start"}""",
        """{"type":"tool_execution_start","toolName":"read","args":{"path":"render/old.png"}}""",
        """{"type":"tool_execution_end","toolName":"read","isError":false,"result":{"content":[]}}""",
        """{"type":"tool_execution_start","toolName":"write","args":{"path":"index.html"}}""",
        """{"type":"tool_execution_end","toolName":"write","isError":false,"result":{"isError":false}}""",
        """{"type":"turn_end","message":{"role":"assistant","usage":{"input":1000,"cacheRead":500,"output":42},"content":[{"type":"text","text":"Fertig: die Szene steht."}]}}""",
        """{"type":"turn_start"}""",
        """{"type":"compaction_start"}""",
        "{\"type\":\"tool_execution_start\",\"toolName\":\"write\",\"args\":{\"path\":\"" + outsidePath.Replace("\\", "\\\\") + "\"}}",
        """{"type":"tool_execution_end","toolName":"write","isError":true,"result":{"isError":true,"content":[{"type":"text","text":"denied"}]}}""",
        """{"type":"turn_end","message":{"role":"assistant","usage":{"input":700,"output":8},"content":[]}}""",
        """{"type":"agent_end"}""") + "\n";

    [TestMethod]
    public void Stats_FromSyntheticPiEvents()
    {
        var root = TempDir("stats");
        try
        {
            var work = Path.Combine(root, "run", "work");
            Directory.CreateDirectory(Path.Combine(work));
            File.WriteAllText(Path.Combine(work, "index.html"), "<html></html>");
            var events = Path.Combine(root, "run", "events.jsonl");
            var outside = Path.Combine(root, "elsewhere", "x.txt");
            File.WriteAllText(events, SyntheticEvents(outside));

            var st = AgentRunStats.Compute(events, work, AgentProfiles.PiJsonl, new[] { "index.html", "server.js" });

            Assert.AreEqual(2, st.Rounds);
            Assert.AreEqual(2, st.Tools["write"]);
            Assert.AreEqual(1, st.Tools["read"]);
            Assert.AreEqual(3, st.ToolCalls);
            Assert.AreEqual(1, st.ToolErrors);
            Assert.AreEqual(1500, st.MaxContext);
            Assert.AreEqual(50, st.OutputTokens);
            Assert.AreEqual(1, st.Compactions);
            Assert.AreEqual(1, st.ImagesViewed);
            CollectionAssert.Contains(st.ExpectedPresent, "index.html");
            CollectionAssert.Contains(st.ExpectedMissing, "server.js");
            Assert.AreEqual(1, st.OutsideWrites.Count, "nur der absolute Pfad außerhalb zählt, der relative (index.html) ist innen");
            StringAssert.StartsWith(st.FinalMessage, "Fertig: die Szene steht.");
            Assert.AreEqual(1, st.FileCount);
        }
        finally { Cleanup(root); }
    }

    [TestMethod]
    public void Stats_PlainFormatCountsOnlyFiles()
    {
        var root = TempDir("plain");
        try
        {
            var work = Path.Combine(root, "work");
            Directory.CreateDirectory(work);
            File.WriteAllText(Path.Combine(work, "README.md"), "x");
            var st = AgentRunStats.Compute(null, work, AgentProfiles.Plain, new[] { "README.md" });
            Assert.AreEqual(0, st.Rounds);
            Assert.AreEqual(0, st.ToolCalls);
            CollectionAssert.Contains(st.ExpectedPresent, "README.md");
            Assert.AreEqual(1, st.FileCount);
        }
        finally { Cleanup(root); }
    }

    [TestMethod]
    public void FinalImage_PrefersFinalThenNewest()
    {
        var root = TempDir("img");
        try
        {
            Assert.IsNull(AgentRunStats.FindFinalImage(root), "ohne render-Ordner kein Endbild");
            var render = Path.Combine(root, "render");
            Directory.CreateDirectory(render);
            File.WriteAllBytes(Path.Combine(render, "a.png"), new byte[] { 1 });
            File.SetLastWriteTimeUtc(Path.Combine(render, "a.png"), DateTime.UtcNow.AddHours(-2));
            File.WriteAllBytes(Path.Combine(render, "b.png"), new byte[] { 2 });
            Assert.AreEqual("render/b.png", AgentRunStats.FindFinalImage(root), "die neueste render/*.png");
            File.WriteAllBytes(Path.Combine(render, "final.png"), new byte[] { 3 });
            Assert.AreEqual("render/final.png", AgentRunStats.FindFinalImage(root), "final.png hat Vorrang");
        }
        finally { Cleanup(root); }
    }

    // Übernahme: Kopie im Datenordner, Quelle unverändert, zweite Übernahme überspringt, Browser-Profile bleiben draußen
    [TestMethod]
    public void Import_CopiesOnceSkipsDuplicatesAndLeavesSourceAlone()
    {
        var src = TempDir("src");
        var data = TempDir("data");
        try
        {
            var run = Path.Combine(src, "modell-x-20261218-2200");
            Directory.CreateDirectory(Path.Combine(run, "render"));
            Directory.CreateDirectory(Path.Combine(run, ".chrome-profile", "Default"));
            Directory.CreateDirectory(Path.Combine(run, "session"));
            Directory.CreateDirectory(Path.Combine(run, "node_modules", "three"));
            File.WriteAllText(Path.Combine(run, "index.html"), "<html>szene</html>");
            File.WriteAllText(Path.Combine(run, "node_modules", "three", "three.js"), "// three");
            File.WriteAllBytes(Path.Combine(run, "render", "final.png"), new byte[] { 9, 9, 9 });
            File.WriteAllText(Path.Combine(run, "session", "s.jsonl"), "{}");
            File.WriteAllText(Path.Combine(run, ".chrome-profile", "Default", "x"), "p");
            File.WriteAllText(Path.Combine(run, "run.json"),
                "{\n  \"name\": \"modell-x\",\n  \"start\": \"2026-12-18T22:00:05\",\n  \"model\": \"qwen-test\",\n  \"server_model\": \"C:\\\\models\\\\x.gguf\",\n  \"build\": \"b1\",\n  \"task\": \"szene\",\n  \"minutes\": 12.5,\n  \"timed_out\": false,\n  \"exit_code\": 0\n}");
            var events = SyntheticEvents(Path.Combine(run, "work", "index.html"));
            File.WriteAllText(Path.Combine(run, "events.jsonl"), events);
            // Ein Ordner ohne Ereignisse wird übersprungen
            Directory.CreateDirectory(Path.Combine(src, "leer"));
            File.WriteAllText(Path.Combine(src, "leer", "run.json"), "{}");
            var before = File.ReadAllText(Path.Combine(run, "run.json"));

            var paths = new AppPaths(data);
            var first = AgentRunImport.Import(paths, src);
            Assert.AreEqual(1, first.Imported);

            var rec = AgentRunStore.List(paths).Single();
            Assert.AreEqual("import", rec.Origin);
            Assert.AreEqual("modell-x-20261218-2200", rec.Source);
            Assert.AreEqual("x.gguf", rec.Model);
            Assert.AreEqual("done", rec.Status);
            Assert.AreEqual(12.5, rec.Minutes, 0.001);
            Assert.AreEqual("final.png", rec.Image);
            Assert.IsTrue(File.Exists(Path.Combine(AgentRunStore.Dir(paths, rec.Id)!, "final.png")));

            var work = Path.Combine(AgentRunStore.Dir(paths, rec.Id)!, "work");
            Assert.IsTrue(File.Exists(Path.Combine(work, "index.html")));
            Assert.IsTrue(File.Exists(Path.Combine(work, "node_modules", "three", "three.js")), "node_modules bleibt im Ergebnis");
            Assert.IsFalse(Directory.Exists(Path.Combine(work, ".chrome-profile")), "Browser-Profile bleiben draußen");
            Assert.IsFalse(Directory.Exists(Path.Combine(work, "session")), "Pi-Sitzung bleibt draußen");
            Assert.IsFalse(File.Exists(Path.Combine(work, "run.json")));
            Assert.IsNotNull(rec.Stats);
            Assert.AreEqual(2, rec.Stats!.Rounds);
            Assert.AreEqual(0, rec.Stats.OutsideWrites.Count, "Pfade in der Quelle gelten als innen");

            // Quelle unverändert
            Assert.AreEqual(before, File.ReadAllText(Path.Combine(run, "run.json")));
            Assert.IsTrue(File.Exists(Path.Combine(run, ".chrome-profile", "Default", "x")));

            var second = AgentRunImport.Import(paths, src);
            Assert.AreEqual(0, second.Imported);
            Assert.AreEqual(1, AgentRunStore.List(paths).Count, "zweite Übernahme erzeugt keinen Doppelgänger");
        }
        finally { Cleanup(src); Cleanup(data); }
    }

    [TestMethod]
    public void Ids_AreSafeAndUnique()
    {
        var data = TempDir("ids");
        try
        {
            var paths = new AppPaths(data);
            var t = new DateTime(2026, 12, 18, 22, 0, 0);
            var a = AgentRunStore.NewId(paths, t, "Pi qwen/4 (IQ3)!");
            Directory.CreateDirectory(Path.Combine(paths.AgentRunsDir, a));
            var b = AgentRunStore.NewId(paths, t, "Pi qwen/4 (IQ3)!");
            Assert.AreNotEqual(a, b);
            StringAssert.StartsWith(a, "20261218-220000_");
            Assert.IsTrue(AgentRunStore.ValidId(a));
            Assert.IsFalse(AgentRunStore.ValidId(".."));
            Assert.IsFalse(AgentRunStore.ValidId("..\\x"));
            Assert.IsNull(AgentRunStore.Dir(paths, "../x"));
            Assert.IsFalse(AgentRunStore.Delete(paths, "../x"));
        }
        finally { Cleanup(data); }
    }

    [TestMethod]
    public void Profile_CommandIsRedactedAndPlaceholdersFill()
    {
        var p = new AgentProfile
        {
            Program = "C:/tools/node.exe",
            Args = new() { "cli.js", "--api-key", "GEHEIM", "--model", "{model}", "--session-dir", "{work}/session", "{prompt}" },
        };
        var cmd = AgentProfiles.DisplayCommand(p);
        Assert.IsFalse(cmd.Contains("GEHEIM", StringComparison.Ordinal), "Geheimnis geschwärzt");
        Assert.IsTrue(cmd.Contains("***", StringComparison.Ordinal));
        var args = AgentProfiles.Expand(p, "D:/w", "Mach es", "qwen", "http://127.0.0.1:8085");
        CollectionAssert.Contains(args, "qwen");
        CollectionAssert.Contains(args, "D:/w/session");
        CollectionAssert.Contains(args, "Mach es");
    }

    // Fake-Agent (PowerShell): liest die Standardeingabe bis EOF, schreibt zwei Ereignisse, startet einen Kindprozess
    // (ping), der die Ausgabe offen hält, und endet. Erwartet: Lauf endet von selbst, Kindprozess ist danach beendet.
    [TestMethod]
    public async Task AgentProcess_EmptyInputEventsAndChildEndsWithJob()
    {
        if (!OperatingSystem.IsWindows()) Assert.Inconclusive("Job-Objekt und PowerShell nur unter Windows");
        var dir = TempDir("proc");
        try
        {
            var script = Path.Combine(dir, "fake.ps1");
            File.WriteAllText(script, """
                [Console]::In.ReadToEnd() | Out-Null
                Write-Output '{"type":"turn_start"}'
                Write-Output '{"type":"turn_end","message":{"usage":{"input":10,"output":5},"content":[{"type":"text","text":"fertig"}]}}'
                $child = Start-Process -FilePath 'ping.exe' -ArgumentList '-n','120','127.0.0.1' -NoNewWindow -PassThru
                Set-Content -LiteralPath (Join-Path $PWD 'child.pid') -Value $child.Id
                exit 0
                """);
            var work = Path.Combine(dir, "work");
            Directory.CreateDirectory(work);
            var lines = new List<string>();
            var sw = Stopwatch.StartNew();
            var outcome = await AgentProcess.RunAsync("powershell.exe",
                new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script }, work,
                Path.Combine(dir, "events.jsonl"), Path.Combine(dir, "stderr.log"), TimeSpan.FromSeconds(90),
                l => { lock (lines) lines.Add(l); }, CancellationToken.None);
            sw.Stop();

            Assert.IsFalse(outcome.TimedOut, "der Lauf hängt nicht am offenen Kind");
            Assert.AreEqual(0, outcome.ExitCode);
            Assert.IsTrue(sw.Elapsed < TimeSpan.FromSeconds(60), $"zu langsam: {sw.Elapsed}");
            var events = File.ReadAllText(Path.Combine(dir, "events.jsonl"));
            StringAssert.Contains(events, "turn_start");
            Assert.IsTrue(lines.Any(l => l.Contains("turn_end", StringComparison.Ordinal)), "Zeilen kommen auch live an");

            var pidFile = Path.Combine(work, "child.pid");
            Assert.IsTrue(File.Exists(pidFile));
            var childPid = int.Parse(File.ReadAllText(pidFile).Trim());
            Assert.IsTrue(ProcessEnded(childPid), "Kindprozess mit dem Job beendet");
        }
        finally { Cleanup(dir); }
    }

    [TestMethod]
    public async Task AgentProcess_TimeLimitEndsTheRun()
    {
        if (!OperatingSystem.IsWindows()) Assert.Inconclusive("nur unter Windows");
        var dir = TempDir("limit");
        try
        {
            var script = Path.Combine(dir, "slow.ps1");
            File.WriteAllText(script, """
                [Console]::In.ReadToEnd() | Out-Null
                Start-Sleep -Seconds 120
                """);
            var work = Path.Combine(dir, "work");
            Directory.CreateDirectory(work);
            var sw = Stopwatch.StartNew();
            var outcome = await AgentProcess.RunAsync("powershell.exe",
                new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script }, work,
                Path.Combine(dir, "events.jsonl"), Path.Combine(dir, "stderr.log"), TimeSpan.FromSeconds(4), null, CancellationToken.None);
            sw.Stop();
            Assert.IsTrue(outcome.TimedOut);
            Assert.IsTrue(sw.Elapsed < TimeSpan.FromSeconds(60), $"Zeitlimit greift nicht: {sw.Elapsed}");
        }
        finally { Cleanup(dir); }
    }

    private static bool ProcessEnded(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.HasExited;
        }
        catch (ArgumentException) { return true; }
    }
}
