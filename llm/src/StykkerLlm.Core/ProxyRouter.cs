using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StykkerLlm.Core;

// Ein Backend, an das der Router weiterleiten kann. Model ist der Name, den das Backend selbst führt (alias bzw. Modellname);
// PublicModel ist der Name, unter dem der Client es sieht (bei Namensgleichheit bzw. Cloud „<Anbieter>/<Modell>"). ServerKey ist der
// besitzende lokale Server (für die Aufnahme), Remote markiert Modelle eines angehängten Rechners, Cloud die eines Anbieters im Netz,
// DisplayName dient der Anzeige. HostId: das Ziel läuft auf einem Model-Host (Url ist dort lokal, Weg über den Tunnel).
// ContextLength: Kontext einer Anfrage (bei llama.cpp je Slot), null = unbekannt. Slots/SlotsIdle: parallele Plätze des
// Servers (nur llama.cpp), gesamt und gerade frei – so sieht ein Client, wie viele Anfragen gleichzeitig laufen können.
public sealed record ProxyTarget(string Key, string Url, string? Model, BackendKind Kind, bool Ready, bool Loading,
    string ServerKey = "", bool Remote = false, string? PublicModel = null, string DisplayName = "", bool Cloud = false, string HostId = "",
    int? ContextLength = null, int? Slots = null, int? SlotsIdle = null, bool? Vision = null)
{
    // Name, unter dem das Modell angeboten wird (Adressierung durch den Client)
    public string? EffectiveModel => string.IsNullOrEmpty(PublicModel) ? Model : PublicModel;
    // Kennung für die Zuordnung der Aufnahme: der lokale Server, sonst die Ziel-Kennung
    public string RouteKey => ServerKey.Length > 0 ? ServerKey : Key;

    // Zielkennung eines Cloud-Modells – sie trägt das Modell schon, deshalb wird kein Modell nachgetragen
    public static string CloudKey(string baseUrl, string model) => $"provider:{baseUrl}|{model}";
    public static bool IsCloudKey(string key) => key.StartsWith("provider:", StringComparison.Ordinal);
}

// Der Weg, auf dem eine Anfrage an ihr Ziel kam (ProxyRecord.Route, proxy.csv, Liste „Letzte Anfragen“)
public static class ProxyRoutes
{
    public const string Default = "default";        // Standardziel (auch „stykker“, leer, unbekannt)
    public const string Classifier = "classifier";  // Sicherheitsprüfung von Claude Code (Modus „auto“)
    public const string Vision = "vision";          // Anfrage mit Bild
    public const string Named = "named";            // ausdrücklich angefragter Modellname
    public const string Fallback = "fallback";      // das Standardziel fiel aus oder war zu klein, ein Ersatzziel antwortete
    public const string Retry = "retry";            // das Ziel antwortete erst nicht (Absturz, Neustart), der Proxy wartete und schickte erneut

    // Kennzeichen in der Liste: nur für die Sonderwege, Standard und ausdrücklicher Name bekommen keins
    public static string Label(string? route) => route switch
    {
        Classifier => Strings.ReqRouteAuto, Vision => Strings.ReqRouteImage, Fallback => Strings.ReqRouteFallback, Retry => Strings.ReqRouteRetry, _ => "",
    };
    public static string Tip(string? route) => route switch
    {
        Classifier => Strings.ReqRouteAutoTip, Vision => Strings.ReqRouteImageTip, Fallback => Strings.ReqRouteFallbackTip, Retry => Strings.ReqRouteRetryTip, _ => "",
    };

    // Ein Weg, auf dem der Proxy eine sonst gescheiterte Anfrage gerettet hat
    public static bool IsRescue(string? route) => route is Fallback or Retry;
}

// Der „Stykker-Proxy": genau ein Proxy auf einem festen Port. Er beantwortet /v1/models selbst (alle Backends zusammen plus den
// virtuellen Eintrag „stykker") und leitet Generierungs-Anfragen nach dem Feld „model" an das passende Backend weiter. „stykker",
// ein leeres oder unbekanntes Modell geht an das Standardziel. Ist das Ziel offline, kommt 503 mit JSON-Fehler; lädt das Ziel
// gerade sein Modell, wartet der Proxy bis zu LoadingWait darauf.
public class RouterProxy : RequestProxy
{
    public const string VirtualModel = "stykker";

    private volatile ProxyTarget[] _targets = Array.Empty<ProxyTarget>();
    private volatile string? _defaultKey;
    private volatile string? _classifierKey;
    private volatile string? _visionKey;

    // So lange auf ein noch ladendes Ziel warten, statt sofort 503 zu antworten
    public TimeSpan LoadingWait { get; set; } = TimeSpan.FromSeconds(120);

    // Der API-Schlüssel eines Cloud-Ziels. Der Proxy setzt ihn selbst als Authorization-Kopfzeile; der Schlüssel des Clients
    // wird dabei nicht weitergereicht (er gehört zu stykker, nicht zum Anbieter). Der Wert verlässt diese Schicht nicht.
    public Func<ProxyTarget, string?>? AuthFor { get; set; }

    // Model-Hosts (docs/plan-hosts-gateway.md, P6): der Weg zu einem Host (Tunnel) und der Start eines Modells, das noch
    // nirgends läuft. HostStart liefert NoHostHasIt, wenn kein Host die Datei hat – dann gilt wie bisher das Standardziel.
    public Func<string, HttpClient?>? HostClient { get; set; }
    public Func<string, CancellationToken, Task<HostChoice>>? HostStart { get; set; }
    public Func<IReadOnlyList<string>>? StartableModels { get; set; }
    // So lange auf ein auf einem Host gestartetes Modell warten (Laden großer Modelle dauert)
    public TimeSpan HostStartWait { get; set; } = TimeSpan.FromSeconds(240);

    public RouterProxy(int listenPort) : base(VirtualModel, "", listenPort) { }

    // Wird im Takt der Oberfläche neu gesetzt (Server können kommen und gehen)
    // classifierKey: Ziel für die Sicherheitsprüfung von Claude Code (Modus „auto“), null = wie das Standardziel
    // visionKey: Ziel für Anfragen mit Bildern, null = wie das Standardziel
    public void SetTargets(IReadOnlyList<ProxyTarget> targets, string? defaultKey, string? classifierKey = null, string? visionKey = null)
    {
        _targets = targets.ToArray();
        _defaultKey = defaultKey;
        _classifierKey = classifierKey;
        _visionKey = visionKey;
    }

    // ── Failover ──

    private volatile string[] _fallbackKeys = Array.Empty<string>();
    // Ziele, die eben keine Verbindung annahmen oder 503 meldeten: bis zu diesem Zeitpunkt geht das Standardziel an ein Ersatzziel
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _down = new(StringComparer.Ordinal);

    // So lange gilt ein gescheitertes Ziel als ausgefallen (der Beobachter merkt einen Absturz erst nach einigen Takten)
    public TimeSpan DownFor { get; set; } = TimeSpan.FromSeconds(20);
    // So lange wartet eine Anfrage auf den Neustart ihres Ziels, wenn kein Ersatzziel bereit ist (Absturz-Neustart, Server
    // wird neu gestartet); 0 = nicht warten, der Fehler geht sofort an den Client. Lädt das Ziel wieder, gilt LoadingWait.
    public TimeSpan RestartWait { get; set; } = TimeSpan.FromSeconds(30);
    // Kleinste Pause vor einem neuen Versuch beim selben Ziel (Tests setzen sie kürzer)
    public TimeSpan RetryPause { get; set; } = TimeSpan.FromSeconds(1);

    // Ersatzziele für das Standardziel, in dieser Reihenfolge (Zielkennungen wie bei SetTargets). Sie springen ein, wenn das
    // Standardziel offline ist, lädt, abstürzt, 503 meldet oder die Anfrage nicht in seinen Kontext passt.
    public void SetFallbacks(IReadOnlyList<string> keys) =>
        _fallbackKeys = keys.Where(k => !string.IsNullOrEmpty(k)).Distinct(StringComparer.Ordinal).ToArray();

