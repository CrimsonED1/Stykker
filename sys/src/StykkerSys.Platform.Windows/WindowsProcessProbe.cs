using Stykker.Shared.Gpu;
using Stykker.Shared.Windows;
using StykkerSys.Core;

namespace StykkerSys.Platform.Windows;

// Die Windows-Sonde der Prozessliste: GPU je Prozess über die Leistungsindikatoren (Stykker.Shared) und die
// Programmdatei über den Prozessgriff. Jeder Teil ist verzichtbar – fehlt er, liefert er null und die Liste zeigt „–".
public sealed class WindowsProcessProbe : IProcessProbe
{
    private readonly GpuUtilQuery? _gpuUtil;
    private readonly GpuProcessMemoryQuery? _gpuMem;

    public WindowsProcessProbe()
    {
        _gpuUtil = TryNew(() => new GpuUtilQuery());
        _gpuMem = TryNew(() => new GpuProcessMemoryQuery());
    }

    private static T? TryNew<T>(Func<T> create) where T : class
    {
        try { return create(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    public GpuUtilSample? ReadGpuUtil() => _gpuUtil?.Read();
    public IReadOnlyList<GpuProcRow>? ReadGpuMemory() => _gpuMem?.Read();

    // Die Programmdatei über den Prozessgriff statt über Process.MainModule: das ist deutlich billiger (keine
    // Modulliste) und liefert auch für 32-Bit-Prozesse den Pfad. Verweigert Windows den Griff, gibt es null.
    public string? PathOf(int pid) => OperatingSystem.IsWindows() ? ProcessPath.Of(pid) : null;

    public void Dispose()
    {
        _gpuUtil?.Dispose();
        _gpuMem?.Dispose();
    }
}
