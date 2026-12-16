namespace StykkerLlm.Core;

// Was eine laufende Anfrage gerade tut: wartet auf das erste Token, denkt, antwortet oder ruft ein Werkzeug auf
public enum ProxyLivePhase { Waiting, Thinking, Answering, Tool }

// Momentaufnahme einer laufenden Anfrage für die Anzeige. ServerKey wie ServerWatcher.Key (null = noch nicht geroutet),
// Client wie in der Anfragenliste (erster Teil des User-Agent, sonst leer). PhaseSince = Beginn der aktuellen Phase.
public sealed record ProxyLiveRequest(string? ServerKey, string Client, ProxyLivePhase Phase, string? Tool, DateTime Started, DateTime PhaseSince,
    int ReasoningDeltas, int ContentDeltas, int ToolCalls, IReadOnlyList<LiveSegment>? Past = null);

// Eine abgeschlossene Phase einer laufenden Anfrage (für das Phasenband, UI-Top-10 Platz 6)
public sealed record LiveSegment(ProxyLivePhase Phase, DateTime From, DateTime To, string? Tool);

// Phase samt Beginn und Werkzeugname; unveränderlich, damit ein Leser nie halb geschriebene Werte sieht
public sealed record ProxyLiveState(ProxyLivePhase Phase, DateTime Since, string? Tool)
{
    // die Phasen davor (höchstens MaxPast, älteste fallen weg)
    public IReadOnlyList<LiveSegment> Past { get; init; } = Array.Empty<LiveSegment>();
    public const int MaxPast = 40;

    // Gleich = dieselbe aktuelle Phase (seit, Werkzeug); die früheren Phasen sind Verlauf und zählen nicht mit
    public bool Equals(ProxyLiveState? o) => o is not null && Phase == o.Phase && Since == o.Since && Tool == o.Tool;
    public override int GetHashCode() => HashCode.Combine(Phase, Since, Tool);
    public static ProxyLiveState Initial(DateTime now) => new(ProxyLivePhase.Waiting, now, null);
}

public static class ProxyLive
{
    // Neuer Zustand nach einem Delta der Art „kind“: die Phase ist die Art des letzten Deltas. Der Beginn ändert sich nur
    // bei einem Phasenwechsel; ein Werkzeugname bleibt stehen, bis ein neuer kommt (Argument-Deltas tragen keinen Namen).
    public static ProxyLiveState Next(ProxyLiveState s, ProxyLivePhase kind, DateTime now, string? tool = null)
    {
        if (kind == ProxyLivePhase.Waiting) return s;
        if (kind != ProxyLivePhase.Tool) return s.Phase == kind ? s : new ProxyLiveState(kind, now, null) { Past = Close(s, now) };
        string? name = tool is { Length: > 0 } ? tool : s.Phase == ProxyLivePhase.Tool ? s.Tool : null;
        if (s.Phase == ProxyLivePhase.Tool) return name == s.Tool ? s : s with { Tool = name };
        return new ProxyLiveState(ProxyLivePhase.Tool, now, name) { Past = Close(s, now) };
    }

    private static IReadOnlyList<LiveSegment> Close(ProxyLiveState s, DateTime now)
    {
        var list = s.Past.ToList();
        list.Add(new LiveSegment(s.Phase, s.Since, now, s.Tool));
        if (list.Count > ProxyLiveState.MaxPast) list.RemoveRange(0, list.Count - ProxyLiveState.MaxPast);
        return list;
    }
}
