using System.Text.Json;
using Microsoft.Win32;

namespace StykkerDisplay;

// Was der Benutzer zuletzt gewählt hat, je Monitor (Schlüssel: Gerätepfad). Liegt in
// %LOCALAPPDATA%\Stykker\Display\settings.json. Nur Monitore, die einmal geschaltet wurden, stehen darin.
public sealed class MonitorSetting
{
    public string Name { get; set; } = "";
    public bool On { get; set; } = true;
    public SourceMode? LastMode { get; set; }
}

public sealed class Settings
{
    public Dictionary<string, MonitorSetting> Monitors { get; set; } = new(StringComparer.OrdinalIgnoreCase);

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

// Mit Windows starten: HKCU\…\Run, nur für den Benutzer.
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Stykker Display";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
        return key?.GetValue(ValueName) is string;
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
            key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"", RegistryValueKind.String);
        else
            key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}

public static class Log
{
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