    internal IReadOnlyList<string> FallbackKeys => _fallbackKeys;

    internal bool IsDown(string key) => _down.TryGetValue(key, out var until) && until > DateTime.UtcNow;

    private void MarkDown(string key) => _down[key] = DateTime.UtcNow + DownFor;

    private void ClearDown(string key) => _down.TryRemove(key, out _);

    // Kann dieses Ziel die Anfrage jetzt annehmen? (bereit, nicht eben ausgefallen, Schlüssel da, Kontext reicht)
    private bool Usable(ProxyTarget? t, byte[]? body) =>
        t is { Ready: true, Loading: false } && !IsDown(t.Key) && !(t.Cloud && AuthFor?.Invoke(t) is not { Length: > 0 })
        && (t.HostId.Length == 0 || HostClient?.Invoke(t.HostId) != null) && TooLong(t, body) == null;

    // Die Ersatzziele, die diese Anfrage jetzt annehmen können, in der eingestellten Reihenfolge (ohne die schon gescheiterten)
    internal IEnumerable<ProxyTarget> FallbackCandidates(IReadOnlyList<ProxyTarget> targets, ICollection<string> exclude, byte[]? body)
    {
        foreach (var key in _fallbackKeys)
        {
            if (exclude.Contains(key)) continue;
            var t = targets.FirstOrDefault(x => x.Key == key);
            if (Usable(t, body)) yield return t!;
        }
    }

    private static string NameOf(ProxyTarget? t) => t == null ? "?" : t.DisplayName.Length > 0 ? t.DisplayName : t.EffectiveModel ?? t.Key;

    // Das nächste Ziel nach einem Fehlschlag, bevor ein Byte an den Client ging: zuerst ein bereites Ersatzziel (nur auf dem
    // Standardweg), sonst – bei Absturz oder 503 – dasselbe Ziel, sobald es wieder da ist (höchstens RestartWait bzw. LoadingWait
    // seit Beginn der Anfrage). null = aufgeben, der Fehler geht an den Client.
    internal async Task<(ProxyTarget Target, string Route)?> NextTargetAsync(string? failedKey, string? route, ProxyFailure failure,
        byte[]? body, ProxyAttempts attempts, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(failedKey)) return null;
        var failed = _targets.FirstOrDefault(x => x.Key == failedKey);
        // 429/5xx eines lokalen Servers ist meist ein Fehler der Anfrage oder des Modells (kein Ausfall): unverändert weitergeben
        if (failure == ProxyFailure.Overloaded && failed is not { Cloud: true }) return null;
        attempts.Failed.Add(failedKey);
        if (failure != ProxyFailure.ContextOverflow) MarkDown(failedKey);
        bool mayFallback = route is null or ProxyRoutes.Default or ProxyRoutes.Fallback or ProxyRoutes.Retry;

        if (mayFallback && FallbackCandidates(_targets, attempts.Failed, body).FirstOrDefault() is { } fb)
        {
            AppLog.Write($"proxy: {NameOf(failed)} {Describe(failure)} – fallback to {NameOf(fb)}");
            return (fb, ProxyRoutes.Fallback);
        }
        // Ein Cloud-Anbieter startet nicht neu: dort wird nicht gewartet, nur umgeleitet
        if (failure is ProxyFailure.ContextOverflow or ProxyFailure.Overloaded || failed is { Cloud: true } || RestartWait <= TimeSpan.Zero) return null;

        // Kein Ersatz: warten, bis dasselbe Ziel wieder bereit ist (oder doch ein Ersatzziel), mit wachsender Pause
        var pause = RetryPause * Math.Min(4, 1 << Math.Min(attempts.Count - 1, 2));
        while (true)
        {
            var cur = _targets.FirstOrDefault(x => x.Key == failedKey);
            var limit = cur is { Loading: true } && LoadingWait > RestartWait ? LoadingWait : RestartWait;
            var left = attempts.Started + limit - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) return null;
            await Task.Delay(pause < left ? pause : left, ct).ConfigureAwait(false);

