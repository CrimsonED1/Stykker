using StykkerLlm.Core;
using StykkerLlm.Core.Eval;

namespace StykkerLlm.Tests;

// N129 – Rangliste sortierbar: Klick sortiert, zweiter Klick dreht um, Zahlen numerisch, leere Werte immer am Ende,
// Gleichstand in Rangfolge, gemerkte Wahl als Text; dazu das Datum je Zeile, coding-schwer als eigene Spalte und die Achse ohne „-0“
[TestClass]
public class N129_EvalSortTests
{
    private static EvalRankRow Row(string model, double total, double tps = 0, double sec = 0, string engine = "", double se = 0,
        DateTime last = default, Dictionary<string, double>? perSuite = null, int answers = 10) =>
        new(model, "", "", total, 0, 1, new Dictionary<string, double>(), tps, sec)
        {
            Engine = engine, Se = se, Last = last, Answers = answers, PerSuite = perSuite ?? new Dictionary<string, double>(),
        };

    private static List<EvalRankRow> Rows() => new()
    {
        // Rangfolge wie EvalOverview.Rank: nach Note absteigend
        Row("alpha", 90, tps: 9, sec: 100, engine: "llama.cpp", se: 2, last: new DateTime(2026, 12, 1)),
        Row("Beta", 80, tps: 120, sec: 0, engine: "", se: 0, last: new DateTime(2026, 12, 9)),
        Row("gamma", 70, tps: 0, sec: 50, engine: "Basalt 0.7.3", se: 1, last: default),
        Row("delta", 60, tps: 30, sec: 1000, engine: "Ollama", se: 3, last: new DateTime(2026, 12, 5)),
    };

    private static string[] Names(IReadOnlyList<EvalRankRow> rows, EvalSort s, bool perSuite = false) =>
        s.Order(rows, perSuite).Select(i => rows[i].Model).ToArray();

    [TestMethod]
    public void Default_keeps_the_rank_order()
    {
        var rows = Rows();
        CollectionAssert.AreEqual(new[] { "alpha", "Beta", "gamma", "delta" }, Names(rows, EvalSort.Default));
        Assert.IsTrue(EvalSort.Default.IsDefault);
        CollectionAssert.AreEqual(new[] { "delta", "gamma", "Beta", "alpha" }, Names(rows, EvalSort.Default.Click(EvalSort.Rank)));
    }

    [TestMethod]
    public void Numbers_sort_numerically_and_empty_values_stay_last_in_both_directions()
    {
        var rows = Rows();
        // tok/s: 9 < 30 < 120 numerisch (als Text wäre "120" < "30" < "9"); gamma hat keinen Wert
        var tps = EvalSort.Default.Click(EvalSort.Tps);
        Assert.IsTrue(tps.Desc, "tok/s beginnt mit den schnellsten");
        CollectionAssert.AreEqual(new[] { "Beta", "delta", "alpha", "gamma" }, Names(rows, tps));
        CollectionAssert.AreEqual(new[] { "alpha", "delta", "Beta", "gamma" }, Names(rows, tps.Click(EvalSort.Tps)), "umgedreht, leer bleibt hinten");

        // Dauer: kürzeste zuerst; Beta ohne Zeit hinten
        var time = EvalSort.Default.Click(EvalSort.Time);
        Assert.IsFalse(time.Desc);
        CollectionAssert.AreEqual(new[] { "gamma", "alpha", "delta", "Beta" }, Names(rows, time));
        CollectionAssert.AreEqual(new[] { "delta", "alpha", "gamma", "Beta" }, Names(rows, time.Click(EvalSort.Time)));

        // Standardfehler: 0 heißt „nur ein Lauf“ = leer
        CollectionAssert.AreEqual(new[] { "gamma", "alpha", "delta", "Beta" }, Names(rows, EvalSort.Default.Click(EvalSort.Ci)));
    }

    [TestMethod]
    public void Text_sorts_case_insensitive_with_empty_last()
    {
        var rows = Rows();
        CollectionAssert.AreEqual(new[] { "alpha", "Beta", "delta", "gamma" }, Names(rows, EvalSort.Default.Click(EvalSort.Model)));
        var engine = EvalSort.Default.Click(EvalSort.Engine);
        CollectionAssert.AreEqual(new[] { "gamma", "alpha", "delta", "Beta" }, Names(rows, engine));
        CollectionAssert.AreEqual(new[] { "delta", "alpha", "gamma", "Beta" }, Names(rows, engine.Click(EvalSort.Engine)));
    }

