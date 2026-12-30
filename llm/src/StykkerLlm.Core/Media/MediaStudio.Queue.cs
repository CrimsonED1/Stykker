using System.Text.Json;
using System.Text.Json.Serialization;

namespace StykkerLlm.Core;

// Ein Auftrag, der wartet. Seine Id wird später die des Ergebnisses.
public sealed class MediaQueued
{
    public string Id { get; set; } = "";
    public string ModelName { get; set; } = "";
    public string Family { get; set; } = "";
    public MediaRequest Request { get; set; } = new();
    public DateTime Added { get; set; }

    [JsonIgnore] public MediaKind Kind => MediaFamily.KindOf(Family);
}

// Aufträge der Reihe nach, einer zugleich. Die Liste steht in media-queue.json und geht nach einem Neustart weiter.
public sealed partial class MediaStudio
{
    public const int MaxQueue = 30;
    internal TimeSpan QueueCheck { get; init; } = TimeSpan.FromSeconds(10);
    internal TimeSpan StuckAfter { get; init; } = TimeSpan.FromMinutes(5);

    private readonly string _queueFile;
    private readonly List<MediaQueued> _queue;
    private string _waiting = "";          // warum der erste noch nicht läuft
    private DateTime _waitingSince;
    private bool _told, _closing;
    private Timer? _queueTimer;

    public event Action? Settled;          // ein Auftrag ist zu Ende, und keiner wartet mehr
    public event Action<string>? Stuck;    // die Liste kommt seit StuckAfter nicht weiter, mit dem Grund

    public IReadOnlyList<MediaQueued> Queue { get { lock (_gate) return _queue.ToArray(); } }
    public string QueueWaiting { get { lock (_gate) return _waiting; } }

