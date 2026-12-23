using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Stykker.Shared.Windows;

// Randlose Fenster (Photino: SetChromeless, also WS_POPUP ohne Rahmen) maximiert Windows auf den ganzen Bildschirm, die
// Taskleiste verschwindet dahinter. Attach hängt sich vor das Fenster und begrenzt das maximierte Fenster auf den
// Arbeitsbereich des Bildschirms, auf dem es liegt. Alle Werte sind Pixel dieses Bildschirms, die Skalierung spielt also
// keine Rolle.
//
// Nicht über WM_GETMINMAXINFO: Windows rechnet die Angaben dort vom Hauptbildschirm um, und auf einem zweiten, größeren
// Bildschirm kommt etwas anderes heraus. WM_WINDOWPOSCHANGING nennt dagegen den endgültigen Platz.
public static class TaskbarSpace
{
    public readonly record struct Area(int Left, int Top, int Right, int Bottom)
    {
        public bool Contains(Area other) => Left <= other.Left && Top <= other.Top && Right >= other.Right && Bottom >= other.Bottom;
    }

    [Flags]
    public enum Edges { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

    // Der Platz des maximierten Fensters. Eine automatisch ausgeblendete Taskleiste zählt nicht zum Arbeitsbereich; an ihrer
    // Kante bleiben 2 Pixel frei, sonst klappt sie über einem Fenster in voller Größe nicht mehr aus.
    public static Area Maximized(Area monitor, Area work, Edges hiddenBars)
    {
        const int gap = 2;
        return new Area(
            hiddenBars.HasFlag(Edges.Left) ? Math.Max(work.Left, monitor.Left + gap) : work.Left,
            hiddenBars.HasFlag(Edges.Top) ? Math.Max(work.Top, monitor.Top + gap) : work.Top,
            hiddenBars.HasFlag(Edges.Right) ? Math.Min(work.Right, monitor.Right - gap) : work.Right,
            hiddenBars.HasFlag(Edges.Bottom) ? Math.Min(work.Bottom, monitor.Bottom - gap) : work.Bottom);
    }

    // Auf dem Thread des Fensters aufrufen, sobald es ein Handle hat.
    [SupportedOSPlatform("windows")]
    public static bool Attach(IntPtr window) => window != IntPtr.Zero && SetWindowSubclass(window, Hook, 1, 0);

    private const int WmDestroy = 0x0002, WmSettingChange = 0x001A, WmWindowPosChanging = 0x0046, WmDisplayChange = 0x007E;
    private const int SpiSetWorkArea = 0x002F;
    private const uint SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010;
    private const uint MonitorDefaultToNearest = 2, AbmGetAutoHideBarEx = 0x0000000B;

    private static readonly SubclassProc Hook = OnMessage;   // festhalten: Windows ruft den Zeiger, solange das Fenster lebt

    private static IntPtr OnMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, nuint id, nuint data)
    {
        if (message == WmDestroy) RemoveWindowSubclass(window, Hook, id);
        var result = DefSubclassProc(window, message, wParam, lParam);
        if (message == WmWindowPosChanging) Limit(window, lParam);
        // Taskleiste verschoben, ein- oder ausgeblendet, Auflösung geändert: ein maximiertes Fenster passt sich an
        else if (message == WmDisplayChange || (message == WmSettingChange && wParam == SpiSetWorkArea)) Refit(window);
        return result;
    }

    private static void Limit(IntPtr window, IntPtr lParam)
    {
        if (!IsZoomed(window)) return;
        var pos = Marshal.PtrToStructure<WindowPos>(lParam);
        if ((pos.Flags & (SwpNoSize | SwpNoMove)) != 0) return;
        var target = new Area(pos.X, pos.Y, pos.X + pos.Cx, pos.Y + pos.Cy);
        // Nur wer den ganzen Bildschirm will, wird begrenzt; beim Wiederherstellen ist das Ziel schon das kleine Fenster
        if (Find(target) is not { } place || !target.Contains(place.Monitor)) return;
        (pos.X, pos.Y, pos.Cx, pos.Cy) = (place.Window.Left, place.Window.Top, place.Window.Right - place.Window.Left, place.Window.Bottom - place.Window.Top);
        Marshal.StructureToPtr(pos, lParam, false);
    }

    private static void Refit(IntPtr window)
    {
        if (!IsZoomed(window) || IsIconic(window) || !GetWindowRect(window, out var now) || Find(now) is not { } place || place.Window == now) return;
        var a = place.Window;
        SetWindowPos(window, IntPtr.Zero, a.Left, a.Top, a.Right - a.Left, a.Bottom - a.Top, SwpNoZOrder | SwpNoActivate);
    }

    private static (Area Monitor, Area Window)? Find(Area target)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromRect(target, MonitorDefaultToNearest), ref info)) return null;
        var hidden = Edges.None;
        foreach (var (edge, flag) in new[] { (0u, Edges.Left), (1u, Edges.Top), (2u, Edges.Right), (3u, Edges.Bottom) })
        {
            var bar = new AppBarData { Size = Marshal.SizeOf<AppBarData>(), Edge = edge, Rect = info.Monitor };
            if (SHAppBarMessage(AbmGetAutoHideBarEx, ref bar) != 0) hidden |= flag;
        }
        return (info.Monitor, Maximized(info.Monitor, info.Work, hidden));
    }

    private delegate IntPtr SubclassProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, nuint id, nuint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos { public IntPtr Window, After; public int X, Y, Cx, Cy; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Area Monitor, Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData { public int Size; public IntPtr Window; public uint Callback, Edge; public Area Rect; public IntPtr Param; }

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr window, SubclassProc proc, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr window, SubclassProc proc, nuint id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out Area rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(in Area rect, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("shell32.dll")]
    private static extern nuint SHAppBarMessage(uint message, ref AppBarData data);
}
