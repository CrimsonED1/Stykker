using System.Text.Json;
using System.Threading.Channels;

namespace StykkerLlm.Core;

// Ein Modell, das zwischen den Aufträgen geladen bleibt
public sealed class MediaLoaded
{
    public required string ModelId { get; init; }
    public required string ModelName { get; init; }
    public bool Ready { get; internal set; }   // false = lädt noch
    public DateTime LastUsed { get; internal set; } = DateTime.Now;

    public bool ByQueue { get; internal set; } // nur für die Warteschlange geladen: danach wieder entladen
    internal bool Leaving;                     // wird gerade entladen, nimmt nichts mehr an
    internal string BusyFile = "", Error = "";
    internal readonly Channel<string> Jobs = Channel.CreateUnbounded<string>();
    internal readonly CancellationTokenSource Cts = new();
    internal Action<string>? OnLine;           // der Auftrag, der gerade rechnet
    internal TaskCompletionSource<AgentProcessOutcome>? Job;
    internal Task Task = Task.CompletedTask;
}

// Laden, beliebig viele Aufträge, entladen: das Python des Modells läuft weiter und bekommt jeden Auftrag als Zeile (media_run.py --keep).
// Höchstens ein Modell zugleich, die Karte fasst nicht mehr.
public sealed partial class MediaStudio
{
    // Führt das Python eines Modells aus, das geladen bleibt; endet, wenn ct abbricht. Tests setzen hier einen Ersatz ein.
    internal delegate Task<AgentProcessOutcome> Keeper(MediaModel model, string script, string dir, ChannelReader<string> jobs, Action<string> onLine, CancellationToken ct);

    internal Keeper Keep { get; init; } = KeepPythonAsync;
    internal TimeSpan KeepTime { get; init; } = TimeSpan.FromMinutes(KeepMinutes);
    internal TimeSpan KeepCheck { get; init; } = TimeSpan.FromSeconds(10);
    internal TimeSpan StopGrace { get; init; } = TimeSpan.FromSeconds(20);
    public const int KeepMinutes = 15;

    private const string KeepBusyText = "StykkerLLM loaded";
    private MediaLoaded? _loaded;
    private (string ModelId, string Text) _loadError = ("", "");

    public MediaLoaded? Loaded { get { lock (_gate) return _loaded; } }
    // Warum das Laden zuletzt scheiterte oder das geladene Modell endete; leer, wenn alles gut ging
    public string LoadError(string modelId) { lock (_gate) return _loadError.ModelId == modelId ? _loadError.Text : ""; }

    private string KeepDir => Path.Combine(_root, "loaded");
    private string KeepNote => Path.Combine(_root, "loaded.json");   // welche Hinweisdatei zu löschen ist, falls der Server abstürzt

    public (bool Ok, string Message) Load(string modelId, bool ignoreMemory)
    {
        lock (_gate)
        {
            if (_live != null) return (false, Strings.MediaBusy);
            if (_models.FirstOrDefault(x => x.Id == modelId) is not { } m) return (false, Strings.MediaGone);
            if (_loaded is { Leaving: false } same && same.ModelId == modelId) { same.ByQueue = false; return (true, ""); }
            if (!MediaFamily.CanKeep(m.Family)) return (false, Strings.MediaCannotKeep);
            if ((m.Problem() ?? CheckCard(m, ignoreMemory)) is { } problem) return (false, problem);
            LoadLocked(m);
        }
        Changed?.Invoke();
        return (true, "");
    }

    private MediaLoaded LoadLocked(MediaModel m)
    {
        _loadError = ("", "");
        var k = _loaded = new MediaLoaded { ModelId = m.Id, ModelName = m.Name };
        k.Task = Task.Run(() => KeepAsync(m, k));
        return k;
    }

    // Fehlt zum Laden nur Speicher? Dann lohnt „Start anyway“
    public bool OnlyMemoryMissingToLoad(string modelId)
    {
        lock (_gate)
            return _live == null && _models.FirstOrDefault(x => x.Id == modelId) is { } m && m.Problem() == null
                && CheckCard(m, false) != null && CheckCard(m, true) == null;
    }

