using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Stykker.Shared.Web;

/// <summary>Namen und Fristen der lokalen Zertifizierungsstelle.</summary>
public sealed class LocalCertificateAuthorityOptions
{
    /// <summary>Gemeinsamer Name der CA („CN=…“). Unter diesem Namen wird sie im Zertifikatspeicher gefunden – nicht ändern, sonst entsteht eine neue CA.</summary>
    public string CaName { get; set; } = "Stykker Local CA";

    /// <summary>Name des Serverzertifikats („CN=…“); auch Suchname im Zertifikatspeicher.</summary>
    public string ServerName { get; set; } = "Stykker Local";

    /// <summary>Organisation („O=…“) im Namen beider Zertifikate; nur beim Ausstellen verwendet, nicht beim Suchen.</summary>
    public string Organization { get; set; } = "stykker";

    /// <summary>Weitere DNS-Namen im Serverzertifikat. <c>localhost</c> und der Rechnername sind immer dabei.</summary>
    public IList<string> ExtraDnsNames { get; set; } = [];

    /// <summary>Endungen, die an den Rechnernamen gehängt werden (mit Punkt, z. B. <c>.local</c>).</summary>
    public IList<string> HostNameSuffixes { get; set; } = [".local"];

    /// <summary>So oft wird höchstens geprüft, ob das Serverzertifikat erneuert werden muss.</summary>
    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Erneuern, wenn das Serverzertifikat in dieser Zeit abläuft.</summary>
    public TimeSpan RenewBefore { get; set; } = TimeSpan.FromDays(30);

    public TimeProvider Time { get; set; } = TimeProvider.System;
}

/// <summary>
/// HTTPS im Heimnetz ohne Dienst von außen: eine eigene kleine Zertifizierungsstelle stellt das Serverzertifikat für
/// die Adressen dieses Rechners aus. Das CA-Zertifikat (<see cref="CaCertificateDer"/>) wird einmal auf den Geräten
/// installiert, danach vertrauen deren Browser dem Server. CA und Serverzertifikat liegen im Windows-Zertifikatspeicher
/// des Benutzers (CurrentUser\My), der private Schlüssel verlässt den Rechner nie. Das Serverzertifikat wird neu
/// ausgestellt, wenn eine Adresse fehlt oder es bald abläuft; die CA bleibt.
/// Nur unter Windows gedacht (der Speicher); die reinen Funktionen darunter laufen überall.
/// </summary>
public sealed class LocalCertificateAuthority
{
    private readonly LocalCertificateAuthorityOptions _o;
    private readonly Lock _gate = new();
    private X509Certificate2? _ca, _server;
    private DateTime _nextCheck;

    public LocalCertificateAuthority(LocalCertificateAuthorityOptions options) => _o = options;

    private DateTime Now => _o.Time.GetLocalNow().DateTime;

    public X509Certificate2 Ca { get { lock (_gate) return _ca ??= LoadOrCreateCa(); } }

    /// <summary>Nur der öffentliche Teil der CA (DER), zum Herunterladen und Installieren auf den Geräten.</summary>
    public byte[] CaCertificateDer => Ca.Export(X509ContentType.Cert);

    /// <summary>Serverzertifikat für Kestrel; prüft höchstens im <see cref="LocalCertificateAuthorityOptions.CheckInterval"/>, ob es erneuert werden muss.</summary>
    public X509Certificate2 Server
    {
        get
        {
            lock (_gate)
            {
                if (_server is null || Now >= _nextCheck)
                {
                    _nextCheck = Now + _o.CheckInterval;
                    var names = DnsNames(_o, Environment.MachineName);
                    var ips = ThisPcAddresses();
                    _server ??= Find(_o.ServerName, c => c.HasPrivateKey && c.Issuer == Ca.Subject);
                    if (_server is null || NeedsNewServerCertificate(_server, names, ips, Now, _o.RenewBefore))
                        _server = CreateServer(names, ips);
                }
                return _server;
            }
        }
    }

    /// <summary>SHA-256-Fingerabdruck der CA zum Vergleichen beim Installieren (AA:BB:…).</summary>
    public string CaFingerprint => Fingerprint(Ca);

    /// <summary>LAN-Adressen (IPv4) dieses Rechners, ohne Loopback und ohne VPN-Bereich 100.x (Tailscale).</summary>
    public static List<IPAddress> LanAddresses() => ThisPcAddresses().Where(ip => !IPAddress.IsLoopback(ip) && ip.GetAddressBytes()[0] != 100).ToList();

    // ---- reine Funktionen (ohne Zertifikatspeicher) ----

    public static string Fingerprint(X509Certificate2 cert) =>
        string.Join(':', Convert.ToHexString(SHA256.HashData(cert.RawData)).Chunk(2).Select(c => new string(c)));

