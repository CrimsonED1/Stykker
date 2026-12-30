namespace StykkerLlm.Core;

// Grafikspeicher (GB) und Auslastung (Prozent, null = nicht gemessen) eines Prozesses auf der Karte
public sealed record GpuProcessRow(int Pid, string Name, double Gb, double? Percent = null);

// Was ein Python-Programm auf der Karte wohl tut – aus Modellname, Ordner und Skriptname geraten, sonst Unknown
public enum GpuModelKind { Unknown, Speech, Transcription, Image, Training, Sound, Video }

// Ein Modell, das ohne erkannte Server-API auf der Karte rechnet (z. B. eine Sprachausgabe als Python-Skript).
// Title = Modell aus der Befehlszeile, sonst der Projektordner oder das Skript; Detail = Skript und Programm.
public sealed record GpuModel(int Pid, long StartTicks, string Title, string Detail, GpuModelKind Kind, double VramGb, double MaxVramGb,
    double? GpuPercent, int? Port, DateTime? StartedAt);

// Findet Python-Prozesse mit nennenswertem Grafikspeicher, die keiner der erkannten Server sind. Die Server-Erkennung
// (ServerDiscovery) geht von lauschenden Ports aus; ein Skript, das ein Modell direkt mit PyTorch lädt, hat keinen.
// Nicht threadsicher: ein Durchlauf nach dem anderen (Hintergrund-Task der Engine, alle 5 s).
public sealed class GpuModelWatch
{
    // darunter hält ein Prozess kaum mehr als die CUDA-Laufzeit selbst
    public const double MinGb = 0.3;
    private const int MaxDepth = 4;

    private sealed class Entry { public string Title = "", Detail = ""; public GpuModelKind Kind; public double MaxGb; public int Seen; }

    private readonly IPlatform _platform;
    private readonly Dictionary<(int Pid, long Start), Entry> _known = new();

    public GpuModelWatch(IPlatform platform) => _platform = platform;

    public static bool IsPython(string name) =>
        name.ToLowerInvariant() is var n && (n is "python" or "pythonw" or "python3" or "py" || n.StartsWith("python3.", StringComparison.Ordinal));

    // serverPids: erkannte Server, ihre Engines und die gerade gestarteten; sie und ihre Kindprozesse haben eigene Karten
    public IReadOnlyList<GpuModel> Update(IReadOnlyList<GpuProcessRow>? rows, IReadOnlySet<int> serverPids)
    {
        var result = new List<GpuModel>();
        var alive = new HashSet<(int, long)>();
        IReadOnlyList<ListenerInfo>? listeners = null;
        foreach (var r in rows ?? Array.Empty<GpuProcessRow>())
        {
            if (r.Gb < MinGb || !IsPython(r.Name)) continue;
            if (_platform.ProcessStartTicks(r.Pid) is not long start) continue;
            var key = (r.Pid, start);
            alive.Add(key);
            if (BelongsToServer(r.Pid, serverPids)) { _known.Remove(key); continue; }
            if (!_known.TryGetValue(key, out var e))
            {
                // Befehlszeile nur einmal je Prozess lesen, Geheimnisse sofort schwärzen
                var d = ServerDiscovery.Sanitize(_platform.ReadProcess(r.Pid));
                var parentImage = d is { ParentPid: > 4 } ? _platform.ReadProcessBasic(d.ParentPid)?.ImagePath : null;
                var (title, detail, kind) = Describe(d, parentImage, r.Name);
                _known[key] = e = new Entry { Title = title, Detail = detail, Kind = kind };
            }
            e.Seen++;
            e.MaxGb = Math.Max(e.MaxGb, r.Gb);
            // Mit offenem Port kann es ein Server sein, dessen Erkennung noch wartet (ServerDiscovery.SettleTime und Proben):
            // erst ab der dritten Lesung zeigen, damit er nicht kurz doppelt auftaucht
            listeners ??= _platform.ReadListeners();
            int? port = listeners.Where(l => l.Pid == r.Pid).Select(l => (int?)l.Port).Min();
            if (port != null && e.Seen < 3) continue;
            result.Add(new GpuModel(r.Pid, start, e.Title, e.Detail, e.Kind, r.Gb, e.MaxGb, r.Percent, port, StartOf(start)));
        }
        foreach (var k in _known.Keys.Where(k => !alive.Contains(k)).ToList()) _known.Remove(k);
        return result.OrderByDescending(m => m.VramGb).ToList();
    }

    private static DateTime? StartOf(long ticks)
    {
        try { return ticks > 0 ? DateTime.FromFileTime(ticks) : null; }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private bool BelongsToServer(int pid, IReadOnlySet<int> serverPids)
    {
        for (int depth = 0; depth < MaxDepth && pid > 4; depth++)
        {
            if (serverPids.Contains(pid)) return true;
            pid = _platform.ReadProcessBasic(pid)?.ParentPid ?? 0;
        }
        return false;
    }

    private static readonly HashSet<string> ModelOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--model", "--model-path", "--model-id", "--model-name", "--model-dir", "--model-name-or-path", "--pretrained-model-name-or-path",
        "--ckpt", "--ckpt-path", "--checkpoint",
    };

