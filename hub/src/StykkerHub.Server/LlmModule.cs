using System.Text.Json;
using Stykker.Pairing;
using Stykker.Shared.Modules;
using StykkerLlm.Server;

namespace StykkerHub.Server;

// StykkerLLM als Modul der Zentrale (docs/plan-hub-module.md, M5). LLM ist eine interaktive Blazor-Anwendung mit
// eigenem Proxy (17500), Suche (UDP 17501) und Model-Hosts. Statt sie unter /llm/ in die Zentrale zu falten, läuft
// derselbe Server (LlmServer.RunAsync) als zweite Web-Anwendung in diesem Prozess, auf seinen bisherigen Ports und mit
// seiner eigenen Prüfung. Die Zentrale zeigt ihn im Frame unter seinem Port, wie bisher.
public sealed class LlmModule : IStykkerModule
{
    private readonly string[] _hubArgs;
    private readonly int _hubPort;
    private readonly bool _takeOver;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _stop = new();
    private EngineHost? _engine;   // vom Server nach dem Start gemeldet
    private Task<int>? _run;
    private IDisposable? _marker;
    private string? _notice;
    private readonly int _port;
    // Der Proxy der eigenständigen App (Vorgabe aus den Einstellungen von StykkerLLM)
    private const int LlmProxyPort = StykkerLlm.Core.ProxyManager.DefaultPort;

    public LlmModule(string[] hubArgs, int hubPort, bool takeOver, Action<string> log)
    {
        _hubArgs = hubArgs;
        _hubPort = hubPort;
        _takeOver = takeOver;
        _log = log;
        _port = int.TryParse(Arg("--llm-port"), out var p) ? p : StykkerPorts.Llm;
        Info = new ModuleInfo("llm", "LLM", "Local model servers", "--m-llm", _port);
    }

    public ModuleInfo Info { get; }

    private string? Arg(string name) => _hubArgs.SkipWhile(a => a != name).Skip(1).FirstOrDefault();

    public void AddServices(IServiceCollection services, ModuleContext ctx) { }

    public void Map(IEndpointRouteBuilder routes) { }

    public Task StartAsync(IServiceProvider services, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("StykkerLLM runs on Windows.");
        // Die statischen Dateien (Blazor-Laufzeit, _content/StykkerLlm.Web/…) stehen in den Manifesten der Zentrale:
        // derselbe Inhaltsordner und derselbe Anwendungsname wie die Zentrale.
        var host = new LlmServerHost(AppContext.BaseDirectory, System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? "StykkerHub-Server",
            Started: engine => _engine = engine);
        _run = Task.Run(async () =>
        {
            // Die eigenständige App ablösen (Entscheidung 2): Server und Fenster bitten, nach 10 s den Prozess auf
            // Port und Proxy-Port beenden (nie nach dem Programmnamen).
            bool closed = false;
            // Scheitert das Ablösen, startet der Server trotzdem (der Port sagt dann, ob er frei ist); vorher endete hier
            // der ganze Start ohne ein Wort im Protokoll.
            try
            {
                if (OperatingSystem.IsWindows()) _marker = StandaloneApps.TakeOver(Info.Id, [_port, LlmProxyPort], _takeOver, _log, out closed);
            }
            catch (Exception ex) { _log($"llm: taking over from the standalone app: {ex.Message}"); }
            if (closed)
            {
                _notice = "StykkerLLM was running on its own and was closed; it runs in the hub now.";
                _log("llm: " + _notice);
            }
            var args = new List<string> { "--no-tray", "--no-browser", "--stay", "--port", _port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--hub-port", _hubPort.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            foreach (var (from, to) in new[] { ("--llm-data-dir", "--data-dir"), ("--pairing-file", "--pairing-file"), ("--hub-config", "--hub-config") })
                if (Arg(from) is { } value) { args.Add(to); args.Add(value); }
            try
            {
                int code = OperatingSystem.IsWindows() ? await LlmServer.RunAsync([.. args], host, _stop.Token) : 1;
                _log($"llm: the server ended (code {code})");
                return code;
            }
            catch (Exception ex)
            {
                _log($"llm: the server failed: {ex.Message}");
                _notice = "The LLM server failed: " + ex.Message;
                return 1;
            }
        }, ct);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct)
    {
        _stop.Cancel();
        if (_run != null)
        {
            try { await _run.WaitAsync(TimeSpan.FromSeconds(20), ct); }
            catch (TimeoutException) { _log("llm: the server did not stop within 20 s"); }
        }
        _marker?.Dispose();
    }

    public ModuleTile Tile()
    {
        if (_run is { IsCompleted: true })
            return new ModuleTile(TileState.Bad, "LLM server stopped", _notice != null ? [_notice] : ["Restart the hub to start it again."]);
        var engine = _engine;
        if (engine == null || !OperatingSystem.IsWindows()) return new ModuleTile(TileState.Warn, "Starting…", _notice != null ? [_notice] : null);
        // Der Zustand ohne Verlauf und ohne Zugangscode, wie ihn ein Zuschauer bekommt
        using var doc = JsonDocument.Parse(engine.StateJsonText(_port, withHistory: false, withCode: false));
        return LlmTile.From(doc.RootElement, _notice);
    }

    public Task<ModuleTile> RunAsync(string actionId, CancellationToken ct) => throw new KeyNotFoundException("LLM has no tile actions yet.");
}

// Die Kachel aus dem Zustand des Servers (StateJson, Schema 1). Liest nur, was da ist; fehlt ein Feld, bleibt der Wert weg.
public static class LlmTile
{
    private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

