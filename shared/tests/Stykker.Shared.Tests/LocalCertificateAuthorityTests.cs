using System.Net;
using System.Security.Cryptography.X509Certificates;
using Stykker.Shared.Web;

namespace Stykker.Shared.Tests;

// Diese Tests rühren den Windows-Zertifikatspeicher nicht an: nur reine Funktionen und Zertifikate im Speicher.
public class LocalCertificateAuthorityTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0);
    private static readonly TimeSpan Renew = TimeSpan.FromDays(30);
    private static readonly IPAddress Lan = IPAddress.Parse("192.0.2.10");

    private static readonly string[] Names = ["localhost", "pc", "pc.local"];
    private static readonly IPAddress[] Ips = [IPAddress.Loopback, Lan];

    [Fact]
    public void ACompleteCertificateFarFromExpiryIsKept()
    {
        Assert.False(LocalCertificateAuthority.NeedsNewServerCertificate(Now.AddYears(1), Names, Ips, Names, Ips, Now, Renew));
    }

    [Fact]
    public void ANewAddressOrNameForcesANewCertificate()
    {
        var more = Ips.Append(IPAddress.Parse("192.0.2.99")).ToArray();
        Assert.True(LocalCertificateAuthority.NeedsNewServerCertificate(Now.AddYears(1), Names, Ips, Names, more, Now, Renew));
        Assert.True(LocalCertificateAuthority.NeedsNewServerCertificate(Now.AddYears(1), Names, Ips, [.. Names, "other.local"], Ips, Now, Renew));
    }

    [Fact]
    public void NamesAreComparedWithoutRegardToCase()
    {
        Assert.False(LocalCertificateAuthority.NeedsNewServerCertificate(Now.AddYears(1), ["LOCALHOST", "PC", "Pc.Local"], Ips, Names, Ips, Now, Renew));
    }

    [Fact]
    public void ACertificateThatExpiresSoonIsRenewed()
    {
        Assert.True(LocalCertificateAuthority.NeedsNewServerCertificate(Now.AddDays(29), Names, Ips, Names, Ips, Now, Renew));
        Assert.False(LocalCertificateAuthority.NeedsNewServerCertificate(Now.AddDays(31), Names, Ips, Names, Ips, Now, Renew));
    }

    [Fact]
    public void DnsNamesHaveLocalhostHostSuffixesAndExtras()
    {
        var o = new LocalCertificateAuthorityOptions { HostNameSuffixes = [".lan", ".local"], ExtraDnsNames = ["nas.lan", "PC.lan"] };
        var names = LocalCertificateAuthority.DnsNames(o, "PC");
        Assert.Equal(["localhost", "pc", "pc.lan", "pc.local", "nas.lan"], names);
    }

    [Fact]
    public void ACaAndAServerCertificateCanBeIssuedInMemory()
    {
        var now = DateTimeOffset.Now;
        using var ca = LocalCertificateAuthority.CreateCaCertificate("Test CA", "test", now);
        Assert.Equal(ca.Subject, ca.Issuer);
        Assert.True(ca.HasPrivateKey);
        Assert.Contains("CN=Test CA", ca.Subject);

        using var server = LocalCertificateAuthority.IssueServerCertificate(ca, "Test Server", "test", Names, Ips, now);
        Assert.True(server.HasPrivateKey);
        Assert.Equal(ca.Subject, server.Issuer);
        Assert.True(server.NotAfter <= ca.NotAfter);
        Assert.True(server.NotAfter > now.AddYears(1).DateTime);

        // die Gegenprüfung aus dem Zertifikat selbst
        Assert.False(LocalCertificateAuthority.NeedsNewServerCertificate(server, Names, Ips, now.DateTime, Renew));
        Assert.True(LocalCertificateAuthority.NeedsNewServerCertificate(server, [.. Names, "extra.local"], Ips, now.DateTime, Renew));

        // die Kette stimmt: die CA beglaubigt das Serverzertifikat
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(X509CertificateLoader.LoadCertificate(ca.Export(X509ContentType.Cert)));
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        Assert.True(chain.Build(server));
    }

    [Fact]
    public void TheFingerprintHasColonSeparatedHexPairs()
    {
        using var ca = LocalCertificateAuthority.CreateCaCertificate("Test CA", "test", DateTimeOffset.Now);
        var fp = LocalCertificateAuthority.Fingerprint(ca);
        Assert.Matches("^([0-9A-F]{2}:){31}[0-9A-F]{2}$", fp);
    }
}