    private List<MediaQueued> LoadQueue()
    {
        try
        {
            if (File.Exists(_queueFile))
                return (JsonSerializer.Deserialize<List<MediaQueued>>(File.ReadAllText(_queueFile), MediaJson.Options) ?? new())
                    .Where(q => q is { Request.Text: not null } && IdPattern().IsMatch(q.Id) && _results.All(r => r.Id != q.Id)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { AppLog.Write($"media-queue.json: {ex.Message}"); }
        return new();
    }

    private void SaveQueue()
    {
        try { MediaJson.Write(_queueFile, _queue); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write($"media queue not saved: {ex.Message}"); }
    }

    // Nach dem Start des Servers: was vom letzten Mal wartet, geht weiter, sobald die Karte gemessen ist
    public void StartQueue()
    {
        lock (_gate) _queueTimer ??= new Timer(_ => Pump(), null, QueueCheck, QueueCheck);
    }

    // Sofort starten, wenn nichts läuft und nichts wartet, sonst hinten anstellen
    public (string? Id, string Message, bool Queued) Submit(MediaRequest request)
    {
        lock (_gate)
        {
            if (_live != null || _queue.Count > 0)
            {
                if (_models.FirstOrDefault(x => x.Id == request.ModelId) is not { } m) return (null, Strings.MediaGone, false);
                if (CheckInput(m, request) is { } problem) return (null, problem, false);
                if (_queue.Count >= MaxQueue) return (null, Strings.MediaQueueFull(MaxQueue), false);
                var item = new MediaQueued { Id = NewId(DateTime.Now), ModelName = m.Name, Family = m.Family, Request = request.Copy(), Added = DateTime.Now };
                _queue.Add(item);
                SaveQueue();
                StartQueue();
                _ = Task.Run(() => { Changed?.Invoke(); Pump(); });
                return (item.Id, Strings.MediaQueuedAt(_queue.Count), true);
            }
        }
        var (id, message) = Start(request);
        return (id, message, false);
    }

    public bool RemoveQueued(string id)
    {
        lock (_gate)
        {
            if (_queue.RemoveAll(q => id.Length == 0 || q.Id == id) == 0) return false;
            _waiting = "";
            SaveQueue();
        }
        Changed?.Invoke();
        Pump();
        return true;
    }

    // „Start anyway“ für einen Auftrag, dem nur Speicher fehlt
    public bool QueuedAnyway(string id)
    {
        lock (_gate)
        {
            if (_queue.FirstOrDefault(q => q.Id == id) is not { } item) return false;
            item.Request.IgnoreMemory = true;
            SaveQueue();
        }
        Pump();
        return true;
    }

    // Fehlt dem ersten nur Speicher?
    public bool QueueOnlyMemoryMissing
    {
        get
        {
            lock (_gate)
                return _live == null && _loaded == null && _waiting.Length > 0 && _queue.Count > 0 && _models.FirstOrDefault(x => x.Id == _queue[0].Request.ModelId) is { } m
                    && CheckCard(m, false) != null && CheckCard(m, true) == null;
        }
    }

    // Die Vorlagen wartender Aufträge räumt SaveUploadAsync nicht weg
    private bool IsQueuedUpload(string name)
    {
        lock (_gate) return _queue.Any(q => q.Request.Image == name || q.Request.EndImage == name || q.Request.RefAudio == name);
    }

    // Den nächsten starten, wenn die Karte frei ist. Kommt nach jedem Auftrag, nach dem Entladen und alle QueueCheck.
    internal void Pump()
    {
        Action? after = null;
        string? stuck = null;
        lock (_gate)
        {
            if (_closing || _live != null) return;
            if (_queue.Count == 0)
            {
                // Nur für die Liste geladen: jetzt wieder frei
                if (_loaded is not { ByQueue: true, Leaving: false } idle) return;
                idle.Leaving = true;
                after = idle.Cts.Cancel;
            }
            else
            {
                var next = _queue[0];
                var m = _models.FirstOrDefault(x => x.Id == next.Request.ModelId);
                if ((m == null ? Strings.MediaGone : CheckInput(m, next.Request)) is { } problem) after = Fail(next, problem);
                else if (_loaded is { Leaving: false } other && other.ModelId != m!.Id)
                {
                    other.Leaving = true;
                    after = other.Cts.Cancel;
                    Wait(Strings.MediaUnloading);
                }
                else if (CheckCard(m!, next.Request.IgnoreMemory) is { } card)
                {
                    bool news = Wait(card);
                    if (!_told && DateTime.Now - _waitingSince >= StuckAfter) (_told, stuck) = (true, card);
                    if (!news && stuck == null) return;
                }
                else
                {
                    // Braucht der übernächste dasselbe Modell, bleibt es dazwischen geladen
                    if (_loaded == null && MediaFamily.CanKeep(m!.Family) && _queue.Count > 1 && _queue[1].Request.ModelId == m.Id) LoadLocked(m).ByQueue = true;
                    try
                    {
                        after = Begin(m!, next.Request, next.Id);
                        _queue.RemoveAt(0);
                        SaveQueue();
                        (_waiting, _told) = ("", false);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { after = Fail(next, ex.Message); }
                }
            }
        }
        after?.Invoke();
        Changed?.Invoke();
        if (stuck != null) Stuck?.Invoke(stuck);
    }

    private bool Wait(string why)
    {
        if (_waiting == why) return false;
        if (_waiting.Length == 0) (_waitingSince, _told) = (DateTime.Now, false);
        _waiting = why;
        return true;
    }

    // Was nicht mehr geht (Modell oder Vorlage weg), steht als gescheitertes Ergebnis in der Galerie statt still zu verschwinden
    private Action Fail(MediaQueued item, string problem)
    {
        _queue.Remove(item);
        SaveQueue();
        _waiting = "";
        var r = new MediaResult { Id = item.Id, ModelName = item.ModelName, Family = item.Family, Request = item.Request, Created = DateTime.Now, Status = "error", Error = problem };
        _results.RemoveAll(x => x.Id == r.Id);
        _results.Insert(0, r);
        try { MediaJson.Write(Path.Combine(_root, r.Id, "result.json"), r); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write($"media result not saved: {ex.Message}"); }
        return () => { Finished?.Invoke(r); AfterJob(); };
    }

    private void AfterJob()
    {
        bool last;
        lock (_gate) last = _queue.Count == 0 && _live == null;
        if (last) Settled?.Invoke();
        Pump();
    }
}
