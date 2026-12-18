using System.Text.Json;

namespace StykkerLlm.Core;

// Ein Agent-Profil: welches Programm (z. B. Pi) mit welchen Argumenten auf welchem Aufgabenordner läuft. Die Profile stehen
// in agent-settings.json im Datenordner (nicht in der Repo), Pfade gehören nur dorthin.
// Platzhalter in den Argumenten: {prompt} (Aufgabe), {work} (Arbeitsordner des Laufs), {model} (Modell des Ziels),
// {base_url} (Adresse des Ziels). Jedes Argument ist ein eigener Eintrag, damit nichts durch die Shell geht.
public sealed class AgentProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Program { get; set; } = "";
    public List<string> Args { get; set; } = new();
    public string Prompt { get; set; } = "";
    // Aufgabenordner: sein Inhalt wird in work\ des Laufs kopiert
    public string Task { get; set; } = "";
    public int TimeoutMin { get; set; } = 90;
    // pi-jsonl (Pi-Ereignisse je Zeile, Kennzahlen aus den Ereignissen) oder plain (nur Dauer und Dateien)
    public string Output { get; set; } = AgentProfiles.PiJsonl;
    // erwartete Abgaben relativ zu work\ (leer = Vorgabe)
    public List<string> Expect { get; set; } = new();
    public bool Enabled { get; set; } = true;
}

public sealed class AgentSettings
{
    public List<AgentProfile> Profiles { get; set; } = new();
}

public static class AgentProfiles
{
    public const string PiJsonl = "pi-jsonl", Plain = "plain";
    // Vorgabe für die Aufgabe, wenn das Profil keinen Prompt hat (neutral, ohne Pfade)
    public const string DefaultPrompt = "Lies AUFGABE.md in diesem Ordner und erledige die Aufgabe vollständig und selbstständig.";
    public static readonly string[] DefaultExpect = { "index.html", "server.js", "README.md", "render/final.png" };

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static AgentSettings Load(AppPaths paths)
    {
        try
        {
            if (File.Exists(paths.AgentSettingsFile))
                return JsonSerializer.Deserialize<AgentSettings>(File.ReadAllText(paths.AgentSettingsFile), Json) ?? new AgentSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new AgentSettings();
    }

    public static void Save(AppPaths paths, AgentSettings settings)
    {
        Directory.CreateDirectory(paths.Root);
        File.WriteAllText(paths.AgentSettingsFile, JsonSerializer.Serialize(settings, Json));
    }

    // Die Argumente mit eingesetzten Platzhaltern. Unbekannte {…} bleiben stehen.
    public static List<string> Expand(AgentProfile p, string work, string prompt, string model, string baseUrl)
    {
        string Fill(string a) => a
            .Replace("{work}", work, StringComparison.Ordinal)
            .Replace("{model}", model, StringComparison.Ordinal)
            .Replace("{base_url}", baseUrl, StringComparison.Ordinal)
            .Replace("{prompt}", prompt, StringComparison.Ordinal);
        return p.Args.Select(Fill).ToList();
    }

    public static string EffectivePrompt(AgentProfile p) => string.IsNullOrWhiteSpace(p.Prompt) ? DefaultPrompt : p.Prompt;

    public static IReadOnlyList<string> EffectiveExpect(AgentProfile p) =>
        p.Expect.Count > 0 ? p.Expect : (p.Output == PiJsonl ? DefaultExpect : Array.Empty<string>());

    // Befehl zur Anzeige: Programm und Argumente, Geheimnisse (--api-key …) geschwärzt. Der Prompt steht nicht darin.
    public static string DisplayCommand(AgentProfile p)
    {
        var (args, _) = CmdLine.Redact(p.Args.Select(a => a.Contains("{prompt}", StringComparison.Ordinal) ? "{prompt}" : a).ToList());
        return CmdLine.Join(new[] { p.Program }.Concat(args));
    }

    public static bool IsKnownOutput(string output) => output is PiJsonl or Plain;
}