    // Ordner, die nichts über das Programm sagen: der Ordner darüber gibt den Namen
    private static readonly HashSet<string> GenericFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "src", "app", "bin", "scripts", "script", "tools", "examples", "demo", "server", "serve", "venv", ".venv", "env", "lib", "site-packages",
        "temp", "tmp", "scratchpad",
    };

    // Name, Unterzeile und Art aus Befehlszeile, Arbeitsordner und Elternprozess. Bei einer venv ist der rechnende Prozess
    // das Python des Systems und die venv steht nur im Elternprozess (Starter) oder im ersten Teil der Befehlszeile.
    internal static (string Title, string Detail, GpuModelKind Kind) Describe(ProcessDetails? d, string? parentImage, string exeName)
    {
        var toks = CmdLine.Split(d?.CommandLine);
        string? script = null, module = null;
        int i = 1;
        for (; i < toks.Count && script == null && module == null; i++)
        {
            var t = toks[i];
            if (t == "-m") { module = i + 1 < toks.Count ? toks[++i] : null; continue; }
            if (t == "-c") { i++; break; }                      // Programmtext: weder zeigen noch auswerten
            if (t is "-X" or "-W") { i++; continue; }           // Optionen von Python mit Wert
            if (!t.StartsWith('-')) script = t;
        }
        string? model = null;
        for (; i < toks.Count && model == null; i++)
        {
            int eq = toks[i].IndexOf('=');
            var name = (eq > 0 ? toks[i][..eq] : toks[i]).Replace('_', '-');
            if (!ModelOptions.Contains(name)) continue;
            var value = eq > 0 ? toks[i][(eq + 1)..] : i + 1 < toks.Count ? toks[i + 1] : "";
            if (value.Length > 0 && !value.StartsWith('-')) model = ProcPath.FileName(value.TrimEnd('\\', '/'));
        }

        var scriptPath = script == null ? null : IsRooted(script) ? script : (d?.WorkingDir ?? "") + "\\" + script;
        // Die Ordner, die das Projekt nennen können: der des Skripts, der der venv, der Arbeitsordner
        var folders = new[] { Project(scriptPath), VenvProject(toks.Count > 0 ? toks[0] : null), VenvProject(parentImage), VenvProject(d?.ImagePath),
                              script == null ? Project((d?.WorkingDir ?? "") + "\\x") : null }
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var file = script == null ? null : ProcPath.FileName(script);

        // Ein Ordner, der die Art verrät, geht vor (Skript in einem Temp-Ordner, venv im Ordner des Modells)
        var folder = folders.FirstOrDefault(f => KindOf(f) != GpuModelKind.Unknown) ?? folders.FirstOrDefault();
        var title = model ?? module ?? folder ?? file ?? exeName;
        var kind = new[] { model, module, folder, file }.Select(KindOf).FirstOrDefault(k => k != GpuModelKind.Unknown);
        // ComfyUI rechnet Bilder und Videos: nennt die Befehlszeile ein Videomodell (Ordner, Pfadliste), ist es Video
        if (kind == GpuModelKind.Image && toks.Skip(1).Any(t => KindOf(t) == GpuModelKind.Video)) kind = GpuModelKind.Video;
        return (title, ServerSubtitle.Of(title, "Python", model != null ? folder : null, file ?? module), kind);
    }

    private static bool IsRooted(string p) => p.StartsWith('/') || p.StartsWith('\\') || (p.Length > 1 && p[1] == ':');

    // Der unterste Ordner über der Datei, der etwas aussagt; Laufwerke und allgemeine Namen zählen nicht
    private static string? Project(string? filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return null;
        return filePath.Split('\\', '/').SkipLast(1).Reverse()
            .FirstOrDefault(p => p.Length > 0 && p is not ("." or "..") && !p.EndsWith(':') && !GenericFolders.Contains(p));
    }

    // „E:\tts\venv\Scripts\python.exe“ → „tts“; null, wenn das Python in keiner venv liegt
    private static string? VenvProject(string? pythonPath)
    {
        var parts = (pythonPath ?? "").Split('\\', '/');
        return parts.Length >= 4 && parts[^2].ToLowerInvariant() is "scripts" or "bin" && parts[^3].Contains("env", StringComparison.OrdinalIgnoreCase)
            ? Project(pythonPath) : null;
    }

    // Ganze Wörter vergleichen („tts“ in „qwen3-tts“), nicht Teile davon
    internal static GpuModelKind KindOf(string? text)
    {
        if (string.IsNullOrEmpty(text)) return GpuModelKind.Unknown;
        var words = System.Text.RegularExpressions.Regex.Split(text.ToLowerInvariant(), "[^a-z]+");
        if (words.Any(w => w is "train" or "training" or "finetune" or "lora" or "axolotl" or "unsloth")) return GpuModelKind.Training;
        if (words.Any(w => w is "whisper" or "whisperx" or "asr" or "stt" or "transcribe" or "parakeet")) return GpuModelKind.Transcription;
        if (words.Any(w => w is "tts" or "xtts" or "voice" or "voicedesign" or "speech" or "kokoro" or "piper" or "chatterbox" or "orpheus" or "bark")) return GpuModelKind.Speech;
        if (words.Any(w => w is "soundeffect" or "sfx" or "audiogen" or "musicgen" or "mmaudio")) return GpuModelKind.Sound;
        if (words.Any(w => w is "wan" or "ltx" or "ltxv" or "hunyuanvideo" or "cogvideox" or "mochi")) return GpuModelKind.Video;
        if (System.Text.RegularExpressions.Regex.IsMatch(text, "(z|ming|qwen)[-_ ]image", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return GpuModelKind.Image;
        if (words.Any(w => w is "comfyui" or "diffusion" or "diffusers" or "flux" or "sdxl")) return GpuModelKind.Image;
        return GpuModelKind.Unknown;
    }
}
