using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// N126 – Anfragen-Tabelle: Spalten ohne Werte (Proxy-Spalten, Host) blendet der Monitor aus (RequestRows.Columns)
[TestClass]
public class N126_RequestColumnsTests
{
    private static RequestRow Row(string? host = null, int? tools = null, int? think = null, double? ttft = null) =>
        new("qwen3-8b", "127.0.0.1:8081", host, "qwen3-8b", new DateTime(2026, 12, 16, 14, 0, 0), 4, 500, 60, 200,
            "", "other", tools, think, "ok", Ttft: ttft);

    [TestMethod]
    public void WithoutProxyAndHostsBothColumnGroupsAreEmpty()
    {
        Assert.AreEqual((false, false), RequestRows.Columns(new[] { Row(), Row() }));
        Assert.AreEqual((false, false), RequestRows.Columns(Array.Empty<RequestRow>()));
    }

    [TestMethod]
    public void OneRowWithAProxyValueOrAHostIsEnough()
    {
        Assert.IsTrue(RequestRows.Columns(new[] { Row(), Row(ttft: 0.4) }).Proxy);
        Assert.IsTrue(RequestRows.Columns(new[] { Row(tools: 0) }).Proxy, "0 Werkzeuge kommt aus dem Proxy und zählt");
        Assert.IsTrue(RequestRows.Columns(new[] { Row(think: 120) }).Proxy);
        Assert.IsTrue(RequestRows.Columns(new[] { Row(), Row(host: "pc2") }).Hosts);
    }
}
