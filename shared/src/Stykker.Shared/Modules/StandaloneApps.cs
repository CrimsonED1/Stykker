using System.Diagnostics;
using System.Runtime.Versioning;
using Stykker.Shared.Windows;

namespace Stykker.Shared.Modules;

// Die eigenständigen Apps neben ihren Modulen (docs/plan-hub-module.md, Entscheidungen 1 und 2):
//  - Lädt die Zentrale ein Modul, löst sie die laufende App ab: Sie setzt das Ereignis "Local\Stykker.Quit.<id>", auf das
//    Server und Fenster der App hören (ListenForQuit), und wartet bis zu 10 s, bis die App weg und ihr Port frei ist.
//    Hält dann noch ein Prozess den Port, wird genau dieser beendet (PortOwner) – nie Prozesse nach ihrem Namen.
//  - Solange die Zentrale das Modul hat, steht eine Marke "Local\Stykker.InHub.<id>". Startet dann die App, sieht sie die
//    Marke, startet nicht und öffnet die Zentrale.
public static class StandaloneApps
{
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(10);

    public static string MarkerName(string moduleId) => $@"Local\Stykker.InHub.{moduleId}";
    public static string QuitName(string moduleId) => $@"Local\Stykker.Quit.{moduleId}";

    // Für das Modul in der Zentrale: erst die Marke (eine App, die gerade startet, sieht sie und bleibt weg), dann die
    // laufende App ablösen. Hat schon eine andere Zentrale das Modul (ein Probelauf neben der echten), bleibt alles,
    // wie es ist: ihr Port gehört dann jener Zentrale. Die Marke gilt, bis das Ergebnis freigegeben wird.
    [SupportedOSPlatform("windows")]
    public static IDisposable TakeOver(string moduleId, IReadOnlyList<int> ports, bool closeApp, Action<string> log, out bool closed)
    {
        bool otherHub = InHub(moduleId);
        var marker = MarkInHub(moduleId);
        closed = false;
        if (otherHub) log($"{moduleId}: another hub already has this module; nothing is taken over");
        else if (closeApp) closed = Close(moduleId, ports, log);
        return marker;
    }

    // Für die Zentrale: true, wenn eine App lief (und beendet wurde oder werden sollte).
    [SupportedOSPlatform("windows")]
    public static bool Close(string moduleId, IReadOnlyList<int> ports, Action<string> log)
    {
        bool asked = false;
        if (EventWaitHandle.TryOpenExisting(QuitName(moduleId), out var quit))
        {
            using (quit) quit.Set();
            asked = true;
        }
        var holders = ports.Select(PortOwner.Of).Where(pid => pid > 0 && pid != Environment.ProcessId).Distinct().ToList();
        if (!asked && holders.Count == 0) return false;

        // Ein älterer Stand ohne Ereignis: wenigstens das Fenster höflich schließen
        if (!asked)
            foreach (var pid in holders) Try(pid, p => p.CloseMainWindow());

        var deadline = DateTime.UtcNow + Grace;
        while (DateTime.UtcNow < deadline && (QuitListening(moduleId) || ports.Any(p => Held(p)))) Thread.Sleep(200);

        foreach (var port in ports)
        {
            int pid = PortOwner.Of(port);
            if (pid <= 0 || pid == Environment.ProcessId) continue;
            Try(pid, p =>
            {
                p.Kill(entireProcessTree: false);
                // Kill kehrt sofort zurück; erst nach dem Ende sind Mutex und Port des Prozesses frei.
                p.WaitForExit(5000);
                log($"{moduleId}: {p.ProcessName} ({pid}) held port {port} and did not close in time; it was ended");
            }, log);
        }
        if (QuitListening(moduleId)) log($"{moduleId}: a window of the app did not close in time");
        return true;
    }

    [SupportedOSPlatform("windows")]
    private static bool Held(int port)
    {
        int pid = PortOwner.Of(port);
        return pid > 0 && pid != Environment.ProcessId;
    }

    [SupportedOSPlatform("windows")]
    private static bool QuitListening(string moduleId)
    {
        if (!EventWaitHandle.TryOpenExisting(QuitName(moduleId), out var handle)) return false;
        handle.Dispose();
        return true;
    }

    private static void Try(int pid, Action<Process> action, Action<string>? log = null)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (!p.HasExited) action(p);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            log?.Invoke($"could not end {pid}: {ex.Message}");
        }
    }

    // Für die App (Server und Fenster): ruft onQuit, wenn die Zentrale sie ablösen will. Das Ereignis lebt so lange wie
    // das zurückgegebene Objekt – solange es lebt, wartet die Zentrale.
    [SupportedOSPlatform("windows")]
    public static IDisposable ListenForQuit(string moduleId, Action onQuit) => new QuitListener(moduleId, onQuit);

    [SupportedOSPlatform("windows")]
    private sealed class QuitListener : IDisposable
    {
        private readonly EventWaitHandle _quit;
        private readonly RegisteredWaitHandle _wait;

        public QuitListener(string moduleId, Action onQuit)
        {
            _quit = new EventWaitHandle(false, EventResetMode.ManualReset, QuitName(moduleId));
            _wait = ThreadPool.RegisterWaitForSingleObject(_quit, (_, _) => onQuit(), null, Timeout.Infinite, executeOnlyOnce: true);
        }

        public void Dispose()
        {
            _wait.Unregister(null);
            _quit.Dispose();
        }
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
