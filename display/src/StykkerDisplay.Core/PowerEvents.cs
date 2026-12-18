using System.Runtime.InteropServices;

namespace StykkerDisplay;

// Meldet ohne Fenster, wenn der Bildschirm wieder angeht oder der PC aus dem Standby kommt (für das Modul in der
// Zentrale, das keine Nachrichtenschleife hat). Danach stellt Windows die Anordnung oft aus seiner Datenbank her und
// schaltet dabei einen abgeschalteten Monitor wieder dazu – das ist kein Wunsch des Benutzers.
// Über powrprof mit DEVICE_NOTIFY_CALLBACK; geht auch bei Modern Standby (dort gibt es kein Resume, aber den
// Bildschirmzustand).
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class PowerEvents : IDisposable
{
    private static readonly Guid ConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    private const uint DEVICE_NOTIFY_CALLBACK = 2;
    private const uint PBT_APMRESUMESUSPEND = 0x7;
    private const uint PBT_APMRESUMEAUTOMATIC = 0x12;
    private const uint PBT_POWERSETTINGCHANGE = 0x8013;

    private readonly Action _woke;
    private readonly Callback _callback;      // gehalten, sonst räumt der GC den Zeiger weg, den Windows aufruft
    private readonly IntPtr _params;
    private IntPtr _display, _resume;
    private int _displayOn = -1;

    public PowerEvents(Action woke, Action<string> log)
    {
        _woke = woke;
        _callback = OnEvent;
        _params = Marshal.AllocHGlobal(Marshal.SizeOf<SubscribeParameters>());
        Marshal.StructureToPtr(new SubscribeParameters
        {
            Callback = Marshal.GetFunctionPointerForDelegate(_callback),
            Context = IntPtr.Zero,
        }, _params, false);

        var guid = ConsoleDisplayState;
        int rc = PowerSettingRegisterNotification(ref guid, DEVICE_NOTIFY_CALLBACK, _params, out _display);
        if (rc != 0) log($"display: no display-state events (error {rc})");
        rc = PowerRegisterSuspendResumeNotification(DEVICE_NOTIFY_CALLBACK, _params, out _resume);
        if (rc != 0) log($"display: no resume events (error {rc})");
    }

    private uint OnEvent(IntPtr context, uint type, IntPtr setting)
    {
        try
        {
            if (type is PBT_APMRESUMEAUTOMATIC or PBT_APMRESUMESUSPEND)
            {
                _woke();
            }
            else if (type == PBT_POWERSETTINGCHANGE && setting != IntPtr.Zero)
            {
                // POWERBROADCAST_SETTING: GUID (16), DataLength (4), Data – hier ein DWORD: 0 aus, 1 an, 2 gedimmt.
                if (Marshal.ReadInt32(setting, 16) < 4) return 0;
                int state = Marshal.ReadInt32(setting, 20);
                bool on = state != 0;
                // Die erste Meldung kommt gleich bei der Anmeldung und nennt nur den jetzigen Zustand.
                int was = Interlocked.Exchange(ref _displayOn, on ? 1 : 0);
                if (on && was == 0) _woke();
            }
        }
        catch
        {
            // Ein Fehler darf nicht in den Aufrufer von Windows zurück.
        }
        return 0;
    }

    public void Dispose()
    {
        if (_display != IntPtr.Zero) { PowerSettingUnregisterNotification(_display); _display = IntPtr.Zero; }
        if (_resume != IntPtr.Zero) { PowerUnregisterSuspendResumeNotification(_resume); _resume = IntPtr.Zero; }
        Marshal.FreeHGlobal(_params);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint Callback(IntPtr context, uint type, IntPtr setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct SubscribeParameters
    {
        public IntPtr Callback;
        public IntPtr Context;
    }

    [DllImport("powrprof.dll")]
    private static extern int PowerSettingRegisterNotification(ref Guid settingGuid, uint flags, IntPtr recipient, out IntPtr handle);

    [DllImport("powrprof.dll")]
    private static extern int PowerSettingUnregisterNotification(IntPtr handle);

    [DllImport("powrprof.dll")]
    private static extern int PowerRegisterSuspendResumeNotification(uint flags, IntPtr recipient, out IntPtr handle);

    [DllImport("powrprof.dll")]
    private static extern int PowerUnregisterSuspendResumeNotification(IntPtr handle);
}
