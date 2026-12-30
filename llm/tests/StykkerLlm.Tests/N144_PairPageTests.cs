using System.Net;
using Microsoft.AspNetCore.Http;
using StykkerLlm.Core;
using StykkerLlm.Server;

namespace StykkerLlm.Tests;

// N144 – /pair für ein schon angemeldetes Gerät: eine dort angelegte App auf dem Home-Bildschirm fragte immer wieder nach dem Code
[TestClass]
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class N144_PairPageTests
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "stykker-n144-" + Guid.NewGuid().ToString("N"));

    [TestCleanup]
    public void Clean() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static async Task<(int Status, string To, string Body)> Pair(AccessGate gate, string remote, string query, string? token)
    {
        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = IPAddress.Parse(remote);
        ctx.Request.Method = "GET";
        ctx.Request.Host = new HostString("127.0.0.1", 17401);
        ctx.Request.Path = "/pair";
        ctx.Request.QueryString = new QueryString(query);
        if (token != null) ctx.Request.Headers.Cookie = $"{StateJson.CookieName}={token}";
        ctx.Response.Body = new MemoryStream();
        Assert.IsTrue(await gate.TryHandleAsync(ctx));
        ctx.Response.Body.Position = 0;
        return (ctx.Response.StatusCode, ctx.Response.Headers.Location.ToString(), await new StreamReader(ctx.Response.Body).ReadToEndAsync());
    }

    [TestMethod]
    public async Task PairPage_SendsASignedInDeviceOn_AndShowsTheCodeOnThisPc()
    {
        var access = new AccessControl(new AppPaths(_dir), new FakePlatform());
        access.SetRemote(true);
        var gate = new AccessGate(access, "key", 17401);
        var token = access.Pair(access.Code, "iPhone", "192.0.2.7")!.Value.Token;
        const string phone = "192.0.2.7";

        foreach (var (query, to) in new[] { ("", "/"), ("?code=000000", "/"), ("?next=prompt", "/prompt"), ("?next=//evil", "/evil") })
        {
            var r = await Pair(gate, phone, query, token);
            Assert.AreEqual((302, to), (r.Status, r.To), query);
        }
        StringAssert.Contains((await Pair(gate, phone, "", null)).Body, "name=\"code\"");
        StringAssert.Contains((await Pair(gate, phone, "", "wrong")).Body, "name=\"code\"");
        Assert.AreEqual(200, (await Pair(gate, "127.0.0.1", "", token)).Status, "dieser PC zeigt den Code für andere Geräte");

        access.RemoveToken(token);
        Assert.AreEqual(200, (await Pair(gate, phone, "", token)).Status, "abgemeldet: wieder die Anmeldeseite");
    }
}
