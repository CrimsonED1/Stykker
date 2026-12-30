using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StykkerLlm.Core;

// Eine Stimme mit Namen: Probe und der darin gesprochene Text. Ein Modell, das Stimmen nachahmt, spricht damit jeden Satz gleich.
public sealed class MediaVoice
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string File { get; set; } = "";
    public string Text { get; set; } = "";

    [JsonIgnore] public string Url => $"/media/{MediaStudio.VoicesDir}/{File}";
}

// Gespeicherte Stimmen: media\voices\voices.json und daneben die Proben
public sealed partial class MediaStudio
{
    public const string VoicesDir = "voices";
    public const int MaxName = 80;

    private readonly List<MediaVoice> _voices;
    private string VoicesFile => Path.Combine(_root, VoicesDir, "voices.json");

    public IReadOnlyList<MediaVoice> Voices { get { lock (_gate) return _voices.ToArray(); } }

    private string VoicePath(MediaVoice v) => Path.Combine(_root, VoicesDir, v.File);

    // Die Stimme samt vorhandener Datei, null wenn es sie nicht (mehr) gibt
    private MediaVoice? VoiceOf(string id) => id.Length == 0 ? null : _voices.FirstOrDefault(v => v.Id == id && File.Exists(VoicePath(v)));

    // Aus einem fertigen Sprachergebnis: der gesprochene Satz ist der Auftragstext
    public (string? Id, string Message) SaveVoiceFrom(string resultId, string name)
    {
        lock (_gate)
        {
            var r = _results.FirstOrDefault(x => x.Id == resultId);
            if (r is not { Kind: MediaKind.Speech, Status: "done" } || FileOf(r.Id, r.File) is not { } path) return (null, Strings.MediaVoiceGone);
            return AddVoice(path, name, r.Request.Text);
        }
    }

    // Aus einer hochgeladenen Probe (Name aus SaveUploadAsync)
    public (string? Id, string Message) SaveVoiceUpload(string upload, string name, string text)
    {
        lock (_gate) return Upload(upload) is { } path && text.Trim().Length > 0 ? AddVoice(path, name, text) : (null, Strings.MediaNoRef);
    }

    private (string? Id, string Message) AddVoice(string source, string name, string text)
    {
        name = CleanName(name);
        if (name.Length == 0) return (null, Strings.MediaNameMissing);
        if (_voices.Any(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase))) return (null, Strings.MediaVoiceExists(name));
        var voice = new MediaVoice { Name = name, Text = text.Trim() };
        voice.File = voice.Id + Path.GetExtension(source).ToLowerInvariant();
        Directory.CreateDirectory(Path.Combine(_root, VoicesDir));
        File.Copy(source, VoicePath(voice));
        _voices.Add(voice);
        MediaJson.Write(VoicesFile, _voices);
        Changed?.Invoke();
        return (voice.Id, Strings.MediaVoiceSaved(name));
    }

    public bool RemoveVoice(string id)
    {
        lock (_gate)
        {
            var v = _voices.FirstOrDefault(x => x.Id == id);
            if (v == null) return false;
            _voices.Remove(v);
            MediaJson.Write(VoicesFile, _voices);
            TryDelete(VoicePath(v));
        }
        Changed?.Invoke();
        return true;
    }

    private List<MediaVoice> LoadVoices()
    {
        try
        {
            if (File.Exists(VoicesFile))
                return (JsonSerializer.Deserialize<List<MediaVoice>>(File.ReadAllText(VoicesFile), MediaJson.Options) ?? new()).Where(v => v.File == Path.GetFileName(v.File)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Write($"voices.json: {ex.Message}");
            try { File.Copy(VoicesFile, VoicesFile + ".broken", overwrite: true); } catch { }
        }
        return new();
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    internal static string CleanName(string name)
    {
        name = Spaces().Replace(name, " ").Trim();
        return name.Length > MaxName ? name[..MaxName].Trim() : name;
    }

    // Name der Datei beim Herunterladen: der eigene Name des Ergebnisses, sonst seine Id; bei mehreren Fassungen mit Nummer
    public string DownloadName(string id, string file)
    {
        MediaResult? r;
        lock (_gate) r = _results.FirstOrDefault(x => x.Id == id);
        var name = r?.Name.Length > 0 ? r.Name : id;
        // Auf allen Systemen dieselben Zeichen, denn heruntergeladen wird oft auf einem anderen Gerät
        name = new string(name.Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '-' : c).ToArray()).Trim(' ', '.');
        if (name.Length == 0) name = id;
        var all = r?.Files ?? Array.Empty<MediaVersion>();
        int i = all.Count > 1 ? all.ToList().FindIndex(v => v.File == file) : -1;
        return name + (i >= 0 ? $"-{i + 1}" : "") + Path.GetExtension(file);
    }

    public bool Rename(string id, string name)
    {
        lock (_gate)
        {
            var r = _results.FirstOrDefault(x => x.Id == id);
            if (r == null || _live?.Result == r) return false;
            r.Name = CleanName(name);
            MediaJson.Write(Path.Combine(_root, r.Id, "result.json"), r);
        }
        Changed?.Invoke();
        return true;
    }

    // Von mehreren Fassungen nur diese behalten
    public bool KeepOnly(string id, string file)
    {
        lock (_gate)
        {
            var r = _results.FirstOrDefault(x => x.Id == id);
            if (r == null || _live?.Result == r || r.Files.FirstOrDefault(v => v.File == file) is not { } keep) return false;
            var rest = r.Files.Where(v => v != keep).ToList();
            (r.File, r.Bytes, r.Versions) = (keep.File, keep.Bytes, new());
            r.Request.Seed = keep.Seed;   // Count bleibt: die Dauer gilt für den ganzen Auftrag
            MediaJson.Write(Path.Combine(_root, r.Id, "result.json"), r);
            // Was gerade noch abgespielt wird, bleibt als Rest im Ordner und geht mit dem Ergebnis
            foreach (var v in rest) DeleteFile(r, v);
        }
        Changed?.Invoke();
        return true;
    }

    // Von mehreren Fassungen nur diese löschen; die letzte geht mit dem ganzen Ergebnis (Delete)
    public bool DeleteVersion(string id, string file)
    {
        lock (_gate)
        {
            var r = _results.FirstOrDefault(x => x.Id == id);
            if (r == null || _live?.Result == r || r.Versions.Count < 2 || r.Versions.FirstOrDefault(v => v.File == file) is not { } gone) return false;
            r.Versions = r.Versions.Where(v => v != gone).ToList();
            var first = r.Versions[0];
            (r.File, r.Bytes) = (first.File, first.Bytes);
            if (r.Versions.Count == 1) (r.Versions, r.Request.Seed) = (new(), first.Seed);
            MediaJson.Write(Path.Combine(_root, r.Id, "result.json"), r);
            DeleteFile(r, gone);
        }
        Changed?.Invoke();
        return true;
    }

    private void DeleteFile(MediaResult r, MediaVersion v)
    {
        var path = Path.Combine(_root, r.Id, v.File);
        TryDelete(path);
        TryDelete(ThumbPath(path));
    }
}