    public static ModuleTile From(JsonElement state, string? notice)
    {
        var lines = new List<string>();
        var online = new List<(string Name, string Model, string Backend)>();
        int servers = 0;
        if (state.TryGetProperty("servers", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var s in list.EnumerateArray())
            {
                servers++;
                if (s.TryGetProperty("online", out var up) && up.ValueKind == JsonValueKind.True)
                    online.Add((Text(s, "name"), Text(s, "model"), Text(s, "backend")));
            }
        // Ein laufender Server: sein Modell als Überschrift. Mehrere: die Anzahl oben, darunter je eine Zeile (höchstens drei).
        string headline = online.Count switch
        {
            0 => servers == 0 ? "No model server" : "No model server running",
            1 => Label(online[0]),
            _ => $"{online.Count} models running",
        };
        if (online.Count > 1)
        {
            foreach (var s in online.Take(3)) lines.Add(Label(s));
            if (online.Count > 3) lines.Add($"+{online.Count - 3} more");
        }
        // Ohne Server kein "0 of 0", sondern wo man einen einträgt
        lines.Add(servers == 0 ? "Add one on the LLM page." : $"{online.Count} of {servers} model servers online");
        if (notice != null) lines.Add(notice);

        var metrics = new List<ModuleMetric>();
        if (state.TryGetProperty("gpu", out var gpu) && gpu.ValueKind == JsonValueKind.Object)
        {
            if (Number(gpu, "vramUsedGb") is double used)
            {
                double? total = Number(gpu, "vramTotalGb");
                metrics.Add(new ModuleMetric("VRAM", string.Create(Inv, $"{used:0.0} GB"), total is > 0 ? used / total * 100 : null));
            }
            if (Number(gpu, "util") is double util) metrics.Add(new ModuleMetric("GPU", string.Create(Inv, $"{util:0} %"), util));
        }
        if (state.TryGetProperty("proxy", out var proxy) && proxy.ValueKind == JsonValueKind.Object && Number(proxy, "port") is double port)
            metrics.Add(new ModuleMetric("Proxy", string.Create(Inv, $":{port:0}")));
        return new ModuleTile(TileState.Ok, headline, lines, metrics);
    }

    // Der Name des Modells für die Kachel: llama.cpp meldet die Modelldatei mit ganzem Pfad ("C:\…\x-Q4_K_M.gguf"). Die
    // Kachel zeigt nur den Dateinamen ohne .gguf, wie der Proxy ihn anbietet; ein Pfad gehört nicht auf die Übersicht
    // (er ist lang und nennt die Ordner des PCs). Namen wie "qwen3:8b" (Ollama) oder "org/model" (vLLM) bleiben.
    public static string ModelName(string? model)
    {
        if (model is not { Length: > 0 } || model == "–") return "";
        bool gguf = model.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase);
        bool path = model.Contains('\\') || (model.Length > 2 && model[1] == ':' && model[2] == '/') || model.StartsWith('/');
        if (!gguf && !path) return model;
        string name = StykkerLlm.Core.ProcPath.FileName(model);
        return gguf && name.Length > ".gguf".Length ? name[..^".gguf".Length] : name;
    }

    private static string Label((string Name, string Model, string Backend) s) =>
        (ModelName(s.Model) is { Length: > 0 } m ? m : s.Name) + (s.Backend.Length > 0 ? " · " + s.Backend : "");

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static double? Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}
