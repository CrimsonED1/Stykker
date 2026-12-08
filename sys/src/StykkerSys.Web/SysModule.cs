using System.Globalization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Stykker.Shared.Modules;
using StykkerSys.Core;

namespace StykkerSys.Web;

// StykkerSYS als Modul der Zentrale (docs/plan-hub-module.md, M2): dieselben Seiten und Endpunkte wie StykkerSYS-Server,
// unter /sys/. Die Kachel zeigt die Gesamtwerte (der Monitor hat keine eigene Kachel) und die Prozesse.
public sealed class SysModule : IStykkerModule
{
    private readonly Action<string> _log;
    private readonly bool _takeOver;
    private IServiceProvider? _services;
    private string? _notice;

    // takeOver: false lässt eine laufende StykkerSYS-App in Ruhe (Probeläufe, --no-takeover)
    public SysModule(Action<string> log, bool takeOver = true)
    {
        _log = log;
        _takeOver = takeOver;
    }

    public ModuleInfo Info { get; } = new("sys", "SYS", "This machine and its processes", "--m-sys");

    public void AddServices(IServiceCollection services, ModuleContext ctx) => SysWeb.AddServices(services, basic: false);

    public void Map(IEndpointRouteBuilder routes) => SysWeb.Map(routes);

    public Task StartAsync(IServiceProvider services, CancellationToken ct)
    {
        _services = services;
        if (!OperatingSystem.IsWindows()) return Task.CompletedTask;
        // Die eigenständige App ablösen (Entscheidung 2): Server und Fenster bitten, nach 10 s den Prozess auf dem Port beenden.
        _ = Task.Run(() =>
        {
            if (!OperatingSystem.IsWindows()) return;
            // Ein Fehler hier blieb ungesehen (loser Task): jetzt steht er im Protokoll, SYS läuft trotzdem
            try
            {
                _marker = StandaloneApps.TakeOver(Info.Id, [Stykker.Pairing.StykkerPorts.Sys], _takeOver, _log, out bool closed);
                if (closed)
                {
                    _notice = "StykkerSYS was running on its own and was closed; it runs in the hub now.";
                    _log("sys: " + _notice);
                }
            }
            catch (Exception ex) { _log($"sys: taking over from the standalone app: {ex.Message}"); }
        }, ct);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        _marker?.Dispose();
        return Task.CompletedTask;
    }

    private IDisposable? _marker;

    public ModuleTile Tile()
    {
        var services = _services ?? throw new InvalidOperationException("Not started.");
        var hardware = services.GetRequiredService<OverviewService>().Snapshot();
        var processes = services.GetRequiredService<SysService>().Snapshot();
        var sys = hardware.System;
        var gpu = hardware.Gpu;
        static string Pct(double? v) => v is { } x ? x.ToString("0", CultureInfo.InvariantCulture) + " %" : "–";
        var ram = sys is { RamTotalGb: > 0 } ? sys.RamUsedGb / sys.RamTotalGb * 100 : (double?)null;

        var lines = new List<string>();
        if (processes.Processes.Count > 0)
        {
            var top = hardware.TopByCpu.FirstOrDefault();
            lines.Add($"{processes.Processes.Count} processes" + (top != null ? $" · most CPU: {top.Name}" : ""));
        }
        if (_notice != null) lines.Add(_notice);

        var metrics = new List<ModuleMetric>
        {
            new("CPU", Pct(sys?.CpuPercent), sys?.CpuPercent),
            new("GPU", Pct(gpu?.UtilPercent), gpu?.UtilPercent),
            new("Memory", Pct(ram), ram),
        };
        var busy = sys?.CpuPercent >= 90 || ram >= 92;
        return new ModuleTile(busy ? TileState.Warn : TileState.Ok, busy ? "Under heavy load" : "All normal", lines, metrics);
    }

    public Task<ModuleTile> RunAsync(string actionId, CancellationToken ct) => throw new KeyNotFoundException("SYS has no tile actions.");
}
