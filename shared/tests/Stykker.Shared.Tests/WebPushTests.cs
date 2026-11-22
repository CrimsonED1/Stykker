using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Stykker.Shared.Push;

namespace Stykker.Shared.Tests;

public class WebPushTests
{
    // Testvektor aus RFC 8291, Anhang A
    private const string Plain = "When I grow up, I want to be a watermelon";
    private const string AsPrivate = "yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw";
    private const string AsPublic = "BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8";
    private const string UaPrivate = "q1dXpw3UpT5VOmu_cf_v6ih07Aems3njxI-JWgLcM94";
    private const string UaPublic = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4";
    private const string AuthSecret = "BTBZMqHH6r4Tts7J_aSIgg";
    private const string Salt = "DGv6ra1nlYgDCS1FRnbzlw";
    private const string Expected = "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN";

    private static byte[] B(string text) => Base64Url.DecodeFromChars(text);
    private static string S(byte[] data) => Base64Url.EncodeToString(data);

    private static byte[] PublicOf(ECDiffieHellman key)
    {
        var p = key.ExportParameters(false);
        return [0x04, .. p.Q.X!, .. p.Q.Y!];
    }

    private static ECDiffieHellman Key(string priv, string pub)
    {
        var p = B(pub);
        return ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = B(priv),
            Q = new ECPoint { X = p[1..33], Y = p[33..65] },
        });
    }

    [Fact]
    public void Rfc8291AppendixAGivesTheExactCiphertext()
    {
        using var sender = Key(AsPrivate, AsPublic);
        var body = WebPushEncryption.Encrypt(Encoding.UTF8.GetBytes(Plain), B(UaPublic), B(AuthSecret), B(Salt), sender);
        Assert.Equal(Expected, S(body));
    }

    [Fact]
    public void TheReceiverCanDecryptTheRfcVector()
    {
        using var ua = Key(UaPrivate, UaPublic);
        var plain = WebPushEncryption.Decrypt(B(Expected), ua, B(AuthSecret));
        Assert.Equal(Plain, Encoding.UTF8.GetString(plain));
    }

    [Fact]
    public void EncryptAndDecryptRoundTripWithFreshKeys()
    {
        using var ua = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var auth = RandomNumberGenerator.GetBytes(16);
        var data = RandomNumberGenerator.GetBytes(PushMessage.MaxPayloadBytes);
        var body = WebPushEncryption.Encrypt(data, PublicOf(ua), auth);
        Assert.Equal(data, WebPushEncryption.Decrypt(body, ua, auth));
        Assert.Equal(WebPushEncryption.RecordSize, body.Length);   // die längste Nachricht füllt genau einen Record
    }

    [Fact]
    public void ATooLongPayloadIsRefused()
    {
        using var ua = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<ArgumentException>(() => WebPushEncryption.Encrypt(new byte[PushMessage.MaxPayloadBytes + 1], PublicOf(ua), new byte[16]));
    }

    [Fact]
    public void VapidKeysSurviveExportAndImport()
    {
        using var a = VapidKeys.Generate();
        Assert.Equal(65, a.PublicKeyBytes.Length);
        Assert.Equal(0x04, a.PublicKeyBytes[0]);
        Assert.Equal(32, B(a.PrivateKey).Length);
        Assert.DoesNotContain('=', a.PublicKey);

        using var b = VapidKeys.FromBase64Url(a.PublicKey, a.PrivateKey);
        Assert.Equal(a.PublicKey, b.PublicKey);
        Assert.Equal(a.PrivateKey, b.PrivateKey);
    }

    [Fact]
    public void TheJwtIsSignedWithTheVapidKeyAndCarriesTheClaims()
    {
        using var keys = VapidKeys.Generate();
        var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var jwt = VapidAuthorization.CreateJwt(keys, "https://push.example", "mailto:admin@example.invalid", now);

        var parts = jwt.Split('.');
        Assert.Equal(3, parts.Length);
        using var header = JsonDocument.Parse(B(parts[0]));
        Assert.Equal("ES256", header.RootElement.GetProperty("alg").GetString());
        Assert.Equal("JWT", header.RootElement.GetProperty("typ").GetString());
        using var claims = JsonDocument.Parse(B(parts[1]));
        Assert.Equal("https://push.example", claims.RootElement.GetProperty("aud").GetString());
        Assert.Equal("mailto:admin@example.invalid", claims.RootElement.GetProperty("sub").GetString());
        var exp = claims.RootElement.GetProperty("exp").GetInt64();
        Assert.True(exp > now.ToUnixTimeSeconds() && exp - now.ToUnixTimeSeconds() <= 24 * 3600);

        var signature = B(parts[2]);
        Assert.Equal(64, signature.Length);
        using var verifier = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = keys.PublicKeyBytes[1..33], Y = keys.PublicKeyBytes[33..65] },
        });
        Assert.True(verifier.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), signature, HashAlgorithmName.SHA256));
    }

    [Fact]
    public void TheJwtRefusesABadSubjectAndTooLongALifetime()
    {
        using var keys = VapidKeys.Generate();
        var now = DateTimeOffset.UtcNow;
        Assert.Throws<ArgumentException>(() => VapidAuthorization.CreateJwt(keys, "https://x", "admin@example.invalid", now));
        Assert.Throws<ArgumentOutOfRangeException>(() => VapidAuthorization.CreateJwt(keys, "https://x", "mailto:a@example.invalid", now, TimeSpan.FromHours(25)));
    }

    [Fact]
    public void TheAudienceIsTheOriginOfTheEndpoint()
    {
        Assert.Equal("https://push.example:8443", VapidAuthorization.AudienceOf(new Uri("https://push.example:8443/send/abc?x=1")));
        Assert.Equal("https://push.example", VapidAuthorization.AudienceOf(new Uri("https://push.example/send/abc")));
    }

    // ---- Sender mit falschem Handler ----

    private sealed class FakeHandler(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public byte[]? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(ct);
            return answer();
        }
    }

    private sealed record Rig(WebPushSender Sender, FakeHandler Handler, PushSubscription Sub, ECDiffieHellman Ua, byte[] Auth, VapidKeys Keys);

    private static Rig Setup(Func<HttpResponseMessage> answer)
    {
        var handler = new FakeHandler(answer);
        var keys = VapidKeys.Generate();
        var ua = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var auth = RandomNumberGenerator.GetBytes(16);
        var sub = new PushSubscription("https://push.example/send/abc", S(PublicOf(ua)), S(auth));
        return new Rig(new WebPushSender(new HttpClient(handler), keys, "mailto:admin@example.invalid"), handler, sub, ua, auth, keys);
    }

    [Fact]
    public async Task ASentMessageHasTheRightHeadersAndDecrypts()
    {
        var r = Setup(() => new HttpResponseMessage(HttpStatusCode.Created));
        var result = await r.Sender.SendAsync(r.Sub, new PushMessage("hallo") { Ttl = TimeSpan.FromMinutes(5), Urgency = PushUrgency.High, Topic = "doorbell" });

        Assert.Equal(PushStatus.Delivered, result.Status);
        var req = r.Handler.Request!;
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal("300", req.Headers.GetValues("TTL").Single());
        Assert.Equal("high", req.Headers.GetValues("Urgency").Single());
        Assert.Equal("doorbell", req.Headers.GetValues("Topic").Single());
        Assert.Equal("aes128gcm", req.Content!.Headers.ContentEncoding.Single());

        var authorization = req.Headers.GetValues("Authorization").Single();
        Assert.EndsWith(", k=" + r.Keys.PublicKey, authorization);
        Assert.Matches(@"^vapid t=[\w-]+\.[\w-]+\.[\w-]+, k=[\w-]+$", authorization);

        Assert.Equal("hallo", Encoding.UTF8.GetString(WebPushEncryption.Decrypt(r.Handler.Body!, r.Ua, r.Auth)));
    }

    [Theory]
    [InlineData(200, PushStatus.Delivered)]
    [InlineData(201, PushStatus.Delivered)]
    [InlineData(404, PushStatus.Gone)]
    [InlineData(410, PushStatus.Gone)]
    [InlineData(429, PushStatus.RetryLater)]
    [InlineData(500, PushStatus.RetryLater)]
    [InlineData(503, PushStatus.RetryLater)]
    [InlineData(400, PushStatus.Failed)]
    [InlineData(401, PushStatus.Failed)]
    [InlineData(413, PushStatus.Failed)]
    public async Task StatusCodesMapToResults(int code, PushStatus expected)
    {
        var r = Setup(() => new HttpResponseMessage((HttpStatusCode)code));
        var result = await r.Sender.SendAsync(r.Sub, new PushMessage("x"));
        Assert.Equal(expected, result.Status);
        Assert.Equal(code, result.StatusCode);
    }

    [Fact]
    public async Task RetryAfterIsPassedOn()
    {
        var r = Setup(() =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)429) { Content = new StringContent("slow down") };
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            return response;
        });
        var result = await r.Sender.SendAsync(r.Sub, new PushMessage("x"));
        Assert.Equal(PushStatus.RetryLater, result.Status);
        Assert.Equal(TimeSpan.FromSeconds(30), result.RetryAfter);
        Assert.Equal("slow down", result.Detail);
    }

    [Fact]
    public async Task ABrokenSubscriptionFailsWithoutSending()
    {
        var r = Setup(() => new HttpResponseMessage(HttpStatusCode.Created));
        Assert.Equal(PushStatus.Failed, (await r.Sender.SendAsync(r.Sub with { P256dh = "AAAA" }, new PushMessage("x"))).Status);
        Assert.Equal(PushStatus.Failed, (await r.Sender.SendAsync(r.Sub with { Endpoint = "http://push.example/x" }, new PushMessage("x"))).Status);
        Assert.Equal(PushStatus.Failed, (await r.Sender.SendAsync(r.Sub, new PushMessage("x") { Topic = "bad topic!" })).Status);
        Assert.Null(r.Handler.Request);
    }

    [Fact]
    public async Task ANetworkErrorIsRetryLater()
    {
        var r = Setup(() => throw new HttpRequestException("down"));
        var result = await r.Sender.SendAsync(r.Sub, new PushMessage("x"));
        Assert.Equal(PushStatus.RetryLater, result.Status);
    }
}
