using System.Text.Json;

namespace StykkerDisplay;

// Was der Benutzer zuletzt gewählt hat, je Monitor (Schlüssel: Gerätepfad). Liegt in
// %LOCALAPPDATA%\Stykker\Display\settings.json. Nur Monitore, die einmal geschaltet wurden, stehen darin.
public sealed class MonitorSetting
{
    public string Name { get; set; } = "";
    public bool On { get; set; } = true;
    public SourceMode? LastMode { get; set; }
}

public sealed record Position(int X, int Y);

public sealed class Settings
{
    public Dictionary<string, MonitorSetting> Monitors { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Aus: nichts mehr von selbst – kein Durchsetzen von an/aus und Anordnung, kein Übernehmen, kein Merken der Anordnung.
    // Von Hand schalten geht weiter. Fehlt der Eintrag (ältere settings.json), ist die Automatik an.
    public bool Automatic { get; set; } = true;

    // Die Anordnung (Position je Monitor) je Satz aktiver Monitore. Schlüssel: die Gerätepfade der aktiven Monitore,
    // sortiert, mit "|" verbunden – so hat "mit TV" eine andere Anordnung als "ohne TV". Wird gemerkt, wenn die Anordnung
    // eine Weile ruhig ist, und nach dem Aufwachen wieder hergestellt (Windows vertauscht sie dabei manchmal).
    public Dictionary<string, Dictionary<string, Position>> Layouts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Stykker", "Display");

    private static string FilePath => Path.Combine(Folder, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json);
                if (s is not null)
                {
                    s.Monitors = new Dictionary<string, MonitorSetting>(s.Monitors, StringComparer.OrdinalIgnoreCase);
                    s.Layouts = (s.Layouts ?? []).ToDictionary(kv => kv.Key,
                        kv => new Dictionary<string, Position>(kv.Value, StringComparer.OrdinalIgnoreCase),
                        StringComparer.OrdinalIgnoreCase);
                    return s;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"settings unreadable, starting empty: {ex.Message}");
        }
        return new Settings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }

    public MonitorSetting For(Monitor m)
    {
        if (!Monitors.TryGetValue(m.Id, out var s))
            Monitors[m.Id] = s = new MonitorSetting { On = m.Active };
        s.Name = m.Name;
        return s;
    }
}

public static class Log
{
    /// <summary>Die letzten Zeilen des Protokolls, die neueste zuletzt.</summary>
    public static IReadOnlyList<string> Tail(int count)
    {
        try
        {
            var file = Path.Combine(Settings.Folder, "display.log");
            if (!File.Exists(file)) return [];
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var lines = new Queue<string>();
            while (reader.ReadLine() is { } line)
            {
                lines.Enqueue(line);
                if (lines.Count > count) lines.Dequeue();
            }
            return lines.ToList();
        }
        catch
        {
            return [];
        }
    }

    public static void Write(string line)
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            var file = Path.Combine(Settings.Folder, "display.log");
            if (File.Exists(file) && new FileInfo(file).Length > 256 * 1024)
                File.Move(file, file + ".old", overwrite: true);
            File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
        }
        catch
        {
            // Protokoll ist nur Hilfe; ein Fehler hier darf nichts aufhalten.
        }
    }
}
