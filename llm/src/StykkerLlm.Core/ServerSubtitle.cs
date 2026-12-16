namespace StykkerLlm.Core;

// Unterzeile unter dem Namen auf Serverkarte und Profil-Kachel: welches Modell und womit es läuft,
// z. B. „Ternary-Bonsai-2-27B-PQ2_0-MTP · llama.cpp-prism“. Leere Angaben, „–“ und Wiederholungen (auch des Namens
// darüber) fallen weg.
public static class ServerSubtitle
{
    public static string Of(string title, string backend, params string?[] models)
    {
        var parts = new List<string>();
        foreach (var raw in models.Append(backend))
        {
            var m = raw?.Trim() ?? "";
            if (m.Length == 0 || m == "–" || m.Equals(title.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (!parts.Contains(m, StringComparer.OrdinalIgnoreCase)) parts.Add(m);
        }
        return string.Join(" · ", parts);
    }

    // Womit ein Programm läuft: llama-server → „llama.cpp“, oder der Ordner des Forks, wenn er anders heißt
    // („…\llama.cpp-prism\build\bin\llama-server.exe“ → „llama.cpp-prism“); ein anderes Programm mit seinem Namen
    // (z. B. „python“); Ollama, LM Studio, vLLM mit ihrem Anzeigenamen.
    public static string BackendOf(string? program, BackendKind kind)
    {
        if (kind != BackendKind.LlamaCpp || string.IsNullOrWhiteSpace(program)) return BackendProbes.DisplayName(kind);
        var parts = program.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var file = parts.Length > 0 ? parts[^1] : program;
        if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) file = file[..^4];
        if (!file.StartsWith("llama-server", StringComparison.OrdinalIgnoreCase)) return file;
        const string Base = "llama.cpp";
        var fork = parts.FirstOrDefault(p => p.StartsWith(Base, StringComparison.OrdinalIgnoreCase) && p.Length > Base.Length);
        return fork ?? BackendProbes.DisplayName(kind);
    }

    // Die Engine, die das Modell hält (Chip auf der Serverkarte): nennt sich eine Engine in /props build_info selbst
    // („basalt 0.7.3“ → „Basalt 0.7.3“), gilt dieser Name; eine llama.cpp-Build-Kennung („b6000-abc123“) ist kein Name,
    // dann wie BackendOf aus dem Programm (llama.cpp, ein Fork, python …) oder dem Backend (Ollama, LM Studio, vLLM).
    public static string EngineOf(string? program, BackendKind kind, string? buildInfo)
    {
        var b = buildInfo?.Trim() ?? "";
        if (b.Length > 0 && char.IsLetter(b[0]) && !IsLlamaBuild(b))
            return char.ToUpperInvariant(b[0]) + b[1..];
        return BackendOf(program, kind);
    }

    // llama.cpp meldet „b6000-abc123“ oder „b6000“: ein b, dann Ziffern
    private static bool IsLlamaBuild(string b) =>
        b.Length > 1 && (b[0] == 'b' || b[0] == 'B') && char.IsDigit(b[1]);
}
