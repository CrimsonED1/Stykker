namespace StykkerLlm.Core;

// Ein laufender Lauf für Oberflächen: Zeit, Runden (aus den Ereignissen), Aufnahme
public sealed class AgentLive
{
    private int _rounds;
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public DateTime Start { get; init; }
    public string Phase { get; set; } = "starting";   // starting | running | finishing
    public string Recording { get; set; } = "";
    public int Rounds => Volatile.Read(ref _rounds);
    internal void AddRound() => Interlocked.Increment(ref _rounds);
}

// Agent-Läufe aus Stykker heraus: nur einer gleichzeitig, und nicht während Modelltests laufen. Ziel ist ein Server, der
// online sein muss (sonst wird der Lauf mit Notiz übersprungen). Während des Laufs läuft eine Aufnahme des Ziels mit der
// Marke „agent run <name>“. Ergebnis: Lauf-Ordner unter agent-runs (siehe AgentRunStore).
public sealed class AgentRunQueue
{
    private readonly AppPaths _paths;
    private readonly MonitorEngine _engine;
    private readonly Func<bool> _evalRunning;
    private readonly object _gate = new();
    private AgentLive? _live;

    // Ereignis bei jeder Änderung (Start, Runden, Ende); kommt aus Hintergrundthreads
    public event Action? Changed;

    public AgentRunQueue(AppPaths paths, MonitorEngine engine, Func<bool> evalRunning)
    {
        _paths = paths;
        _engine = engine;
        _evalRunning = evalRunning;
    }

    public AgentLive? Current { get { lock (_gate) return _live; } }

    public IReadOnlyList<AgentProfile> Profiles => AgentProfiles.Load(_paths).Profiles;

    // Oberflächen neu zeichnen lassen (z. B. nach einer Bewertung)
    public void NotifyChanged() => Changed?.Invoke();

    // Startet einen Lauf. Liefert die Kennung (auch bei übersprungenem Lauf, dann mit Notiz) oder null mit Begründung.
    public (string? Id, string Message) Start(string profileId, string serverKey)
    {
        if (_evalRunning()) return (null, Strings.AgentRunEvalBusy);
        var profile = Profiles.FirstOrDefault(p => p.Id == profileId);
        if (profile == null) return (null, Strings.AgentRunNoProfile);
        if (!profile.Enabled || profile.Program.Trim().Length == 0) return (null, Strings.AgentRunProfileIncomplete);
        if (!Directory.Exists(profile.Task)) return (null, Strings.AgentRunNoTask);
        var server = _engine.Servers.FirstOrDefault(s => s.Key == serverKey);
        if (server == null) return (null, Strings.AgentRunNoServer);

        var start = DateTime.Now;
        AgentLive live;
        lock (_gate)
        {
            if (_live != null) return (null, Strings.AgentRunBusy);
            // Kennung und Ordner gleich reservieren: der Lauf erscheint sofort in der Liste
            var id = AgentRunStore.NewId(_paths, start, profile.Name);
            var rec = NewRecord(profile, server, id, start);
            if (!server.Online)
            {
                rec.Status = "skipped";
                rec.Note = Strings.AgentRunSkippedOffline;
                AgentRunStore.Write(_paths, rec);
                Changed?.Invoke();
                return (id, rec.Note);
            }
            AgentRunStore.Write(_paths, rec);
            live = new AgentLive { Id = id, Name = profile.Name, Start = start };
            _live = live;
        }
        Changed?.Invoke();
        _ = Task.Run(() => ExecuteAsync(profile, server.Key, live));
        return (live.Id, "");
    }

