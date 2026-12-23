namespace StykkerDisplay;

// Schalten und Merken. Jede Änderung durch den Benutzer landet in settings.json; beim Start und wenn ein Monitor neu
// auftaucht (TV eingeschaltet), wird der gemerkte Zustand wieder hergestellt.
public static class Controller
{
    public static Monitor? Find(string query)
    {
        var list = Displays.List();
        return list.FirstOrDefault(m => m.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
               ?? list.FirstOrDefault(m => m.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
               ?? list.FirstOrDefault(m => m.Id.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Schaltet einen Monitor und merkt sich den Wunsch – erst nach dem Schalten: schlägt es fehl (etwa der letzte
    /// aktive Monitor), bleibt der alte Wunsch stehen, statt bei jedem Start erneut zu scheitern.</summary>
    public static void Set(Monitor m, bool on)
    {
        var settings = Settings.Load();
        var s = settings.For(m);
        if (!on && m.Active)
            s.LastMode = Displays.CurrentMode(m) ?? s.LastMode;

        SwitchTo(m, on, s.LastMode);

        s.On = on;
        settings.Save();
    }

    private static void SwitchTo(Monitor m, bool on, SourceMode? mode)
    {
        if (on == m.Active) return;
        Log.Write($"{(on ? "on " : "off")} {m.Name}");
        if (on) Displays.Enable(m, mode);
        else Displays.Disable(m);
    }

    /// <summary>Stellt den gemerkten Zustand her, für alle oder nur für die genannten Monitore.</summary>
    public static void ApplySaved(ISet<string>? only = null)
    {
        var settings = Settings.Load();
        foreach (var m in Displays.List())
        {
            if (only is not null && !only.Contains(m.Id)) continue;
            if (!settings.Monitors.TryGetValue(m.Id, out var s)) continue;
            if (s.On == m.Active) continue;
            try
            {
                if (!s.On) s.LastMode = Displays.CurrentMode(m) ?? s.LastMode;
                SwitchTo(m, s.On, s.LastMode);
            }
            catch (Exception ex)
            {
                Log.Write($"apply {m.Name}: {ex.Message}");
            }
        }
        settings.Save();
    }

    private static string LayoutKey(IEnumerable<string> ids) =>
        string.Join("|", ids.Select(i => i.ToUpperInvariant()).Order(StringComparer.Ordinal));

    private static string Describe(IReadOnlyDictionary<string, Position> pos, IEnumerable<Monitor> monitors) =>
        string.Join(", ", pos.OrderBy(kv => kv.Value.X).ThenBy(kv => kv.Value.Y).Select(kv =>
            $"{monitors.FirstOrDefault(m => m.Id.Equals(kv.Key, StringComparison.OrdinalIgnoreCase))?.Name ?? "?"} @{kv.Value.X},{kv.Value.Y}"));

    /// <summary>Merkt die jetzige Anordnung für den jetzigen Satz aktiver Monitore (schreibt nur bei einer Änderung).</summary>
    public static void RememberLayout()
    {
        var now = Displays.ActivePositions();
        if (now.Count < 2) return; // ein Monitor hat keine Anordnung
        var settings = Settings.Load();
        var key = LayoutKey(now.Keys);
        if (settings.Layouts.TryGetValue(key, out var old) && old.Count == now.Count
            && now.All(kv => old.TryGetValue(kv.Key, out var p) && p == kv.Value))
            return;
        settings.Layouts[key] = now;
        settings.Save();
        Log.Write($"layout remembered: {Describe(now, Displays.List())}");
    }

    /// <summary>Stellt die gemerkte Anordnung für den jetzigen Satz aktiver Monitore her. Gibt zurück, ob geändert.</summary>
    public static bool RestoreLayout()
    {
        var now = Displays.ActivePositions();
        if (now.Count < 2) return false;
        var settings = Settings.Load();
        if (!settings.Layouts.TryGetValue(LayoutKey(now.Keys), out var want)) return false;
        if (now.All(kv => want.TryGetValue(kv.Key, out var p) && p == kv.Value)) return false;
        var monitors = Displays.List();
        Log.Write($"layout restored: {Describe(now, monitors)} -> {Describe(want, monitors)}");
        return Displays.ApplyPositions(want);
    }

    public static bool Automatic => Settings.Load().Automatic;

    /// <summary>Schaltet die ganze Automatik an oder aus (gilt für App und Modul, liegt in settings.json).</summary>
    public static void SetAutomatic(bool on)
    {
        var settings = Settings.Load();
        if (settings.Automatic == on) return;
        settings.Automatic = on;
        settings.Save();
        Log.Write($"automatic {(on ? "on" : "off")}");
    }

    /// <summary>Ob ein gemerkter Monitor gerade anders geschaltet ist als gewünscht (ohne zu schreiben).</summary>
    public static bool Deviates(IEnumerable<Monitor> monitors)
    {
        var settings = Settings.Load();
        return monitors.Any(m => settings.Monitors.TryGetValue(m.Id, out var s) && s.On != m.Active);
    }

    /// <summary>Hat der Benutzer in den Windows-Einstellungen geschaltet, gilt das als neuer Wunsch.</summary>
    public static void AdoptActual(IEnumerable<Monitor> monitors)
    {
        var settings = Settings.Load();
        var changed = false;
        foreach (var m in monitors)
        {
            if (!settings.Monitors.TryGetValue(m.Id, out var s) || s.On == m.Active) continue;
            Log.Write($"adopt {m.Name} = {(m.Active ? "on" : "off")} (changed outside)");
            s.On = m.Active;
            changed = true;
        }
        if (changed) settings.Save();
    }
}
