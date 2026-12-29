using System.Text.Json;
using System.Text.RegularExpressions;

namespace StykkerLlm.Core;

// Der Auftrag, der gerade rechnet
public sealed class MediaLive
{
    public required MediaResult Result { get; init; }
    public string Stage { get; set; } = "";   // starting | loading | generating
    public int? Percent { get; set; }         // nur bei Modellen, die ihre Schritte melden
    internal CancellationTokenSource Cts { get; } = new();
}

// Ton- und Videomodelle: gespeicherte Modelle, ein Auftrag nach dem anderen (die Karte fasst nur einen) und die Ergebnisse.
// Alles liegt im Datenordner: media-models.json, media\<Id>\ und media\uploads\ (Bilder und Stimmproben, bis der Auftrag sie nimmt).
public sealed partial class MediaStudio
{
    public const long MaxUploadBytes = 30 * 1024 * 1024;
    public const int MaxText = 4000;
    // Präfix der Auswahlwerte auf der Prompt-Seite (wie PromptTargets.ViaPrefix)
    public const string TargetPrefix = "media:";

    public static ActionRequest RunAction(MediaRequest q) => WithJson("media.run", q);
    public static ActionRequest SaveAction(MediaModel m) => WithJson("media.save", m);
    private static ActionRequest WithJson<T>(string action, T value) =>
        new() { Action = action, Values = { ["json"] = JsonSerializer.Serialize(value, MediaJson.Options) } };

    // Führt das Python eines Modells aus; Tests setzen hier einen Ersatz ein
    internal delegate Task<AgentProcessOutcome> Runner(MediaModel model, string script, string dir, TimeSpan timeout, Action<string> onLine, CancellationToken ct);

    private readonly string _root, _modelsFile;
    private readonly Func<(double? Vram, double? Ram)> _free;
    private readonly Runner _run;
    private readonly object _gate = new();
    private readonly List<MediaModel> _models;
    private readonly List<MediaResult> _results;   // neueste zuerst
    private MediaLive? _live;

    // Kommt aus Hintergrundthreads
    public event Action? Changed;

    public MediaStudio(AppPaths paths, Func<(double? Vram, double? Ram)> free) : this(paths, free, RunPythonAsync) { }

    internal MediaStudio(AppPaths paths, Func<(double? Vram, double? Ram)> free, Runner run)
    {
        _root = Path.Combine(paths.Root, "media");
        _modelsFile = Path.Combine(paths.Root, "media-models.json");
        _free = free;
        _run = run;
        _models = LoadModels();
        _results = LoadResults();
    }

    public MediaLive? Current { get { lock (_gate) return _live; } }
    public bool Running => Current != null;
    public bool Finding { get; private set; }
    public IReadOnlyList<MediaModel> Models { get { lock (_gate) return _models.ToArray(); } }
    public IReadOnlyList<MediaResult> Results { get { lock (_gate) return _results.ToArray(); } }

    // ── Gespeicherte Modelle ──

    private List<MediaModel> LoadModels()
    {
        try
        {
            if (File.Exists(_modelsFile)) return JsonSerializer.Deserialize<List<MediaModel>>(File.ReadAllText(_modelsFile), MediaJson.Options) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Unlesbare Liste zur Seite legen statt sie beim nächsten Speichern zu überschreiben
            AppLog.Write($"media-models.json: {ex.Message}");
            try { File.Copy(_modelsFile, _modelsFile + ".broken", overwrite: true); } catch { }
        }
        return new();
    }

    public void SaveModel(MediaModel model)
    {
        lock (_gate)
        {
            int i = _models.FindIndex(m => m.Id == model.Id);
            if (i < 0) _models.Add(model); else _models[i] = model;
            MediaJson.Write(_modelsFile, _models);
        }
        Changed?.Invoke();
    }

    // Vergisst nur den Eintrag; die Dateien des Modells bleiben liegen
    public bool RemoveModel(string id)
    {
        lock (_gate)
        {
            if (_models.RemoveAll(m => m.Id == id) == 0) return false;
            MediaJson.Write(_modelsFile, _models);
        }
        Changed?.Invoke();
        return true;
    }

