namespace StykkerDisplay;

// Ohne Argumente: Tray. Mit Argumenten: einmal schalten und beenden (für Verknüpfungen mit Tastenkürzel).
//   StykkerDisplay --list
//   StykkerDisplay --toggle SAMSUNG | --on SAMSUNG | --off SAMSUNG
//   StykkerDisplay --apply        gemerkten Zustand herstellen
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0)
            return RunCommand(args);

        using var mutex = new Mutex(true, @"Local\StykkerDisplay.Tray", out var first);
        if (!first) return 0;

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp());
        return 0;
    }

    private static int RunCommand(string[] args)
    {
        // WinExe hat keine Konsole; an die des Aufrufers hängen, damit --list etwas zeigt.
        AttachConsole(-1);
        try
        {
            switch (args[0].ToLowerInvariant())
            {
                case "--list":
                    foreach (var m in Displays.List())
                        Console.WriteLine($"{(m.Active ? "on " : "off")}  {m.Name}  {m.Id}");
                    return 0;
                case "--apply":
                    Controller.ApplySaved();
                    return 0;
                case "--on" or "--off" or "--toggle" when args.Length > 1:
                    var query = string.Join(' ', args.Skip(1));
                    var mon = Controller.Find(query);
                    if (mon is null)
                    {
                        Console.Error.WriteLine($"No display matches \"{query}\".");
                        return 2;
                    }
                    var on = args[0].ToLowerInvariant() switch { "--on" => true, "--off" => false, _ => !mon.Active };
                    Controller.Set(mon, on);
                    return 0;
                default:
                    Console.Error.WriteLine("Usage: StykkerDisplay [--list | --apply | --on <name> | --off <name> | --toggle <name>]");
                    return 1;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"command {string.Join(' ', args)}: {ex.Message}");
            Console.Error.WriteLine(ex.Message);
            return 3;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
}
