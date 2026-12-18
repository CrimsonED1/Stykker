using System.Diagnostics;
using System.Runtime.InteropServices;

namespace StykkerLlm.Core;

// Windows-Job-Objekt: Speichergrenze je Prozess und "alle beenden, wenn der Job geschlossen wird"
internal sealed class JobObject : IDisposable
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr attr, string? name);
    [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr job, int cls, ref ExtendedLimits info, int size);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong a, b, c, d, e, f; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic; public IoCounters Io; public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    private IntPtr _h;
    private JobObject(IntPtr h) { _h = h; }

    // memoryLimit 0 = ohne Speichergrenze (Agenten-Läufe), sonst je Prozess begrenzt
    public static JobObject? Create(long memoryLimit)
    {
        try
        {
            var h = CreateJobObject(IntPtr.Zero, null);
            if (h == IntPtr.Zero) return null;
            var info = new ExtendedLimits();
            info.Basic.LimitFlags = 0x2000 | (memoryLimit > 0 ? 0x100u : 0u);   // KILL_ON_JOB_CLOSE | PROCESS_MEMORY
            info.ProcessMemoryLimit = (UIntPtr)(ulong)Math.Max(0, memoryLimit);
            SetInformationJobObject(h, 9, ref info, Marshal.SizeOf<ExtendedLimits>());   // JobObjectExtendedLimitInformation
            return new JobObject(h);
        }
        catch { return null; }
    }

    public void Assign(Process p) { try { AssignProcessToJobObject(_h, p.Handle); } catch { } }

    public void Dispose()
    {
        if (_h != IntPtr.Zero) { CloseHandle(_h); _h = IntPtr.Zero; }
    }
}
