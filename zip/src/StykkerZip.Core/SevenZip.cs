using System.Diagnostics;
using System.Text;

namespace StykkerZip.Core;

/// Findet und startet 7-Zip (Windows: 7z.exe, Linux: 7z, 7zz oder 7za im PATH).
public static class SevenZip
{
    public static string? Find()
    {
        var candidates = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var env in new[] { "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432" })
                if (Environment.GetEnvironmentVariable(env) is { Length: > 0 } pf)
                    candidates.Add(Path.Combine(pf, "7-Zip", "7z.exe"));
        }
        var names = OperatingSystem.IsWindows() ? new[] { "7z.exe", "7zz.exe", "7za.exe" } : new[] { "7z", "7zz", "7za" };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var n in names) candidates.Add(Path.Combine(dir, n));
        return candidates.FirstOrDefault(File.Exists);
    }

    public static async Task<string> RunAsync(string exe, IEnumerable<string> args, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("-sccUTF-8");
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("7-Zip did not start.");
        var o = p.StandardOutput.ReadToEndAsync(ct);
        var e = p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        return await o + await e;
    }
}
