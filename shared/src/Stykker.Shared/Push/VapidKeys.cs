using System.Security.Cryptography;

namespace Stykker.Shared.Push;

/// <summary>
/// Das Schlüsselpaar des Absenders für VAPID (RFC 8292): ECDSA P-256. Als base64url gespeichert:
/// öffentlicher Schlüssel unkomprimiert (65 Byte, 0x04 + X + Y), privater Schlüssel 32 Byte.
/// Der öffentliche Schlüssel ist auch der <c>applicationServerKey</c>, den der Browser beim Anmelden braucht.
/// </summary>
public sealed class VapidKeys : IDisposable
{
    private readonly ECDsa _key;

    private VapidKeys(ECDsa key, byte[] publicKey)
    {
        _key = key;
        PublicKeyBytes = publicKey;
    }

    /// <summary>Der öffentliche Schlüssel, 65 Byte.</summary>
    public byte[] PublicKeyBytes { get; }

    /// <summary>Der öffentliche Schlüssel als base64url (für <c>applicationServerKey</c> und den Header <c>k=</c>).</summary>
    public string PublicKey => Base64UrlText.Encode(PublicKeyBytes);

    /// <summary>Der private Schlüssel als base64url (32 Byte). Geheim halten.</summary>
    public string PrivateKey => Base64UrlText.Encode(_key.ExportParameters(true).D!);

    public static VapidKeys Generate()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new VapidKeys(key, ExportPublic(key.ExportParameters(false)));
    }

    /// <summary>
    /// Lädt ein gespeichertes Paar. Beide Teile sind nötig: .NET leitet den öffentlichen Schlüssel nicht
    /// auf allen Systemen aus dem privaten ab, und das Paar wird ohnehin zusammen abgelegt.
    /// </summary>
    public static VapidKeys FromBase64Url(string publicKey, string privateKey)
    {
        var pub = Base64UrlText.Decode(publicKey);
        var priv = Base64UrlText.Decode(privateKey);
        if (pub.Length != 65 || pub[0] != 0x04) throw new ArgumentException("The public key must be 65 bytes (uncompressed P-256).", nameof(publicKey));
        if (priv.Length != 32) throw new ArgumentException("The private key must be 32 bytes.", nameof(privateKey));
        var key = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = priv,
            Q = new ECPoint { X = pub[1..33], Y = pub[33..65] },
        });
        return new VapidKeys(key, pub);
    }

    internal byte[] Sign(byte[] data) => _key.SignData(data, HashAlgorithmName.SHA256);   // r || s, je 32 Byte

    internal static byte[] ExportPublic(ECParameters p)
    {
        var bytes = new byte[65];
        bytes[0] = 0x04;
        p.Q.X!.CopyTo(bytes, 1);
        p.Q.Y!.CopyTo(bytes, 33);
        return bytes;
    }

    public void Dispose() => _key.Dispose();
}
