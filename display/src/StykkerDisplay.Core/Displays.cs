using static StykkerDisplay.Native;

namespace StykkerDisplay;

// Ein angeschlossener Monitor. Id ist der Gerätepfad des Monitors (\\?\DISPLAY#SAM0F9F#…); er bleibt über Neustarts
// gleich, anders als \\.\DISPLAY1 …
public sealed record Monitor(string Id, string Name, bool Active, LUID AdapterId, uint TargetId);

public sealed record SourceMode(uint Width, uint Height, uint PixelFormat, int X, int Y);

public static class Displays
{
    private sealed record Config(PATH_INFO[] Paths, MODE_INFO[] Modes);

    private static Config Query(uint flags)
    {
        for (var attempt = 0; ; attempt++)
        {
            Check(GetDisplayConfigBufferSizes(flags, out var np, out var nm), "GetDisplayConfigBufferSizes");
            var paths = new PATH_INFO[np];
            var modes = new MODE_INFO[nm];
            var rc = QueryDisplayConfig(flags, ref np, paths, ref nm, modes, IntPtr.Zero);
            // Zwischen den beiden Aufrufen kann sich die Anordnung ändern; dann einfach noch einmal.
            if (rc == ERROR_INSUFFICIENT_BUFFER && attempt < 5) continue;
            Check(rc, "QueryDisplayConfig");
            return new Config(paths[..(int)np], modes[..(int)nm]);
        }
    }

    private static void Check(int rc, string what)
    {
        if (rc != ERROR_SUCCESS)
            throw new InvalidOperationException($"{what} failed (error {rc}).");
    }

    private static (string Name, string Path) TargetName(LUID adapter, uint targetId)
    {
        var req = new TARGET_DEVICE_NAME
        {
            header = new DEVICE_INFO_HEADER
            {
                type = DEVICE_INFO_GET_TARGET_NAME,
                size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<TARGET_DEVICE_NAME>(),
                adapterId = adapter,
                id = targetId,
            },
        };
        return DisplayConfigGetDeviceInfo(ref req) == ERROR_SUCCESS
            ? (req.monitorFriendlyDeviceName ?? "", req.monitorDevicePath ?? "")
            : ("", "");
    }

    /// <summary>Alle angeschlossenen Monitore, aktiv oder nicht.</summary>
    public static List<Monitor> List()
    {
        var all = Query(QDC_ALL_PATHS);
        var result = new List<Monitor>();
        foreach (var p in all.Paths)
        {
            var t = p.targetInfo;
            if (t.targetAvailable == 0) continue;
            if (result.Any(m => m.AdapterId.Same(t.adapterId) && m.TargetId == t.id)) continue;

            var (name, path) = TargetName(t.adapterId, t.id);
            if (path.Length == 0) continue;

            var active = all.Paths.Any(q => (q.flags & DISPLAYCONFIG_PATH_ACTIVE) != 0
                                            && q.targetInfo.adapterId.Same(t.adapterId) && q.targetInfo.id == t.id);
            result.Add(new Monitor(path, name.Length > 0 ? name : "Monitor", active, t.adapterId, t.id));
        }
        // Gleiche Namen unterscheidbar machen (zwei gleiche Modelle).
        foreach (var g in result.GroupBy(m => m.Name).Where(g => g.Count() > 1))
        {
            var i = 1;
            foreach (var m in g.ToList())
                result[result.IndexOf(m)] = m with { Name = $"{m.Name} ({i++})" };
        }
        return result;
    }

    private static bool IsTarget(in PATH_INFO p, Monitor m) =>
        p.targetInfo.adapterId.Same(m.AdapterId) && p.targetInfo.id == m.TargetId;

    /// <summary>Der aktuelle Quell-Modus (Auflösung, Position) eines aktiven Monitors, damit er beim Einschalten
    /// wieder an dieselbe Stelle kommt.</summary>
    public static SourceMode? CurrentMode(Monitor m)
    {
        var cfg = Query(QDC_ONLY_ACTIVE_PATHS);
        foreach (var p in cfg.Paths)
        {
            if (!IsTarget(p, m)) continue;
            var idx = p.sourceInfo.modeInfoIdx;
            if (idx == MODE_IDX_INVALID || idx >= cfg.Modes.Length) return null;
            var mode = cfg.Modes[idx];
            return new SourceMode(mode.Width, mode.Height, mode.PixelFormat, mode.X, mode.Y);
        }
        return null;
    }

