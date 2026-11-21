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
    private IServiceProvider? _services;
    private string? _notice;

    public SysModule(Action<string> log) => _log = log;

    public ModuleInfo Info { get; } = new("sys", "SYS", "This machine and its processes", "--m-sys");

    public void AddServices(IServiceCollection services, ModuleContext ctx) => SysWeb.AddServices(services, basic: false);

    public void Map(IEndpointRouteBuilder routes) => SysWeb.Map(routes);

    public Task StartAsync(IServiceProvider services, CancellationToken ct)
    {
        _services = services;
        // Erst die Marke, dann ablösen: eine App, die gerade startet, sieht sie und bleibt weg.
        if (OperatingSystem.IsWindows()) _marker = StandaloneApps.MarkInHub(Info.Id);
        // Die eigenständige App ablösen (Entscheidung 2): Server und Fenster, erst höflich, nach 10 s hart.
        _ = Task.Run(() =>
        {
            var closed = StandaloneApps.Close(["StykkerSYS-Server", "StykkerSYS"], _log);
            if (closed)
            {
                _notice = "StykkerSYS was running on its own and was closed; it runs in the hub now.";
                _log("sys: " + _notice);
            }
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

    public Task<ModuleTile> RunAsync(string actionId, CancellationToken ct) => throw new InvalidOperationException("SYS has no tile actions.");
}