    private AgentRunRecord NewRecord(AgentProfile profile, ServerWatcher server, string id, DateTime start) => new()
    {
        Id = id, Name = profile.Name, Command = AgentProfiles.DisplayCommand(profile),
        Task = Path.GetFileName(profile.Task.TrimEnd('\\', '/')), Profile = profile.Name,
        ServerKey = server.Key, Model = server.Model,
        Engine = ServerSubtitle.EngineOf(server.Info.Program, server.Kind, server.Props?.BuildInfo),
        Build = server.Props?.BuildInfo ?? "", Start = start, TimeoutMin = profile.TimeoutMin,
        Output = AgentProfiles.IsKnownOutput(profile.Output) ? profile.Output : AgentProfiles.Plain,
        Status = "running",
    };

    private async Task ExecuteAsync(AgentProfile profile, string serverKey, AgentLive live)
    {
        var rec = AgentRunStore.Read(_paths, live.Id) ?? new AgentRunRecord { Id = live.Id, Name = profile.Name, Start = live.Start };
        try
        {
            var dir = AgentRunStore.Dir(_paths, live.Id)!;
            var work = Path.Combine(dir, "work");
            var events = Path.Combine(dir, "events.jsonl");
            var stderr = Path.Combine(dir, "stderr.log");
            AgentRunStore.CopyTree(profile.Task, work);
            var server = _engine.Servers.FirstOrDefault(s => s.Key == serverKey);
            if (server == null || !server.Online)
            {
                rec.Status = "skipped";
                rec.Note = Strings.AgentRunSkippedOffline;
                return;
            }

            // Aufnahme des Ziels und Marke; ohne Aufnahme läuft der Agent trotzdem, mit Notiz
            var session = _engine.StartRecording(server, out var problem);
            if (session != null) { rec.Recording = session.Id; rec.RecordingFile = session.File; }
            else if (problem != null) rec.Note = problem;
            _engine.MarkRecording("agent run " + profile.Name);
            live.Recording = session?.Id ?? "";
            live.Phase = "running";
            Changed?.Invoke();
            AgentRunStore.Write(_paths, rec);
            AppLog.Write($"agent run started: {profile.Name}");

            var args = AgentProfiles.Expand(profile, work, AgentProfiles.EffectivePrompt(profile), server.Model, server.Url);
            var outcome = await AgentProcess.RunAsync(profile.Program, args, work, events, stderr,
                TimeSpan.FromMinutes(Math.Max(1, profile.TimeoutMin)),
                line => { if (line.Contains("\"turn_start\"", StringComparison.Ordinal)) live.AddRound(); Changed?.Invoke(); },
                CancellationToken.None).ConfigureAwait(false);

            live.Phase = "finishing";
            Changed?.Invoke();
            if (session != null)
            {
                var sum = await _engine.StopRecordingAsync(session, quiet: true).ConfigureAwait(false);
                if (sum != null) { rec.Recording = sum.Id; rec.RecordingFile = sum.File; }
            }

            rec.Stats = AgentRunStats.Compute(events, work, rec.Output, AgentProfiles.EffectiveExpect(profile));
            if (rec.Stats.FinalImage is { } img)
            {
                File.Copy(Path.Combine(work, img.Replace('/', Path.DirectorySeparatorChar)), Path.Combine(dir, "final.png"), overwrite: true);
                rec.Image = "final.png";
            }
            rec.End = DateTime.Now;
            rec.Minutes = Math.Round((rec.End.Value - rec.Start).TotalMinutes, 1);
            rec.TimedOut = outcome.TimedOut;
            rec.ExitCode = outcome.ExitCode;
            if (outcome.StartFailed) { rec.Status = "error"; rec.Note = outcome.Problem; }
            else rec.Status = outcome.TimedOut ? "timeout" : outcome.ExitCode == 0 ? "done" : "error";
            AppLog.Write($"agent run finished: {profile.Name} ({rec.Status})");
        }
        catch (Exception ex)
        {
            rec.Status = "error";
            rec.Note = ex.Message;
            AppLog.Write($"agent run failed: {profile.Name}: {ex.Message}");
        }
        finally
        {
            try { AgentRunStore.Write(_paths, rec); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            lock (_gate) _live = null;
            Changed?.Invoke();
        }
    }
}
