using System.Net;
using System.Net.Sockets;
using Stykker.Shared.Modules;
using Stykker.Shared.Web;
using Stykker.Shared.Windows;

namespace Stykker.Shared.Tests;

// Ablösen der eigenständigen Apps ohne Programmnamen (Ereignis Quit, dann der Prozess auf dem Port) und der Ausweis
// des Hub-Fensters. Jeder Test nimmt eine eigene Modul-Id und einen freien Port: nichts trifft echte Apps.
public class StandaloneAppsTests
{
    private static string NewId() => "test-" + Guid.NewGuid().ToString("N")[..12];

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    [Fact]
    public void WithoutAnAppNothingIsClosed()
    {
        if (!OperatingSystem.IsWindows()) return;
        var log = new List<string>();
        Assert.False(StandaloneApps.Close(NewId(), [FreePort()], log.Add));
        Assert.Empty(log);
    }

    [Fact]
    public void TheAppHearsTheRequestAndTheHubWaitsUntilItIsGone()
    {
        if (!OperatingSystem.IsWindows()) return;
        var id = NewId();
        IDisposable? listener = null;
        listener = StandaloneApps.ListenForQuit(id, () => { Thread.Sleep(300); listener!.Dispose(); });
        var log = new List<string>();
        var started = DateTime.UtcNow;
        Assert.True(StandaloneApps.Close(id, [FreePort()], log.Add));
        Assert.True(DateTime.UtcNow - started < StandaloneApps.Grace);
        Assert.Empty(log);
    }

    [Fact]
    public void OwnPortIsNeverEnded()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var own = new TcpListener(IPAddress.Loopback, 0);
        own.Start();
        int port = ((IPEndPoint)own.LocalEndpoint).Port;
        Assert.Equal(Environment.ProcessId, PortOwner.Of(port));
        // Der Port gehört diesem Prozess: kein App-Prozess, also nichts abzulösen
        Assert.False(StandaloneApps.Close(NewId(), [port], _ => { }));
    }

    [Fact]
    public void AFreePortHasNoOwner()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(0, PortOwner.Of(FreePort()));
    }

    [Fact]
    public void AnotherHubWithTheModuleMeansNoTakeOver()
    {
        if (!OperatingSystem.IsWindows()) return;
        var id = NewId();
        bool asked = false;
        using var app = StandaloneApps.ListenForQuit(id, () => asked = true);
        using var otherHub = StandaloneApps.MarkInHub(id);
        var log = new List<string>();
        using (StandaloneApps.TakeOver(id, [FreePort()], closeApp: true, log.Add, out bool closed))
            Assert.False(closed);
        Thread.Sleep(200);
        Assert.False(asked);
        Assert.Single(log);
    }

    [Fact]
    public void WindowKeyIsPerPortAndMatchesOnlyItself()
    {
        var dir = Path.Combine(Path.GetTempPath(), "stykker-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pairing = Path.Combine(dir, "pairing.dat");
            var a = HubWindowKey.Create(pairing, 1);
            var b = HubWindowKey.Create(pairing, 2);
            Assert.NotEqual(a, b);
            Assert.Equal(a, HubWindowKey.Read(pairing, 1));
            Assert.True(HubWindowKey.Matches(a, a));
            Assert.False(HubWindowKey.Matches(b, a));
            Assert.False(HubWindowKey.Matches("", a));
            Assert.False(HubWindowKey.Matches(null, a));
            Assert.Null(HubWindowKey.Read(pairing, 3));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }
}
