using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// Eingefrorene Seite: Meldung ins Protokoll (PageLog) und die Haken zwischen App.razor, MainLayout, app.css und stale.js
[TestClass]
public class N140_StalePageTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static string Web(params string[] path) => File.ReadAllText(Path.Combine(
        new[] { AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "StykkerLlm.Web" }.Concat(path).ToArray()));

    [TestMethod]
    public void Line_IsOneShortLine()
    {
        var log = new PageLog();
        Assert.AreEqual("page out of date: no update, reloading at x", log.Line("no update,\r\n  reloading\tat \u001b x\n", T0));
        Assert.IsNull(log.Line(" \r\n", T0));
        Assert.IsNull(log.Line(null, T0));
        Assert.AreEqual(PageLog.MaxChars, PageLog.OneLine(new string('a', 10_000)).Length);
    }

    [TestMethod]
    public void Line_IsLimitedPerMinute()
    {
        var log = new PageLog();
        for (int i = 0; i < PageLog.MaxPerMinute; i++) Assert.IsNotNull(log.Line("x", T0.AddSeconds(i)));
        Assert.IsNull(log.Line("x", T0.AddSeconds(30)));
        Assert.IsNotNull(log.Line("x", T0.AddSeconds(60)), "nach einer Minute wieder");
    }

    [TestMethod]
    public void App_HasTheHooksOfTheScript()
    {
        var app = Web("Components", "App.razor");
        Assert.IsTrue(app.IndexOf("stale.js", StringComparison.Ordinal) < app.IndexOf("blazor.web.js", StringComparison.Ordinal), "vor Blazor laden");
        foreach (var hook in new[] { "id=\"stale-bar\"", "id=\"blazor-error-ui\"", "data-reload=", "data-input=", "data-limit=", "data-gone=", "data-engine=" })
            StringAssert.Contains(app, hook);
        var layout = Web("Components", "Layout", "MainLayout.razor");
        StringAssert.Contains(layout, "data-beat=\"@(++_beat)\"");
        StringAssert.Contains(layout, "data-tick=\"@Host.Engine.Ticks\"");
        StringAssert.Contains(Web("wwwroot", "app.css"), "#stale-bar[hidden]");
    }

    [TestMethod]
    public void Script_AsksTheServerAndCountsBeforeReloading()
    {
        var js = Web("wwwroot", "stale.js");
        foreach (var part in new[] { "'/api/ping'", "'/api/pagelog'", "'blazor-error-ui'", "'stale-bar'", "MAX_RELOADS = 3", "hasInput()", ".chat .turn" })
            StringAssert.Contains(js, part);
        StringAssert.Contains(Web("LlmServer.cs"), "\"/api/pagelog\"");
    }
}
