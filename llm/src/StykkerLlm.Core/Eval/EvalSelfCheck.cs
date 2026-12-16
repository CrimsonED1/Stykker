using System.Text.Json;

namespace StykkerLlm.Core.Eval;

// Selbsttest einer Suite ohne Modell: Musterantworten müssen 100 % bekommen, absichtlich falsche Antworten weniger.
// So lässt sich eine neue oder geänderte Aufgabe prüfen, bevor ein Modell daran gemessen wird (sonst misst man den
// Prüfcode statt des Modells). Die Antworten liegen getrennt von der Suite, weil sie die Lösungen verraten:
//   <Ordner der Suite>\pruefung\<suite>.pruefung.json  (Stykker lädt nur *.json direkt im Ordner als Suite)
//   { "<Aufgaben-Id>": { "referenz": "<Antwort>", "fehl": ["<falsche Antwort>", …] }, … }
// Statt referenz/fehl gehen auch reference/wrong.
public sealed record EvalSelfCheckItem(string Id, string Title, double Reference, int Wrong, double WrongMax, bool Ok, string Note);

public static class EvalSelfCheck
{
    public const string Folder = "pruefung";

    public static string FileFor(EvalSuite suite) =>
        suite.BaseDir == null ? "" : Path.Combine(suite.BaseDir, Folder, suite.Name + ".pruefung.json");

    public static bool Available(EvalSuite suite) => FileFor(suite) is { Length: > 0 } f && File.Exists(f);

    // Antworten je Aufgabe aus der Datei; fehlt eine Aufgabe in der Datei, steht sie nicht in der Liste
    public static Dictionary<string, (string Reference, List<string> Wrong)> Read(string file)
    {
        var map = new Dictionary<string, (string, List<string>)>(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.Object) continue;
            string reference = Str(p.Value, "referenz") ?? Str(p.Value, "reference") ?? "";
            var wrong = new List<string>();
            foreach (var key in new[] { "fehl", "wrong" })
                if (p.Value.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                    wrong.AddRange(arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? ""));
            map[p.Name] = (reference, wrong);
        }
        return map;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // Bewertet alle Antworten der Datei mit dem echten Bewerter. Aufgaben ohne Eintrag fehlen im Ergebnis.
    public static async Task<List<EvalSelfCheckItem>> RunAsync(EvalSuite suite, PythonRunner? python, string? node, CancellationToken ct,
        Action<int, int>? progress = null)
    {
        var answers = Read(FileFor(suite));
        var list = new List<EvalSelfCheckItem>();
        var tasks = suite.Tasks.Where(t => answers.ContainsKey(t.Id)).ToList();
        foreach (var t in tasks)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke(list.Count, tasks.Count);
            var (reference, wrong) = answers[t.Id];
            var (refScore, refNote) = await EvalGrader.GradeAsync(t, reference, Array.Empty<EvalToolCall>(), python, ct, python, node).ConfigureAwait(false);
            double wrongMax = 0; string wrongNote = "";
            foreach (var w in wrong)
            {
                var (s, n) = await EvalGrader.GradeAsync(t, w, Array.Empty<EvalToolCall>(), python, ct, python, node).ConfigureAwait(false);
                if (s >= wrongMax) { wrongMax = s; wrongNote = n; }
            }
            bool refOk = refScore >= 0.999, wrongOk = wrong.Count == 0 || wrongMax < 0.999;
            string note = !refOk ? "reference: " + EvalGrader.Short(refNote, 120) : !wrongOk ? "a wrong answer passed: " + EvalGrader.Short(wrongNote, 100) : "";
            list.Add(new EvalSelfCheckItem(t.Id, t.Title, refScore, wrong.Count, wrongMax, refOk && wrongOk, note));
        }
        progress?.Invoke(list.Count, tasks.Count);
        return list;
    }
}
