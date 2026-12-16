using System.Globalization;

namespace StykkerLlm.Core;

// Gesundheitsbefund (UI-Top-10, Platz 8): aus den Hinweisen, die es schon gibt (verlorener Server wie TabStatus,
// SpeedHint, Paging wie StorageVerdict, CtxPressure, Überlauf in den geteilten Speicher, volles VRAM), der wichtigste
// Befund als ein Satz mit einem Knopf oben auf dem Monitor; betroffene Karten tragen den Warnstreifen.
public enum HealthLevel { Ok, Warn, Bad }

// Was ein Server zum Befund beiträgt (aus dem ServerWatcher und dem Verlauf, ohne Prozesse)
public sealed record HealthServer(string Key, string Name, BackendKind Kind, bool Online, int? SlowerPct = null, double? SpillGb = null,
    bool Paging = false, double CtxFraction = 0, int? CtxSlot = null, IReadOnlyList<LoadedModel>? Models = null, bool Busy = false);

// Action: Name der Aktion (unload, …) mit Arg/Arg2, null = nur Text
public sealed record HealthFinding(HealthLevel Level, string Text, string? ServerKey = null, string? ActionLabel = null,
    string? Action = null, string? Arg = null, string? Arg2 = null)
{
    public string Word => Level switch { HealthLevel.Ok => Strings.HealthOk, HealthLevel.Warn => Strings.HealthWarn, _ => Strings.HealthBad };
    public string Icon => Level switch { HealthLevel.Ok => "r-ok", HealthLevel.Warn => "r-full", _ => "e-crash" };
}

public static class HealthCheck
{
    // unter diesem Anteil freien Grafikspeichers gilt das VRAM als voll
    public const double VramFullShare = 0.05;

    private static string G(double gb) => gb.ToString("0.0", CultureInfo.InvariantCulture);

    public static List<HealthFinding> All(IReadOnlyList<HealthServer> servers, ServerLost? lost, DateTime now, double? vramFreeGb, double? vramTotalGb)
    {
        var res = new List<HealthFinding>();
        if (lost != null && now - lost.When < TimeSpan.FromMinutes(10))
            res.Add(new HealthFinding(HealthLevel.Bad, Strings.HealthLost(lost.Name, lost.Cause)));

        // Ollama hält ein Modell, das gerade nichts tut: Entladen ist der naheliegende Knopf, wenn das VRAM voll ist oder überläuft
        var ollama = servers.Where(s => s.Kind == BackendKind.Ollama && s.Online && !s.Busy && s.Models is { Count: > 0 })
            .SelectMany(s => s.Models!.Select(m => (Server: s, Model: m))).OrderByDescending(x => x.Model.VramBytes).FirstOrDefault();
        double ollamaGb = ollama.Model is { } om ? (om.VramBytes > 0 ? om.VramBytes : om.SizeBytes) / 1073741824.0 : 0;
        HealthFinding WithUnload(HealthFinding f) => ollama.Server == null ? f
            : f with { ActionLabel = Strings.HealthUnload(G(ollamaGb)), Action = "unload", Arg = ollama.Server.Key, Arg2 = ollama.Model.Name };

        foreach (var s in servers.Where(s => s.SpillGb is > 0.05 && s.Kind != BackendKind.Ollama))
            res.Add(WithUnload(new HealthFinding(HealthLevel.Warn, Strings.HealthSpill(s.Name, G(s.SpillGb!.Value)), s.Key)));
        if (!res.Any(r => r.Action != null) && vramFreeGb is double vf && vramTotalGb is > 0 and var vt && vf / vt < VramFullShare && ollama.Server != null)
            res.Add(WithUnload(new HealthFinding(HealthLevel.Warn, Strings.HealthVramFull(G(vf), ollama.Model.Name))));
        foreach (var s in servers.Where(s => s.Paging))
            res.Add(new HealthFinding(HealthLevel.Warn, Strings.HealthPaging(s.Name), s.Key));
        foreach (var s in servers.Where(s => s.CtxFraction >= CtxPressure.NearlyFull))
            res.Add(new HealthFinding(HealthLevel.Warn, Strings.HealthCtx(s.Name, s.CtxSlot ?? 0, (int)Math.Round(s.CtxFraction * 100)), s.Key));
        foreach (var s in servers.Where(s => s.SlowerPct is int))
            res.Add(new HealthFinding(HealthLevel.Warn, Strings.HealthSlower(s.Name, s.SlowerPct!.Value), s.Key));

        if (res.Count == 0)
            res.Add(new HealthFinding(HealthLevel.Ok, Strings.HealthAllGood(servers.Count(s => s.Online), vramFreeGb is double f ? G(f) : null)));
        // schlimmster zuerst, bei gleicher Stufe der mit Knopf
        return res.OrderByDescending(r => r.Level).ThenBy(r => r.Action == null).ToList();
    }

    // Karten mit einem Befund (Warnstreifen)
    public static HashSet<string> Flagged(IEnumerable<HealthFinding> all) =>
        all.Where(f => f.Level != HealthLevel.Ok && f.ServerKey != null).Select(f => f.ServerKey!).ToHashSet();
}
