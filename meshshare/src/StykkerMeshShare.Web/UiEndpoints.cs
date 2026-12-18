using System.Diagnostics;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;
using Stykker.Shared.Web;
using StykkerMeshShare.Core;
using Result = Stykker.Shared.ActionResult;

namespace StykkerMeshShare.Server;

// Was die Seite braucht. Zwei Sorten Aktionen:
//  - nur am PC selbst (IsLocal): Ordner, Gegenstellen, Löschungen bestätigen, Explorer. Bis zur Kopplung darf das
//    niemand aus dem Netz.
//  - von der eigenen Seite, auch am Handy (Guarded: gleiche Herkunft): hochladen (auch an bestimmte PCs), Dateien
//    senden, löschen und verschieben (wirkt auf allen PCs, endgültig), Reihenfolge, pausieren, überspringen.
public static class UiEndpoints
{
    // Inhalte, die im Browser geöffnet werden dürfen (statt herunterzuladen). Kein HTML, kein SVG: die liefen sonst als
    // Seite dieses Servers und könnten seine Aktionen auslösen.
    private static readonly HashSet<string> Viewable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".heic", ".heif", ".avif",
        ".pdf", ".txt", ".log", ".md", ".csv",
        ".mp3", ".m4a", ".wav", ".aac", ".flac", ".mp4", ".m4v", ".mov", ".webm",
    };
    private static readonly FileExtensionContentTypeProvider Types = new();

    public static void Map(IEndpointRouteBuilder app, MeshNode node, ServerSettings settings, int port, bool localOnly, string version, bool allowShutdown = true)
    {
        app.MapGet("/api/ping", () => Results.Json(new { app = "StykkerMeshShare", module = "meshshare", version }));

        app.MapGet("/api/status", (HttpContext ctx, PeerManager peers) => Results.Json(Status.Build(node, peers, NetworkAccess.IsLocal(ctx), localOnly)));

        // Alle Dateien im Mesh (auch die, die nur auf anderen PCs liegen), dazu die bekannten PCs. here: liegt auf diesem
        // PC; to: Ziel-PCs (null = alle); on: wo sie liegt.
        app.MapGet("/api/files", () =>
        {
            var conflict = " (conflict ";
            var (nodes, files) = node.Overview();
            return Results.Json(new FilesDto(
                nodes.Select(n => new NodeRefDto(n.Id, n.Name, n.Self)).ToArray(),
                files.Select(v => new FileDto(v.Entry.Path, v.Entry.Size, new DateTime(v.Entry.MtimeTicks, DateTimeKind.Utc), v.Entry.OriginName,
                    v.Entry.Path.Contains(conflict, StringComparison.Ordinal), Viewable.Contains(Path.GetExtension(v.Entry.Path)),
                    !v.Entry.Away, v.Entry.To?.ToArray(), v.Holders.ToArray())).ToArray()));
        });

        // An bestimmte PCs senden (zusätzlich), löschen auf bestimmten PCs, verschieben/umbenennen. Von jedem PC und vom
        // Handy; die anderen PCs übernehmen es beim nächsten Abgleich. Gelöscht wird endgültig.
        app.MapPost("/api/files/send", (HttpContext ctx, SendRequest body) => LocalRequests.Guarded(ctx, () =>
            (body.To ?? []).Length == 0 && !body.RemoveHere ? Result.Invalid(NoPc) :
            node.Send(body.Paths ?? [], body.To ?? [], body.RemoveHere) is { } problem ? new Result(false, problem)
                : new Result(true, Count(body.Paths, "file") + " on the way")));
        app.MapPost("/api/files/delete", (HttpContext ctx, DeleteRequest body) => LocalRequests.Guarded(ctx, () =>
            (body.On ?? []).Length == 0 ? Result.Invalid(NoPc) :
            node.DeleteOn(body.Paths ?? [], body.On ?? []) is { } problem ? new Result(false, problem)
                : new Result(true, Count(body.Paths, "file") + " deleted")));
        app.MapPost("/api/files/move", (HttpContext ctx, MoveRequest body) => LocalRequests.Guarded(ctx, () =>
        {
            var moves = MoveList(body);
            if (moves.Count == 0) return Result.Invalid(NoMove);
            return node.Move(moves) is { } problem ? new Result(false, problem) : new Result(true, Count(moves, "file") + " moved");
        }));

        // Herunterladen, oder mit inline=1 im Browser ansehen (nur sichere Arten, ohne Skripte).
        app.MapGet("/api/download", (HttpContext ctx, string path, int? inline) =>
        {
            var stream = node.OpenForDownload(path);
            if (stream == null) return Results.NotFound();
            var name = Path.GetFileName(stream.Name);
            if (inline == 1 && Viewable.Contains(Path.GetExtension(name)))
            {
                if (!Types.TryGetContentType(name, out var type)) type = "application/octet-stream";
                if (type.StartsWith("text/", StringComparison.Ordinal)) type = "text/plain; charset=utf-8";
                var headers = ctx.Response.Headers;
                headers.ContentDisposition = new ContentDispositionHeaderValue("inline") { FileNameStar = name }.ToString();
                headers.XContentTypeOptions = "nosniff";
                headers.ContentSecurityPolicy = "sandbox; default-src 'none'; img-src 'self'; media-src 'self'; style-src 'unsafe-inline'; frame-ancestors 'self'";
                return Results.Stream(stream, type, enableRangeProcessing: true);
            }
            return Results.File(stream, "application/octet-stream", name, enableRangeProcessing: true);
        });

        // Hochladen: eine Datei je Anfrage, der Rumpf ist der Inhalt. path ist der Pfad im Ordner (mit Unterordnern beim
        // Ablegen eines Ordners). Nur von der eigenen Seite (Origin), damit keine fremde Seite Dateien hineinlegt.
        app.MapPost("/api/upload", async (HttpContext ctx, string path, string? to, int? keep, FolderWatcher watcher, CancellationToken ct) =>
        {
            if (!LocalRequests.SameOrigin(ctx)) return Results.Json(new { ok = false, message = "Refused: that request did not come from this page." }, statusCode: 403);
            // Platte fast voll: nichts annehmen (auch nicht, wenn die Datei die Grenze erst unterschreiten würde).
            if (node.Disk is { } disk && node.MinFreeBytes > 0 && disk.Free - (ctx.Request.ContentLength ?? 0) < node.MinFreeBytes)
                return Results.Json(new { ok = false, message = $"Not enough free space on this PC: {Gb(disk.Free)} free, it keeps at least {Gb(node.MinFreeBytes)} free." }, statusCode: StatusCodes.Status507InsufficientStorage);
            var feature = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = null;   // nur hier: große Dateien
            // to: Ziel-PCs, durch Komma getrennt (leer = alle); keep=0: dieser PC gibt die Datei frei, sobald sie dort ist.
            var targets = (to ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var name = await node.AddFileAsync(path, ctx.Request.Body, ct, targets, keep != 0);
            if (name == null) return Results.Json(new { ok = false, message = "This name is not allowed in the shared folder." }, statusCode: 400);
            watcher.Soon(200);
            return Results.Json(new { ok = true, path = name });
        });

        // ── Nur am PC selbst ──

        // Ordner wechseln: move = true zieht die Dateien mit um, sonst fängt der neue Ordner leer an und holt alles von
        // den anderen PCs. Der neue Ordner wird in settings.json gemerkt.
        app.MapPost("/api/folder", (HttpContext ctx, FolderRequest body) => LocalOnly(ctx, "The folder can only be changed on the PC itself.", () =>
        {
            if (string.IsNullOrWhiteSpace(body.Path)) return Result.Invalid(NoFolder);
            var problem = node.ChangeFolder(body.Path.Trim(), body.Move);
            if (problem != null) return new Result(false, problem);
            settings.SetFolder(node.Folder);
            return new Result(true, body.Move ? $"Moved to {node.Folder}." : $"Now using {node.Folder}. The files come from the other PCs.");
        }));
        // Beim Tippen: taugt der Ordner?
        app.MapPost("/api/folder/check", (HttpContext ctx, FolderRequest body) => LocalOnly(ctx, "Only on the PC itself.", () =>
            string.IsNullOrWhiteSpace(body.Path) ? Result.Invalid(NoFolder) :
            node.CheckFolder(body.Path?.Trim() ?? "") is { } problem ? new Result(false, problem) : new Result(true, "This folder works.")));
        // Grenze für den freien Platz (in GB, 0 = aus). Wird in settings.json gemerkt.
        app.MapPost("/api/settings/min-free", (HttpContext ctx, MinFreeRequest body) => LocalOnly(ctx, "Change this on the PC itself.", () =>
        {
            if (body.Gb is not (>= 0 and <= 10_000)) return Result.Invalid("Enter a number of GB between 0 and 10000.");
            node.MinFreeBytes = (long)(body.Gb.Value * 1024 * 1024 * 1024);
            settings.SetMinFreeGb(body.Gb.Value);
            return new Result(true, body.Gb.Value == 0 ? "No limit: receives until the disk is full." : $"Receives only while at least {body.Gb.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} GB stay free.");
        }));
        app.MapPost("/api/allow-deletes", (HttpContext ctx) => LocalOnly(ctx, "Confirm deletions on the PC itself.", () =>
        {
            node.AllowHeldDeletes();
            return new Result(true, "Deletions sent to the other PCs.");
        }));
        app.MapPost("/api/peers", (HttpContext ctx, PeerRequest body, PeerManager peers) => LocalOnly(ctx, "PCs are added on the PC itself.", () =>
        {
            var address = ServerSettings.NormalizeAddress(body.Address, port);
            if (address == null) return Result.Invalid("Enter a name or an address, for example pc.example.ts.net or 192.0.2.10.");
            peers.AddManual(address);
            return new Result(true, $"Added {address}.");
        }));
        app.MapPost("/api/peers/remove", (HttpContext ctx, PeerRequest body, PeerManager peers) => LocalOnly(ctx, "PCs are removed on the PC itself.", () =>
            peers.Remove(body.Address ?? "") ? new Result(true, "Removed.") : new Result(false, "Not in the list.")));
        // Den Server beenden: nur vom PC selbst (das Fenster ruft es bei „Quit“, damit mit der GUI auch der Abgleich endet).
        if (allowShutdown) app.MapPost("/api/shutdown", (HttpContext ctx, IHostApplicationLifetime lifetime) => LocalOnly(ctx, "Only the PC itself can shut StykkerMeshShare down.", () =>
        {
            _ = Task.Run(async () => { await Task.Delay(300); lifetime.StopApplication(); });   // erst antworten, dann beenden
            return new Result(true, "StykkerMeshShare shuts down.");
        }));
        app.MapPost("/api/open-folder", (HttpContext ctx) => LocalOnly(ctx, "The Explorer opens on the PC. Use this from the PC itself.", () =>
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{node.Folder}\"") { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or PlatformNotSupportedException) { return new Result(false, ex.Message); }
            return new Result(true, "Opened in the Explorer.");
        }));

        // ── Von der eigenen Seite, auch am Handy ──

        // Reihenfolge der Warteschlange (Ziehen und Ablegen auf der Seite): die Pfade in der gewünschten Reihenfolge.
        app.MapPost("/api/queue/order", (HttpContext ctx, OrderRequest body) => LocalRequests.Guarded(ctx, () =>
        {
            // Fehlt die Liste ganz: 400. Eine leere Liste ist erlaubt (Reihenfolge zurücksetzen).
            if (body.Paths == null) return Result.Invalid("No order given.");
            node.SetOrder(body.Paths);
            return new Result(true, "Order saved.");
        }));
        // Sync-Pause: für diesen PC (address leer) oder einen anderen im Mesh. Von jeder Seite aus, auch vom Handy.
        app.MapPost("/api/sync-pause", async (HttpContext ctx, SyncPauseRequest body, PeerManager peers, CancellationToken ct) =>
        {
            if (!LocalRequests.SameOrigin(ctx))
                return Results.Json(new Result(false, "Refused: that request did not come from this page."), statusCode: StatusCodes.Status403Forbidden);
            if (string.IsNullOrEmpty(body.Address))
            {
                var by = NetworkAccess.IsLocal(ctx) ? node.NodeName : $"a browser at {ctx.Connection.RemoteIpAddress}";
                node.SetPaused(body.Paused, by);
                return Results.Json(new Result(true, body.Paused ? "Sync paused on this PC." : "Sync continues on this PC."));
            }
            var (ok, message) = await peers.SetRemotePausedAsync(body.Address, body.Paused, ct);
            var result = ok ? new Result(true, body.Paused ? "Sync paused on that PC." : "Sync continues on that PC.") : new Result(false, message);
            return Results.Json(result, statusCode: ok ? StatusCodes.Status200OK : StatusCodes.Status409Conflict);
        });
        app.MapPost("/api/queue/skip", (HttpContext ctx, SkipRequest body) => LocalRequests.Guarded(ctx, () =>
        {
            if (string.IsNullOrEmpty(body.Path)) return Result.Invalid("No file given.");
            node.Skip(body.Path, body.Skip);
            return new Result(true, body.Skip ? "This file will not be loaded." : "This file will be loaded.");
        }));
    }

    private static string Count<T>(IReadOnlyCollection<T>? items, string what)
    {
        int n = items?.Count ?? 0;
        return n == 1 ? $"1 {what}" : $"{n} {what}s";
    }

    // Dieselben Texte wie MeshNode/FolderRules: leere Eingaben prüft schon die Schnittstelle (400 statt 409).
    private const string NoPc = "Choose at least one PC.";
    private const string NoFolder = "Enter a folder.";
    private const string NoMove = "Choose at least one file to move.";

    // Nur vollständige Paare (von, nach); der Rest fällt weg
    internal static List<(string From, string To)> MoveList(MoveRequest body) =>
        (body.Moves ?? []).Where(m => !string.IsNullOrWhiteSpace(m?.From) && !string.IsNullOrWhiteSpace(m?.To))
            .Select(m => (m!.From!, m.To!)).ToList();

    private static string Gb(long bytes) => (bytes / (1024.0 * 1024 * 1024)).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " GB";

    private static IResult LocalOnly(HttpContext ctx, string refusal, Func<Result> action) => NetworkAccess.IsLocal(ctx)
        ? LocalRequests.Guarded(ctx, action)
        : Results.Json(new Result(false, refusal), statusCode: StatusCodes.Status403Forbidden);
}

internal sealed record PeerRequest(string? Address);
internal sealed record OrderRequest(string[]? Paths);
internal sealed record FolderRequest(string? Path, bool Move);
internal sealed record SyncPauseRequest(string? Address, bool Paused);
internal sealed record SkipRequest(string? Path, bool Skip);
internal sealed record SendRequest(string[]? Paths, string[]? To, bool RemoveHere);
internal sealed record DeleteRequest(string[]? Paths, string[]? On);
internal sealed record MoveRequest(MoveItem[]? Moves);
internal sealed record MoveItem(string? From, string? To);
internal sealed record MinFreeRequest(double? Gb);
internal sealed record FilesDto(NodeRefDto[] Nodes, FileDto[] Files);
internal sealed record NodeRefDto(string Id, string Name, bool Self);
internal sealed record FileDto(string Path, long Size, DateTime Modified, string? From, bool Conflict, bool Viewable,
    bool Here, string[]? To, string[] On);
