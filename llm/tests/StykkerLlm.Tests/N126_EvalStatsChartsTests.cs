using System.Text.Json.Nodes;
using StykkerLlm.Core.Eval;

namespace StykkerLlm.Tests;

// N126 – Modelltests erweiterbar und grafisch: Gewichtung je Suite, Standardfehler und Schwelle, Rollen und Engine in
// der Rangliste, Lauf-Optionen je Anfrage, Diagramm-Punkte, Selbsttest mit Musterantworten
[TestClass]
public class N126_EvalStatsChartsTests
{
    private static EvalTaskResult T(string id, string cat, double score, double points = 1, bool cut = false, double sec = 60) =>
        new() { Id = id, Category = cat, Score = score, Points = points, Cut = cut, Seconds = sec, GenTokens = 100, GenTps = 50 };

    private static EvalRun Run(string model, params EvalTaskResult[] tasks) =>
        new() { Model = model, Suite = "s", SuiteVersion = 1, Started = DateTime.Now, Tasks = tasks.ToList() };

    [TestMethod]
    public void Total_counts_categories_or_tasks_equally()
    {
        // Kategorie a: eine Aufgabe 100 %, Kategorie b: drei Aufgaben 0 %
        var run = Run("m", T("1", "a", 1), T("2", "b", 0), T("3", "b", 0), T("4", "b", 0));
        Assert.AreEqual(50, run.Total, 1e-9, "Standard: jede Kategorie zählt gleich");
        run.Weighting = "tasks";
        Assert.AreEqual(25, run.Total, 1e-9, "tasks: jede Aufgabe zählt gleich");
        run.Tasks.Add(new EvalTaskResult { Id = "5", Category = "b", Skipped = true });
        Assert.AreEqual(25, run.Total, 1e-9, "übersprungene Aufgaben zählen nicht");
        Assert.AreEqual(1, EvalStats.Weights(run).Sum(), 1e-9);
    }

    [TestMethod]
    public void Standard_error_comes_from_the_repeats()
    {
        Assert.AreEqual(0, EvalStats.StandardError(new[] { Run("m", T("1", "a", 1)) }), "ein Lauf: nicht schätzbar");
        // Zwei Aufgaben (Gewicht je 0,5 mit tasks): eine fest, eine 1 / 0 → Varianz 0,5, /2 Läufe → 0,25; × 0,5² → 0,0625; √ = 0,25
        var a = Run("m", T("1", "a", 1), T("2", "a", 1)); a.Weighting = "tasks";
        var b = Run("m", T("1", "a", 1), T("2", "a", 0)); b.Weighting = "tasks";
        Assert.AreEqual(25, EvalStats.StandardError(new[] { a, b }), 1e-9);
        Assert.AreEqual(1.96 * Math.Sqrt(2) * 2, EvalStats.Threshold(2, 2), 1e-9);
        Assert.AreEqual(0, EvalStats.Compare(80, 2, 76, 2), "4 Punkte bei SE 2: nicht belastbar");
        Assert.AreEqual(1, EvalStats.Compare(90, 2, 76, 2));
        Assert.AreEqual(0, EvalStats.Compare(90, 0, 10, 2), "ohne Standardfehler keine Aussage");
    }