    // Sucht auf der Platte und speichert, was neu ist. Vorhandene Einträge bleiben, wie der Nutzer sie eingestellt hat.
    public async Task<int> FindAsync(IEnumerable<string> roots, CancellationToken ct = default)
    {
        lock (_gate) { if (Finding) return 0; Finding = true; }
        Changed?.Invoke();
        try
        {
            var list = roots.ToList();
            var found = await Task.Run(() => MediaDiscovery.Find(list, TimeSpan.FromSeconds(60), ct), ct).ConfigureAwait(false);
            lock (_gate)
            {
                var added = found.Where(n => !_models.Any(m => m.Family == n.Family && string.Equals(m.ModelPath, n.ModelPath, StringComparison.OrdinalIgnoreCase))).ToList();
                if (added.Count > 0) { _models.AddRange(added); MediaJson.Write(_modelsFile, _models); }
                return added.Count;
            }
        }
        finally { Finding = false; Changed?.Invoke(); }
    }

    // ── Ergebnisse ──

    [GeneratedRegex(@"^\d{8}-\d{6}-[0-9a-f]{6}$")] private static partial Regex IdPattern();
    [GeneratedRegex(@"^[0-9a-f]{32}\.[a-z0-9]{2,4}$")] private static partial Regex UploadPattern();