    // false: nichts geladen, oder es rechnet gerade (dann zuerst Stop)
    public bool Unload()
    {
        MediaLoaded k;
        lock (_gate)
        {
            if (_loaded is not { } loaded || _live != null) return false;
            k = loaded;
            k.Leaving = true;
        }
        k.Cts.Cancel();
        Changed?.Invoke();
        return true;
    }

    // Wartet, bis die Karte wieder frei ist
    public async Task<bool> UnloadAsync(TimeSpan max)
    {
        var k = Loaded;
        if (k == null || !Unload()) return false;
        return await Task.WhenAny(k.Task, Task.Delay(max)).ConfigureAwait(false) == k.Task;
    }

    private async Task KeepAsync(MediaModel m, MediaLoaded k)
    {
        AgentProcessOutcome? outcome = null;
        var busyFile = m.BusyFiles().FirstOrDefault();
        try
        {
            if (Directory.Exists(KeepDir)) Directory.Delete(KeepDir, recursive: true);
            Directory.CreateDirectory(KeepDir);
            if (busyFile != null)
            {
                // Zuerst merken, dann anlegen, wie bei einem einzelnen Auftrag
                MediaJson.Write(KeepNote, busyFile);
                await using var mark = new StreamWriter(new FileStream(busyFile, FileMode.CreateNew));
                await mark.WriteAsync(KeepBusyText).ConfigureAwait(false);
                k.BusyFile = busyFile;
            }
            await File.WriteAllTextAsync(Path.Combine(KeepDir, "load.json"), JsonSerializer.Serialize(new { model = m }, MediaJson.Options)).ConfigureAwait(false);
            var script = Path.Combine(KeepDir, "media_run.py");
            await File.WriteAllTextAsync(script, Script()).ConfigureAwait(false);
            AppLog.Write($"media model loading: {m.Name}");
            _ = WatchAsync(m, k);
            outcome = await Keep(m, script, KeepDir, k.Jobs.Reader, line => OnKeepLine(k, line), k.Cts.Token).ConfigureAwait(false);
            if (!k.Cts.IsCancellationRequested) k.Error = outcome.Problem.Length > 0 ? outcome.Problem : k.Error.Length > 0 ? k.Error : Strings.MediaKeepEnded(outcome.ExitCode);
        }
        catch (Exception ex)
        {
            k.Error = ex is IOException && busyFile != null && k.BusyFile.Length == 0 && File.Exists(busyFile) ? Strings.MediaOtherProgram(busyFile) : ex.Message;
        }
        finally
        {
            ReleaseKeepBusy();
            TaskCompletionSource<AgentProcessOutcome>? job;
            lock (_gate)
            {
                k.Leaving = true;
                job = k.Job;
                if (_loaded == k) _loaded = null;
                _loadError = (k.ModelId, k.Error);
            }
            k.Jobs.Writer.TryComplete();
            job?.TrySetResult(new AgentProcessOutcome(outcome?.ExitCode, false, false, k.Error));
            AppLog.Write($"media model unloaded: {m.Name} {k.Error}");
            Changed?.Invoke();
            Pump();
        }
    }

    // Nach einer Pause von selbst entladen, und sofort, wenn ein anderes Programm die Karte anmeldet
    private async Task WatchAsync(MediaModel m, MediaLoaded k)
    {
        while (!k.Cts.IsCancellationRequested && Loaded == k)
        {
            await Task.Delay(KeepCheck).ConfigureAwait(false);
            bool idle;
            lock (_gate) idle = _loaded == k && k.Ready && _live == null;
            if (idle && (DateTime.Now - k.LastUsed > KeepTime || OtherBusyFile(m, k) != null)) Unload();
        }
    }

    private static string? OtherBusyFile(MediaModel m, MediaLoaded k) =>
        m.BusyFiles().FirstOrDefault(f => !string.Equals(f, k.BusyFile, StringComparison.OrdinalIgnoreCase) && File.Exists(f));

