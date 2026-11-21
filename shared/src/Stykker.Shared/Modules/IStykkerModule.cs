using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Stykker.Shared.Modules;

// Ein Stykker-Werkzeug als Modul im Prozess der Zentrale (docs/plan-hub-module.md, Abschnitt 3.2). Die Zentrale lädt
// jedes Modul beim Start und lässt es laufen, bis sie endet. Seiten und API des Moduls liegen unter /<Id>/; die
// Seiten rufen ihre API relativ auf, damit sie unter dem Präfix funktionieren.
public interface IStykkerModule
{
    ModuleInfo Info { get; }

    // Eigene Dienste. ctx.DataDir ist der Datenordner, den auch die eigenständige App benutzt.
    void AddServices(IServiceCollection services, ModuleContext ctx);

    // Seiten und API. routes ist schon die Gruppe /<Id>; die Zugangsprüfung liegt davor (Rolle je Modul).
    void Map(IEndpointRouteBuilder routes);

    // Wird nach dem Start einmal aufgerufen (z. B. die eigenständige App ablösen) und beim Ende wieder.
    Task StartAsync(IServiceProvider services, CancellationToken ct);
    Task StopAsync(CancellationToken ct);

    // Die Kachel der Übersicht. Schnell: die Zentrale wartet höchstens zwei Sekunden.
    ModuleTile Tile();

    // Eine Aktion aus der Kachel. Nur für Admins dieses Moduls; die Prüfung macht die Zentrale.
    Task<ModuleTile> RunAsync(string actionId, CancellationToken ct);
}

// Id: klein, Buchstaben, Ziffern und "-"; zugleich der Pfad (/display/) und der Rollenschlüssel in der Kopplung.
public sealed record ModuleInfo(string Id, string Name, string What, string Color);

public sealed record ModuleContext(string DataDir);

// Ein Zustand erscheint nur, wenn etwas nicht stimmt (Module laufen immer): ok zeigt keinen.
public static class TileState
{
    public const string Ok = "ok";
    public const string Warn = "warn";
    public const string Bad = "bad";
}

public sealed record ModuleMetric(string Label, string Value, double? Fill = null);

// Kind: "toggle" (On gilt) oder "button".
public sealed record ModuleAction(string Id, string Label, string Kind, bool On = false, bool Enabled = true);

public sealed record ModuleTile(
    string State,
    string Headline,
    IReadOnlyList<string>? Lines = null,
    IReadOnlyList<ModuleMetric>? Metrics = null,
    IReadOnlyList<ModuleAction>? Actions = null,
    string? Message = null)
{
    public static ModuleTile Problem(string message) => new(TileState.Bad, message, Message: message);
}