    /// <summary>Die Position jedes aktiven Monitors, Schlüssel: Gerätepfad.</summary>
    public static Dictionary<string, Position> ActivePositions()
    {
        var cfg = Query(QDC_ONLY_ACTIVE_PATHS);
        var result = new Dictionary<string, Position>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in cfg.Paths)
        {
            var idx = p.sourceInfo.modeInfoIdx;
            if (idx == MODE_IDX_INVALID || idx >= cfg.Modes.Length) continue;
            var (_, path) = TargetName(p.targetInfo.adapterId, p.targetInfo.id);
            if (path.Length == 0) continue;
            result[path] = new Position(cfg.Modes[idx].X, cfg.Modes[idx].Y);
        }
        return result;
    }

    /// <summary>Setzt die aktiven Monitore auf die genannten Positionen (Auflösung bleibt). Gibt zurück, ob etwas
    /// geändert wurde.</summary>
    public static bool ApplyPositions(IReadOnlyDictionary<string, Position> want)
    {
        var cfg = Query(QDC_ONLY_ACTIVE_PATHS);
        var modes = cfg.Modes.ToArray();
        var changed = false;
        foreach (var p in cfg.Paths)
        {
            var idx = p.sourceInfo.modeInfoIdx;
            if (idx == MODE_IDX_INVALID || idx >= modes.Length) continue;
            var (_, path) = TargetName(p.targetInfo.adapterId, p.targetInfo.id);
            if (!want.TryGetValue(path, out var pos)) continue;
            if (modes[idx].X == pos.X && modes[idx].Y == pos.Y) continue;
            modes[idx].X = pos.X;
            modes[idx].Y = pos.Y;
            changed = true;
        }
        if (!changed) return false;
        Check(Apply(cfg.Paths, modes), "SetDisplayConfig");
        return true;
    }

    private static int Apply(PATH_INFO[] paths, MODE_INFO[] modes) =>
        SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Length, modes,
            SDC_APPLY | SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES | SDC_SAVE_TO_DATABASE);

    /// <summary>Schaltet einen Monitor ab (nimmt ihn aus dem Desktop). Der letzte aktive Monitor bleibt an.</summary>
    public static void Disable(Monitor m)
    {
        var cfg = Query(QDC_ONLY_ACTIVE_PATHS);
        var keep = cfg.Paths.Where(p => !IsTarget(p, m)).ToArray();
        if (keep.Length == cfg.Paths.Length) return; // ist schon aus
        if (keep.Length == 0)
            throw new InvalidOperationException("The last active display cannot be turned off.");

        // Erst den Pfad nur als inaktiv markieren; das nimmt Windows am zuverlässigsten an.
        var marked = cfg.Paths.ToArray();
        for (var i = 0; i < marked.Length; i++)
            if (IsTarget(marked[i], m))
                marked[i].flags &= ~DISPLAYCONFIG_PATH_ACTIVE;
        if (Apply(marked, cfg.Modes) == ERROR_SUCCESS) return;

        // Sonst ohne den Pfad und mit den Modi, die die übrigen Pfade noch brauchen.
        var (paths, modes) = Compact(keep, cfg.Modes);
        Check(Apply(paths, modes), "SetDisplayConfig");
    }

    private static (PATH_INFO[], MODE_INFO[]) Compact(PATH_INFO[] paths, MODE_INFO[] modes)
    {
        var newModes = new List<MODE_INFO>();
        uint Remap(uint idx)
        {
            if (idx == MODE_IDX_INVALID || idx >= modes.Length) return MODE_IDX_INVALID;
            newModes.Add(modes[idx]);
            return (uint)(newModes.Count - 1);
        }
        var result = paths.ToArray();
        for (var i = 0; i < result.Length; i++)
        {
            result[i].sourceInfo.modeInfoIdx = Remap(result[i].sourceInfo.modeInfoIdx);
            result[i].targetInfo.modeInfoIdx = Remap(result[i].targetInfo.modeInfoIdx);
        }
        return (result, newModes.ToArray());
    }

    /// <summary>Schaltet einen Monitor ein (erweitert den Desktop), auf Wunsch mit dem gemerkten Modus.</summary>
    public static void Enable(Monitor m, SourceMode? mode)
    {
        var active = Query(QDC_ONLY_ACTIVE_PATHS);
        if (active.Paths.Any(p => IsTarget(p, m))) return; // ist schon an

        // Ein Pfad zu diesem Monitor, dessen Quelle noch kein anderer aktiver Pfad benutzt.
        var all = Query(QDC_ALL_PATHS);
        PATH_INFO? found = null;
        foreach (var p in all.Paths)
        {
            if (!IsTarget(p, m) || p.targetInfo.targetAvailable == 0) continue;
            var used = active.Paths.Any(a => a.sourceInfo.adapterId.Same(p.sourceInfo.adapterId) && a.sourceInfo.id == p.sourceInfo.id);
            if (used) continue;
            found = p;
            break;
        }
        if (found is null)
            throw new InvalidOperationException($"No free output found for {m.Name}.");

        var path = found.Value;
        path.flags = DISPLAYCONFIG_PATH_ACTIVE;
        path.targetInfo.modeInfoIdx = MODE_IDX_INVALID;

        int rc;
        if (mode is not null)
        {
            var src = new MODE_INFO
            {
                infoType = MODE_INFO_TYPE_SOURCE,
                id = path.sourceInfo.id,
                adapterId = path.sourceInfo.adapterId,
                Width = mode.Width,
                Height = mode.Height,
                PixelFormat = mode.PixelFormat,
                X = mode.X,
                Y = mode.Y,
            };
            var modes = active.Modes.Append(src).ToArray();
            path.sourceInfo.modeInfoIdx = (uint)(modes.Length - 1);
            rc = Apply(active.Paths.Append(path).ToArray(), modes);
            if (rc == ERROR_SUCCESS) return;
        }

        // Ohne gemerkten Modus: Windows wählt Auflösung und Position aus seiner Datenbank.
        path.sourceInfo.modeInfoIdx = MODE_IDX_INVALID;
        rc = Apply(active.Paths.Append(path).ToArray(), active.Modes);
        Check(rc, "SetDisplayConfig");
    }
}
