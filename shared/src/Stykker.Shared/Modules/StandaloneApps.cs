using System.Diagnostics;
using System.Runtime.Versioning;

namespace Stykker.Shared.Modules;

// Die eigenständigen Apps neben ihren Modulen (docs/plan-hub-module.md, Entscheidungen 1 und 2):
//  - Lädt die Zentrale ein Modul, beendet sie die laufende App: erst höflich (Fenster schließen), nach 10 s hart. Nur
//    Prozesse mit genau den genannten Programmnamen.
//  - Solange die Zentrale das Modul hat, steht eine Marke "Local\Stykker.InHub.<id>". Startet dann die App, sieht sie die
//    Marke, startet nicht und öffnet die Zentrale.
public static class StandaloneApps
{
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(10);

    public static string MarkerName(string moduleId) => $@"Local\Stykker.InHub.{moduleId}";

    // true, wenn mindestens ein Prozess lief (und beendet wurde oder werden sollte).
    public static bool Close(IEnumerable<string> programNames, Action<string> log)
    {
        var running = programNames.SelectMany(Process.GetProcessesByName)
            .Where(p => p.Id != Environment.ProcessId).ToList();
        if (running.Count == 0) return false;

        foreach (var p in running)
        {
            try { p.CloseMainWindow(); } catch (InvalidOperationException) { /* schon weg */ }
        }
        var deadline = DateTime.UtcNow + Grace;
        foreach (var p in running)
        {
            using (p)
            {
                try
                {
                    var left = deadline - DateTime.UtcNow;
                    if (left > TimeSpan.Zero && p.WaitForExit(left)) continue;
                    if (!p.HasExited)
                    {
                        p.Kill(entireProcessTree: false);
                        // Kill kehrt sofort zurück; erst nach dem Ende sind Mutex und Port des Prozesses frei.
                        p.WaitForExit(5000);
                        log($"{p.ProcessName} ({p.Id}) did not close in time and was ended");
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    log($"could not end {p.Id}: {ex.Message}");
                }
            }
        }
        return true;
    }

    // Für die Zentrale: die Marke setzen, solange das Modul läuft.
    [SupportedOSPlatform("windows")]
    public static IDisposable MarkInHub(string moduleId) =>
        new EventWaitHandle(false, EventResetMode.ManualReset, MarkerName(moduleId));

    // Für die App: hat die Zentrale das Modul?
    public static bool InHub(string moduleId)
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (!EventWaitHandle.TryOpenExisting(MarkerName(moduleId), out var handle)) return false;
        handle.Dispose();
        return true;
    }
}
