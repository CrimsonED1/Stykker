using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Photino.NET;
using Stykker.Pairing;
using Stykker.Shared.Windows;

namespace StykkerHub.UI;

// StykkerHub: das Fenster um die Weboberfläche des Servers (Photino: unter Windows WebView2), mit dem einzigen Tray des
// Hubs (docs/plan-hub-module.md, Entscheidung D). Ablauf:
//   1. Antwortet der Server auf dem Port? Sonst starten (StykkerHub-Server.exe --no-tray) und warten.
//   2. Die Seite laden – ab da ist es dieselbe Oberfläche wie im Browser, ohne eigenen Zeichencode.
//   3. X legt das Fenster ins Tray; der Hub läuft weiter (LLM-Proxy, MeshShare-Abgleich). „Shut down“ im Tray beendet
//      den Server sauber (Module enden geordnet) und dann das Fenster. Ohne Tray beendet X alles.
// Das Fenster zeichnet ohne Grafikkarte (--disable-gpu): ein Monitor soll die GPU messen, nicht benutzen.
// Mit dem Schalter --gpu zeichnet es über die Grafikkarte.
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var opt = Options.Parse(args);
        if (!opt.Gpu && OperatingSystem.IsWindows())
            Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "--disable-gpu --disable-gpu-compositing");

        // Läuft das Fenster schon (gleicher Port), nur dieses nach vorn holen.
        using var open = new EventWaitHandle(false, EventResetMode.AutoReset, $"Local\\StykkerHub.UI.{opt.Port}", out bool first);
        if (!first)
        {
            open.Set();
            return 0;
        }
        return new HubWindow(opt, open).Run();
    }
}