    /// <summary>DNS-Namen des Serverzertifikats: localhost, der Rechnername, Rechnername mit den Endungen, dazu die zusätzlichen Namen.</summary>
    public static List<string> DnsNames(LocalCertificateAuthorityOptions o, string machineName)
    {
        var host = machineName.ToLowerInvariant();
        var names = new List<string> { "localhost", host };
        names.AddRange(o.HostNameSuffixes.Select(s => host + s));
        names.AddRange(o.ExtraDnsNames);
        return names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Muss das Serverzertifikat neu ausgestellt werden? Ja, wenn es in <paramref name="renewBefore"/> abläuft
    /// oder einer der Namen oder eine der Adressen fehlt.
    /// </summary>
    public static bool NeedsNewServerCertificate(DateTime notAfter, IEnumerable<string> haveNames, IEnumerable<IPAddress> haveIps,
        IReadOnlyCollection<string> wantNames, IReadOnlyCollection<IPAddress> wantIps, DateTime now, TimeSpan renewBefore)
    {
        if (notAfter < now + renewBefore) return true;
        var ips = haveIps.ToHashSet();
        var names = haveNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return !(wantIps.All(ips.Contains) && wantNames.All(names.Contains));
    }

    /// <summary>Wie oben, liest Namen und Adressen aus dem Zertifikat; ein Zertifikat ohne SAN gilt als unvollständig.</summary>
    public static bool NeedsNewServerCertificate(X509Certificate2 cert, IReadOnlyCollection<string> wantNames, IReadOnlyCollection<IPAddress> wantIps, DateTime now, TimeSpan renewBefore)
    {
        var san = cert.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        if (san is null) return true;
        return NeedsNewServerCertificate(cert.NotAfter, san.EnumerateDnsNames(), san.EnumerateIPAddresses(), wantNames, wantIps, now, renewBefore);
    }

    /// <summary>Stellt ein selbstsigniertes CA-Zertifikat aus (20 Jahre). Legt nichts im Speicher ab.</summary>
    public static X509Certificate2 CreateCaCertificate(string caName, string organization, DateTimeOffset now)
    {
        using var key = RSA.Create(3072);
        var req = new CertificateRequest($"CN={caName}, O={organization}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        return req.CreateSelfSigned(now.AddDays(-1), now.AddYears(20));
    }

    /// <summary>Stellt ein Serverzertifikat (2 Jahre, höchstens bis zum Ablauf der CA) mit Schlüssel aus. Legt nichts im Speicher ab.</summary>
    public static X509Certificate2 IssueServerCertificate(X509Certificate2 ca, string serverName, string organization,
        IEnumerable<string> dnsNames, IEnumerable<IPAddress> ips, DateTimeOffset now)
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest($"CN={serverName}, O={organization}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        foreach (var n in dnsNames) san.AddDnsName(n);
        foreach (var ip in ips) san.AddIpAddress(ip);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));   // Serverauthentifizierung
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, true, false));

        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        // Browser akzeptieren bei eigenen CAs auch lange Laufzeiten; 2 Jahre, erneuert sich ohnehin selbst
        var notAfter = now.AddYears(2);
        if (notAfter > ca.NotAfter) notAfter = ca.NotAfter;
        using var cert = req.Create(ca, now.AddDays(-1), notAfter, serial);
        return cert.CopyWithPrivateKey(key);
    }

    // ---- Zertifikatspeicher ----

    private static List<IPAddress> ThisPcAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
            .Append(IPAddress.Loopback)
            .Distinct()
            .ToList();

    private X509Certificate2 LoadOrCreateCa()
    {
        var ca = Find(_o.CaName, c => c.HasPrivateKey && c.Subject == c.Issuer);
        if (ca is not null) return ca;
        using var created = CreateCaCertificate(_o.CaName, _o.Organization, _o.Time.GetLocalNow());
        return Store(created);
    }

    private X509Certificate2 CreateServer(List<string> names, List<IPAddress> ips)
    {
        using var withKey = IssueServerCertificate(Ca, _o.ServerName, _o.Organization, names, ips, _o.Time.GetLocalNow());
        var stored = Store(withKey);

        // alte Serverzertifikate aufräumen
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        foreach (var old in store.Certificates.Where(c => c.GetNameInfo(X509NameType.SimpleName, false) == _o.ServerName && c.Thumbprint != stored.Thumbprint).ToList())
            store.Remove(old);
        return stored;
    }

    // ephemere Schlüssel lassen sich nicht im Speicher ablegen – über PFX mit dauerhaftem Schlüssel importieren
    private static X509Certificate2 Store(X509Certificate2 cert)
    {
        var persisted = X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pkcs12), null,
            X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.UserKeySet);
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        store.Add(persisted);
        return persisted;
    }

    private X509Certificate2? Find(string name, Func<X509Certificate2, bool> match)
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        var now = Now;
        return store.Certificates
            .Where(c => c.GetNameInfo(X509NameType.SimpleName, false) == name && c.NotAfter > now && match(c))
            .OrderByDescending(c => c.NotAfter)
            .FirstOrDefault();
    }
}
