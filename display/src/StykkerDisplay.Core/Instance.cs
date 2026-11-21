using System.Diagnostics;

namespace StykkerDisplay;

// Nie zwei Display gleichzeitig: die App allein und das Modul in der Zentrale halten denselben Mutex
// (docs/plan-hub-module.md, „Nach der Prüfung“, Entscheidungen 1 und 2).
//  - Das Modul in der Zentrale setzt zusätzlich die Marke InHub. Startet dann die App, sieht sie die Marke, startet nicht
//    und zeigt die Zentrale.
//  - Läuft die App schon, wenn die Zentrale lädt, bittet die Zentrale sie über das Ereignis Quit, sich zu beenden, und
//    beendet sie nach 10 s hart (nur Prozesse mit dem Programmnamen StykkerDisplay).
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class Instance
{
    public const string MutexName = @"Local\StykkerDisplay.Tray";
    public const string QuitEventName = @"Local\StykkerDisplay.Quit";
    public const string InHubName = @"Local\StykkerDisplay.InHub";
    public const string ProgramName = "StykkerDisplay";

    public static bool HubHasIt() => EventWaitHandle.TryOpenExisting(InHubName, out var handle) && Dispose(handle);

    private static bool Dispose(IDisposable d) { d.Dispose(); return true; }

    // Für die App: ruft onQuit, wenn die Zentrale sie ablösen will. Das Ereignis lebt so lange wie die App.
    public static EventWaitHandle ListenForQuit(Action onQuit)
    {
        var quit = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
        ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => onQuit(), null, Timeout.Infinite, executeOnlyOnce: true);
        return quit;
    }

    // Für die Zentrale: die laufende App ablösen und dann Mutex und Marke halten, bis Dispose. Gibt zurück, ob eine App
    // beendet wurde (für die Meldung).
    public static Claim TakeOver(Action<string> log)
    {
        bool closedApp = false;
        if (Mutex.TryOpenExisting(MutexName, out var existing))
        {
            existing.Dispose();
            closedApp = true;
            if (EventWaitHandle.TryOpenExisting(QuitEventName, out var quit))
            {
                quit.Set();
                quit.Dispose();
            }
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline && Mutex.TryOpenExisting(MutexName, out var still))
            {
                still.Dispose();
                Thread.Sleep(200);
            }
            foreach (var p in Process.GetProcessesByName(ProgramName))
            {
                using (p)
                {
                    try
                    {
                        if (!p.HasExited) { p.Kill(); log($"display: {ProgramName} ({p.Id}) did not close in time and was ended"); }
                    }
                    catch (Exception ex) { log($"display: could not end {ProgramName} ({p.Id}): {ex.Message}"); }
                }
            }
        }
        return new Claim(closedApp);
    }

    // Mutex und Marke auf einem eigenen Faden: ein Mutex gehört dem Faden, der ihn hält.
    public sealed class Claim : IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        private readonly Thread _thread;
        public bool ClosedApp { get; }

        internal Claim(bool closedApp)
        {
            ClosedApp = closedApp;
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                using var mutex = new Mutex(true, MutexName, out _);
                using var marker = new EventWaitHandle(false, EventResetMode.ManualReset, InHubName);
                ready.Set();
                _release.Wait();
                try { mutex.ReleaseMutex(); } catch (ApplicationException) { /* nicht besessen */ }
            }) { IsBackground = true, Name = "StykkerDisplay.Claim" };
            _thread.Start();
            ready.Wait(TimeSpan.FromSeconds(5));
        }

        public void Dispose()
        {
            _release.Set();
            _thread.Join(TimeSpan.FromSeconds(2));
        }
    }
}
