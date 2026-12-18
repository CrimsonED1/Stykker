using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StykkerLlm.Core;

// Ein Agent-Lauf, wie er in run.json steht. Der Ordner <Datenordner>\agent-runs\<id> ist das dauerhafte Ergebnis:
// run.json, events.jsonl (stdout), stderr.log, final.png (Kopie des Endbilds) und work\ (der Arbeitsordner des Agenten).
public sealed class AgentRunRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    public string Task { get; set; } = "";
    public string Profile { get; set; } = "";
    public string ServerKey { get; set; } = "";
    public string Model { get; set; } = "";
    public string Engine { get; set; } = "";
    public string Build { get; set; } = "";
    public DateTime Start { get; set; }
    public DateTime? End { get; set; }
    public double Minutes { get; set; }
    public int TimeoutMin { get; set; }
    public bool TimedOut { get; set; }
    public int? ExitCode { get; set; }
    // running | done | timeout | error | skipped | unknown (Import ohne Angaben)
    public string Status { get; set; } = "running";
    public string Note { get; set; } = "";
    // Aufnahme-Id (leer, wenn keine lief) und Datei der Aufnahme (für den Link zur Aufnahme)
    public string Recording { get; set; } = "";
    public string RecordingFile { get; set; } = "";
    public string Output { get; set; } = AgentProfiles.PiJsonl;
    public AgentRunStats? Stats { get; set; }
    // Bewertung: Sterne 0–5 und Notiz
    public int Stars { get; set; }
    public string Review { get; set; } = "";
    // run (von Stykker gestartet) | import (aus einem Ordner im Pi-Format übernommen)
    public string Origin { get; set; } = "run";
    // Quellordnername ohne Pfad (nur bei import)
    public string Source { get; set; } = "";
    // Endbild im Lauf-Ordner (final.png) oder leer
    public string Image { get; set; } = "";
}

public sealed record ImportResult(int Imported, int Skipped, string Message);

// Lesen, Schreiben und Löschen der Lauf-Ordner. Pfade werden nur aus der Kennung gebildet und vorher geprüft.
public static class AgentRunStore
{
    private static readonly Regex IdPattern = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant);
    // Dateien, die ein Lauf anbieten darf (Download und Bild); alles andere bleibt im Ordner
    public static readonly string[] Downloads = { "final.png", "events.jsonl", "stderr.log" };
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static bool ValidId(string? id) => id != null && IdPattern.IsMatch(id) && !id.EndsWith('.');

    // Ordner eines Laufs; null, wenn die Kennung ungültig ist oder der Ordner nicht unter agent-runs liegt
    public static string? Dir(AppPaths paths, string? id)
    {
        if (!ValidId(id)) return null;
        var dir = Path.Combine(paths.AgentRunsDir, id!);
        return AppPaths.IsUnder(dir, paths.AgentRunsDir) ? dir : null;
    }

    // Kennung: Startzeit und Name, Zeichen außerhalb von [A-Za-z0-9._-] werden zu „-“; bei Kollision eine Nummer dahinter
    public static string NewId(AppPaths paths, DateTime start, string name)
    {
        var safe = Regex.Replace(name.Trim(), @"[^A-Za-z0-9._-]+", "-").Trim('-', '.');
        if (safe.Length > 40) safe = safe[..40].Trim('-', '.');
        if (safe.Length == 0) safe = "run";
        var baseId = start.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "_" + safe;
        var id = baseId;
        for (int n = 2; Directory.Exists(Path.Combine(paths.AgentRunsDir, id)); n++) id = $"{baseId}-{n}";
        return id;
    }

    public static AgentRunRecord? Read(AppPaths paths, string? id)
    {
        var dir = Dir(paths, id);
        if (dir == null) return null;
        try
        {
            var file = Path.Combine(dir, "run.json");
            return File.Exists(file) ? JsonSerializer.Deserialize<AgentRunRecord>(File.ReadAllText(file), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public static void Write(AppPaths paths, AgentRunRecord r)
    {
        var dir = Dir(paths, r.Id) ?? throw new ArgumentException("invalid run id", nameof(r));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "run.json"), JsonSerializer.Serialize(r, Json), new UTF8Encoding(false));
    }

    // Alle Läufe, neueste zuerst
    public static List<AgentRunRecord> List(AppPaths paths)
    {
        var list = new List<AgentRunRecord>();
        if (!Directory.Exists(paths.AgentRunsDir)) return list;
        foreach (var d in Directory.EnumerateDirectories(paths.AgentRunsDir))
        {
            var r = Read(paths, Path.GetFileName(d));
            if (r != null) { if (r.Id.Length == 0) r.Id = Path.GetFileName(d); list.Add(r); }
        }
        return list.OrderByDescending(r => r.Start).ToList();
    }

    // Löscht den Lauf-Ordner (nur unter agent-runs). Die Quelle einer Übernahme bleibt unberührt.
    public static bool Delete(AppPaths paths, string? id)
    {
        var dir = Dir(paths, id);
        if (dir == null || !Directory.Exists(dir)) return false;
        Directory.Delete(dir, true);
        return true;
    }

    // Datei eines Laufs für Download oder Bild (feste Liste, keine Pfade von außen)
    public static string? DownloadFile(AppPaths paths, string? id, string? name)
    {
        var dir = Dir(paths, id);
        if (dir == null || name == null || Array.IndexOf(Downloads, name) < 0) return null;
        var file = Path.Combine(dir, name);
        return File.Exists(file) ? file : null;
    }

    // Kopiert einen Ordner. Der Filter entscheidet je Eintrag (Name, ist Ordner, oberste Ebene).
    public static void CopyTree(string src, string dst, Func<string, bool, bool, bool>? skip = null, bool top = true)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.EnumerateFiles(src))
        {
            var name = Path.GetFileName(f);
            if (skip != null && skip(name, false, top)) continue;
            File.Copy(f, Path.Combine(dst, name), overwrite: true);
        }
        foreach (var d in Directory.EnumerateDirectories(src))
        {
            var name = Path.GetFileName(d);
            if (skip != null && skip(name, true, top)) continue;
            // Verknüpfte Ordner (Junction, Symlink) nicht verfolgen: sie können aus dem Lauf hinaus oder im Kreis führen
            if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue;
            CopyTree(d, Path.Combine(dst, name), skip, top: false);
        }
    }

    // Browser-Profile und (bei Übernahmen) die Pi-Sitzung im obersten Ordner bleiben draußen
    internal static bool SkipOnImport(string name, bool isDir, bool top)
    {
        if (isDir)
        {
            if (name.StartsWith(".chrome", StringComparison.OrdinalIgnoreCase) || name.StartsWith(".edge-profile", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.Equals("user-data-dir", StringComparison.OrdinalIgnoreCase)) return true;
            return top && name.Equals("session", StringComparison.OrdinalIgnoreCase);
        }
        return top && name is "run.json" or "events.jsonl" or "pi-stderr.log" or "stderr.log" or "stdin-leer.txt";
    }
}