internal sealed class HubWindow(Options opt, EventWaitHandle openSignal)
{
    private const int MenuOpen = 1, MenuQuit = 2, MenuDisplayBase = 100;
    private readonly BlockingCollection<Action> _requests = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(2) };
    private readonly Dictionary<int, string> _displayActions = new();
    private PhotinoWindow? _window;
    private TrayIcon? _tray;
    private Process? _started;
    private string? _startError;
    private volatile bool _quit;

    private string Base => $"http://127.0.0.1:{opt.Port}";

    public int Run()
    {
        // Startet der Server nicht, zeigt das Fenster den Grund, statt ohne Meldung zu verschwinden.
        try { _started = EnsureServer(opt.Port, opt.Server); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { _startError = ex.Message; }

        if (OperatingSystem.IsWindows() && TrayIcon.Possible)
        {
            _tray = new TrayIcon(TrayItems, OnTrayMenu, () => Post(ShowWindow));
            if (!_tray.TryShow("StykkerHub", out var error)) { Console.Error.WriteLine($"[tray] {error}"); _tray = null; }
        }
        // Zweiter Start: das Fenster nach vorn.
        var listener = new Thread(() =>
        {
            while (!_quit)
            {
                try { if (openSignal.WaitOne(1000) && !_quit) Post(ShowWindow); }
                catch (ObjectDisposedException) { return; }
            }
        }) { IsBackground = true, Name = "open-signal" };
        listener.Start();

        Post(OpenWindow);
        while (!_quit) _requests.Take()();
        ShutDownServer();
        if (OperatingSystem.IsWindows()) _tray?.Dispose();
        return 0;
    }

    private void Post(Action action)
    {
        try { _requests.Add(action); }
        catch (InvalidOperationException) { }
    }

    // Auf dem Hauptthread: ist das Fenster offen, nach vorn; sonst öffnen.
    private void ShowWindow()
    {
        var window = _window;
        if (window == null) { OpenWindow(); return; }
        try { window.Invoke(() => window.SetMinimized(false)); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { OpenWindow(); }
    }

    // Läuft auf dem Hauptthread und kehrt erst zurück, wenn das Fenster geschlossen ist.
    private void OpenWindow()
    {
        if (_quit || _window != null) return;
        // Immer die Zentrale mit ihrer Leiste; der Monitor ist darin eine Seite wie die Module
        var url = $"{Base}/hub?window=1" + (opt.Gpu ? "" : "&shell=1");
        var window = new PhotinoWindow()
            .SetTitle("StykkerHub")
            .SetUseOsDefaultSize(false)
            .SetUseOsDefaultLocation(false)   // ohne diese Angabe nimmt Photino kein randloses Fenster an (ArgumentException)
            .SetSize(new System.Drawing.Size(1280, 880))
            .Center()
            // Randlos wie der Starter: die Leiste des Hubs ist die Titelleiste (ziehen, Doppelklick, –, □, ✕)
            .SetChromeless(true)
            .SetTemporaryFilesPath(Path.Combine(CacheDir(), "web-shell"));
        window.RegisterWebMessageReceivedHandler((_, message) => OnWindowMessage(window, message));
        _window = window;
        try
        {
            if (_startError == null) window.Load(new Uri(url));
            else window.LoadRawString(ErrorPage(_startError));
            window.WaitForClose();
        }
        finally { _window = null; }
        // Ohne Tray gibt es keinen Weg zurück: dann beendet das Schließen alles.
        if (_tray == null) Quit();
    }

    // Die Titelleiste der Seite (hub.js, nur im Fenster): Knöpfe und Verschieben, als einfache Zeichenketten wie beim Starter.
    private static void OnWindowMessage(PhotinoWindow window, string message)
    {
        try
        {
            switch (message)
            {
                case "window:minimize": window.SetMinimized(true); return;
                case "window:maximize": window.SetMaximized(true); return;
                case "window:restore": window.SetMaximized(false); return;
                case "window:close": window.Close(); return;
            }
            if (message.StartsWith("window:move ", StringComparison.Ordinal))
            {
                var parts = message["window:move ".Length..].Split(',');
                if (parts.Length == 2 && int.TryParse(parts[0], out var dx) && int.TryParse(parts[1], out var dy) && !window.Maximized)
                    window.Offset(new System.Drawing.Point(dx, dy));
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
    }

    private void Quit()
    {
        _quit = true;
        var window = _window;
        if (window != null)
        {
            try { window.Invoke(window.Close); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
        }
        Post(() => { });   // die Schleife aufwecken
    }

    // Das Tray-Menü wird bei jedem Öffnen neu gebaut: die Monitore mit Haken, wie sie gerade sind.
    private IReadOnlyList<TrayIcon.Item> TrayItems()
    {
        var items = new List<TrayIcon.Item> { new(MenuOpen, "Open StykkerHub") };
        var displays = DisplayItems();
        if (displays.Count > 0) items.Add(new TrayIcon.Item(0, "Displays", Children: displays));
        items.Add(new TrayIcon.Item(0, "", Separator: true));
        items.Add(new TrayIcon.Item(MenuQuit, "Shut down StykkerHub (stops every module)"));
        return items;
    }

    private List<TrayIcon.Item> DisplayItems()
    {
        var result = new List<TrayIcon.Item>();
        lock (_displayActions)
        {
            _displayActions.Clear();
            try
            {
                using var doc = JsonDocument.Parse(_http.GetStringAsync($"{Base}/api/hub/modules").GetAwaiter().GetResult());
                foreach (var module in doc.RootElement.GetProperty("modules").EnumerateArray())
                {
                    if (module.GetProperty("id").GetString() != "display") continue;
                    if (!module.TryGetProperty("tile", out var tile) || !tile.TryGetProperty("actions", out var actions) || actions.ValueKind != JsonValueKind.Array) break;
                    int i = 0;
                    foreach (var a in actions.EnumerateArray())
                    {
                        int id = MenuDisplayBase + i++;
                        _displayActions[id] = a.GetProperty("id").GetString() ?? "";
                        bool on = a.TryGetProperty("on", out var o) && o.ValueKind == JsonValueKind.True;
                        bool enabled = !a.TryGetProperty("enabled", out var e) || e.ValueKind != JsonValueKind.False;
                        result.Add(new TrayIcon.Item(id, (on ? "✓ " : "    ") + a.GetProperty("label").GetString(), Disabled: !enabled));
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        }
        return result;
    }

    private void OnTrayMenu(int id)
    {
        if (id == MenuOpen) { Post(ShowWindow); return; }
        if (id == MenuQuit) { Quit(); return; }
        string? action;
        lock (_displayActions) _displayActions.TryGetValue(id, out action);
        if (action != null) _ = RunAsync($"/api/hub/modules/display/actions/{Uri.EscapeDataString(action)}");
    }

    // Eine Aktion der Zentrale, als käme sie von ihrer eigenen Seite (dieselbe Herkunft, diese Maschine).
    private async Task<bool> RunAsync(string path)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Base + path) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            request.Headers.Add("Origin", Base);
            using var response = await _http.SendAsync(request).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return false; }
    }

    // Sauber beenden: der Server beendet die Module geordnet (MeshShare speichert seinen Index, LLM fährt herunter).
    // Erst wenn er nach 15 s noch läuft und wir ihn selbst gestartet haben, hart.
    private void ShutDownServer()
    {
        bool asked = RunAsync("/api/hub/shutdown").GetAwaiter().GetResult();
        var end = DateTime.Now.AddSeconds(15);
        while (DateTime.Now < end && asked && PortAnswers()) Thread.Sleep(300);
        if (_started != null)
        {
            try
            {
                if (!_started.HasExited && !_started.WaitForExit(asked ? 2000 : 0)) _started.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    private bool PortAnswers()
    {
        try { return _http.GetAsync($"{Base}/api/snapshot").GetAwaiter().GetResult().IsSuccessStatusCode; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return false; }
    }

    private static string ErrorPage(string message) =>
        "<!doctype html><meta charset=\"utf-8\"><body style=\"font-family:'Segoe UI',sans-serif;margin:32px\">" +
        "<h2>StykkerHub could not start its server</h2><p>" + WebUtility.HtmlEncode(message) + "</p>" +
        "<p>Build the solution first, or start with <code>--server &lt;path&gt;</code>.</p></body>";

    private static string CacheDir()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StykkerHub");
        Directory.CreateDirectory(root);
        return root;
    }

    // Läuft schon ein Server auf dem Port, wird er benutzt; sonst gestartet und bis zu 30 s abgewartet.
    // Der Rückgabewert ist der gestartete Prozess – nur der wird beim Schließen wieder beendet.
    private static Process? EnsureServer(int port, string? serverPath)
    {
        if (WaitForPort(port, TimeSpan.FromMilliseconds(600)).GetAwaiter().GetResult()) return null;

        var exe = FindServer(serverPath)
            ?? throw new InvalidOperationException("StykkerHub-Server.exe not found – build the solution first, or pass --server <path>.");
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory,
        };
        foreach (var arg in new[] { "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--no-tray", "--no-browser" })
            start.ArgumentList.Add(arg);
        var process = Process.Start(start) ?? throw new InvalidOperationException("the server did not start");
        if (!WaitForPort(port, TimeSpan.FromSeconds(30)).GetAwaiter().GetResult())
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            throw new InvalidOperationException($"the server did not answer on port {port}");
        }
        return process;
    }

    private static async Task<bool> WaitForPort(int port, TimeSpan timeout)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(700) };
        var end = DateTime.Now + timeout;
        while (true)
        {
            try
            {
                using var response = await http.GetAsync($"http://127.0.0.1:{port}/api/snapshot").ConfigureAwait(false);
                if (response.IsSuccessStatusCode) return true;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException) { }
            if (DateTime.Now >= end) return false;
            await Task.Delay(200).ConfigureAwait(false);
        }
    }

    // Der Server liegt veröffentlicht neben dem Fenster; beim Entwickeln im eigenen bin-Ordner nebenan.
    private static string? FindServer(string? explicitPath)
    {
        const string name = "StykkerHub-Server.exe";
        if (!string.IsNullOrEmpty(explicitPath)) return File.Exists(explicitPath) ? explicitPath : null;

        var here = Path.Combine(AppContext.BaseDirectory, name);
        if (File.Exists(here)) return here;

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var project = Path.Combine(dir.FullName, "StykkerHub.Server");
            if (!Directory.Exists(project)) continue;
            var found = Directory.GetFiles(project, name, SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (found != null) return found;
        }
        return null;
    }
}

internal sealed record Options(int Port, string? Server, bool Gpu)
{
    // StykkerHub [--port 17400] [--server <Pfad>] [--gpu]
    public static Options Parse(string[] args)
    {
        int port = StykkerPorts.Hub;
        string? server = null;
        bool gpu = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p): port = p; i++; break;
                case "--server" when i + 1 < args.Length: server = args[++i]; break;
                case "--gpu": gpu = true; break;
            }
        }
        return new Options(port, server, gpu);
    }
}