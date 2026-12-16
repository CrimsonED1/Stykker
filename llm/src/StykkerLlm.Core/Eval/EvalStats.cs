namespace StykkerLlm.Core.Eval;

// Statistik der Modelltests: Gewichte der Aufgaben in der Gesamtnote, Standardfehler aus Wiederholungen und die Schwelle,
// ab der ein Unterschied zweier Modelle belastbar ist (95 %). Gleiche Rechnung wie der Coding-Test außerhalb von Stykker:
// Varianz je Aufgabe über die Wiederholungen / Anzahl Wiederholungen, mit dem Gewicht der Aufgabe in der Note summiert.
public static class EvalStats
{
    public const double Z95 = 1.96;

    // Gewicht jeder Aufgabe (gleiche Reihenfolge wie run.Tasks) in der Gesamtnote 0..1; übersprungene und fehlerhafte
    // Aufgaben haben 0. Die Summe ist 1, wenn mindestens eine Aufgabe bewertet wurde (bei Kategorien ohne Punkte weniger).
    public static double[] Weights(EvalRun run)
    {
        var w = new double[run.Tasks.Count];
        var rated = Enumerable.Range(0, run.Tasks.Count).Where(i => !run.Tasks[i].Skipped && !run.Tasks[i].Error).ToList();
        if (rated.Count == 0) return w;
        if (run.ByTasks)
        {
            double sum = rated.Sum(i => run.Tasks[i].Points);
            if (sum > 0) foreach (var i in rated) w[i] = run.Tasks[i].Points / sum;
            return w;
        }
        var groups = rated.GroupBy(i => run.Tasks[i].Category).ToList();
        foreach (var g in groups)
        {
            double sum = g.Sum(i => run.Tasks[i].Points);
            if (sum > 0) foreach (var i in g) w[i] = run.Tasks[i].Points / (sum * groups.Count);
        }
        return w;
    }

    // Standardfehler (in Punkten 0..100) des Mittels mehrerer Wiederholungen derselben Suite; 0 = nicht schätzbar
    // (weniger als 2 Wiederholungen). Aufgaben werden über ihre Id zusammengeführt.
    public static double StandardError(IReadOnlyList<EvalRun> reps)
    {
        var runs = reps.Where(r => r.Tasks.Count > 0).ToList();
        if (runs.Count < 2) return 0;
        var byId = new Dictionary<string, (List<double> Scores, List<double> Weights)>();
        foreach (var r in runs)
        {
            var w = Weights(r);
            for (int i = 0; i < r.Tasks.Count; i++)
            {
                if (r.Tasks[i].Skipped || r.Tasks[i].Error) continue;
                if (!byId.TryGetValue(r.Tasks[i].Id, out var e)) byId[r.Tasks[i].Id] = e = (new(), new());
                e.Scores.Add(r.Tasks[i].Score); e.Weights.Add(w[i]);
            }
        }
        double var = 0;
        foreach (var (scores, weights) in byId.Values)
        {
            if (scores.Count < 2) continue;
            double mean = scores.Average();
            double v = scores.Sum(s => (s - mean) * (s - mean)) / (scores.Count - 1);
            double a = weights.Average();
            var += a * a * v / scores.Count;
        }
        return 100 * Math.Sqrt(var);
    }

    // Kleinster belastbarer Unterschied zweier Ergebnisse mit diesen Standardfehlern (95 %); 0 = nicht bekannt
    public static double Threshold(double seA, double seB) => seA <= 0 || seB <= 0 ? 0 : Z95 * Math.Sqrt(seA * seA + seB * seB);

    // Schwelle für eine ganze Rangliste: zwei Modelle mit dem mittleren (Median-)Standardfehler; 0 = keine Wiederholungen
    public static double Threshold(IEnumerable<double> ses)
    {
        var s = ses.Where(x => x > 0).OrderBy(x => x).ToList();
        if (s.Count == 0) return 0;
        double med = s[s.Count / 2];
        return Threshold(med, med);
    }

    // Ist a belastbar besser (+1), schlechter (−1) oder nicht unterscheidbar (0)? Ohne Standardfehler: 0
    public static int Compare(double totalA, double seA, double totalB, double seB)
    {
        double t = Threshold(seA, seB);
        if (t <= 0) return 0;
        return totalA - totalB > t ? 1 : totalB - totalA > t ? -1 : 0;
    }

    // Standardfehler eines Mittels über mehrere Suiten (unabhängig): sqrt(Σ se²) / k; 0, wenn einer fehlt
    public static double CombinedSe(IReadOnlyList<double> ses) =>
        ses.Count == 0 || ses.Any(s => s <= 0) ? 0 : Math.Sqrt(ses.Sum(s => s * s)) / ses.Count;
}
