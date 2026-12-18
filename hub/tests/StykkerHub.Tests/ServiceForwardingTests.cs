using Stykker.Shared.Config;
using StykkerHub.Server;

namespace StykkerHub.Tests;

// Welche fremden Dienste die Zentrale weiterleitet (ServiceForwarding.Plan) und auf welche Ports sie hört (Urls).
public class ServiceForwardingTests
{
    private static readonly HubConfigFile Config =
        new(Path.Combine(Path.GetTempPath(), "hub-fwd-" + Guid.NewGuid().ToString("N") + ".json"), () => ["127.0.0.1"]);

    private static HubModule Service(string id, int? port, string? target = "http://127.0.0.1:9000/", HubStart? start = null, string? token = null) =>
        new(id, id.ToUpperInvariant(), port, null, External: true, Target: target, Start: start, Token: token);

    [Fact]
    public void OnlyExternalServicesWithPortAndTargetAreForwarded()
    {
        var log = new List<string>();
        var routes = ServiceForwarding.Plan([
            Service("a", 17450),
            Service("no-port", null),
            Service("no-target", 17451, target: null),
            new HubModule("sys", "SYS", 17420, null, External: false),
        ], 17400, Config, log.Add);
        Assert.Equal(["a"], routes.Select(r => r.Id));
        Assert.Equal(17450, routes[0].Port);
        Assert.Contains(log, l => l.Contains("forwards to") && l.Contains("without a token"));
    }

    [Fact]
    public void APortOfTheHubOrATakenPortIsNotForwarded()
    {
        var log = new List<string>();
        var routes = ServiceForwarding.Plan([Service("hub-port", 17400), Service("first", 17450), Service("second", 17450)], 17400, Config, log.Add);
        Assert.Equal(["first"], routes.Select(r => r.Id));
        Assert.Equal(2, log.Count(l => l.Contains("already in use")));
    }

    [Fact]
    public void AStartEntryIsIgnoredWithANoteAndATokenIsNeverLogged()
    {
        var log = new List<string>();
        var start = new HubStart("x.exe", [], new Dictionary<string, string>(), "TOKEN");
        ServiceForwarding.Plan([Service("a", 17450, start: start, token: "secret-value")], 17400, Config, log.Add);
        Assert.Contains(log, l => l.Contains("\"start\" is ignored"));
        Assert.Contains(log, l => l.Contains("with its token"));
        Assert.DoesNotContain(log, l => l.Contains("secret-value"));
    }

    [Fact]
    public void UrlsListTheHubFirstAndTheNetworkOnlyWhenAllowed()
    {
        var routes = ServiceForwarding.Plan([Service("a", 17450)], 17400, Config, _ => { });
        Assert.Equal(["http://127.0.0.1:17400", "http://127.0.0.1:17450"], ServiceForwarding.Urls(17400, network: false, routes));
        Assert.Equal(["http://*:17400", "http://*:17450"], ServiceForwarding.Urls(17400, network: true, routes));
    }
}
