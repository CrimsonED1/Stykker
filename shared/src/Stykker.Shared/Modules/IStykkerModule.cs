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
    // Unbekannte Aktion: KeyNotFoundException (404); geht sie gerade nicht: InvalidOperationException (409).
    Task<ModuleTile> RunAsync(string actionId, CancellationToken ct);
}

// Ein Modul mit eigenem Port neben der Zentrale (MeshShare: der Abgleich zwischen den PCs auf 17404,
// docs/plan-meshshare-modul.md). Auf diesem Port gilt nicht die Prüfung der Zentrale, sondern die des Moduls.
public interface IStykkerPortModule : IStykkerModule
{
    IReadOnlyList<int> ExtraPorts { get; }

    // true: nur auf 127.0.0.1, sonst im ganzen Netz.
    bool ExtraPortsLocalOnly { get; }

    // Vor dem Bauen der Web-Anwendung: z. B. die eigenständige App ablösen, damit der Port frei ist.
    Task PrepareAsync(CancellationToken ct);

    // Die ganze Kette für Anfragen auf diesen Ports (Prüfung, Seiten, API).
    void MapPort(Microsoft.AspNetCore.Builder.IApplicationBuilder branch);
}

// Id: klein, Buchstaben, Ziffern und "-"; zugleich der Pfad (/display/) und der Rollenschlüssel in der Kopplung.
// Port: ein Modul mit eigener Web-Anwendung im Prozess (LLM auf 17401) wird unter diesem Port gezeigt statt unter /<Id>/.
// Service: steht in der Zentrale unter „Services“ (der Starter: ein eigenes Programm, die Zentrale zeigt nur seinen Stand).
// HasPage: false = keine eigene Seite (kein „Open“ in den Frame).
public sealed record ModuleInfo(string Id, string Name, string What, string Color, int? Port = null, bool Service = false, bool HasPage = true);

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