    [TestMethod]
    public void Date_points_and_suite_columns_sort()
    {
        var rows = Rows();
        CollectionAssert.AreEqual(new[] { "Beta", "delta", "alpha", "gamma" }, Names(rows, EvalSort.Default.Click(EvalSort.Last)), "neueste zuerst, ohne Datum hinten");
        var total = EvalSort.Default.Click(EvalSort.Total);
        CollectionAssert.AreEqual(new[] { "alpha", "Beta", "gamma", "delta" }, Names(rows, total));
        CollectionAssert.AreEqual(new[] { "delta", "gamma", "Beta", "alpha" }, Names(rows, total.Click(EvalSort.Total)));

        var suite = new List<EvalRankRow>
        {
            Row("a", 80, perSuite: new() { ["coding-de"] = 70, ["coding-schwer"] = 40 }),
            Row("b", 75, perSuite: new() { ["coding-de"] = 90 }),
            Row("c", 70, perSuite: new() { ["coding-de"] = 60, ["coding-schwer"] = 55 }),
        };
        var col = EvalSort.Default.Click(EvalSort.Col("coding-schwer"));
        Assert.IsTrue(col.Desc);
        CollectionAssert.AreEqual(new[] { "c", "a", "b" }, Names(suite, col, perSuite: true), "b hat coding-schwer nicht: hinten");
        CollectionAssert.AreEqual(new[] { "a", "c", "b" }, Names(suite, col.Click(EvalSort.Col("coding-schwer")), perSuite: true));
        // Spalte, die es in dieser Ansicht nicht gibt (Kategorien statt Suiten): alle leer → Rangfolge
        CollectionAssert.AreEqual(new[] { "a", "b", "c" }, Names(suite, col, perSuite: false));
    }

    [TestMethod]
    public void Ties_keep_the_rank_order()
    {
        var rows = new List<EvalRankRow> { Row("x", 90, tps: 50), Row("y", 80, tps: 50), Row("z", 70, tps: 60) };
        var s = EvalSort.Default.Click(EvalSort.Tps);
        CollectionAssert.AreEqual(new[] { "z", "x", "y" }, Names(rows, s));
        CollectionAssert.AreEqual(new[] { "x", "y", "z" }, Names(rows, s.Click(EvalSort.Tps)), "Gleichstand auch umgedreht in Rangfolge");
    }

    [TestMethod]
    public void Click_arrow_and_stored_text()
    {
        var s = EvalSort.Default.Click(EvalSort.Total);
        Assert.AreEqual(Strings.EvalSortDesc, s.Arrow(EvalSort.Total));
        Assert.AreEqual("", s.Arrow(EvalSort.Tps));
        Assert.AreEqual("descending", s.AriaSort(EvalSort.Total));
        Assert.AreEqual("none", s.AriaSort(EvalSort.Model));
        s = s.Click(EvalSort.Total);
        Assert.AreEqual(Strings.EvalSortAsc, s.Arrow(EvalSort.Total));
        Assert.AreEqual("ascending", s.AriaSort(EvalSort.Total));

        Assert.AreEqual(new EvalSort("col:coding-schwer", true), EvalSort.Parse(new EvalSort("col:coding-schwer", true).ToString()));
        Assert.AreEqual(new EvalSort(EvalSort.Time, false), EvalSort.Parse("time:asc"));
        foreach (var bad in new[] { null, "", "time", "time:up", "nope:asc", "col::desc", ":asc" })
            Assert.AreEqual(EvalSort.Default, EvalSort.Parse(bad), bad ?? "null");
    }

    [TestMethod]
    public void Rank_rows_carry_last_run_and_suites()
    {
        EvalRun Run(string suite, string role, DateTime started) => new()
        {
            Model = "m", Suite = suite, SuiteVersion = 1, Role = role, Started = started,
            Tasks = new() { new EvalTaskResult { Id = "1", Category = "coding", Score = 1, Seconds = 30, GenTokens = 10, GenTps = 40 } },
        };
        var runs = new List<EvalRun>
        {
            Run("coding-de", "coding", new DateTime(2026, 12, 3)),
            Run("coding-schwer", "coding", new DateTime(2026, 12, 18)),
            Run("vision-agent", "vision", new DateTime(2026, 12, 7)),
        };
        var all = EvalOverview.Rank(runs, null);
        Assert.AreEqual(1, all.Count);
        Assert.AreEqual(new DateTime(2026, 12, 18), all[0].Last);
        Assert.AreEqual(3, all[0].PerSuite.Count, "coding-schwer steht als eigene Suite neben den anderen");
        var coding = EvalOverview.Rank(runs, null, "coding");
        CollectionAssert.AreEquivalent(new[] { "coding-de", "coding-schwer" }, coding[0].PerSuite.Keys.ToArray());
    }

    [TestMethod]
    public void Axis_ticks_have_no_negative_zero()
    {
        var ticks = EvalView.Steps(0, 2.5);
        Assert.AreEqual(0.0, ticks[0]);
        Assert.IsFalse(double.IsNegative(ticks[0]), "−0 erschien als „-0“ an der Achse");
        Assert.AreEqual("0", ticks[0].ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
