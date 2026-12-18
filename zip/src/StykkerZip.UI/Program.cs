using Avalonia;

namespace StykkerZip.UI;

internal static class Program
{
    /// --check &lt;part&gt;: prüft diesen Teil gleich beim Start.
    /// --snapshot &lt;png&gt;: nach der Prüfung das Fenster als Bild speichern und beenden (für die Doku).
    public static string? CheckPath { get; private set; }
    public static string? SnapshotPath { get; private set; }
    /// --theme &lt;id&gt;: Thema beim Start (dark, titan).
    public static string? ThemeId { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--check") CheckPath = args[i + 1];
            if (args[i] == "--snapshot") SnapshotPath = args[i + 1];
            if (args[i] == "--theme") ThemeId = args[i + 1];
        }
        if (CheckPath == null && args.Length == 1 && File.Exists(args[0])) CheckPath = args[0];
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Auch der Designer nutzt diese Konfiguration. Schriften kommen vom System.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
