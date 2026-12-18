using Stykker.Shared.Config;
using StykkerHub.Server;

namespace StykkerHub.Tests;

// Die Spalten der Geräteliste: feste vorn, dann die Module im Prozess, dann stykker.json, jede Kennung nur einmal
public class DeviceColumnsTests
{
    private static HubModule Entry(string id, string name) => new(id, name, null, null, External: true);

    [Fact]
    public void Without_modules_the_fixed_columns_stay()
    {
        var columns = DeviceColumns.For([], []);
        Assert.Equal(["hud", "sys", "llm"], columns.Select(c => c.Id));
        Assert.Equal("Monitor", columns[0].Name);
    }

    [Fact]
    public void Each_id_comes_once_and_the_monitor_entry_is_left_out()
    {
        var columns = DeviceColumns.For(
            [Entry(HubModules.MonitorId, "Monitor"), Entry("sys", "System"), Entry("home", "Home"), Entry("scan", "Scan again")],
            [("sys", "SYS"), ("scan", "Scan"), ("display", "Display")]);

        Assert.Equal(["hud", "sys", "llm", "scan", "display", "home"], columns.Select(c => c.Id));
        Assert.Equal("SYS", columns[1].Name);    // der feste Name gewinnt
        Assert.Equal("Scan", columns[3].Name);   // das Modul im Prozess vor stykker.json
    }
}
