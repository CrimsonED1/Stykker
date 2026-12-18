using Stykker.Shared.Config;

namespace StykkerHub.Server;

// Die Spalten der Geräteliste (docs/plan-stykkernode.md, Abschnitt 4.9): Monitor (Rollenschlüssel "hud"), SYS, LLM und
// die übrigen Module aus stykker.json, ohne den Monitor-Eintrag selbst.
public static class DeviceColumns
{
    public static List<(string Id, string Name)> For(IEnumerable<HubModule> modules, IEnumerable<(string Id, string Name)> inProcess)
    {
        var columns = new List<(string Id, string Name)> { ("hud", "Monitor"), ("sys", "SYS"), ("llm", "LLM") };
        foreach (var module in inProcess)
            if (columns.All(c => c.Id != module.Id)) columns.Add(module);
        foreach (var module in modules)
            if (module.Id != HubModules.MonitorId && columns.All(c => c.Id != module.Id)) columns.Add((module.Id, module.Name));
        return columns;
    }
}