// Übernahme vorhandener Läufe im Pi-Test-Format: je Unterordner mit run.json und events.jsonl wird eine Kopie angelegt.
// Die Quelle wird nie verändert oder gelöscht.
public static class AgentRunImport
{
    public static ImportResult Import(AppPaths paths, string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return new ImportResult(0, 0, "folder not found");
        int imported = 0, skipped = 0;
        var existing = AgentRunStore.List(paths);
        foreach (var d in Directory.EnumerateDirectories(folder).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var runFile = Path.Combine(d, "run.json");
            var events = Path.Combine(d, "events.jsonl");
            if (!File.Exists(runFile) || !File.Exists(events)) continue;
            var sourceName = Path.GetFileName(d);
            var meta = ReadPiMeta(runFile);
            if (meta == null || meta.Value.Start == null) { skipped++; continue; }
            var start = meta.Value.Start.Value;
            if (existing.Any(r => r.Origin == "import" && r.Source == sourceName && r.Start.Ticks == start.Ticks)) { skipped++; continue; }

            var name = meta.Value.Name is { Length: > 0 } n ? n : sourceName;
            var id = AgentRunStore.NewId(paths, start, name);
            var dir = AgentRunStore.Dir(paths, id)!;
            Directory.CreateDirectory(dir);
            AgentRunStore.CopyTree(d, Path.Combine(dir, "work"), AgentRunStore.SkipOnImport);
            File.Copy(events, Path.Combine(dir, "events.jsonl"), overwrite: true);
            var stderr = File.Exists(Path.Combine(d, "pi-stderr.log")) ? Path.Combine(d, "pi-stderr.log") : null;
            if (stderr != null) File.Copy(stderr, Path.Combine(dir, "stderr.log"), overwrite: true);

            var work = Path.Combine(dir, "work");
            var stats = AgentRunStats.Compute(Path.Combine(dir, "events.jsonl"), work, AgentProfiles.PiJsonl,
                AgentProfiles.DefaultExpect, new[] { d });
            var rec = new AgentRunRecord
            {
                Id = id, Name = name, Task = meta.Value.Task, Model = meta.Value.Model, Build = meta.Value.Build,
                Start = start, Minutes = meta.Value.Minutes ?? 0, TimedOut = meta.Value.TimedOut, ExitCode = meta.Value.ExitCode,
                End = meta.Value.Minutes is { } m ? start.AddMinutes(m) : null,
                Status = meta.Value.TimedOut ? "timeout" : meta.Value.ExitCode is { } code && code != 0 ? "error"
                    : meta.Value.Minutes != null ? "done" : "unknown",
                Output = AgentProfiles.PiJsonl, Stats = stats, Origin = "import", Source = sourceName,
            };
            if (stats.FinalImage is { } img)
            {
                File.Copy(Path.Combine(work, img.Replace('/', Path.DirectorySeparatorChar)), Path.Combine(dir, "final.png"), overwrite: true);
                rec.Image = "final.png";
            }
            AgentRunStore.Write(paths, rec);
            existing.Add(rec);
            imported++;
        }
        var msg = imported == 0 && skipped == 0 ? "no runs found" : $"imported {imported}, skipped {skipped}";
        return new ImportResult(imported, skipped, msg);
    }

    private readonly record struct PiMeta(string Name, string Task, string Model, string Build, DateTime? Start,
        double? Minutes, bool TimedOut, int? ExitCode);

    // Angaben aus dem run.json des Pi-Tests (snake_case, alte Läufe haben nur einen Teil)
    private static PiMeta? ReadPiMeta(string file)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
            var r = doc.RootElement;
            string S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            double? D(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
            int? I(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
            DateTime? start = DateTime.TryParse(S("start"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var st) ? st : null;
            var server = S("server_model");
            var model = server.Length > 0 ? Path.GetFileName(server.Replace('\\', '/')) : S("model");
            bool timedOut = r.TryGetProperty("timed_out", out var to) && to.ValueKind == JsonValueKind.True;
            return new PiMeta(S("name"), S("task"), model, S("build"), start, D("minutes"), timedOut, I("exit_code"));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
}
