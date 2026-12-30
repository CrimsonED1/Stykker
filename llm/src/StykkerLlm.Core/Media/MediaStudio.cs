using System.Text.Json;
using System.Text.RegularExpressions;

namespace StykkerLlm.Core;

// Der Auftrag, der gerade rechnet
public sealed class MediaLive
{
    public required MediaResult Result { get; init; }
    public string Stage { get; set; } = "";   // starting | loading | generating
    public int? Percent { get; set; }         // nur bei Modellen, die ihre Schritte melden
    internal MediaRequest Asked { get; init; } = new();   // wie er bestellt wurde, mit den Namen der Uploads
    internal string Requeued = "";                         // beim Ende des Servers wieder angestellt, unter dieser Nummer
    internal CancellationTokenSource Cts { get; } = new();
}

// Ton- und Videomodelle: gespeicherte Modelle, ein Auftrag nach dem anderen (die Karte fasst nur einen) und die Ergebnisse.
// Alles liegt im Datenordner: media-models.json, media\<Id>\ und media\uploads\ (Bilder und Stimmproben, bis der Auftrag sie nimmt).
public sealed partial class MediaStudio
{
    public const long MaxUploadBytes = 30 * 1024 * 1024;
    public const int MaxText = 4000, MaxCount = 8;
    private const string UploadsDir = "uploads";
    // Präfix der Auswahlwerte auf der Prompt-Seite (wie PromptTargets.ViaPrefix)
    public const string TargetPrefix = "media:";

    public static ActionRequest RunAction(MediaRequest q) => WithJson("media.run", q);
    public static ActionRequest SaveAction(MediaModel m) => WithJson("media.save", m);
    private static ActionRequest WithJson<T>(string action, T value) =>
        new() { Action = action, Values = { ["json"] = JsonSerializer.Serialize(value, MediaJson.Options) } };

    // Führt das Python (oder das Programm) eines Modells aus; Tests setzen hier einen Ersatz ein
    internal delegate Task<AgentProcessOutcome> Runner(MediaModel model, string script, string dir, TimeSpan timeout, Action<string> onLine, CancellationToken ct);

    private readonly string _root, _modelsFile;
    private readonly Func<(double? Vram, double? Ram, double? Commit)> _free;
    private readonly Runner _run;
    private readonly object _gate = new();
    private readonly List<MediaModel> _models;
    private readonly List<MediaResult> _results;   // neueste zuerst
    private MediaLive? _live;
    private Task _job = Task.CompletedTask;
    internal TimeSpan SearchTime { get; init; } = TimeSpan.FromMinutes(2);

    // Kommen aus Hintergrundthreads
    public event Action? Changed;
    public event Action<MediaResult>? Finished;   // fertig oder gescheitert, nicht wenn jemand abbricht

    public MediaStudio(AppPaths paths, Func<(double? Vram, double? Ram, double? Commit)> free) : this(paths, free, RunModelAsync) { }

    internal MediaStudio(AppPaths paths, Func<(double? Vram, double? Ram, double? Commit)> free, Runner run)
    {
        _root = Path.Combine(paths.Root, "media");
        _modelsFile = Path.Combine(paths.Root, "media-models.json");
        _free = free;
        _run = run;
        _models = LoadModels();
        _results = LoadResults();
        _voices = LoadVoices();
        _queueFile = Path.Combine(paths.Root, "media-queue.json");
        _queue = LoadQueue();
        ReleaseKeepBusy();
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

    // Sucht auf der Platte und speichert, was neu ist. In vorhandenen, noch nicht startklaren Einträgen ergänzt sie nur leere Felder.
    public async Task<(int Added, int Completed, bool TimedOut)> FindAsync(IEnumerable<string> roots, CancellationToken ct = default)
    {
        lock (_gate) { if (Finding) return (0, 0, false); Finding = true; }
        Changed?.Invoke();
        try
        {
            var list = roots.ToList();
            bool timedOut = false;
            var found = await Task.Run(() => MediaDiscovery.Find(list, SearchTime, out timedOut, ct), ct).ConfigureAwait(false);
            lock (_gate)
            {
                var added = found.Where(n => !_models.Any(m => Same(m, n))).ToList();
                int completed = 0;
                for (int i = 0; i < _models.Count; i++)
                {
                    var old = _models[i];
                    if (old.Problem() == null || found.FirstOrDefault(n => Same(old, n))?.Copy() is not { } n2 || old.FilledFrom(n2) is not { } full) continue;
                    _models[i] = full;
                    completed++;
                }
                _models.AddRange(added);
                if (added.Count + completed > 0) MediaJson.Write(_modelsFile, _models);
                return (added.Count, completed, timedOut);
            }
        }
        finally { Finding = false; Changed?.Invoke(); }
    }

    private static bool Same(MediaModel a, MediaModel b) => a.Family == b.Family && string.Equals(a.ModelPath, b.ModelPath, StringComparison.OrdinalIgnoreCase);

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
                if (r.Status == "running")   // der Server endete mittendrin
                {
                    r.Status = r.Files.Count > 0 ? "done" : "stopped";   // fertige Fassungen bleiben
                    r.Error = Strings.MediaInterrupted;
                    ReleaseBusy(r);
                    Tidy(r.Family, dir);
                }
                list.Add(r);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return list.OrderByDescending(r => r.Created).ToList();
    }

