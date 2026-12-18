using System.Text.Json;

namespace StykkerLlm.Core;

// Kennzahlen eines Agent-Laufs. Format pi-jsonl: die Ereignisse je Zeile (Runden, Werkzeuge, Fehler, Kontext, Abgaben,
// Schreibzugriffe). Format plain: nur Dateien und die erwarteten Abgaben. Die Dauer steht in run.json, nicht hier.
public sealed class AgentRunStats
{
    public const int MaxFinalMessage = 600;
    private static readonly string[] ImageExt = { ".png", ".jpg", ".jpeg", ".webp" };

    public int Rounds { get; set; }
    public Dictionary<string, int> Tools { get; set; } = new(StringComparer.Ordinal);
    public int ToolCalls => Tools.Values.Sum();
    public int ToolErrors { get; set; }
    public long MaxContext { get; set; }
    public long OutputTokens { get; set; }
    public int Compactions { get; set; }
    public int ImagesViewed { get; set; }
    public List<string> ExpectedPresent { get; set; } = new();
    public List<string> ExpectedMissing { get; set; } = new();
    // Abschlussmeldung des Modells, gekürzt; der Prompt steht nie darin
    public string FinalMessage { get; set; } = "";
    // Schreibzugriffe außerhalb von work\ (Name und Pfad). Relative Pfade gelten als innen.
    public List<string> OutsideWrites { get; set; } = new();
    // Endbild relativ zu work\ (render/final.png, sonst die neueste render/*.png), null wenn keins da ist
    public string? FinalImage { get; set; }
    public int FileCount { get; set; }

    // events: Ereignisdatei (JSONL). workDir: Arbeitsordner. innerRoots: weitere Ordner, die als "innen" gelten
    // (beim Übernehmen der Ordner, dessen Pfade im Lauf noch auf die Quelle zeigen).
    public static AgentRunStats Compute(string? events, string workDir, string format, IEnumerable<string> expected,
        IEnumerable<string>? innerRoots = null)
    {
        var st = new AgentRunStats();
        var roots = new List<string> { Path.GetFullPath(workDir) };
        if (innerRoots != null) roots.AddRange(innerRoots.Select(Path.GetFullPath));

        if (format == AgentProfiles.PiJsonl && events != null && File.Exists(events))
            foreach (var line in File.ReadLines(events))
            {
                if (line.Length == 0) continue;
                JsonDocument doc;
                try { doc = JsonDocument.Parse(line); }
                catch (JsonException) { continue; }
                using (doc) st.Apply(doc.RootElement, roots);
            }

        foreach (var rel in expected)
        {
            var full = Path.Combine(workDir, rel.Replace('/', Path.DirectorySeparatorChar));
            (File.Exists(full) ? st.ExpectedPresent : st.ExpectedMissing).Add(rel);
        }
        st.FinalImage = FindFinalImage(workDir);
        st.FileCount = Directory.Exists(workDir) ? Directory.EnumerateFiles(workDir, "*", SearchOption.AllDirectories).Count() : 0;
        return st;
    }

    private void Apply(JsonElement e, List<string> roots)
    {
        var type = e.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
        if (type.Contains("compact", StringComparison.OrdinalIgnoreCase)) Compactions++;
        switch (type)
        {
            case "turn_start":
                Rounds++;
                break;
            case "turn_end":
            {
                if (!e.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object) break;
                if (msg.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
                {
                    long input = Num(u, "input") + Num(u, "cacheRead");
                    MaxContext = Math.Max(MaxContext, input);
                    OutputTokens += Num(u, "output");
                }
                var texts = new List<string>();
                if (msg.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                    foreach (var c in content.EnumerateArray())
                        if (c.ValueKind == JsonValueKind.Object && Str(c, "type") == "text" && Str(c, "text") is { } tx && tx.Trim().Length > 0)
                            texts.Add(tx);
                if (texts.Count > 0)
                {
                    var joined = string.Join(' ', texts).Replace('\r', ' ').Replace('\n', ' ').Trim();
                    FinalMessage = joined.Length <= MaxFinalMessage ? joined : joined[..(MaxFinalMessage - 1)] + "…";
                }
                break;
            }
            case "tool_execution_start":
            {
                var name = Str(e, "toolName") ?? "?";
                Tools[name] = Tools.GetValueOrDefault(name) + 1;
                string path = "";
                if (e.TryGetProperty("args", out var args) && args.ValueKind == JsonValueKind.Object)
                    path = Str(args, "path") ?? Str(args, "file_path") ?? "";
                if (name == "read" && ImageExt.Any(x => path.EndsWith(x, StringComparison.OrdinalIgnoreCase))) ImagesViewed++;
                if ((name == "write" || name == "edit") && path.Length > 0 && !InsideAny(path, roots))
                    OutsideWrites.Add($"{name}: {path}");
                break;
            }
            case "tool_execution_end":
            {
                bool err = e.TryGetProperty("isError", out var ie) && ie.ValueKind == JsonValueKind.True;
                if (!err && e.TryGetProperty("result", out var res) && res.ValueKind == JsonValueKind.Object &&
                    res.TryGetProperty("isError", out var rie) && rie.ValueKind == JsonValueKind.True) err = true;
                if (err) ToolErrors++;
                break;
            }
        }
    }

    // Endbild: render/final.png, sonst die neueste render/*.png, sonst null (relativ zu work\, mit /)
    public static string? FindFinalImage(string workDir)
    {
        if (File.Exists(Path.Combine(workDir, "render", "final.png"))) return "render/final.png";
        var render = Path.Combine(workDir, "render");
        if (!Directory.Exists(render)) return null;
        try
        {
            var newest = new DirectoryInfo(render).EnumerateFiles("*.png").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            return newest == null ? null : "render/" + newest.Name;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    // Liegt der Pfad in einem der Ordner? Relativ = innen.
    internal static bool InsideAny(string path, IEnumerable<string> roots)
    {
        if (!Path.IsPathRooted(path)) return true;
        try
        {
            var full = Path.GetFullPath(path).TrimEnd('\\', '/');
            foreach (var r in roots)
            {
                var root = r.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                if (full.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return true;
                if (string.Equals(full, r.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
        catch (ArgumentException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
}
