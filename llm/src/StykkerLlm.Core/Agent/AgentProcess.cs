using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace StykkerLlm.Core;

// Das Ergebnis eines Agent-Laufs als Prozess: Ende, Zeitlimit, Start gescheitert
public sealed record AgentProcessOutcome(int? ExitCode, bool TimedOut, bool StartFailed, string Problem);

// Startet den Agenten als Prozess: Standardeingabe leer (sonst wartet Pi auf eine geerbte offene Eingabe und gibt bis zum
// Zeitlimit nichts aus), stdout nach events.jsonl, stderr nach stderr.log, alles in einem Job-Objekt. Beim Ende (oder beim
// Zeitlimit) beendet der Job alle Nachkommen, auch einen vom Agenten gestarteten „node server.js“, der sonst die Ausgabe offen
// hielte. Es werden nie Prozesse über ihren Namen beendet.
public static class AgentProcess
{
    // Umgebung, die der Agent behält: nur was ein Programm zum Starten braucht. Keine Schlüssel, Tokens oder Proxys.
    private static readonly string[] KeepEnv = { "SYSTEMROOT", "WINDIR", "TEMP", "TMP", "PATH", "PATHEXT", "COMSPEC", "SYSTEMDRIVE",
        "USERPROFILE", "APPDATA", "LOCALAPPDATA", "PROGRAMDATA", "PROGRAMFILES", "PROGRAMFILES(X86)", "HOMEDRIVE", "HOMEPATH", "LANG", "HOME" };

    // onLine bekommt jede Zeile der Ausgabe (für Live-Anzeigen), der Aufrufer zählt selbst
    public static async Task<AgentProcessOutcome> RunAsync(string exe, IReadOnlyList<string> args, string workDir,
        string eventsFile, string stderrFile, TimeSpan timeout, Action<string>? onLine, CancellationToken ct,
        IReadOnlyDictionary<string, string>? extraEnv = null, System.Threading.Channels.ChannelReader<string>? input = null)
    {
        Process? proc = null;
        using var job = OperatingSystem.IsWindows() ? JobObject.Create(0) : null;
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workDir,
                StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false),
            };
            foreach (var k in psi.Environment.Keys.ToList())
                if (!KeepEnv.Contains(k, StringComparer.OrdinalIgnoreCase)) psi.Environment.Remove(k);
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            foreach (var (k, v) in extraEnv ?? new Dictionary<string, string>()) psi.Environment[k] = v;
            foreach (var a in args) psi.ArgumentList.Add(a);
            try { proc = Process.Start(psi); }
            catch (Win32Exception ex) { return new AgentProcessOutcome(null, false, true, ex.Message); }
            if (proc == null) return new AgentProcessOutcome(null, false, true, "did not start");
            job?.Assign(proc);
            try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            if (input == null) proc.StandardInput.Close();   // leere Standardeingabe: EOF sofort

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (input != null) _ = FeedAsync(proc.StandardInput.BaseStream, input, cts.Token);
            cts.CancelAfter(timeout);
            var pumps = Task.WhenAll(
                PumpLines(proc.StandardOutput, eventsFile, onLine),
                PumpRaw(proc.StandardError, stderrFile));
            bool timedOut = false;
            try { await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                timedOut = !ct.IsCancellationRequested;
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            }
            // Nachkommen beenden (der Job schließt; KILL_ON_JOB_CLOSE), danach enden die Ausgabe-Pipes
            job?.Dispose();
            await Task.WhenAny(pumps, Task.Delay(TimeSpan.FromSeconds(15))).ConfigureAwait(false);
            int? code = proc.HasExited ? proc.ExitCode : null;
            return new AgentProcessOutcome(code, timedOut, false, timedOut ? $"timeout after {timeout.TotalMinutes:0} min" : "");
        }
        finally
        {
            if (proc != null)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                try { proc.WaitForExit(3000); } catch { }
                proc.Dispose();
            }
        }
    }

    // Jede Zeile gleich an den Prozess; EOF, wenn keine mehr kommt
    private static async Task FeedAsync(Stream stdin, System.Threading.Channels.ChannelReader<string> lines, CancellationToken ct)
    {
        try
        {
            await using (stdin)
                await foreach (var line in lines.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    await stdin.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), ct).ConfigureAwait(false);
                    await stdin.FlushAsync(ct).ConfigureAwait(false);
                }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }   // der Prozess ist schon zu Ende
    }

    // Zeile für Zeile in die Datei und an onLine. Endet, wenn die Pipe zu ist.
    private static async Task PumpLines(StreamReader reader, string file, Action<string>? onLine)
    {
        await using var fs = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.Read, 65536, useAsync: true);
        await using var w = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = false };
        string? line;
        while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
        {
            await w.WriteLineAsync(line).ConfigureAwait(false);
            await w.FlushAsync().ConfigureAwait(false);
            try { onLine?.Invoke(line); } catch { }
        }
    }

    private static async Task PumpRaw(StreamReader reader, string file)
    {
        await using var fs = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.Read, 65536, useAsync: true);
        await using var w = new StreamWriter(fs, new UTF8Encoding(false));
        var buf = new char[4096];
        int n;
        while ((n = await reader.ReadAsync(buf.AsMemory()).ConfigureAwait(false)) > 0)
        {
            await w.WriteAsync(buf.AsMemory(0, n)).ConfigureAwait(false);
            await w.FlushAsync().ConfigureAwait(false);
        }
    }
}
