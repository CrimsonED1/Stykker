using System.Globalization;
using System.Reflection;

namespace Stykker.Shared;

// Welcher Stand läuft: die Version des Werkzeugs und der Commit, aus dem es gebaut ist. Den Commit schreibt der Build in
// diese Assembly (Stykker.Shared.csproj); ohne git bleibt er leer, dann steht nur die Version da.
public sealed record BuildInfo(string Version, string Commit = "", DateTimeOffset? CommittedAt = null, bool Changed = false)
{
    // Die Version kommt aus der Assembly des Werkzeugs (im Hub hat LLM eine andere als der Hub), der Commit gilt für alle
    public static BuildInfo Of(Assembly tool)
    {
        var version = tool.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";
        var meta = typeof(BuildInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToList();
        return Parse(version, meta.FirstOrDefault(m => m.Key == "StykkerCommit")?.Value, meta.Any(m => m.Key == "StykkerChanges"));
    }

    // commit: "<Kurzform> <Zeitpunkt nach ISO 8601>", wie git ihn ausgibt
    public static BuildInfo Parse(string version, string? commit, bool changed)
    {
        var parts = (commit ?? "").Trim().Split(' ', 2);
        if (parts[0].Length == 0) return new BuildInfo(version);
        DateTimeOffset? at = parts.Length > 1 && DateTimeOffset.TryParse(parts[1], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;
        return new BuildInfo(version, parts[0], at, changed);
    }

    // Für die Leiste: "4f7da3a · 23 Dec", mit "+" bei Änderungen ohne Commit; ohne Commit "v0.4.0"
    public string Label => Commit.Length == 0 ? "v" + Version : Mark + (CommittedAt is { } t ? " · " + t.ToLocalTime().ToString("d MMM", CultureInfo.InvariantCulture) : "");

    // Vollständig: "0.4.0 · 4f7da3a · 2026-12-23 07:12"
    public string Text => Commit.Length == 0 ? Version
        : $"{Version} · {Mark}" + (CommittedAt is { } t ? " · " + t.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "");

    // Als Hinweis beim Zeigen
    public string Tip => Commit.Length == 0 ? "Version " + Version
        : $"Version {Version}, built from commit {Commit}" + (CommittedAt is { } t ? " of " + t.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "")
          + (Changed ? ", with changes that are not committed" : "");

    private string Mark => Commit + (Changed ? "+" : "");
}