    // Die Datei eines Ergebnisses zum Ausliefern; nur genau der eingetragene Name, nie ein anderer Pfad
    public string? FileOf(string? id, string? file)
    {
        MediaResult? r;
        MediaVoice? v;
        lock (_gate)
        {
            r = _results.FirstOrDefault(x => x.Id == id);
            v = id == VoicesDir ? _voices.FirstOrDefault(x => x.File == file) : null;
        }
        if (id == UploadsDir) return Upload(file ?? "");
        if (v != null) return File.Exists(VoicePath(v)) ? VoicePath(v) : null;
        if (r == null || string.IsNullOrEmpty(file) || r.Files.All(x => x.File != file)) return null;
        var path = Path.Combine(_root, r.Id, file);
        return File.Exists(path) ? path : null;
    }

    // Das kleine Vorschaubild, das media_run.py neben jedes Bild legt; ohne eines das Bild selbst. Ein 3D-Modell zeigt das Bild, aus dem es entstand.
    public string? ThumbOf(string? id, string? file)
    {
        if (FileOf(id, file) is not { } path) return null;
        if (File.Exists(ThumbPath(path))) return ThumbPath(path);
        if (!path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) return path;
        var picture = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileName(Results.FirstOrDefault(r => r.Id == id)?.Request.Image ?? ""));
        return File.Exists(picture) ? picture : null;
    }

    private static string ThumbPath(string path) => Path.ChangeExtension(path, ".thumb.webp");

    public static string ContentType(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".wav" => "audio/wav", ".mp3" => "audio/mpeg", ".flac" => "audio/flac", ".ogg" => "audio/ogg", ".mp4" => "video/mp4", ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", ".glb" => "model/gltf-binary", _ => "application/octet-stream",
    };

    public bool Delete(string id)
    {
        lock (_gate)
        {
            if (_live?.Result.Id == id) return false;
            var r = _results.FirstOrDefault(x => x.Id == id);
            if (r == null) return false;
            // Erst umbenennen: das scheitert als Ganzes, solange jemand die Datei noch lädt, und löscht nie nur die Hälfte
            var dir = Path.Combine(_root, r.Id);
            var gone = dir + ".deleted";
            if (Directory.Exists(dir)) Directory.Move(dir, gone);
            _results.Remove(r);
            try { if (Directory.Exists(gone)) Directory.Delete(gone, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write($"media result not deleted: {ex.Message}"); }
        }
        Changed?.Invoke();
        return true;
    }

    // Wie lange die letzten fertigen Aufträge dieses Modells brauchten (Median), null ohne Erfahrung. Mit und ohne geladenes Modell getrennt.
    // Derselbe Auftrag noch einmal kommt bei geladenem Modell fertig aus dem Speicher: zählt nicht.
    public double? TypicalSeconds(string modelId, int count = 1, bool kept = false, int detail = 0)
    {
        double[] t;
        lock (_gate) t = _results.Where(r => r.Status == "done" && r.Request.ModelId == modelId && r.Request.Count == count && r.Kept == kept && (r.Kind != MediaKind.Model || r.Request.Detail == detail) && !Repeats(r)).Take(5).Select(r => r.TookSeconds).Order().ToArray();
        return t.Length == 0 ? null : t[t.Length / 2];
    }

    private bool Repeats(MediaResult r)
    {
        static object Key(MediaRequest q) => (q.ModelId, q.Text, q.Seed, q.Width, q.Height, q.Count, (q.Voice, q.VoiceId, q.Transparent));
        return r.Kept && r.Request.Image.Length == 0   // ob es dieselbe Vorlage war, sagt ihr Name nicht
            && _results.SkipWhile(x => x.Id != r.Id).Skip(1).Any(x => x.Kept && x.Status == "done" && x.Request.Image.Length == 0 && Key(x.Request).Equals(Key(r.Request)));
    }

    // ── Aufträge ──

    // Nimmt ein Bild oder eine Stimmprobe entgegen; liefert den Namen für MediaRequest oder null, wenn die Art nicht passt
    public async Task<string?> SaveUploadAsync(Stream data, string fileName, bool audio, CancellationToken ct = default)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (!(audio ? new[] { ".wav", ".mp3", ".flac", ".ogg" } : new[] { ".png", ".jpg", ".jpeg", ".webp" }).Contains(ext)) return null;
        var dir = Path.Combine(_root, UploadsDir);
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir).Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1) && !IsQueuedUpload(Path.GetFileName(f)))) TryDelete(old);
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

    // Unter dieser Adresse zeigt die Prompt-Seite die Vorschau einer Vorlage (der Name ist zufällig und nur ihr bekannt)
    public static string UploadUrl(string name) => $"/media/{UploadsDir}/{name}";

    // Der Fortschritt gilt für alle Bilder zusammen: das wievielte gerade entsteht (ab 0) und sein Anteil, 0 bis 99.
    // Manche Modelle rechnen erst alle und schreiben die Dateien am Ende, darum zählen nicht nur die fertigen Dateien.
    public static (int At, int Part) Progress(int percent, int count, int ready)
    {
        count = Math.Max(1, count);
        int at = Math.Clamp(Math.Max(ready, percent * count / 100), 0, count - 1);
        return (at, Math.Clamp(percent * count - 100 * at, 0, 99));
    }

    // Ist die Datei einer Vorlage noch da? Alte räumt SaveUploadAsync weg.
    public bool HasUpload(string name) => name.Length > 0 && Upload(name) != null;

    private string? Upload(string name) =>
        UploadPattern().IsMatch(name) && Path.Combine(_root, UploadsDir, name) is var p && File.Exists(p) ? p : null;

    private string? Check(MediaModel m, MediaRequest q) => CheckInput(m, q) ?? CheckCard(m, q.IgnoreMemory);

    private string? CheckInput(MediaModel m, MediaRequest q)
    {
        if (m.Problem() is { } missing) return missing;
        if (m.NeedsText && q.Text.Trim().Length == 0) return Strings.MediaNoText;
        if (q.Text.Length > MaxText) return Strings.MediaTextTooLong(MaxText);
        if (m.NeedsImage && Upload(q.Image) == null) return m.Kind == MediaKind.Model ? Strings.MediaNoPicture : Strings.MediaNoImage;
        if (m.Family == MediaFamily.Trellis && q.Image.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)) return Strings.MediaNoWebp;   // das Programm liest nur PNG und JPG
        if (m.Family == MediaFamily.QwenDesign && q.Voice.Trim().Length == 0) return Strings.MediaNoVoice;
        if (m.NeedsVoice && q.VoiceId.Length > 0 && VoiceOf(q.VoiceId) == null) return Strings.MediaVoiceGone;
        if (m.NeedsVoice && q.VoiceId.Length == 0 && (Upload(q.RefAudio) == null || q.RefText.Trim().Length == 0)) return Strings.MediaNoRef;
        return null;
    }

    // Ist die Karte frei für dieses Modell?
    private string? CheckCard(MediaModel m, bool ignoreMemory)
    {
        if (_loaded is { } k)
            return k.Leaving ? Strings.MediaUnloading : k.ModelId != m.Id ? Strings.MediaOtherLoaded(k.ModelName)
                : OtherBusyFile(m, k) is { } other ? Strings.MediaOtherProgram(other) : null;
        if (m.BusyFiles().FirstOrDefault(File.Exists) is { } busy) return Strings.MediaOtherProgram(busy);
        if (ignoreMemory) return null;
        var (vram, ram, commit) = _free();
        if (vram < m.NeedGb) return Strings.MediaNoMemory(m.NeedGb, vram.Value);
        if (ram < MediaFamily.NeedRamGb(m.Family)) return Strings.MediaNoRam(MediaFamily.NeedRamGb(m.Family), ram.Value);
        if (commit < MediaFamily.NeedCommitGb(m.Family)) return Strings.MediaNoCommit(MediaFamily.NeedCommitGb(m.Family), commit.Value);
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
        Directory.CreateDirectory(Path.Combine(_root, UploadsDir));
        var target = Path.Combine(_root, UploadsDir, name);
        File.Copy(source, target);
        File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
        return name;
    }

    // Startet einen Auftrag. Id = null: abgelehnt, die Meldung sagt warum.
    public (string? Id, string Message) Start(MediaRequest request)
    {
        Action run;
        string id;
        lock (_gate)
        {
            if (_live != null) return (null, Strings.MediaBusy);
            if (_models.FirstOrDefault(x => x.Id == request.ModelId) is not { } m) return (null, Strings.MediaGone);
            if (Check(m, request) is { } problem) return (null, problem);
            run = Begin(m, request, id = NewId(DateTime.Now));
        }
        Changed?.Invoke();
        run();
        return (id, "");
    }

    private static string NewId(DateTime now) => $"{now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";

    // Legt den geprüften Auftrag an (unter _gate); der Rückgabewert rechnet ihn, außerhalb von _gate aufzurufen
    private Action Begin(MediaModel m, MediaRequest request, string id)
    {
        var q = request.Copy();
        q.Text = q.Text.Trim();
        if (q.Text.Length == 0 && !m.NeedsText) q.Text = Strings.MediaModelName;   // so steht es in Liste und Galerie
        q.Detail = q.Detail == 512 ? 512 : 1024;
        q.Count = m.Kind is MediaKind.Sound or MediaKind.Image ? Math.Clamp(q.Count, 1, MaxCount) : 1;
        q.Strength = Math.Clamp(q.Strength, 0.1, 0.95);
        q.Loop &= m.Kind == MediaKind.Video;
        q.Transparent &= m.EditsImages;
        if (q.Seed < 0) q.Seed = Random.Shared.Next(1, int.MaxValue - MaxCount);
        q.Seconds = Math.Clamp(q.Seconds, 1, m.Kind == MediaKind.Video ? 5 : 30);
        q.Steps = Math.Clamp(q.Steps, 1, 200);
        q.Cfg = Math.Clamp(q.Cfg, 0, 20);
        int side = m.Kind == MediaKind.Image ? 2560 : 1280;
        q.Width = Math.Clamp(q.Width, 256, side) / 16 * 16;
        q.Height = Math.Clamp(q.Height, 256, side) / 16 * 16;

        var now = DateTime.Now;
        var r = new MediaResult { Id = id, ModelName = m.Name, Family = m.Family, Request = q, Created = now, Kept = _loaded?.Ready == true };
        var dir = Path.Combine(_root, r.Id);
        Directory.CreateDirectory(dir);
        q.Image = m.NeedsImage || (m.TakesTemplate && Upload(q.Image) != null) ? Take(q.Image, dir, "start") : "";
        q.EndImage = q.Loop ? q.Image : (m.Kind == MediaKind.Video || (m.EditsImages && q.Image.Length > 0)) && Upload(q.EndImage) != null ? Take(q.EndImage, dir, "end") : "";
        if (m.NeedsVoice && VoiceOf(q.VoiceId) is { } voice)
        {
            q.RefText = voice.Text;
            q.RefAudio = "voice" + Path.GetExtension(voice.File);
            File.Copy(VoicePath(voice), Path.Combine(dir, q.RefAudio));
        }
        else (q.RefAudio, q.VoiceId) = (m.NeedsVoice ? Take(q.RefAudio, dir, "voice") : "", "");
        MediaJson.Write(Path.Combine(dir, "result.json"), r);
        _results.Insert(0, r);
        _last = m.Id;
        var live = _live = new MediaLive { Result = r, Stage = "starting", Asked = request.Copy() };
        var kept = _loaded;   // geladen ist hier nur noch dieses Modell (CheckCard)
        return () => _job = Task.Run(() => ExecuteAsync(m, live, kept, dir));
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

    // Beim Ende des Servers: Auftrag abbrechen und entladen
    public void StopAll()
    {
        lock (_gate)
        {
            // Die Liste geht nach dem nächsten Start weiter, und was gerade rechnet, stellt sich mit dem fehlenden Rest vorn an.
            // Nach einem Absturz nicht: vielleicht war es dieser Auftrag.
            if (!_closing && _live is { Cts.IsCancellationRequested: false } live) Requeue(live);
            _closing = true;
        }
        _queueTimer?.Dispose();
        Stop();
        Loaded?.Cts.Cancel();
    }

    public async Task StopAndWaitAsync(TimeSpan max)
    {
        var all = Task.WhenAll(_job, Loaded?.Task ?? Task.CompletedTask);
        StopAll();
        await Task.WhenAny(all, Task.Delay(max)).ConfigureAwait(false);
    }

    // Löscht die Hinweisdatei nur, wenn sie von diesem Auftrag stammt; inzwischen kann ein anderes Programm eine eigene angelegt haben
    private static void ReleaseBusy(MediaResult r)
    {
        if (r.BusyFile.Length == 0) return;
        try { if (File.Exists(r.BusyFile) && File.ReadAllText(r.BusyFile) == BusyText(r)) File.Delete(r.BusyFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write($"busy file not deleted: {ex.Message}"); }
    }

    private static string BusyText(MediaResult r) => "StykkerLLM " + r.Id;

    private async Task ExecuteAsync(MediaModel m, MediaLive live, MediaLoaded? kept, string dir)
    {
        var r = live.Result;
        var start = System.Diagnostics.Stopwatch.StartNew();
        var busyFile = kept == null ? m.BusyFiles().FirstOrDefault() : null;   // das geladene Modell hat sie schon angelegt
        try
        {
            if (busyFile != null)
            {
                // Zuerst merken, dann anlegen: so räumt der nächste Start auch nach einem Absturz genau hier auf.
                // CreateNew: legt ein anderes Programm sie im selben Moment an, gewinnt nur einer.
                r.BusyFile = busyFile;
                MediaJson.Write(Path.Combine(dir, "result.json"), r);
                await using var mark = new StreamWriter(new FileStream(busyFile, FileMode.CreateNew));
                await mark.WriteAsync(BusyText(r)).ConfigureAwait(false);
            }
            await File.WriteAllTextAsync(Path.Combine(dir, "job.json"), JsonSerializer.Serialize(new { model = m, request = r.Request }, MediaJson.Options)).ConfigureAwait(false);
            var script = Path.Combine(dir, "media_run.py");
            if (kept == null && !MediaFamily.UsesProgram(m.Family)) await File.WriteAllTextAsync(script, Script()).ConfigureAwait(false);

            string error = "";
            AppLog.Write($"media job started: {m.Name} ({r.Id})");
            var limit = TimeLimit(m, r.Request);
            void OnLine(string line)
            {
                // Bibliotheken schreiben eigene Zeilen dazwischen: nur unsere JSON-Zeilen zählen
                if (!line.StartsWith('{')) return;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (J.Str(doc.RootElement, "stage") is { } stage) { live.Stage = stage; live.Percent = null; Changed?.Invoke(); }
                    if (doc.RootElement.TryGetProperty("percent", out var pct) && pct.TryGetInt32(out var p) && p != live.Percent) { live.Percent = p; Changed?.Invoke(); }
                    if (J.Str(doc.RootElement, "file") is { } f) AddFile(r, dir, Path.GetFileName(f), doc.RootElement.TryGetProperty("seed", out var sd) && sd.TryGetInt64(out var seed) ? seed : r.Request.Seed);
                    if (J.Str(doc.RootElement, "error") is { } err) error = err;
                }
                catch (JsonException) { }
            }
            var outcome = await (kept == null ? _run(m, script, dir, limit, OnLine, live.Cts.Token) : RunLoadedAsync(kept, dir, limit, OnLine, live.Cts.Token)).ConfigureAwait(false);

            if (live.Cts.IsCancellationRequested) { r.Status = "stopped"; r.Error = r.Files.Count > 0 ? Strings.MediaStopped : ""; }
            else if (outcome is { TimedOut: false, StartFailed: false, ExitCode: 0 } && r.Files.Count > 0) r.Status = "done";
            else
            {
                r.Status = "error";
                r.Error = outcome.Problem.Length > 0 ? outcome.Problem : error.Length > 0 ? error : Strings.MediaFailed(outcome.ExitCode);
            }
            // Mehrere Fassungen: was vor dem Abbruch oder Fehler fertig war, bleibt brauchbar, der Grund steht daneben
            if (r.Versions.Count > 0) r.Status = "done";
        }
        catch (Exception ex)
        {
            r.Status = "error";
            r.Error = ex is IOException && busyFile != null && !Marked(r) && File.Exists(busyFile) ? Strings.MediaOtherProgram(busyFile) : ex.Message;
        }
        finally
        {
            ReleaseBusy(r);
            Tidy(m.Family, dir);
            r.BusyFile = "";
            r.TookSeconds = Math.Round(start.Elapsed.TotalSeconds, 1);
            AppLog.Write($"media job {r.Status}: {m.Name} ({r.Id}) {r.TookSeconds:0} s {r.Error}");
            try { MediaJson.Write(Path.Combine(dir, "result.json"), r); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write($"media result not saved: {ex.Message}"); }
            bool stopped = live.Cts.IsCancellationRequested;
            bool last;
            lock (_gate)
            {
                if (live.Requeued.Length > 0)
                {
                    Requeue(live);
                    if (r.Files.Count == 0) Forget(r);   // er kommt nach dem Start wieder, nicht auch noch als „Stopped“
                }
                _live = null;
                last = IsLast();
            }
            live.Cts.Dispose();
            Changed?.Invoke();
            if (!stopped) Finished?.Invoke(r);
            AfterJob(last);
        }
    }

    // Eine fertige Datei gleich festhalten: bei mehreren Fassungen übersteht sie so auch einen Absturz
    private static void AddFile(MediaResult r, string dir, string file, long seed)
    {
        var info = new FileInfo(Path.Combine(dir, file));
        if (info is not { Exists: true, Length: > 0 }) return;
        if (r.File.Length == 0) (r.File, r.Bytes) = (file, info.Length);
        if (r.Request.Count < 2) return;
        r.Versions = r.Versions.Append(new MediaVersion(file, seed, info.Length)).ToList();
        try { MediaJson.Write(Path.Combine(dir, "result.json"), r); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write($"media result not saved: {ex.Message}"); }
    }

    // Großzügig, nur gegen Hänger: ein Bild in 2048 × 2048 kann neun Minuten dauern
    internal static TimeSpan TimeLimit(MediaModel m, MediaRequest q) =>
        TimeSpan.FromMinutes(m.Kind switch { MediaKind.Video => 45, MediaKind.Image => 10 + 15 * q.Count, MediaKind.Model => 30, _ => 15 });

    private static bool Marked(MediaResult r)
    {
        try { return File.ReadAllText(r.BusyFile) == BusyText(r); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static string Script()
    {
        using var s = typeof(MediaStudio).Assembly.GetManifestResourceStream("StykkerLlm.Core.Media.media_run.py")!;
        using var reader = new StreamReader(s);
        return reader.ReadToEnd();
    }

    private static Task<AgentProcessOutcome> RunModelAsync(MediaModel m, string script, string dir, TimeSpan timeout, Action<string> onLine, CancellationToken ct) =>
        MediaFamily.UsesProgram(m.Family) ? RunTrellisAsync(m, dir, timeout, onLine, ct) : RunPythonAsync(m, script, dir, timeout, onLine, ct);

    // --model nennt den Namen, damit „Also on the GPU“ den Auftrag richtig zeigt (GpuModels.cs)
    private static Task<AgentProcessOutcome> RunPythonAsync(MediaModel m, string script, string dir, TimeSpan timeout, Action<string> onLine, CancellationToken ct) =>
        AgentProcess.RunAsync(m.Python, new[] { "-u", script, "--model", m.Name, Path.Combine(dir, "job.json") }, dir,
            Path.Combine(dir, "output.log"), Path.Combine(dir, "error.log"), timeout, onLine, ct, ModelEnv);

    // PyTorch fragt beim Laden nach dem Benutzernamen und bricht unter Windows ohne ihn ab. Irgendeiner genügt, der echte geht das Modell nichts an.
    private static readonly Dictionary<string, string> ModelEnv = new() { ["USERNAME"] = "stykker" };
}