            if (mayFallback && FallbackCandidates(_targets, attempts.Failed, body).FirstOrDefault() is { } late)
            {
                AppLog.Write($"proxy: {NameOf(failed)} {Describe(failure)} – fallback to {NameOf(late)}");
                return (late, ProxyRoutes.Fallback);
            }
            cur = _targets.FirstOrDefault(x => x.Key == failedKey);
            if (cur is { Ready: true, Loading: false })
            {
                attempts.Failed.Remove(failedKey);
                ClearDown(failedKey);
                AppLog.Write($"proxy: {NameOf(cur)} {Describe(failure)} – sending again after {(DateTime.UtcNow - attempts.Started).TotalSeconds:0.0} s");
                return (cur, ProxyRoutes.Retry);
            }
            if (cur == null && mayFallback && DefaultTarget(_targets) is { } other && other.Key != failedKey && Usable(other, body))
            {
                // Das Ziel ist verschwunden (Server beendet), ein anderes ist jetzt das Standardziel
                AppLog.Write($"proxy: {NameOf(failed)} is gone – sending to {NameOf(other)}");
                return (other, ProxyRoutes.Fallback);
            }
            pause = RetryPause;
        }
    }

    private static string Describe(ProxyFailure f) => f switch
    {
        ProxyFailure.Unreachable => "did not answer",
        ProxyFailure.Unavailable => "answered 503",
        ProxyFailure.Overloaded => "is rate-limited or failing",
        _ => "has too little context",
    };

    // Die Weiterleitung an ein bestimmtes Ziel (model auf den Namen des Ziels, Schlüssel eines Cloud-Ziels, Weg zu einem Host);
    // null, wenn der Host gerade nicht verbunden ist
    private ProxyRoute? RouteTo(ProxyTarget t, byte[]? body, string route)
    {
        var rewritten = t.Model != null ? RewriteModel(body, t.Model) : body;
        if (t.Kind == BackendKind.LlamaCpp && !t.Cloud && rewritten != null) rewritten = AllowParallelToolCalls(rewritten);
        var own = t.Cloud && AuthFor?.Invoke(t) is { Length: > 0 } key
            ? new[] { ("Authorization", "Bearer " + key) } : null;
        if (t.HostId.Length == 0) return new ProxyRoute(t.Url, t.RouteKey, rewritten, Headers: own, Route: route, TargetKey: t.Key);
        var via = HostClient?.Invoke(t.HostId);
        return via == null ? null : new ProxyRoute(t.Url, t.RouteKey, rewritten, Headers: own, Client: via, Route: route, TargetKey: t.Key);
    }

    protected override async Task<ProxyRoute?> RerouteAsync(ProxyRoute failed, ProxyFailure failure, byte[]? body, ProxyAttempts attempts, CancellationToken ct)
    {
        var next = await NextTargetAsync(failed.TargetKey, failed.Route, failure, body, attempts, ct).ConfigureAwait(false);
        if (next is not { } n) return null;
        // Bilder für ein Ersatzziel ohne Bildeingabe beschreiben; meist schon beim ersten Versuch geschehen (nach Inhalt gemerkt)
        body = await DescribeImagesAsync(_targets, body, ct, n.Target).ConfigureAwait(false);
        return RouteTo(n.Target, body, n.Route);
    }

    // Das Ziel für eine Anfrage mit Bild, oder null (kein Bild, nicht gesetzt oder Ziel nicht da)
    internal ProxyTarget? VisionTarget(IReadOnlyList<ProxyTarget> targets, byte[]? body)
    {
        var key = _visionKey;
        if (string.IsNullOrEmpty(key) || !HasImage(body)) return null;
        if (SeesImages(AnswerTarget(targets, body))) return null;   // das Ziel kann Bilder selbst lesen
        return targets.FirstOrDefault(x => x.Key == key);
    }

    // Das Ziel, das die Anfrage ohne Bild-Umleitung beantworten würde: ausdrücklich genannter Name, sonst das Standardziel.
    // Nur ein bereites Ziel zählt – ist es offline, übernimmt vielleicht ein Ersatzziel, und von dem weiß man es nicht.
    internal ProxyTarget? AnswerTarget(IReadOnlyList<ProxyTarget> targets, byte[]? body)
    {
        string? wanted = ReadModel(body);
        var t = !string.IsNullOrWhiteSpace(wanted) && !wanted.Equals(VirtualModel, StringComparison.OrdinalIgnoreCase)
            ? targets.FirstOrDefault(x => Matches(x, wanted)) : null;
        t ??= DefaultTarget(targets);
        return t is { Ready: true, Loading: false } ? t : null;
    }

    // Liest das Ziel Bilder selbst? Nur bei sicherem Ja (llama.cpp mit mmproj); unbekannt zählt als nein
    internal static bool SeesImages(ProxyTarget? t) => t?.Vision == true;

    // Enthält eine Nachricht ein Bild? Anthropic: Block „type: image“; OpenAI: „type: image_url“. Nur die Typen werden gelesen.
    internal static bool HasImage(byte[]? body)
    {
        if (body == null || body.Length == 0) return false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("messages", out var msgs) || msgs.ValueKind != JsonValueKind.Array) return false;
            foreach (var m in msgs.EnumerateArray())
                if (m.ValueKind == JsonValueKind.Object && m.TryGetProperty("content", out var c) && ContainsImage(c)) return true;
            return false;
        }
        catch (JsonException) { return false; }
    }

    // Bilder stecken auch in Werkzeugergebnissen (tool_result → content); darum rekursiv über Blocklisten
    private static bool ContainsImage(JsonElement content)
    {
        if (content.ValueKind != JsonValueKind.Array) return false;
        foreach (var b in content.EnumerateArray())
        {
            if (b.ValueKind != JsonValueKind.Object) continue;
            if (b.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() is "image" or "image_url") return true;
            if (b.TryGetProperty("content", out var inner) && ContainsImage(inner)) return true;
        }
        return false;
    }

    // Bilder als Text: das Vision-Modell beschreibt jedes Bild einmal (gemerkt nach Inhalt), das Gespräch geht ohne Bilder weiter
    public bool VisionDescribe { get; set; } = true;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _imageText = new();
    public TimeSpan DescribeTimeout { get; set; } = TimeSpan.FromSeconds(90);

    public const string DescribePrompt = "Describe this image for an assistant that cannot see it. Copy all visible text exactly "
        + "(code, error messages, labels, numbers). Then describe layout, UI elements, charts and anything unusual. Be complete but concise.";

    // Jeden Bild-Block (Anthropic „image“, OpenAI „image_url“, auch in Werkzeugergebnissen) durch „[Image: …]“ ersetzen.
    // describe bekommt die Bild-Adresse (data:-URL oder http-URL) und einen Schlüssel (Hash des Inhalts) und liefert den Text.
    internal static async Task<byte[]> ReplaceImagesAsync(byte[] body, Func<string, string, Task<string>> describe)
    {
        JsonObject? root;
        try { root = JsonNode.Parse(body) as JsonObject; } catch (JsonException) { return body; }
        if (root?["messages"] is not JsonArray msgs) return body;
        bool changed = false;
        async Task Replace(JsonArray content, int i, string url)
        {
            string text = url.Length == 0 ? "an image (it has no address)"
                : await describe(url, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(url)))).ConfigureAwait(false);
            content[i] = new JsonObject { ["type"] = "text", ["text"] = "[Image: " + text + "]" };
            changed = true;
        }
        async Task Walk(JsonArray content)
        {
            for (int i = 0; i < content.Count; i++)
            {
                if (content[i] is not JsonObject b) continue;
                string type = b["type"]?.GetValue<string>() ?? "";
                if (type == "image" && b["source"] is JsonObject src)
                {
                    string srcType = src["type"]?.GetValue<string>() ?? "";
                    string url = srcType == "url" ? src["url"]?.GetValue<string>() ?? ""
                        : $"data:{src["media_type"]?.GetValue<string>() ?? "image/png"};base64,{src["data"]?.GetValue<string>() ?? ""}";
                    await Replace(content, i, url).ConfigureAwait(false);
                }
                else if (type == "image_url")
                {
                    // OpenAI: „image_url": {"url": …}; manche Clients schicken die Adresse direkt als Text
                    string url = b["image_url"] switch
                    {
                        JsonObject o => o["url"] is JsonValue u && u.TryGetValue<string>(out var s) ? s : "",
                        JsonValue v => v.TryGetValue<string>(out var s) ? s : "",
                        _ => "",
                    };
                    await Replace(content, i, url).ConfigureAwait(false);
                }
                else if (b["content"] is JsonArray inner) await Walk(inner).ConfigureAwait(false);
            }
        }
        foreach (var m in msgs)
            if (m?["content"] is JsonArray c) await Walk(c).ConfigureAwait(false);
        return changed ? Encoding.UTF8.GetBytes(root.ToJsonString()) : body;
    }

    // „Describe images only“: enthält die Anfrage ein Bild und ist das Vision-Ziel bereit, werden die Bilder durch seine
    // Beschreibung ersetzt. Das Gespräch (mit Werkzeugen und langem Verlauf) bleibt so beim Standardziel; ein kleines
    // Vision-Modell lehnt Agent-Aufgaben oft ab. Gilt für die Claude-App (Anthropic) und für OpenAI-Clients.
    // answer: das Ziel, das antworten wird, falls schon bekannt (Ersatzziel); sonst wird es wie beim Routen bestimmt
    internal async Task<byte[]?> DescribeImagesAsync(IReadOnlyList<ProxyTarget> targets, byte[]? body, Func<ProxyTarget, string, string, Task<string>> describe,
        ProxyTarget? answer = null)
    {
        if (!VisionDescribe || body == null || _visionKey is not { Length: > 0 } vk || !HasImage(body)) return body;
        if (SeesImages(answer ?? AnswerTarget(targets, body))) return body;   // das Ziel bekommt die Bilder selbst
        if (targets.FirstOrDefault(x => x.Key == vk) is not { Ready: true } vt) return body;
        return await ReplaceImagesAsync(body, (url, key) => describe(vt, url, key)).ConfigureAwait(false);
    }

    private Task<byte[]?> DescribeImagesAsync(IReadOnlyList<ProxyTarget> targets, byte[]? body, CancellationToken ct, ProxyTarget? answer = null) =>
        DescribeImagesAsync(targets, body, (vt, url, key) => DescribeImageAsync(vt, url, key, ct), answer);

    // Ein Bild vom Vision-Ziel beschreiben lassen (OpenAI-Form, ein Bild je Anfrage); gemerkt nach Inhalt
    private async Task<string> DescribeImageAsync(ProxyTarget vt, string url, string key, CancellationToken ct)
    {
        if (_imageText.TryGetValue(key, out var known)) return known;
        var req = new JsonObject
        {
            ["model"] = vt.Model ?? "",
            ["max_tokens"] = 1024,
            ["messages"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonArray(
                    new JsonObject { ["type"] = "text", ["text"] = DescribePrompt },
                    new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = url } }),
            }),
        };
        var started = DateTime.Now;
        try
        {
            using var msg = new HttpRequestMessage(HttpMethod.Post, NetAddr.JoinUpstream(vt.Url, "/v1/chat/completions"))
            {
                Content = new StringContent(req.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            if (vt.Cloud && AuthFor?.Invoke(vt) is { Length: > 0 } k) msg.Headers.TryAddWithoutValidation("Authorization", "Bearer " + k);
            var client = vt.HostId.Length > 0 ? HostClient?.Invoke(vt.HostId) ?? UpstreamClient : UpstreamClient;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(DescribeTimeout);
            using var resp = await client.SendAsync(msg, cts.Token).ConfigureAwait(false);
            string json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                AppLog.Write($"proxy: image description by {vt.Model} failed: {(int)resp.StatusCode}");
                return $"an image (it could not be described: the vision model answered {(int)resp.StatusCode})";
            }
            string text = "";
            try { text = JsonNode.Parse(json)?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? ""; } catch (Exception) { }
            if (text.Trim().Length == 0) return "an image (the vision model returned no description)";
            text = text.Trim();
            _imageText[key] = text;
            AppLog.Write($"proxy: image described by {vt.Model} in {(DateTime.Now - started).TotalSeconds:0.0} s ({text.Length} chars)");
            return text;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            if (ct.IsCancellationRequested) throw;
            AppLog.Write($"proxy: image description by {vt.Model} failed: {ex.GetType().Name}");
            return "an image (it could not be described: the vision model did not answer)";
        }
    }

    // Die stop_sequences einer Anthropic-Anfrage (leer, wenn keine)
    internal static IReadOnlyList<string> StopsOf(byte[]? body)
    {
        if (body == null || body.Length == 0) return Array.Empty<string>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("stop_sequences", out var a) || a.ValueKind != JsonValueKind.Array)
                return Array.Empty<string>();
            return a.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
        }
        catch (JsonException) { return Array.Empty<string>(); }
    }

    // Will der Client einen Strom („stream": true)? Ohne Angabe nicht – wie bei der Anthropic-API
    internal static bool WantsStream(byte[]? body)
    {
        if (body == null || body.Length == 0) return false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("stream", out var v) && v.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }

    // Gelernte Bildgrenzen je Ziel (aus der Fehlermeldung des Anbieters), bis zum Neustart
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _imageLimits = new();

    private static readonly System.Text.RegularExpressions.Regex ImageLimitPattern =
        new(@"at most (\d+) image", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // Die Bildgrenze aus einer Fehlermeldung („At most 1 image(s) may be provided in one prompt“), sonst null
    internal static int? ImageLimit(string? errorText) =>
        errorText != null && ImageLimitPattern.Match(errorText) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n) && n >= 0 ? n : null;

    // Nur die letzten max Bilder (OpenAI-Teile „image_url“) behalten; ältere werden zu einem kurzen Text, damit das Modell
    // weiß, dass dort ein Bild war. Unverändert, wenn es nicht mehr Bilder sind oder der Text kein JSON ist.
    internal static byte[] TrimImages(byte[] openAiBody, int max)
    {
        try
        {
            if (JsonNode.Parse(openAiBody) is not JsonObject root || root["messages"] is not JsonArray msgs) return openAiBody;
            var parts = new List<(JsonArray Content, int Index)>();
            foreach (var m in msgs)
                if (m?["content"] is JsonArray content)
                    for (int i = 0; i < content.Count; i++)
                        if (content[i]?["type"]?.GetValue<string>() == "image_url") parts.Add((content, i));
            if (parts.Count <= max) return openAiBody;
            foreach (var (content, index) in parts.Take(parts.Count - max))
                content[index] = new JsonObject { ["type"] = "text", ["text"] = "[an earlier image was left out]" };
            return Encoding.UTF8.GetBytes(root.ToJsonString());
        }
        catch (JsonException) { return openAiBody; }
    }

    // Ein Claude-Modellname, der nicht claude-stykker ist (claude-sonnet-…, claude-haiku-…): so fragt Claude Code im Modus
    // „auto“ seine Sicherheitsprüfung an. Die Sitzung selbst läuft über claude-stykker.
    internal static bool IsOtherClaudeModel(string? model) =>
        !string.IsNullOrWhiteSpace(model) && model.StartsWith("claude-", StringComparison.OrdinalIgnoreCase)
        && !model.Equals(ClaudeDesktop.ModelAlias, StringComparison.OrdinalIgnoreCase);

    // Das Ziel der Sicherheitsprüfung für diese Anfrage, oder null (keine Prüfung, nicht gesetzt oder Ziel nicht da).
    // Eine Prüfung ist eine Anfrage an einen anderen Claude-Namen, oder – so fragt Claude Code hinter einem Proxy an –
    // eine Anfrage unter dem Namen des Gesprächs, die wie die Prüfung aufgebaut ist (IsSafetyCheck).
    internal ProxyTarget? ClassifierTarget(IReadOnlyList<ProxyTarget> targets, string? wanted, byte[]? body = null)
    {
        var key = _classifierKey;
        if (string.IsNullOrEmpty(key) || !(IsOtherClaudeModel(wanted) || IsSafetyCheck(body))) return null;
        return targets.FirstOrDefault(x => x.Key == key);
    }

    // Die Sicherheitsprüfung von Claude Code (Modus „auto“): keine Werkzeuge und das Stoppzeichen „</block>“, mit dem sie ihr
    // Urteil abschließt. Gelesen werden nur diese beiden Felder, nie der Text.
    internal static bool IsSafetyCheck(byte[]? body)
    {
        if (body == null || body.Length == 0) return false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (root.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array && tools.GetArrayLength() > 0) return false;
            if (!root.TryGetProperty("stop_sequences", out var stops) || stops.ValueKind != JsonValueKind.Array) return false;
            foreach (var s in stops.EnumerateArray())
                if (s.ValueKind == JsonValueKind.String && s.GetString() == "</block>") return true;
            return false;
        }
        catch (JsonException) { return false; }
    }

    protected override async Task<ProxyRoute> RouteAsync(string method, string target, IReadOnlyList<(string Name, string Value)> headers, byte[]? body, CancellationToken ct)
    {
        var targets = _targets;
        int q = target.IndexOf('?');
        string path = q >= 0 ? target[..q] : target;

        // Modellliste zusammenfassen (der Client sieht so alle Backends auf einmal)
        if (method == "GET" && (path.Equals("/v1/models", StringComparison.OrdinalIgnoreCase) || path.Equals("/models", StringComparison.OrdinalIgnoreCase)))
        {
            // Claude Desktop (Anthropic-Client) bekommt nur, was sofort antwortet: laufende lokale Server und die gewählten
            // Cloud-Modelle – keine Modelldateien, die erst starten müssten. Andere Clients sehen die Liste wie bisher.
            bool anthropic = headers.Any(h => h.Name.Equals("anthropic-version", StringComparison.OrdinalIgnoreCase));
            var def = DefaultTarget(targets);
            return anthropic
                ? Local(200, ModelsJson(targets.Where(t => t.Cloud || t.Ready).ToList(), def: def))
                : Local(200, ModelsJson(targets, StartableModels?.Invoke(), def));
        }

        // Zustand des Proxys (wie /health bei llama.cpp): 200, wenn das Standardziel oder ein Ersatzziel jetzt annimmt, sonst 503
        if (method == "GET" && (path.Equals("/health", StringComparison.OrdinalIgnoreCase) || path.Equals("/v1/health", StringComparison.OrdinalIgnoreCase)))
        {
            var (code, json) = HealthJson(targets);
            return Local(code, json);
        }

        // Die Claude-App schickt /v1/messages und erwartet Anthropic-Ereignisse zurück: übersetzen statt durchreichen
        if (method == "POST" && AnthropicBridge.IsMessagesPath(path))
            return await RouteAnthropicAsync(targets, headers, body, ct).ConfigureAwait(false);

        if (method == "POST") body = await DescribeImagesAsync(targets, body, ct).ConfigureAwait(false);
        var (t, error, errorStatus, route) = await ResolveAsync(targets, body, ct).ConfigureAwait(false);
        if (t == null) return Local(errorStatus, errorStatus == 400 ? TooLongJson(error!) : ErrorJson(error!));

        // model auf den Namen setzen, den das Ziel erwartet (bei „stykker" → Modell des Ziels)
        return RouteTo(t, body, route) ?? Local(503, ErrorJson(Strings.HostNotConnected));
    }

    // Der Weg einer Anfrage ohne Zustandsprüfung: ausdrücklich genannter Modellname, dann Sicherheitsprüfung, dann Bild.
    // Ohne Treffer: null und „default“ (das Standardziel wählt ResolveAsync).
    internal (ProxyTarget? Target, string Route) Pick(IReadOnlyList<ProxyTarget> targets, byte[]? body)
    {
        string? wanted = ReadModel(body);
        if (!string.IsNullOrWhiteSpace(wanted) && !wanted.Equals(VirtualModel, StringComparison.OrdinalIgnoreCase))
        {
            var named = targets.FirstOrDefault(x => Matches(x, wanted));
            if (named != null) return (named, ProxyRoutes.Named);
        }
        var classifier = ClassifierTarget(targets, wanted, body);
        if (classifier != null) return (classifier, ProxyRoutes.Classifier);
        var vision = VisionTarget(targets, body);
        if (vision != null) return (vision, ProxyRoutes.Vision);
        return (null, ProxyRoutes.Default);
    }

    // Das Ziel einer Anfrage bestimmen: nach model, sonst das Standardziel, dazu die Zustandsprüfungen.
    // Bei einem Fehler kommt statt des Ziels die Meldung (und der Status) für die Antwort des Proxys zurück.
    // Der Weg (route) gehört zum Ziel; er wird für die Aufzeichnung der Anfrage mitgegeben.
    private async Task<(ProxyTarget? Target, string? Error, int Status, string Route)> ResolveAsync(ProxyTarget[] targets, byte[]? body, CancellationToken ct)
    {
        string? wanted = ReadModel(body);
        var (t, route) = Pick(targets, body);
        if (t == null && HostStart != null && !string.IsNullOrWhiteSpace(wanted) && !wanted.Equals(VirtualModel, StringComparison.OrdinalIgnoreCase))
        {
            // Läuft nirgends: auf einem Host mit der Datei und genug Grafikspeicher starten und warten, bis es bereit ist
            var choice = await HostStart(wanted, ct).ConfigureAwait(false);
            if (choice.Error != null) return (null, choice.Error, 503, route);
            if (choice.Ok)
            {
                t = await WaitForModelAsync(wanted, ct).ConfigureAwait(false);
                if (t == null) return (null, Strings.HostStartTimeout(choice.File.Name, choice.HostName), 503, route);
                route = ProxyRoutes.Named;   // ausdrücklich angefragt, nur eben erst gestartet
            }
        }
        if (t == null)
        {
            t = DefaultTarget(targets);   // stykker, leer, unbekannt oder nicht gefunden → Standardziel
            route = ProxyRoutes.Default;
        }

        // Failover vor dem Senden: kann das Standardziel die Anfrage nicht annehmen (offline, lädt, eben abgestürzt, ohne
        // Schlüssel, Kontext zu klein), übernimmt das erste bereite Ersatzziel
        if (route == ProxyRoutes.Default && !Usable(t, body)
            && FallbackCandidates(targets, t != null ? new[] { t.Key } : Array.Empty<string>(), body).FirstOrDefault() is { } fb)
        {
            AppLog.Write($"proxy: {NameOf(t)} cannot take the request – fallback to {NameOf(fb)}");
            t = fb;
            route = ProxyRoutes.Fallback;
        }

        if (t == null) return (null, Strings.ProxyNoTarget, 503, route);
        if (t.Cloud && AuthFor?.Invoke(t) is not { Length: > 0 }) return (null, Strings.ProxyProviderNoKey, 503, route);
        if (t.Loading) t = await WaitForReadyAsync(t.Key, t, ct).ConfigureAwait(false);
        if (t == null || !t.Ready) return (null, t != null && t.Cloud ? Strings.ProxyProviderOfflineProxy : Strings.ProxyTargetOffline, 503, route);
        if (t.Loading) return (null, Strings.ProxyTargetLoading, 503, route);   // immer noch am Laden (Zeit abgelaufen)
        if (TooLong(t, body) is { } tooLong) return (null, tooLong, 400, route);
        return (t, null, 200, route);
    }

    // ── Kontext-Vorprüfung ──

    // Passt die Anfrage sicher nicht in den Kontext des Ziels, antwortet der Proxy sofort mit der Meldung, die Clients als
    // „zu langer Prompt“ kennen (Claude Code verdichtet dann). Wichtig vor allem für Ollama: es schneidet zu lange Prompts
    // still ab, statt einen Fehler zu melden. Geschätzt wird eine Untergrenze; Grenzfälle entscheidet weiter das Backend.
    internal static string? TooLong(ProxyTarget t, byte[]? body)
    {
        if (t.ContextLength is not > 0 || body == null) return null;
        int min = MinPromptTokens(body);
        return min > t.ContextLength ? Strings.ProxyPromptTooLong(min, t.ContextLength.Value) : null;
    }

    // Zeichen je Token für die Untergrenze: echte Texte liegen bei 3–4 Zeichen je Token, 6 ist großzügig. So wird nur
    // abgelehnt, was auch bei sehr günstigem Text nicht passt.
    internal const int CharsPerTokenMin = 6;

    // Untergrenze der Prompt-Token: alle Textwerte der Anfrage (Nachrichten, System, Werkzeuge), ohne Bilddaten
    // (Anthropic „source.data“ bei base64, OpenAI-„data:“-Adressen). Kein JSON → 0 (keine Prüfung).
    internal static int MinPromptTokens(byte[] body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            long chars = TextChars(doc.RootElement, isImageData: false);
            return (int)Math.Min(int.MaxValue, chars / CharsPerTokenMin);
        }
        catch (JsonException) { return 0; }
    }

    private static long TextChars(JsonElement e, bool isImageData)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.String:
                if (isImageData) return 0;
                var str = e.GetString() ?? "";
                return str.StartsWith("data:", StringComparison.Ordinal) ? 0 : str.Length;
            case JsonValueKind.Array:
                long a = 0;
                foreach (var x in e.EnumerateArray()) a += TextChars(x, false);
                return a;
            case JsonValueKind.Object:
                bool base64 = e.TryGetProperty("type", out var ty) && ty.ValueKind == JsonValueKind.String && ty.GetString() == "base64";
                long o = 0;
                foreach (var p in e.EnumerateObject())
                {
                    if (p.NameEquals("model")) continue;
                    o += TextChars(p.Value, base64 && p.NameEquals("data"));
                }
                return o;
            default:
                return 0;
        }
    }

    // Kontext-Überlauf in der Meldung eines Backends (llama.cpp, vLLM, LM Studio, Ollama, OpenAI-artige Anbieter)
    private static readonly System.Text.RegularExpressions.Regex OverflowPattern = new(
        @"exceeds? the available context|context (size|length|window) (has been )?exceeded|maximum context length|context_length_exceeded|too many tokens|prompt is too long|input is too long",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    internal static bool IsContextOverflow(string? message) => message != null && OverflowPattern.IsMatch(message);

    // Für die Claude-App: ein Kontext-Überlauf des Backends in der Form der Anthropic-API („prompt is too long: …“),
    // daran erkennt Claude Code den Überlauf und verdichtet das Gespräch. Andere Meldungen bleiben, wie sie sind.
    internal static string AnthropicOverflowMessage(string message) =>
        IsContextOverflow(message) && !message.StartsWith("prompt is too long", StringComparison.OrdinalIgnoreCase)
            ? "prompt is too long: " + message
            : message;

    // ── Anthropic-Brücke (die Claude-App) ──

    // Eine Anfrage in Anthropic-Form: Ziel bestimmen, nach OpenAI übersetzen, weiterleiten und die Antwort wieder als
    // Anthropic-Ereignisse ausgeben. Die Antwort schreibt der Proxy selbst (auch im Strom), weil er umformen muss;
    // die Aufzeichnung läuft über den Mitschreiber wie bei jeder anderen Anfrage.
    private async Task<ProxyRoute> RouteAnthropicAsync(ProxyTarget[] targets, IReadOnlyList<(string Name, string Value)> headers, byte[]? body, CancellationToken ct)
    {
        string requested = ReadModel(body) ?? VirtualModel;
        // Bilder beschreiben lassen statt das ganze Gespräch an das Vision-Modell zu geben (DescribeImagesAsync)
        body = await DescribeImagesAsync(targets, body, ct).ConfigureAwait(false);
        var (t, error, status, route) = await ResolveAsync(targets, body, ct).ConfigureAwait(false);
        if (t == null) return AnthropicError(status, error!);
        var first = PrepareBridge(t, headers, body);
        if (first == null) return AnthropicError(503, Strings.HostNotConnected);

        var anthropicBody = body ?? Array.Empty<byte>();
        bool clientStream = WantsStream(body);
        var stops = StopsOf(body);
        return new ProxyRoute("", t.RouteKey, null,
            LocalStream: (net, tap, token) => BridgeWithFailoverAsync(net, headers, anthropicBody, requested, t, route, first, tap, token, clientStream, stops),
            Route: route, TargetKey: t.Key);
    }

    // Was die Brücke für ein Ziel braucht: Adresse, übersetzter Anfragetext, Kopfzeilen, eigener Schlüssel, Weg zum Host.
    // null, wenn das Ziel auf einem Host liegt, der gerade nicht verbunden ist.
    private sealed record BridgePlan(string Url, byte[] OpenAi, List<(string Name, string Value)> Headers,
        IReadOnlyList<(string Name, string Value)>? Own, HttpClient? Via);

    private BridgePlan? PrepareBridge(ProxyTarget t, IReadOnlyList<(string Name, string Value)> headers, byte[]? body)
    {
        var openAi = AnthropicBridge.ToOpenAi(body ?? Array.Empty<byte>(), t.Model ?? "", noThinking: IsSafetyCheck(body));
        if (t.Kind == BackendKind.LlamaCpp && !t.Cloud) openAi = AllowParallelToolCalls(openAi);
        var own = t.Cloud && AuthFor?.Invoke(t) is { Length: > 0 } key ? new[] { ("Authorization", "Bearer " + key) } : null;
        HttpClient? via = null;
        if (t.HostId.Length > 0)
        {
            via = HostClient?.Invoke(t.HostId);
            if (via == null) return null;
        }

        // Das Ziel bekommt die Kopfzeilen des Clients (ohne Verbindungs-Kopfzeilen); den Authorization-Kopf eines
        // Cloud-Ziels setzt der Proxy selbst, der des Clients gehört zu stykker.
        var send = new List<(string Name, string Value)>();
        foreach (var (name, value) in headers)
        {
            if (RequestProxy.HopHeaders.Contains(name)) continue;
            if (own != null && name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)) continue;
            send.Add((name, value));
        }
        // Kennt der Proxy schon eine Bildgrenze dieses Ziels, gleich nur die letzten Bilder schicken
        if (_imageLimits.TryGetValue(t.Key, out var known)) openAi = TrimImages(openAi, known);
        return new BridgePlan(NetAddr.JoinUpstream(t.Url, "/v1/chat/completions"), openAi, send, own, via);
    }

    // Ein umleitbarer Fehlschlag der Brücke (noch nichts an den Client geschrieben): Art, Status und Meldung für den Client
    private sealed class BridgeFailure
    {
        public ProxyFailure? Kind;
        public int Status;
        public string Message = "";
        public void Set(ProxyFailure kind, int status, string message) { Kind = kind; Status = status; Message = message; }
    }

    // Die Brücke mit Failover: scheitert ein Ziel, bevor etwas geschrieben wurde (keine Verbindung, 503, Kontext zu klein),
    // geht die Anfrage an ein Ersatzziel oder nach dem Neustart erneut an dasselbe; erst dann bekommt der Client den Fehler.
    private async Task<int> BridgeWithFailoverAsync(Stream net, IReadOnlyList<(string Name, string Value)> headers, byte[] body,
        string requested, ProxyTarget t, string route, BridgePlan? first, ProxyTap tap, CancellationToken ct, bool clientStream, IReadOnlyList<string> stops)
    {
        var attempts = new ProxyAttempts();
        while (true)
        {
            var plan = attempts.Count == 0 && first != null ? first : PrepareBridge(t, headers, body);
            if (plan == null)
            {
                await WriteJsonAsync(net, 503, AnthropicBridge.ErrorJson(503, Strings.HostNotConnected), ct).ConfigureAwait(false);
                return 503;
            }
            var failure = new BridgeFailure();
            int status = await BridgeAsync(net, plan.Url, plan.Headers, plan.OpenAi, requested, plan.Own, plan.Via, tap, ct, t.Key,
                clientStream: clientStream, stops: stops, failure: failure).ConfigureAwait(false);
            if (failure.Kind is not { } kind)
            {
                tap.RoutedServerKey = t.RouteKey;
                tap.RoutedRoute = route;
                return status;
            }
            if (attempts.Count < MaxAttempts)
            {
                attempts.Count++;
                if (await NextTargetAsync(t.Key, route, kind, body, attempts, ct).ConfigureAwait(false) is { } next)
                {
                    t = next.Target;
                    route = next.Route;
                    continue;
                }
            }
            tap.RoutedServerKey = t.RouteKey;
            tap.RoutedRoute = route;
            await WriteJsonAsync(net, failure.Status, AnthropicBridge.ErrorJson(failure.Status, failure.Message), ct).ConfigureAwait(false);
            return failure.Status;
        }
    }

    private static ProxyRoute AnthropicError(int status, string message)
        => new("", VirtualModel, null, "application/json; charset=utf-8", AnthropicBridge.ErrorJson(status, message), status);

    // Weiterleiten und umformen: Anthropic-Bytes an das Ziel, die Antwort als Anthropic-Ereignisse an den Client.
    // Schreibt Kopfzeilen und Rumpf selbst; die Bytes des Ziels bekommt der Mitschreiber, damit die Anfrage gezählt wird.
    private async Task<int> BridgeAsync(Stream net, string url, IReadOnlyList<(string Name, string Value)> headers, byte[] body,
        string model, IReadOnlyList<(string Name, string Value)>? own, HttpClient? client, ProxyTap tap, CancellationToken ct,
        string targetKey = "", bool retried = false, bool clientStream = true, IReadOnlyList<string>? stops = null, BridgeFailure? failure = null)
    {
        // failure != null: ein umleitbarer Fehler (keine Verbindung, 503, Kontext zu klein) wird nicht geschrieben, sondern
        // dort gemeldet – der Aufrufer versucht dann ein anderes Ziel oder schreibt den Fehler selbst
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(body) };
        foreach (var (name, value) in headers)
        {
            if (RequestProxy.ContentHeaders.Contains(name)) req.Content.Headers.TryAddWithoutValidation(name, value);
            else req.Headers.TryAddWithoutValidation(name, value);
        }
        if (own != null)
            foreach (var (name, value) in own) req.Headers.TryAddWithoutValidation(name, value);

        HttpResponseMessage resp;
        try
        {
            using var hdr = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hdr.CancelAfter(HeaderTimeout);
            resp = await (client ?? UpstreamClient).SendAsync(req, HttpCompletionOption.ResponseHeadersRead, hdr.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }   // der Client ist weg
        catch (OperationCanceledException)
        {
            await WriteJsonAsync(net, 504, AnthropicBridge.ErrorJson(504, Strings.ProxyAnthropicTimeout), ct).ConfigureAwait(false);
            return 504;
        }
        catch (Exception)
        {
            if (failure != null) { failure.Set(ProxyFailure.Unreachable, 502, Strings.ProxyAnthropicUnreachable); return 502; }
            await WriteJsonAsync(net, 502, AnthropicBridge.ErrorJson(502, Strings.ProxyAnthropicUnreachable), ct).ConfigureAwait(false);
            return 502;
        }

        using (resp)
        {
            int status = (int)resp.StatusCode;
            if (status != 200)
            {
                // Fehler unverändert weiterreichen: die App erkennt daran z. B. einen zu kleinen Kontext und verdichtet
                string text = await ReadStartAsync(resp, 8192, ct).ConfigureAwait(false);
                // „At most 1 image(s) may be provided in one prompt“: Grenze merken und einmal mit den letzten Bildern wiederholen
                if (status == 400 && !retried && ImageLimit(text) is int limit && targetKey.Length > 0)
                {
                    _imageLimits[targetKey] = limit;
                    AppLog.Write($"proxy: {model} takes at most {limit} image(s) per request; older images are left out from now on");
                    var trimmed = TrimImages(body, limit);
                    if (!trimmed.AsSpan().SequenceEqual(body))
                        return await BridgeAsync(net, url, headers, trimmed, model, own, client, tap, ct, targetKey, retried: true, clientStream: clientStream, stops: stops, failure: failure).ConfigureAwait(false);
                }
                int code = status is 400 or 401 or 403 or 404 or 413 or 429 or 529 ? status : 502;
                string message = ErrorMessage(text) ?? resp.ReasonPhrase ?? "error";
                bool overflow = IsContextOverflow(message);
                if (overflow) { code = 400; message = AnthropicOverflowMessage(message); }
                if (failure != null && (overflow || status is 503 or 429 or 500 or 502 or 529))
                {
                    failure.Set(overflow ? ProxyFailure.ContextOverflow : status == 503 ? ProxyFailure.Unavailable : ProxyFailure.Overloaded, code, message);
                    return code;
                }
                await WriteJsonAsync(net, code, AnthropicBridge.ErrorJson(code, message), ct).ConfigureAwait(false);
                return code;
            }

            bool sse = resp.Content.Headers.ContentType?.MediaType?.Contains("event-stream", StringComparison.OrdinalIgnoreCase) == true;
            if (!sse)
            {
                // Ziel streamt nicht: das ganze JSON einmal übersetzen und als Ereignisfolge ausgeben
                var json = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                if (json.Length > 0) tap.Feed(json, DateTime.Now);
                // Der Client wollte keinen Strom (z. B. die Sicherheitsprüfung von Claude Code): eine fertige Nachricht als JSON
                if (!clientStream)
                {
                    await WriteJsonAsync(net, 200, AnthropicBridge.ToAnthropic(json, model, stops), ct).ConfigureAwait(false);
                    return 200;
                }
                string events = AnthropicBridge.MessageAsStream(AnthropicBridge.ToAnthropic(json, model));
                if (events.Length == 0)
                {
                    await WriteJsonAsync(net, 200, json, ct).ConfigureAwait(false);
                    return 200;
                }
                await WriteStreamHeadAsync(net, ct).ConfigureAwait(false);
                await WriteTextAsync(net, events, ct).ConfigureAwait(false);
                return 200;
            }

            await WriteStreamHeadAsync(net, ct).ConfigureAwait(false);
            var stream = new AnthropicBridge.AnthropicStream(model);
            await WriteTextAsync(net, stream.Begin(), ct).ConfigureAwait(false);
            try
            {
                await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                var buf = new byte[16 * 1024];
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                while (true)
                {
                    idle.CancelAfter(IdleTimeout);
                    int n;
                    try { n = await src.ReadAsync(buf, idle.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { break; }   // still geworden: der Strom endet hier
                    if (n <= 0) break;
                    tap.Feed(buf.AsSpan(0, n), DateTime.Now);
                    string events = stream.Feed(buf.AsSpan(0, n));
                    if (events.Length > 0) await WriteTextAsync(net, events, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* Ziel bricht ab: der Abschluss unten beendet den Strom sauber */ }
            await WriteTextAsync(net, stream.Finish(), ct).ConfigureAwait(false);
            return 200;
        }
    }

    // Die Kopfzeilen eines Ereignisstroms. Kein Content-Length: der Rumpf endet mit der Verbindung (Connection: close).
    private static Task WriteStreamHeadAsync(Stream net, CancellationToken ct)
        => net.WriteAsync(Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n"), ct).AsTask();

    private static async Task WriteJsonAsync(Stream net, int status, byte[] body, CancellationToken ct)
    {
        var head = $"HTTP/1.1 {status} {ReasonText(status)}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        await net.WriteAsync(Encoding.Latin1.GetBytes(head), ct).ConfigureAwait(false);
        if (body.Length > 0) await net.WriteAsync(body, ct).ConfigureAwait(false);
    }

    private static async Task WriteTextAsync(Stream net, string text, CancellationToken ct)
    {
        if (text.Length > 0) await net.WriteAsync(Encoding.UTF8.GetBytes(text), ct).ConfigureAwait(false);
    }

    private static string ReasonText(int status) => status switch
    {
        200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", 413 => "Payload Too Large",
        429 => "Too Many Requests", 500 => "Internal Server Error", 502 => "Bad Gateway", 503 => "Service Unavailable",
        504 => "Gateway Timeout", 529 => "Overloaded", _ => "Error",
    };

    // Die ersten Bytes einer Fehlerantwort (begrenzt) – mehr braucht die Meldung nicht
    private static async Task<string> ReadStartAsync(HttpResponseMessage resp, int limit, CancellationToken ct)
    {
        try
        {
            await using var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var buf = new byte[limit];
            int got = 0, n;
            while (got < limit && (n = await s.ReadAsync(buf.AsMemory(got), ct).ConfigureAwait(false)) > 0) got += n;
            return Encoding.UTF8.GetString(buf, 0, got);
        }
        catch { return ""; }
    }

    // Meldung aus einem Fehlerobjekt des Ziels ({"error":{"message":…}} bzw. {"message":…}), sonst der kurze Text selbst
    private static string? ErrorMessage(string text)
    {
        if (text.Length == 0 || text.Length > 400) return text.Length > 400 ? null : "";
        try
        {
            if (JsonNode.Parse(text) is JsonObject o)
            {
                if (o["error"] is JsonObject e && e["message"] is JsonValue em && em.TryGetValue<string>(out var m)) return m;
                if (o["message"] is JsonValue vm && vm.TryGetValue<string>(out var m2)) return m2;
                if (o["error"] is JsonValue ev && ev.TryGetValue<string>(out var m3)) return m3;
            }
        }
        catch { }
        return text;
    }

    // Auf ein auf einem Host gestartetes Modell warten, bis es als bereites Ziel auftaucht
    private async Task<ProxyTarget?> WaitForModelAsync(string wanted, CancellationToken ct)
    {
        var end = DateTime.UtcNow + HostStartWait;
        while (DateTime.UtcNow < end)
        {
            var cur = _targets.FirstOrDefault(x => Matches(x, wanted));
            if (cur is { Ready: true, Loading: false }) return cur;
            await Task.Delay(500, ct).ConfigureAwait(false);
        }
        return null;
    }

    // Ein Modellname passt auf das angebotene Modell oder auf den Namen, den das Backend selbst führt
    private static bool Matches(ProxyTarget x, string wanted) =>
        (x.Model != null && x.Model.Equals(wanted, StringComparison.OrdinalIgnoreCase))
        || (x.PublicModel != null && x.PublicModel.Equals(wanted, StringComparison.OrdinalIgnoreCase));

    // Ein noch ladendes Ziel: bis LoadingWait warten, bis der Beobachter es als bereit meldet. Platzhalter-Zustand der Oberfläche
    // wird bei jedem Takt ersetzt, deshalb hier die jeweils aktuelle Fassung nachschlagen.
    private async Task<ProxyTarget?> WaitForReadyAsync(string key, ProxyTarget initial, CancellationToken ct)
    {
        var end = DateTime.UtcNow + LoadingWait;
        var t = initial;
        while (DateTime.UtcNow < end)
        {
            await Task.Delay(500, ct).ConfigureAwait(false);
            var cur = _targets.FirstOrDefault(x => x.Key == key);
            if (cur == null) return null;   // Ziel ist verschwunden
            t = cur;
            if (cur.Ready || !cur.Loading) return cur;
        }
        return t;
    }

    private ProxyTarget? DefaultTarget(IReadOnlyList<ProxyTarget> targets)
    {
        var key = _defaultKey;
        if (!string.IsNullOrEmpty(key))
        {
            var exact = targets.FirstOrDefault(x => x.Key == key);
            if (exact != null) return exact;
        }
        // Ohne gesetztes Ziel: nur lokale Modelle, dann die angehängten Stykker-Rechner. Ein Cloud-Modell wird nie automatisch
        // gewählt – es verlässt den Rechner und muss ausdrücklich als Ziel eingetragen sein (Nutzerentscheidung zu Nr. 46).
        var local = targets.Where(x => !x.Remote && !x.Cloud).ToList();
        return local.FirstOrDefault(x => x.Kind == BackendKind.LlamaCpp && x.Ready)
            ?? local.FirstOrDefault(x => x.Ready)
            ?? local.FirstOrDefault()
            ?? targets.FirstOrDefault(x => !x.Cloud);
    }

    // „model" aus dem Anfragetext (nur dieses eine Feld; niemals der restliche Inhalt)
    internal static string? ReadModel(byte[]? body)
    {
        if (body == null || body.Length == 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String
                ? m.GetString() : null;
        }
        catch { return null; }
    }

    // Nur das Feld „model" ersetzen, alles andere unverändert übernehmen
    internal static byte[] RewriteModel(byte[]? body, string model)
    {
        if (body == null || body.Length == 0) return Array.Empty<byte>();
        try
        {
            if (JsonNode.Parse(body) is JsonObject obj)
            {
                obj["model"] = model;
                return Encoding.UTF8.GetBytes(obj.ToJsonString());
            }
        }
        catch { }
        return body;
    }

    // llama.cpp erlaubt ohne „parallel_tool_calls“ nur einen Werkzeugaufruf je Antwort. Ruft das Modell mehrere auf, bricht
    // llama-server mit 400 „This model only supports single tool-calls at once!“ ab (pi und andere OpenAI-Clients schicken das
    // Feld nicht mit). Deshalb bei Anfragen mit Werkzeugen auf true setzen – nur wenn der Client es nicht selbst festgelegt hat.
    internal static byte[] AllowParallelToolCalls(byte[] body)
    {
        if (body.Length == 0) return body;
        try
        {
            if (JsonNode.Parse(body) is JsonObject obj && obj["tools"] is JsonArray { Count: > 0 } && !obj.ContainsKey("parallel_tool_calls"))
            {
                obj["parallel_tool_calls"] = true;
                return Encoding.UTF8.GetBytes(obj.ToJsonString());
            }
        }
        catch (JsonException) { }
        return body;
    }

    private static ProxyRoute Local(int status, string json) => new("", VirtualModel, null, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json), status);

    // Die Modellliste in einer Form, die OpenAI- und Anthropic-Clients beide lesen: je Eintrag „object“/„owned_by“ (OpenAI)
    // und „type“/„display_name“/„created_at“ (Anthropic), dazu „has_more“, „first_id“, „last_id“. Claude Desktop füllt
    // damit seine Modellauswahl (modelDiscoveryEnabled); der erste Eintrag ist dort das Standardmodell.
    // def: das Standardziel – die beiden Standard-Einträge tragen seine Angaben (dorthin gehen ihre Anfragen)
    private static string ModelsJson(IReadOnlyList<ProxyTarget> targets, IReadOnlyList<string>? startable = null, ProxyTarget? def = null)
    {
        var entries = new List<(string Id, string Display, string Owner, ProxyTarget? Target)>
        {
            // Der Name, den die Claude-App als Standard ansprach: geht an das Standardziel des Proxys
            (ClaudeDesktop.ModelAlias, "Stykker · current target", "stykker", def),
            (VirtualModel, "Stykker · current target (stykker)", "stykker", def),
        };
        var seen = new HashSet<string>(entries.Select(e => e.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var t in targets)
            if (t.EffectiveModel is { Length: > 0 } m && seen.Add(m))
                entries.Add((m, string.IsNullOrWhiteSpace(t.DisplayName) ? m : t.DisplayName, "stykker-proxy", t));
        // dazu die Modelldateien der Hosts: sie starten bei der ersten Anfrage
        foreach (var m in startable ?? Array.Empty<string>())
            if (!string.IsNullOrEmpty(m) && seen.Add(m)) entries.Add((m, m, "stykker-proxy", null));

        var sb = new StringBuilder();
        sb.Append("{\"object\":\"list\",\"data\":[");
        for (int i = 0; i < entries.Count; i++)
        {
            var (id, display, owner, t) = entries[i];
            if (i > 0) sb.Append(',');
            sb.Append("{\"id\":\"").Append(JsonEscape(id)).Append("\",\"object\":\"model\",\"owned_by\":\"").Append(owner)
              .Append("\",\"type\":\"model\",\"display_name\":\"").Append(JsonEscape(display)).Append("\",\"created_at\":\"1970-01-01T00:00:00Z\"");
            // Zusatzangaben nur, wenn bekannt (keine falschen Werte): Kontext je Anfrage, parallele Slots gesamt/frei
            if (t?.ContextLength is > 0 and var ctx)
                sb.Append(",\"context_length\":").Append(ctx);
            if (t?.Slots is > 0 and var slots)
                sb.Append(",\"slots_total\":").Append(slots);
            if (t?.Slots is > 0 && t.SlotsIdle is >= 0 and var idle)
                sb.Append(",\"slots_idle\":").Append(idle);
            sb.Append('}');
        }
        sb.Append("],\"has_more\":false,\"first_id\":\"").Append(JsonEscape(entries[0].Id))
          .Append("\",\"last_id\":\"").Append(JsonEscape(entries[^1].Id)).Append("\"}");
        return sb.ToString();
    }

    // /health: Zustand des Standardziels und der Ersatzziele (nur Namen und Zustände, keine Adressen von Anbietern, keine Schlüssel).
    // status: ok (Standardziel nimmt an), fallback (nur ein Ersatzziel nimmt an), loading (Standardziel lädt), unavailable.
    internal (int Status, string Json) HealthJson(IReadOnlyList<ProxyTarget> targets)
    {
        var def = DefaultTarget(targets);
        bool defOk = Usable(def, null);
        var fallbacks = _fallbackKeys.Select(k => targets.FirstOrDefault(t => t.Key == k)).Where(t => t != null).Select(t => t!).ToList();
        bool anyFallback = fallbacks.Any(t => Usable(t, null));
        string status = defOk ? "ok" : anyFallback ? "fallback" : def is { Loading: true } ? "loading" : "unavailable";

        var sb = new StringBuilder();
        sb.Append("{\"status\":\"").Append(status).Append('"');
        if (def != null)
        {
            sb.Append(",\"target\":{\"name\":\"").Append(JsonEscape(NameOf(def))).Append("\",\"model\":\"").Append(JsonEscape(def.EffectiveModel ?? ""))
              .Append("\",\"ready\":").Append(defOk ? "true" : "false").Append(",\"loading\":").Append(def.Loading ? "true" : "false")
              .Append(",\"down\":").Append(IsDown(def.Key) ? "true" : "false");
            if (def.ContextLength is > 0 and var ctx) sb.Append(",\"context_length\":").Append(ctx);
            sb.Append('}');
        }
        sb.Append(",\"fallbacks\":[");
        for (int i = 0; i < fallbacks.Count; i++)
        {
            var t = fallbacks[i];
            if (i > 0) sb.Append(',');
            sb.Append("{\"name\":\"").Append(JsonEscape(NameOf(t))).Append("\",\"model\":\"").Append(JsonEscape(t.EffectiveModel ?? ""))
              .Append("\",\"ready\":").Append(Usable(t, null) ? "true" : "false").Append('}');
        }
        sb.Append(']');
        if (!defOk && !anyFallback)
            sb.Append(",\"error\":{\"code\":503,\"type\":\"unavailable_error\",\"message\":\"")
              .Append(JsonEscape(def is { Loading: true } ? Strings.ProxyTargetLoading : def == null ? Strings.ProxyNoTarget : Strings.ProxyTargetOffline)).Append("\"}");
        sb.Append('}');
        return (defOk || anyFallback ? 200 : 503, sb.ToString());
    }

    private static string ErrorJson(string message)
    {
        // Das Fehlerobjekt bedient OpenAI- und Anthropic-Clients (beide lesen "error" mit "type" und "message")
        return "{\"type\":\"error\",\"error\":{\"type\":\"service_unavailable\",\"message\":\"" + JsonEscape(message) + "\"}}";
    }

    // Fehlerobjekt für eine zu lange Anfrage: Typ und Code wie bei der OpenAI-API, damit Clients den Überlauf erkennen
    private static string TooLongJson(string message) =>
        "{\"type\":\"error\",\"error\":{\"type\":\"invalid_request_error\",\"code\":\"context_length_exceeded\",\"message\":\"" + JsonEscape(message) + "\"}}";

    private static string JsonEscape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
