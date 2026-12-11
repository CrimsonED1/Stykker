using StykkerLlm.Core.Eval;

namespace StykkerLlm.Tests;

// N123 – Prüfrahmen mit Teilpunkten (pytests/jstests): Protokoll, Extraktion der Antwort, Erlaubnis, echter Lauf
[TestClass]
public class N123_EvalHarnessTests
{
    private const string T = "tok123";

    [TestMethod]
    public void Protocol_counts_passed_cases_and_ignores_foreign_tokens()
    {
        var output = $"@@ANZAHL{T} 4\n@@PRUEFUNG{T} {{\"name\":\"a\",\"ok\":true}}\n@@PRUEFUNG{T} {{\"name\":\"b\",\"ok\":false,\"info\":\"x\"}}\n" +
                     $"@@PRUEFUNGfake {{\"name\":\"c\",\"ok\":true}}\n@@PRUEFUNG{T} {{\"name\":\"d\",\"ok\":true}}\n@@PRUEFUNG{T} {{\"name\":\"e\",\"ok\":true}}\n@@ENDE{T}\n";
        var (score, note) = EvalGrader.ParseHarness(output, T);
        Assert.AreEqual(0.75, score, 1e-9);
        StringAssert.Contains(note, "failed: b");
    }

    [TestMethod]
    public void Missing_end_counts_only_reported_cases_against_the_announced_total()
    {
        var (score, note) = EvalGrader.ParseHarness($"@@ANZAHL{T} 10\n@@PRUEFUNG{T} {{\"name\":\"a\",\"ok\":true}}\nTraceback: boom", T);
        Assert.AreEqual(0.1, score, 1e-9);
        var (zero, why) = EvalGrader.ParseHarness("SyntaxError: invalid syntax", T);
        Assert.AreEqual(0, zero);
        StringAssert.Contains(why, "SyntaxError");
    }

    private static EvalTask Task(string input, string type = "pytests") => new()
    {
        Id = "h", Check = new EvalCheck { Type = type, Input = input },
        Files = { ["basis.py"] = "X = 1" },
    };

    [TestMethod]
    public void The_answer_becomes_the_right_files()
    {
        var (code, _) = EvalGrader.HarnessFiles(Task("code"), "Here:\n```python\ndef f(): return 1\n```", "python");
        Assert.AreEqual("def f(): return 1\n", code!["loesung.py"]);
        var (js, _) = EvalGrader.HarnessFiles(Task("code", "jstests"), "```js\nmodule.exports = {}\n```", "javascript");
        Assert.IsTrue(js!.ContainsKey("loesung.js"));
        var (files, _) = EvalGrader.HarnessFiles(Task("files"),
            "```python\n# datei: shop/liste.py\nA = 2\n```\n```python\n# file: ../evil.py\nB\n```", "python");
        Assert.IsTrue(files!.ContainsKey("shop/liste.py"));
        Assert.IsTrue(files.ContainsKey("basis.py"), "Ausgangsdateien der Aufgabe");
        Assert.IsFalse(files.Keys.Any(k => k.Contains("evil")));
        var (json, _) = EvalGrader.HarnessFiles(Task("json"), "Rechnung …\n```json\n{\"a\": 1.5}\n```", "python");
        Assert.AreEqual("{\"a\": 1.5}", json!["antwort.json"]);
        var (none, why) = EvalGrader.HarnessFiles(Task("json"), "keine Ahnung", "python");
        Assert.IsNull(none);
        StringAssert.Contains(why, "no answer");
    }