    [TestMethod]
    public void Ranking_filters_roles_separates_engines_and_shares_ranks_for_ties()
    {
        var runs = new List<EvalRun>();
        void Add(string model, string engine, string suite, string role, params double[] scores)
        {
            foreach (var s in scores)
            {
                var r = Run(model, T("1", "x", s, sec: 120), T("2", "x", 1, cut: s < 0.5, sec: 60));
                r.Engine = engine; r.Suite = suite; r.Role = role; r.Weighting = "tasks";
                runs.Add(r);
            }
        }
        Add("qwen", "llama.cpp", "code", "coding", 1, 0);
        Add("qwen", "Basalt 0.7.3", "code", "coding", 1, 1);
        Add("qwen", "llama.cpp", "vis", "vision", 1);
        var coding = EvalOverview.Rank(runs, null, "coding");
        Assert.AreEqual(2, coding.Count, "gleiche Modelldatei, zwei Engines = zwei Zeilen");
        Assert.AreEqual("Basalt 0.7.3", coding[0].Engine);
        Assert.AreEqual(100, coding[0].Total, 1e-9);
        Assert.AreEqual(1.5, coding[1].MinutesPerTask, 1e-9, "Minuten je Aufgabe");
        Assert.AreEqual(1, coding[1].Cut);
        Assert.AreEqual(4, coding[1].Answers);
        Assert.IsTrue(coding[1].Se > 0, "zwei Wiederholungen mit Streuung");
        Assert.AreEqual(1, EvalOverview.Rank(runs, null, "vision").Count);
        CollectionAssert.AreEqual(new[] { "coding", "vision" }, EvalOverview.Roles(runs));

        // Gleichstand: der zweite ist nicht belastbar schlechter → gleicher Rang
        var tie = new List<EvalRankRow>
        {
            new("a", "", "", 80, 0, 2, new Dictionary<string, double>(), 0, 0) { Se = 3 },
            new("b", "", "", 78, 0, 2, new Dictionary<string, double>(), 0, 0) { Se = 3 },
            new("c", "", "", 40, 0, 2, new Dictionary<string, double>(), 0, 0) { Se = 3 },
        };
        CollectionAssert.AreEqual(new[] { 1, 1, 3 }, EvalView.Ranks(tie));
    }

    [TestMethod]
    public void Old_runs_get_the_role_of_their_suite()
    {
        var r = Run("m", T("1", "a", 1));
        EvalOverview.FillRoles(new[] { r }, new[] { new EvalSuite { Name = "S", Role = "engineering" } });
        Assert.AreEqual("engineering", r.Role);
    }

    [TestMethod]
    public void Request_options_go_into_every_request_and_into_the_run()
    {
        var o = new EvalRequestOptions { MaxTokens = 180000, Thinking = false, Effort = "High", Extra = "{\"reasoning_budget_tokens\": 0}" };
        var body = new JsonObject { ["max_tokens"] = 4096 };
        o.Apply(body);
        Assert.AreEqual(180000, (int)body["max_tokens"]!);
        Assert.AreEqual(false, (bool)body["chat_template_kwargs"]!["enable_thinking"]!);
        Assert.AreEqual("high", (string)body["reasoning_effort"]!);
        Assert.AreEqual(0, (int)body["reasoning_budget_tokens"]!);
        StringAssert.Contains(o.Summary(), "max 180000");
        StringAssert.Contains(o.Summary(), "effort high");
        Assert.AreEqual("", new EvalRequestOptions().Summary());
        Assert.IsNotNull(new EvalRequestOptions { Extra = "[1]" }.ParseExtra().Error);
        Assert.IsNotNull(new EvalRequestOptions { Extra = "{kaputt" }.ParseExtra().Error);
    }

    [TestMethod]
    public async Task Runner_sends_the_options_and_saves_role_weighting_and_options()
    {
        var h = new FakeHandler();
        h.Responder = (key, body) => key.EndsWith("/v1/chat/completions")
            ? (System.Net.HttpStatusCode.OK, "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"blau\"}}]}") : null;
        var suite = new EvalSuite
        {
            Name = "farben", Role = "vision", Weighting = "tasks",
            Tasks = { new EvalTask { Id = "f", Category = "x", Prompt = "Farbe?", MaxTokens = 100, Check = new EvalCheck { Type = "contains", Expected = { "blau" } } } },
        };
        var run = await EvalRunner.RunAsync(new HttpClient(h), "http://127.0.0.1:9", suite,
            new EvalOptions { Request = new EvalRequestOptions { MaxTokens = 2048, Effort = "low" } }, default);
        Assert.AreEqual(1, run.Tasks[0].Score);
        Assert.AreEqual("vision", run.Role);
        Assert.AreEqual("tasks", run.Weighting);
        Assert.AreEqual("max 2048 · effort low", run.Options);
        var post = h.Posts.Single(p => p.Contains("/v1/chat/completions"));
        StringAssert.Contains(post, "\"max_tokens\":2048");
        StringAssert.Contains(post, "\"reasoning_effort\":\"low\"");
    }

