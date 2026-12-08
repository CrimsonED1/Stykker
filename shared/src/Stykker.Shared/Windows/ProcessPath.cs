using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Stykker.Shared.Windows;

// Die Programmdatei eines Prozesses über den Prozessgriff (QueryFullProcessImageNameW mit
// PROCESS_QUERY_LIMITED_INFORMATION) statt über Process.MainModule. MainModule liest die ganze Modulliste und wirft für
// jeden fremden Prozess: bei 150 Prozessen dauert das unter Last Sekunden, der Griff nur Millisekunden. Verweigert Windows
// den Griff oder gibt es den Prozess nicht mehr, kommt null.
[SupportedOSPlatform("windows")]
public static class ProcessPath
{
    public static string? Of(int pid)
    {
        IntPtr handle = OpenProcess(QueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return null;
        try { return OfHandle(handle); }
        finally { CloseHandle(handle); }
    }

    // Für einen Griff, den der Aufrufer schon offen hat (er braucht mindestens PROCESS_QUERY_LIMITED_INFORMATION) und
    // selbst schließt.
    public static string? OfHandle(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return null;
        var buffer = new StringBuilder(1024);
        int size = buffer.Capacity;
        return QueryFullProcessImageNameW(handle, 0, buffer, ref size) ? buffer.ToString(0, size) : null;
    }

    private const uint QueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref int size);
}
