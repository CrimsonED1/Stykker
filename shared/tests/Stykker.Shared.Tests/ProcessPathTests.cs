using System.Diagnostics;
using Stykker.Shared.Windows;

namespace Stykker.Shared.Tests;

// Die Programmdatei über den Prozessgriff (ProcessPath): nur unter Windows.
public class ProcessPathTests
{
    [Fact]
    public void The_own_process_has_its_program_file()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var self = Process.GetCurrentProcess();
        string? path = ProcessPath.Of(self.Id);
        Assert.NotNull(path);
        Assert.Equal(self.MainModule!.FileName, path, ignoreCase: true);
    }

    [Fact]
    public void An_open_handle_gives_the_same_path()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var self = Process.GetCurrentProcess();
        Assert.Equal(ProcessPath.Of(self.Id), ProcessPath.OfHandle(self.Handle));
        Assert.Null(ProcessPath.OfHandle(IntPtr.Zero));
    }

    [Fact]
    public void A_process_that_is_gone_has_none()
    {
        if (!OperatingSystem.IsWindows()) return;
        // Prozesskennungen sind Vielfache von 4: eine ungerade gibt es nie
        Assert.Null(ProcessPath.Of(3));
    }
}
