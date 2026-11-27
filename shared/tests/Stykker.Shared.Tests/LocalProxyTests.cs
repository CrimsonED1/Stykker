using System.Net;
using Microsoft.AspNetCore.Http;
using Stykker.Shared.Web;

namespace Stykker.Shared.Tests;

// tailscale serve und andere Weiterleitungen auf diesem PC: die Anfrage kommt von 127.0.0.1, das Gerät steht in X-Forwarded-For
public class LocalProxyTests
{
    private static DefaultHttpContext Request(string remote, string? forwardedFor = null, string? proto = null)
    {
        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = IPAddress.Parse(remote);
        if (forwardedFor != null) ctx.Request.Headers["X-Forwarded-For"] = forwardedFor;
        if (proto != null) ctx.Request.Headers["X-Forwarded-Proto"] = proto;
        return ctx;
    }

    [Fact]
    public void Loopback_without_forwarding_stays_this_machine()
    {
        var ctx = Request("127.0.0.1");
        PairingGate.TrustLocalProxy(ctx);
        Assert.True(PairingGate.IsLocal(ctx));
    }

    [Fact]
    public void Forwarded_request_counts_as_the_real_device()
    {
        var ctx = Request("127.0.0.1", "100.101.102.103", "https");
        PairingGate.TrustLocalProxy(ctx);
        Assert.False(PairingGate.IsLocal(ctx));
        Assert.Equal("100.101.102.103", PairingGate.AddressText(ctx.Connection.RemoteIpAddress));
        Assert.True(ctx.Request.IsHttps);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("garbage")]
    [InlineData("")]
    public void A_forwarded_loopback_or_junk_address_is_never_local(string forwarded)
    {
        var ctx = Request("::1", forwarded);
        PairingGate.TrustLocalProxy(ctx);
        Assert.False(PairingGate.IsLocal(ctx));
    }

    [Fact]
    public void Forwarding_headers_from_the_network_are_ignored()
    {
        var ctx = Request("192.168.0.23", "127.0.0.1", "https");
        PairingGate.TrustLocalProxy(ctx);
        Assert.Equal("192.168.0.23", PairingGate.AddressText(ctx.Connection.RemoteIpAddress));
        Assert.False(ctx.Request.IsHttps);
    }

    [Fact]
    public void The_first_entry_is_the_device()
    {
        var ctx = Request("127.0.0.1", "100.64.0.7, 10.0.0.1");
        PairingGate.TrustLocalProxy(ctx);
        Assert.Equal("100.64.0.7", PairingGate.AddressText(ctx.Connection.RemoteIpAddress));
    }
}