    private void OnKeepLine(MediaLoaded k, string line)
    {
        if (!line.StartsWith('{')) return;
        Action<string>? onLine;
        TaskCompletionSource<AgentProcessOutcome>? job;
        lock (_gate) (onLine, job) = (k.OnLine, k.Job);
        onLine?.Invoke(line);
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var error = J.Str(root, "error");
            if (root.TryGetProperty("done", out _)) job?.TrySetResult(new AgentProcessOutcome(error == null ? 0 : 1, false, false, ""));
            else if (error != null) k.Error = error;   // beim Laden: danach endet das Programm
            else if (root.TryGetProperty("loaded", out _))
            {
                (k.Ready, k.LastUsed) = (true, DateTime.Now);
                Changed?.Invoke();
            }
        }
        catch (JsonException) { }
    }

    // Ein Auftrag an das geladene Modell. Stop beendet nur den Auftrag; reagiert das Modell nicht, wird es entladen.
    private async Task<AgentProcessOutcome> RunLoadedAsync(MediaLoaded k, string dir, TimeSpan timeout, Action<string> onLine, CancellationToken ct)
    {
        var job = new TaskCompletionSource<AgentProcessOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (k.Leaving) return new AgentProcessOutcome(null, false, false, k.Error.Length > 0 ? k.Error : Strings.MediaUnloading);
            (k.OnLine, k.Job) = (onLine, job);
        }
        using var over = new CancellationTokenSource();
        try
        {
            using var registration = ct.Register(() => stop.TrySetResult());
            k.Jobs.Writer.TryWrite(Path.Combine(dir, "job.json"));
            var first = await Task.WhenAny(job.Task, stop.Task, Task.Delay(timeout, over.Token)).ConfigureAwait(false);
            if (first == job.Task) return await job.Task.ConfigureAwait(false);
            // Nur für die Liste geladen, und der nächste braucht es nicht: gleich beenden statt auf das Ende eines Schritts zu warten
            bool needed;
            lock (_gate) needed = !k.ByQueue || _queue.Count > 0 && _queue[0].Request.ModelId == k.ModelId;
            if (first == stop.Task && needed)
            {
                await File.WriteAllTextAsync(Path.Combine(dir, "stop"), "").ConfigureAwait(false);
                if (await Task.WhenAny(job.Task, Task.Delay(StopGrace, over.Token)).ConfigureAwait(false) == job.Task) return await job.Task.ConfigureAwait(false);
            }
            lock (_gate) k.Leaving = true;
            k.Cts.Cancel();
            await Task.WhenAny(k.Task, Task.Delay(TimeSpan.FromSeconds(20), over.Token)).ConfigureAwait(false);
            bool late = first != stop.Task;
            return new AgentProcessOutcome(null, late, false, late ? $"timeout after {timeout.TotalMinutes:0} min" : "");
        }
        finally
        {
            over.Cancel();
            lock (_gate) (k.OnLine, k.Job, k.LastUsed) = (null, null, DateTime.Now);
        }
    }

    // Auch beim Start des Servers, falls er zuletzt mit geladenem Modell abgestürzt ist
    private void ReleaseKeepBusy()
    {
        try
        {
            if (!File.Exists(KeepNote)) return;
            var busy = JsonSerializer.Deserialize<string>(File.ReadAllText(KeepNote), MediaJson.Options) ?? "";
            if (File.Exists(busy) && File.ReadAllText(busy) == KeepBusyText) File.Delete(busy);
            File.Delete(KeepNote);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { AppLog.Write($"busy file not deleted: {ex.Message}"); }
    }

    private static Task<AgentProcessOutcome> KeepPythonAsync(MediaModel m, string script, string dir, ChannelReader<string> jobs, Action<string> onLine, CancellationToken ct) =>
        AgentProcess.RunAsync(m.Python, new[] { "-u", script, "--model", m.Name, "--keep", Path.Combine(dir, "load.json") }, dir,
            Path.Combine(dir, "output.log"), Path.Combine(dir, "error.log"), Timeout.InfiniteTimeSpan, onLine, ct, ModelEnv, jobs);
}
