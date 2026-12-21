namespace StykkerLlm.Core;

// Startkarte für den leeren Monitor (UI-Top-10, Platz 13): „Setup N of 5 ready“ – GPU, llama-server, Modellordner,
// Proxy, Telefon – je mit Zustand als Wort und Symbol und einem Knopf. Reine Rechnung bis auf FindProgram (Dateisystem).
public sealed record SetupItem(string Name, bool Ready, string Text, string Button, string Href)
{
    public string Word => Ready ? Strings.SetupReady : Strings.SetupMissing;
    public string Icon => Ready ? "r-ok" : "r-err";
}

public static class SetupCheck
{
    // Ein Programm als vollständiger Pfad oder aus PATH (unter Windows auch mit .exe); null = nicht gefunden
    public static string? FindProgram(string? nameOrPath, string? pathVar = null)
    {
        if (string.IsNullOrWhiteSpace(nameOrPath)) return null;
        var n = nameOrPath.Trim().Trim('"');
        if (Path.IsPathFullyQualified(n)) return File.Exists(n) ? n : null;
        var names = OperatingSystem.IsWindows() && !n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? new[] { n + ".exe", n } : new[] { n };
        foreach (var dir in (pathVar ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var name in names)
            {
                try { var f = Path.Combine(dir.Trim(), name); if (File.Exists(f)) return f; }
                catch (ArgumentException) { }
            }
        return null;
    }

    public static List<SetupItem> Items(string? gpuName, string? llamaServer, int? models, bool proxy, bool phone) =>
    [
        new(Strings.SetupGpu, gpuName != null, gpuName ?? Strings.SetupGpuNone, Strings.SetupGpuBtn, "gpu"),
        new(Strings.SetupLlama, llamaServer != null, llamaServer != null ? ServerSubtitle.EngineOf(llamaServer, BackendKind.LlamaCpp, null) : Strings.SetupLlamaNone, Strings.SetupSetPath, "models"),
        new(Strings.SetupModels, models is > 0, models switch { null => Strings.SetupModelsLooking, 0 => Strings.SetupModelsNone, var n => Strings.SetupModelsFound(n.Value) }, Strings.SetupSetFolder, "models"),
        new(Strings.SetupProxy, proxy, proxy ? Strings.SetupProxyOn : Strings.SetupProxyOff, Strings.SetupProxyBtn, "settings"),
        new(Strings.SetupPhone, phone, phone ? Strings.SetupPhoneOn : Strings.SetupPhoneOff, Strings.SetupPhoneBtn, "phone"),
    ];
}
