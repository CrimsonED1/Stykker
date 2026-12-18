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
