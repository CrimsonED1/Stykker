namespace StykkerDisplay;

// Ohne Argumente: Tray. Mit Argumenten: einmal schalten und beenden (für Verknüpfungen mit Tastenkürzel).
//   StykkerDisplay --list
//   StykkerDisplay --toggle SAMSUNG | --on SAMSUNG | --off SAMSUNG
//   StykkerDisplay --apply        gemerkten Zustand herstellen
internal static class Program
{
    private const string HubPage = "http://127.0.0.1:17400/hub#display";

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0)
            return RunCommand(args);

        ApplicationConfiguration.Initialize();
        using var mutex = new Mutex(true, Instance.MutexName, out var first);
        if (!first)
        {
            // Läuft Display schon in der Zentrale, nicht ein zweites Mal starten, sondern dorthin zeigen.
            if (Instance.HubHasIt())
            {
                MessageBox.Show("Stykker Display runs in the Stykker hub. The hub opens on its page.", "Stykker Display",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(HubPage) { UseShellExecute = true }); }
                catch (Exception ex) { Log.Write($"open hub: {ex.Message}"); }
            }
            return 0;
        }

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
