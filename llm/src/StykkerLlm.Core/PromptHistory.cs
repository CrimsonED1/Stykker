using System.Text.Json;

namespace StykkerLlm.Core;

// Ein Prompt mit Modell und Einstellungen, wie er abgeschickt wurde
public sealed class PromptEntry
{
    public string Id { get; set; } = "";
    public DateTime When { get; set; }
    public string Target { get; set; } = "";      // Server-Key, Proxy-Eintrag oder „media:<Id>“
    public string TargetName { get; set; } = "";  // zur Anzeige, auch wenn es das Ziel nicht mehr gibt
    public string Text { get; set; } = "";
    // Sprachmodelle
    public string Model { get; set; } = "";
    public string System { get; set; } = "";
    public double Temperature { get; set; } = 0.7;
    public int MaxTokens { get; set; } = 1024;
    // Bilder, Töne, Videos: der ganze Auftrag; ResultId führt zum Ergebnis, von dort kommen Vorlage und Stimmprobe zurück
    public MediaRequest? Media { get; set; }
    public MediaKind Kind { get; set; }
    public string ResultId { get; set; } = "";

    // Gleicher Prompt: derselbe Text an dasselbe Ziel mit denselben Einstellungen. Der neue ersetzt den alten.
    internal bool SameAs(PromptEntry o) => Target == o.Target && Text == o.Text && Model == o.Model && System == o.System
        && Temperature.Equals(o.Temperature) && MaxTokens == o.MaxTokens
        && JsonSerializer.Serialize(Media, MediaJson.Options) == JsonSerializer.Serialize(o.Media, MediaJson.Options);
}

// Die zuletzt gewählten Einstellungen der Prompt-Seite
public sealed class PromptLast
{
    public string Target { get; set; } = "";
    public string System { get; set; } = "";
    public double Temperature { get; set; } = 0.7;
    public int MaxTokens { get; set; } = 1024;
}

// Frühere Prompts und die letzte Wahl, in prompt-history.json im Datenordner: übersteht einen Neustart und ist auf allen Geräten
// gleich. API-Schlüssel und „ohne Rückfrage“ stehen bewusst nicht darin.
public sealed class PromptHistory
{
    public const int MaxEntries = 60;

    private sealed class Data
    {
        public PromptLast Last { get; set; } = new();
        public List<PromptEntry> Entries { get; set; } = new();
    }

    private readonly object _gate = new();
    private readonly string _file;
    private readonly Data _data;

    public PromptHistory(AppPaths paths)
    {
        _file = Path.Combine(paths.Root, "prompt-history.json");
        _data = Load(_file);
    }

    public IReadOnlyList<PromptEntry> Entries { get { lock (_gate) return _data.Entries.ToArray(); } }

    public PromptLast Last
    {
        get { lock (_gate) return new PromptLast { Target = _data.Last.Target, System = _data.Last.System, Temperature = _data.Last.Temperature, MaxTokens = _data.Last.MaxTokens }; }
    }

    public void Add(PromptEntry e)
    {
        if (e.Text.Trim().Length == 0) return;
        if (e.Id.Length == 0) e.Id = Guid.NewGuid().ToString("N");
        lock (_gate)
        {
            _data.Entries.RemoveAll(o => o.SameAs(e));
            _data.Entries.Insert(0, e);
            if (_data.Entries.Count > MaxEntries) _data.Entries.RemoveRange(MaxEntries, _data.Entries.Count - MaxEntries);
            Save();
        }
    }

    public void Remove(string id)
    {
        lock (_gate) if (_data.Entries.RemoveAll(e => e.Id == id) > 0) Save();
    }

    public void Clear()
    {
        lock (_gate) { _data.Entries.Clear(); Save(); }
    }

    public void SetLast(PromptLast last)
    {
        lock (_gate)
        {
            if (JsonSerializer.Serialize(last) == JsonSerializer.Serialize(_data.Last)) return;
            _data.Last = last;
            Save();
        }
    }

    // Eine kaputte Datei bleibt daneben liegen, statt beim nächsten Speichern still überschrieben zu werden
    private static Data Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return new Data();
            var data = JsonSerializer.Deserialize<Data>(File.ReadAllText(file), MediaJson.Options) ?? new Data();
            data.Last ??= new PromptLast();
            data.Entries = (data.Entries ?? new()).Where(e => e is { Id.Length: > 0, Text: not null }).ToList();
            return data;
        }
        catch (JsonException ex)
        {
            AppLog.Write($"prompt history: {ex.Message}");
            try { File.Move(file, file + ".bad", overwrite: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write($"prompt history: {ex.Message}"); }
        return new Data();
    }

    // Ein voller oder gesperrter Datenträger darf das Abschicken nicht verhindern
    private void Save()
    {
        try { MediaJson.Write(_file, _data); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write($"prompt history: {ex.Message}"); }
    }
}