    private List<MediaResult> LoadResults()
    {
        var list = new List<MediaResult>();
        if (!Directory.Exists(_root)) return list;
        foreach (var dir in Directory.GetDirectories(_root).Where(d => IdPattern().IsMatch(Path.GetFileName(d))))
            try
            {
                var r = JsonSerializer.Deserialize<MediaResult>(File.ReadAllText(Path.Combine(dir, "result.json")), MediaJson.Options);
                if (r == null || r.Id != Path.GetFileName(dir)) continue;
                if (r.Status == "running") { r.Status = "stopped"; r.Error = Strings.MediaInterrupted; }   // der Server endete mittendrin
                list.Add(r);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return list.OrderByDescending(r => r.Created).ToList();
    }

    // Die Datei eines Ergebnisses zum Ausliefern; nur genau der eingetragene Name, nie ein anderer Pfad
    public string? FileOf(string? id, string? file)
    {
        MediaResult? r;
        lock (_gate) r = _results.FirstOrDefault(x => x.Id == id);
        if (r == null || r.File.Length == 0 || r.File != file) return null;
        var path = Path.Combine(_root, r.Id, r.File);
        return File.Exists(path) ? path : null;
    }

    public static string ContentType(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".wav" => "audio/wav", ".mp4" => "video/mp4", _ => "application/octet-stream",
    };

    public bool Delete(string id)
    {
        lock (_gate)
        {
            if (_live?.Result.Id == id) return false;
            var r = _results.FirstOrDefault(x => x.Id == id);
            if (r == null) return false;
            Directory.Delete(Path.Combine(_root, r.Id), recursive: true);
            _results.Remove(r);
        }
        Changed?.Invoke();
        return true;
    }

    // Wie lange die letzten fertigen Aufträge dieses Modells brauchten (Median), null ohne Erfahrung
    public double? TypicalSeconds(string modelId)
    {
        double[] t;
        lock (_gate) t = _results.Where(r => r.Status == "done" && r.Request.ModelId == modelId).Take(5).Select(r => r.TookSeconds).Order().ToArray();
        return t.Length == 0 ? null : t[t.Length / 2];
    }

    // ── Aufträge ──

    // Nimmt ein Bild oder eine Stimmprobe entgegen; liefert den Namen für MediaRequest oder null, wenn die Art nicht passt
    public async Task<string?> SaveUploadAsync(Stream data, string fileName, bool audio, CancellationToken ct = default)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (!(audio ? new[] { ".wav", ".mp3", ".flac", ".ogg" } : new[] { ".png", ".jpg", ".jpeg", ".webp" }).Contains(ext)) return null;
        var dir = Path.Combine(_root, "uploads");
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir).Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1))) TryDelete(old);
        var name = Guid.NewGuid().ToString("N") + ext;
        var path = Path.Combine(dir, name);
        try
        {
            await using var fs = new FileStream(path, FileMode.CreateNew);
            await data.CopyToAsync(fs, ct).ConfigureAwait(false);
        }
        catch { TryDelete(path); throw; }
        return name;
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string? Upload(string name) =>
        UploadPattern().IsMatch(name) && Path.Combine(_root, "uploads", name) is var p && File.Exists(p) ? p : null;

    private string? Check(MediaModel m, MediaRequest q)
    {
        if (m.Problem() is { } missing) return missing;
        if (q.Text.Trim().Length == 0) return Strings.MediaNoText;
        if (q.Text.Length > MaxText) return Strings.MediaTextTooLong(MaxText);
        if (m.NeedsImage && Upload(q.Image) == null) return Strings.MediaNoImage;
        if (m.Family == MediaFamily.QwenDesign && q.Voice.Trim().Length == 0) return Strings.MediaNoVoice;
        if (m.NeedsVoice && (Upload(q.RefAudio) == null || q.RefText.Trim().Length == 0)) return Strings.MediaNoRef;
        if (m.BusyFiles().FirstOrDefault(File.Exists) is { } busy) return Strings.MediaOtherProgram(busy);
        if (q.IgnoreMemory) return null;
        var (vram, ram) = _free();
        if (vram < m.NeedGb) return Strings.MediaNoMemory(m.NeedGb, vram.Value);
        if (ram < MediaFamily.NeedRamGb(m.Family)) return Strings.MediaNoRam(MediaFamily.NeedRamGb(m.Family), ram.Value);
        return null;
    }

    // Wäre der Auftrag startklar, wenn der Speicher keine Rolle spielte? Dann lohnt „Start anyway“
    public bool OnlyMemoryMissing(MediaRequest request)
    {
        var q = request.Copy();
        lock (_gate)
        {
            if (_live != null || _models.FirstOrDefault(x => x.Id == q.ModelId) is not { } m) return false;
            q.IgnoreMemory = false;
            if (Check(m, q) == null) return false;
            q.IgnoreMemory = true;
            return Check(m, q) == null;
        }
    }

    // Eine Datei eines früheren Auftrags wieder als Eingabe anbieten; leer, wenn es sie nicht gibt
    public string TakeBack(MediaResult r, string file)
    {
        if (file.Length == 0 || file != Path.GetFileName(file) || !IdPattern().IsMatch(r.Id)) return "";
        var source = Path.Combine(_root, r.Id, file);
        if (!File.Exists(source)) return "";
        var name = Guid.NewGuid().ToString("N") + Path.GetExtension(file);
        Directory.CreateDirectory(Path.Combine(_root, "uploads"));
        var target = Path.Combine(_root, "uploads", name);
        File.Copy(source, target);
        File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
        return name;
    }

    // Startet einen Auftrag. Id = null: abgelehnt, die Meldung sagt warum.
    public (string? Id, string Message) Start(MediaRequest request)
    {
        MediaModel? m;
        MediaLive live;
        string dir;
        lock (_gate)
        {
            if (_live != null) return (null, Strings.MediaBusy);
            m = _models.FirstOrDefault(x => x.Id == request.ModelId);
            if (m == null) return (null, Strings.MediaGone);
            if (Check(m, request) is { } problem) return (null, problem);

            var q = request.Copy();
            q.Text = q.Text.Trim();
            if (q.Seed < 0) q.Seed = Random.Shared.Next(1, int.MaxValue);
            q.Seconds = Math.Clamp(q.Seconds, 1, m.Kind == MediaKind.Video ? 5 : 30);
            q.Steps = Math.Clamp(q.Steps, 1, 200);
            q.Cfg = Math.Clamp(q.Cfg, 0, 20);
            q.Width = Math.Clamp(q.Width, 256, 1280) / 16 * 16;
            q.Height = Math.Clamp(q.Height, 256, 1280) / 16 * 16;

            var now = DateTime.Now;
            var r = new MediaResult { Id = $"{now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}", ModelName = m.Name, Family = m.Family, Request = q, Created = now };
            dir = Path.Combine(_root, r.Id);
            Directory.CreateDirectory(dir);
            q.Image = m.NeedsImage ? Take(q.Image, dir, "start") : "";
            q.EndImage = m.NeedsImage && Upload(q.EndImage) != null ? Take(q.EndImage, dir, "end") : "";
            q.RefAudio = m.NeedsVoice ? Take(q.RefAudio, dir, "voice") : "";
            MediaJson.Write(Path.Combine(dir, "result.json"), r);
            _results.Insert(0, r);
            _live = live = new MediaLive { Result = r, Stage = "starting" };
        }
        Changed?.Invoke();
        _ = Task.Run(() => ExecuteAsync(m, live, dir));
        return (live.Result.Id, "");
    }

    // Kopie statt Verschieben: dasselbe Bild soll für den nächsten Versuch noch da sein
    private string Take(string upload, string dir, string name)
    {
        var file = name + Path.GetExtension(upload);
        File.Copy(Upload(upload)!, Path.Combine(dir, file), overwrite: true);
        return file;
    }

    public bool Stop()
    {
        var live = Current;
        if (live == null) return false;
        live.Cts.Cancel();
        return true;
    }

    private async Task ExecuteAsync(MediaModel m, MediaLive live, string dir)
    {
        var r = live.Result;
        var start = System.Diagnostics.Stopwatch.StartNew();
        var busyFile = m.BusyFiles().FirstOrDefault();
        bool ownsBusy = false;
        try
        {
            if (busyFile != null)
            {
                // CreateNew: legt ein anderes Programm sie im selben Moment an, gewinnt nur einer
                await using (new FileStream(busyFile, FileMode.CreateNew)) { }
                ownsBusy = true;
            }
            await File.WriteAllTextAsync(Path.Combine(dir, "job.json"), JsonSerializer.Serialize(new { model = m, request = r.Request }, MediaJson.Options)).ConfigureAwait(false);
            var script = Path.Combine(dir, "media_run.py");
            await File.WriteAllTextAsync(script, Script()).ConfigureAwait(false);

            string file = "", error = "";
            AppLog.Write($"media job started: {m.Name} ({r.Id})");
            var outcome = await _run(m, script, dir, TimeSpan.FromMinutes(m.Kind == MediaKind.Video ? 45 : 15), line =>
            {
                // Bibliotheken schreiben eigene Zeilen dazwischen: nur unsere JSON-Zeilen zählen
                if (!line.StartsWith('{')) return;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (J.Str(doc.RootElement, "stage") is { } stage) { live.Stage = stage; live.Percent = null; Changed?.Invoke(); }
                    if (doc.RootElement.TryGetProperty("percent", out var pct) && pct.TryGetInt32(out var p) && p != live.Percent) { live.Percent = p; Changed?.Invoke(); }
                    if (J.Str(doc.RootElement, "file") is { } f) file = Path.GetFileName(f);
                    if (J.Str(doc.RootElement, "error") is { } err) error = err;
                }
                catch (JsonException) { }
            }, live.Cts.Token).ConfigureAwait(false);

            var info = file.Length > 0 ? new FileInfo(Path.Combine(dir, file)) : null;
            if (live.Cts.IsCancellationRequested) r.Status = "stopped";
            else if (outcome is { TimedOut: false, StartFailed: false, ExitCode: 0 } && info is { Exists: true, Length: > 0 })
            {
                r.File = file;
                r.Bytes = info.Length;
                r.Status = "done";
            }
            else
            {
                r.Status = "error";
                r.Error = outcome.Problem.Length > 0 ? outcome.Problem : error.Length > 0 ? error : Strings.MediaFailed(outcome.ExitCode);
            }
        }
        catch (Exception ex)
        {
            r.Status = "error";
            r.Error = !ownsBusy && File.Exists(busyFile) ? Strings.MediaOtherProgram(busyFile!) : ex.Message;
        }
        finally
        {
            if (ownsBusy) TryDelete(busyFile!);
            r.TookSeconds = Math.Round(start.Elapsed.TotalSeconds, 1);
            AppLog.Write($"media job {r.Status}: {m.Name} ({r.Id}) {r.TookSeconds:0} s {r.Error}");
            try { MediaJson.Write(Path.Combine(dir, "result.json"), r); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write($"media result not saved: {ex.Message}"); }
            lock (_gate) _live = null;
            live.Cts.Dispose();
            Changed?.Invoke();
        }
    }

    internal static string Script()
    {
        using var s = typeof(MediaStudio).Assembly.GetManifestResourceStream("StykkerLlm.Core.Media.media_run.py")!;
        using var reader = new StreamReader(s);
        return reader.ReadToEnd();
    }

    // --model nennt den Namen, damit „Also on the GPU“ den Auftrag richtig zeigt (GpuModels.cs)
    private static Task<AgentProcessOutcome> RunPythonAsync(MediaModel m, string script, string dir, TimeSpan timeout, Action<string> onLine, CancellationToken ct) =>
        AgentProcess.RunAsync(m.Python, new[] { "-u", script, "--model", m.Name, Path.Combine(dir, "job.json") }, dir,
            Path.Combine(dir, "output.log"), Path.Combine(dir, "error.log"), timeout, onLine, ct);
}
