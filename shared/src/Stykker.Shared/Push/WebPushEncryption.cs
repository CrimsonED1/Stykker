using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Stykker.Shared.Push;

/// <summary>
/// Verschlüsselung der Nutzdaten nach RFC 8291 (Content-Encoding <c>aes128gcm</c>, Aufbau nach RFC 8188):
/// ein Record, Kopf aus Salt, Record-Größe 4096 und dem öffentlichen Schlüssel des Absenders als Key-ID.
/// </summary>
public static class WebPushEncryption
{
    public const int RecordSize = 4096;
    private const int HeaderFixed = 16 + 4 + 1;   // Salt, Record-Größe, Länge der Key-ID

    /// <summary>Verschlüsselt mit einem frischen Salt und einem frischen Absender-Schlüssel (so im Betrieb).</summary>
    public static byte[] Encrypt(byte[] plaintext, byte[] userAgentPublicKey, byte[] authSecret)
    {
        using var sender = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return Encrypt(plaintext, userAgentPublicKey, authSecret, RandomNumberGenerator.GetBytes(16), sender);
    }

    /// <summary>Wie oben, aber mit vorgegebenem Salt und Absender-Schlüssel – für den Testvektor aus RFC 8291, Anhang A.</summary>
    public static byte[] Encrypt(byte[] plaintext, byte[] userAgentPublicKey, byte[] authSecret, byte[] salt, ECDiffieHellman senderKey)
    {
        if (plaintext.Length > PushMessage.MaxPayloadBytes) throw new ArgumentException("The payload is too long for one record.", nameof(plaintext));
        if (salt.Length != 16) throw new ArgumentException("The salt must be 16 bytes.", nameof(salt));
        if (authSecret.Length != 16) throw new ArgumentException("The auth secret must be 16 bytes.", nameof(authSecret));

        var senderPublic = VapidKeys.ExportPublic(senderKey.ExportParameters(false));
        using var ua = ImportPublic(userAgentPublicKey);
        var (cek, nonce) = DeriveKeys(senderKey, ua, userAgentPublicKey, senderPublic, authSecret, salt);

        // Klartext + 0x02 (Trenner des letzten Records), kein weiteres Auffüllen
        var padded = new byte[plaintext.Length + 1];
        plaintext.CopyTo(padded, 0);
        padded[^1] = 0x02;

        var result = new byte[HeaderFixed + senderPublic.Length + padded.Length + 16];
        salt.CopyTo(result, 0);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(16, 4), RecordSize);
        result[20] = (byte)senderPublic.Length;
        senderPublic.CopyTo(result, HeaderFixed);
        var offset = HeaderFixed + senderPublic.Length;

        using var aes = new AesGcm(cek, 16);
        aes.Encrypt(nonce, padded, result.AsSpan(offset, padded.Length), result.AsSpan(offset + padded.Length, 16));
        return result;
    }

    /// <summary>Gegenstück zu <c>Encrypt</c> für den Empfänger (Tests, Werkzeuge).</summary>
    public static byte[] Decrypt(byte[] body, ECDiffieHellman userAgentKey, byte[] authSecret)
    {
        if (body.Length < HeaderFixed) throw new CryptographicException("The message is too short.");
        var salt = body[..16];
        var idLen = body[20];
        if (body.Length < HeaderFixed + idLen + 17) throw new CryptographicException("The message is too short.");
        var senderPublic = body[HeaderFixed..(HeaderFixed + idLen)];
        var userAgentPublic = VapidKeys.ExportPublic(userAgentKey.ExportParameters(false));
        using var sender = ImportPublic(senderPublic);
        var (cek, nonce) = DeriveKeys(userAgentKey, sender, userAgentPublic, senderPublic, authSecret, salt);

        var cipher = body.AsSpan(HeaderFixed + idLen);
        var padded = new byte[cipher.Length - 16];
        using var aes = new AesGcm(cek, 16);
        aes.Decrypt(nonce, cipher[..^16], cipher[^16..], padded);
        var end = padded.Length;
        while (end > 0 && padded[end - 1] == 0) end--;
        if (end == 0 || padded[end - 1] != 0x02) throw new CryptographicException("The padding delimiter is missing.");
        return padded[..(end - 1)];
    }

    private static (byte[] Cek, byte[] Nonce) DeriveKeys(ECDiffieHellman own, ECDiffieHellman other, byte[] userAgentPublic, byte[] senderPublic, byte[] authSecret, byte[] salt)
    {
        var shared = own.DeriveRawSecretAgreement(other.PublicKey);

        var prkKey = HKDF.Extract(HashAlgorithmName.SHA256, shared, authSecret);
        var keyInfo = Concat(Encoding.ASCII.GetBytes("WebPush: info\0"), userAgentPublic, senderPublic);
        var ikm = HKDF.Expand(HashAlgorithmName.SHA256, prkKey, 32, keyInfo);

        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));
        return (cek, nonce);
    }

    /// <summary>Ein unkomprimierter P-256-Punkt (65 Byte) als Schlüssel; wirft bei ungültigen Werten.</summary>
    public static ECDiffieHellman ImportPublic(byte[] key)
    {
        if (key.Length != 65 || key[0] != 0x04) throw new ArgumentException("A P-256 public key must be 65 bytes (uncompressed).", nameof(key));
        return ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = key[1..33], Y = key[33..65] },
        });
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        var o = 0;
        foreach (var p in parts) { p.CopyTo(result, o); o += p.Length; }
        return result;
    }
}
