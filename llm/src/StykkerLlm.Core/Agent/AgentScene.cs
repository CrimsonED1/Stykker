using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace StykkerLlm.Core;

// Antwort auf eine Szenen-Anfrage: Status, Art, Inhalt und Köpfe (ohne Cookie)
public sealed record SceneReply(int Status, string ContentType, byte[] Body, IReadOnlyDictionary<string, string> Headers);

// Ausliefern der Szene eines Laufs (work\) unter /agent-scene/<id>/<sig>/. Der Inhalt hat das Modell geschrieben (HTML, JS).
// Deshalb läuft er in einer Sandbox ohne allow-same-origin: die Seite hat einen eigenen, undurchsichtigen Ursprung und kommt
// nicht an die Aktions-API der Oberfläche. Nur lesend, kein Cookie, Pfade bleiben in work\.
// Zugang über die Signatur im Pfad statt über das Gerätecookie: aus dem undurchsichtigen Ursprung schickt der Browser beim
// Nachladen (Module, Skripte, fetch, GLB) kein Cookie mit, die Zugangsprüfung würde sonst jede Datei auf /pair umleiten.
// Die Signatur gibt nur die angemeldete Oberfläche aus; der Schlüssel gilt bis zum Neustart des Servers.
public static class AgentScene
{
    public const string Root = "/agent-scene/";
    private static readonly byte[] Secret = RandomNumberGenerator.GetBytes(32);

    // Signatur einer Lauf-Kennung (HMAC-SHA256, 128 Bit, base64url)
    public static string Sig(string id)
    {
        var mac = HMACSHA256.HashData(Secret, Encoding.UTF8.GetBytes(id));
        return Convert.ToBase64String(mac, 0, 16).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool SigOk(string? id, string? sig)
    {
        if (!AgentRunStore.ValidId(id) || string.IsNullOrEmpty(sig)) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sig(id!)), Encoding.ASCII.GetBytes(sig));
    }

    // Anfang der Adresse einer Szene: /agent-scene/<id>/<sig>/
    public static string Prefix(string id) => $"{Root}{Uri.EscapeDataString(id)}/{Sig(id)}/";

    // Für die Zugangsprüfung: ein Pfad /agent-scene/<id>/<sig>[/…] mit gültiger Signatur
    public static bool IsSignedPath(string? path)
    {
        if (path == null || !path.StartsWith(Root, StringComparison.OrdinalIgnoreCase)) return false;
        var parts = path[Root.Length..].Split('/', 3);
        return parts.Length >= 2 && SigOk(Uri.UnescapeDataString(parts[0]), parts[1]);
    }

    // Sandbox ohne allow-same-origin: undurchsichtiger Ursprung
    public const string Csp = "sandbox allow-scripts allow-pointer-lock";

    // Zeichenkette, die mit genau einem „/“ beginnt („/main.js“, nicht „//cdn“ und nicht „/“ allein)
    private static readonly Regex RootPath = new(@"([""'`])/(?=[A-Za-z0-9_.\-])", RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".htm"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8", [".mjs"] = "text/javascript; charset=utf-8",
        [".json"] = "application/json; charset=utf-8", [".css"] = "text/css; charset=utf-8",
        [".txt"] = "text/plain; charset=utf-8", [".svg"] = "image/svg+xml",
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".webp"] = "image/webp",
        [".glb"] = "model/gltf-binary", [".gltf"] = "model/gltf+json", [".bin"] = "application/octet-stream",
        [".wasm"] = "application/wasm",
    };

    public static IReadOnlyDictionary<string, string> Headers() => new Dictionary<string, string>
    {
        ["Content-Security-Policy"] = Csp,
        // Module und GLB-Dateien werden aus dem undurchsichtigen Ursprung geladen: CORS nur auf diesen Pfaden
        ["Access-Control-Allow-Origin"] = "*",
        ["Cache-Control"] = "no-store",
        ["X-Content-Type-Options"] = "nosniff",
    };

    // rest: der Weg innerhalb der Szene („index.html“, „models/x.glb“; leer = index.html)
    public static SceneReply Serve(AppPaths paths, string? id, string? rest)
    {
        var dir = AgentRunStore.Dir(paths, id);
        if (dir == null || !Directory.Exists(dir)) return Plain(404, "not found");
        var work = Path.GetFullPath(Path.Combine(dir, "work"));
        var parts = (rest ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p == "..")) return Plain(403, "forbidden");
        var clean = parts.Where(p => p != ".").ToArray();
        var relative = clean.Length == 0 ? "index.html" : string.Join('/', clean);
        var full = Path.GetFullPath(Path.Combine(work, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!AppPaths.IsUnder(full, work) && !string.Equals(full, work, StringComparison.OrdinalIgnoreCase)) return Plain(403, "forbidden");
        if (Directory.Exists(full)) full = Path.Combine(full, "index.html");
        if (!File.Exists(full)) return Plain(404, "not found");

        var ext = Path.GetExtension(full);
        var type = Types.TryGetValue(ext, out var t) ? t : "application/octet-stream";
        byte[] body = File.ReadAllBytes(full);
        bool vendored = clean.Any(p => p is "node_modules" or "vendor");
        if (!vendored && ext.ToLowerInvariant() is ".html" or ".htm" or ".js" or ".mjs")
            body = Encoding.UTF8.GetBytes(RewriteRootPaths(Encoding.UTF8.GetString(body), id!));
        return new SceneReply(200, type, body, Headers());
    }

    // "/main.js" → "/agent-scene/<id>/<sig>/main.js", damit Szenen mit Wurzelpfaden im Lauf bleiben
    public static string RewriteRootPaths(string text, string id) =>
        RootPath.Replace(text, m => m.Groups[1].Value + Prefix(id));

    private static SceneReply Plain(int status, string text) =>
        new(status, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(text), Headers());
}