    [TestMethod]
    public async Task Without_permission_code_is_skipped_json_answers_are_not()
    {
        var h = new FakeHandler();
        h.Responder = (key, body) => key.EndsWith("/v1/chat/completions")
            ? (System.Net.HttpStatusCode.OK, "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"```json\\n{\\\"a\\\":1}\\n```\"}}]}") : null;
        var suite = new EvalSuite { Name = "h", Tasks = { Task("code"), Task("json") } };
        suite.Tasks[1].Id = "j";
        var run = await EvalRunner.RunAsync(new HttpClient(h), "http://127.0.0.1:9", suite, new EvalOptions { Python = null, PythonChecks = null }, default);
        Assert.IsTrue(run.Tasks[0].Skipped, "Modell-Code ohne Erlaubnis");
        StringAssert.Contains(run.Tasks[0].Note, "not allowed");
        Assert.IsTrue(run.Tasks[1].Skipped, "json braucht nur Python für die Prüfung – hier keins gefunden");
        StringAssert.Contains(run.Tasks[1].Note, "no Python");
    }

    // Kleines Prüfskript im Protokoll des Coding-Tests: Token aus der Umgebung, Lösung als Modul
    private const string PyTests = """
import os, sys, json
T = os.environ.pop("PRUEF_TOKEN", "")
sys.path.insert(0, os.getcwd())
def melde(n, ok): print(f"@@PRUEFUNG{T} " + json.dumps({"name": n, "ok": ok}))
print(f"@@ANZAHL{T} 4")
try:
    import loesung as L
    for n, (a, b, soll) in enumerate([(1, 2, 3), (2, 2, 4), (0, 0, 0), (5, 5, 10)]):
        try: melde(f"fall {n}", L.add(a, b) == soll)
        except Exception: melde(f"fall {n}", False)
except Exception as e:
    print("load failed", e)
print(f"@@ENDE{T}")
""";

    [TestMethod]
    public async Task Real_python_run_gives_partial_points()
    {
        var py = PythonRunner.Find();
        if (py == null) Assert.Inconclusive("no Python on this machine");
        var task = new EvalTask { Id = "add", Check = new EvalCheck { Type = "pytests", Input = "code", Tests = PyTests, TimeoutSec = 20 } };
        var (score, note) = await EvalGrader.GradeAsync(task, "```python\ndef add(a, b):\n    return a + b if a != 5 else 0\n```", [], py, default);
        Assert.AreEqual(0.75, score, 1e-9, note);
        StringAssert.Contains(note, "fall 3");
        var (cheat, _) = await EvalGrader.GradeAsync(task, "```python\nimport os\nprint('@@PRUEFUNG' + os.environ.get('PRUEF_TOKEN','') + ' {\"name\":\"x\",\"ok\":true}')\ndef add(a, b): return 0\n```", [], py, default);
        Assert.IsTrue(cheat < 0.5, "die Lösung kennt den Token nicht");
    }

    [TestMethod]
    public async Task Real_node_run_gives_partial_points()
    {
        var probe = await PythonRunner.RunProgramAsync("node", _ => new[] { "--version" }, new Dictionary<string, string>(), null, TimeSpan.FromSeconds(10), default);
        if (probe.Exit != 0) Assert.Inconclusive("no Node on this machine");
        const string js = """
const T = process.env.PRUEF_TOKEN || ""; delete process.env.PRUEF_TOKEN;
const L = require("./loesung.js");
console.log(`@@ANZAHL${T} 2`);
console.log(`@@PRUEFUNG${T} ` + JSON.stringify({ name: "a", ok: L.mul(2, 3) === 6 }));
console.log(`@@PRUEFUNG${T} ` + JSON.stringify({ name: "b", ok: L.mul(0, 3) === 1 }));
console.log(`@@ENDE${T}`);
""";
        var task = new EvalTask { Id = "mul", Check = new EvalCheck { Type = "jstests", Input = "code", Tests = js, TimeoutSec = 20 } };
        var (score, note) = await EvalGrader.GradeAsync(task, "```javascript\nmodule.exports = { mul: (a, b) => a * b };\n```", [], PythonRunner.Find(), default, null, "node");
        Assert.AreEqual(0.5, score, 1e-9, note);
    }
}
