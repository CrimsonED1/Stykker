namespace StykkerDisplay;

// Nie zwei Display gleichzeitig: die App allein und das Modul in der Zentrale halten denselben Mutex
// (docs/plan-hub-module.md, „Nach der Prüfung“, Entscheidungen 1 und 2).
//  - Das Modul in der Zentrale setzt zusätzlich die Marke InHub. Startet dann die App, sieht sie die Marke, startet nicht
//    und zeigt die Zentrale.
//  - Läuft die App schon, wenn die Zentrale lädt, bittet die Zentrale sie über das Ereignis Quit, sich zu beenden, und
//    wartet bis zu 10 s. Beendet wird nichts: Display hat keinen Port, und nach dem Programmnamen beenden wir nie.
//    Hängt die App, steht es im Log; dann schalten beide, bis sie endet.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class Instance
{
    public const string MutexName = @"Local\StykkerDisplay.Tray";
    public const string QuitEventName = @"Local\StykkerDisplay.Quit";
    public const string InHubName = @"Local\StykkerDisplay.InHub";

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
    // closeApp: false lässt eine laufende App in Ruhe (Probeläufe, --no-takeover).
    public static Claim TakeOver(Action<string> log, bool closeApp = true)
    {
        // Die Marke zuerst: eine App, die gerade startet, sieht sie und bleibt weg, statt mit abgelöst zu werden.
        var marker = new EventWaitHandle(false, EventResetMode.ManualReset, InHubName);
        bool closedApp = false;
        if (closeApp && Mutex.TryOpenExisting(MutexName, out var existing))
        {
            existing.Dispose();
            closedApp = true;
            if (EventWaitHandle.TryOpenExisting(QuitEventName, out var quit))
            {
                quit.Set();
                quit.Dispose();
            }
            var deadline = DateTime.UtcNow.AddSeconds(10);
            bool gone = false;
            while (!gone && DateTime.UtcNow < deadline)
            {
                if (Mutex.TryOpenExisting(MutexName, out var still)) { still.Dispose(); Thread.Sleep(200); }
                else gone = true;
            }
            if (!gone) log("display: the Stykker Display app did not close within 10 s");
        }
        return new Claim(closedApp, marker);
    }

    // Mutex und Marke auf einem eigenen Faden: ein Mutex gehört dem Faden, der ihn hält.
    public sealed class Claim : IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        private readonly Thread _thread;
        public bool ClosedApp { get; }

        private readonly EventWaitHandle _marker;

        internal Claim(bool closedApp, EventWaitHandle marker)
        {
            ClosedApp = closedApp;
            _marker = marker;
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                using var mutex = new Mutex(true, MutexName, out _);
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
            _marker.Dispose();
        }
    }
}