    [TestMethod]
    public void Charts_place_bars_and_points_inside_the_plot()
    {
        var rows = new List<EvalRankRow>
        {
            new("fast", "", "", 90, 0, 2, new Dictionary<string, double>(), 280, 0) { Se = 2, MinutesPerTask = 0.5 },
            new("slow", "", "", 60, 0, 2, new Dictionary<string, double>(), 30, 0) { Se = 0, MinutesPerTask = 3 },
        };
        var bars = EvalView.ScoreBars(rows);
        Assert.AreEqual(2, bars.Bars.Count);
        Assert.IsTrue(bars.Bars[0].Width > bars.Bars[1].Width);
        Assert.IsTrue(bars.Bars[0].Hi > bars.Bars[0].Lo, "Fehlerbalken mit Standardfehler");
        Assert.AreEqual(bars.Bars[1].Hi, bars.Bars[1].Lo, "ohne Standardfehler kein Fehlerbalken");
        Assert.AreEqual("good", bars.Bars[0].Tone);
        var sc = EvalView.ScoreVsTime(rows);
        Assert.IsFalse(sc.Empty);
        var (f, s) = (sc.Dots[0], sc.Dots[1]);
        Assert.IsTrue(f.X < s.X, "schneller = weiter links");
        Assert.IsTrue(f.Y < s.Y, "besser = weiter oben");
        foreach (var d in sc.Dots)
        {
            Assert.IsTrue(d.X >= EvalView.Left && d.X <= EvalView.W - EvalView.Right);
            Assert.IsTrue(d.Y >= EvalView.Top && d.Y <= EvalView.H - EvalView.Bottom);
        }
        Assert.IsTrue(sc.YTicks.Count >= 3 && sc.XTicks.Count >= 3);
        Assert.AreEqual("85", EvalView.CellText(new EvalTaskResult { Score = 0.85 }), "Teilpunkte als Zahl");
    }

    [TestMethod]
    public async Task Self_check_grades_reference_and_wrong_answers()
    {
        var dir = Path.Combine(Path.GetTempPath(), "stykker-selfcheck-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(dir, EvalSelfCheck.Folder));
        try
        {
            var suite = new EvalSuite
            {
                Name = "mini", BaseDir = dir,
                Tasks =
                {
                    new EvalTask { Id = "a", Title = "A", Check = new EvalCheck { Type = "number", Expected = { "42" } } },
                    new EvalTask { Id = "b", Title = "B", Check = new EvalCheck { Type = "contains", Expected = { "rot" } } },
                    new EvalTask { Id = "c", Title = "C", Check = new EvalCheck { Type = "exact", Expected = { "ja" } } },
                },
            };
            Assert.IsFalse(EvalSelfCheck.Available(suite));
            File.WriteAllText(EvalSelfCheck.FileFor(suite), """
                { "a": { "referenz": "42", "fehl": ["41", "keine Ahnung"] },
                  "b": { "reference": "rot und grün", "wrong": ["rötlich und rot"] } }
                """);
            Assert.IsTrue(EvalSelfCheck.Available(suite));
            var items = await EvalSelfCheck.RunAsync(suite, null, null, default);
            Assert.AreEqual(2, items.Count, "c hat keine Musterantwort");
            Assert.IsTrue(items[0].Ok);
            Assert.AreEqual(2, items[0].Wrong);
            Assert.IsFalse(items[1].Ok, "die falsche Antwort enthält auch „rot“ – der Selbsttest zeigt die zu weiche Prüfung");
            StringAssert.Contains(items[1].Note, "wrong answer passed");
            // Die Prüfdatei liegt im Unterordner: Stykker lädt sie nicht als Suite
            Assert.AreEqual(0, Directory.GetFiles(dir, "*.json").Length);
        }
        finally { Directory.Delete(dir, true); }
    }
}
