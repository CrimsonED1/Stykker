using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Stykker.Shared.Push;

/// <summary>
/// Schickt eine Nachricht an den Push-Dienst des Browsers (Web Push, RFC 8030/8291/8292).
/// Der <see cref="HttpClient"/> kommt vom Aufrufer (z. B. aus <c>IHttpClientFactory</c>).
/// </summary>
public sealed class WebPushSender
{
    private readonly HttpClient _http;
    private readonly VapidKeys _keys;
    private readonly string _subject;
    private readonly TimeProvider _time;

    /// <param name="subject">Kontaktadresse des Betreibers, <c>mailto:</c> oder <c>https:</c>; der Push-Dienst darf sie bei Problemen nutzen.</param>
    public WebPushSender(HttpClient http, VapidKeys keys, string subject, TimeProvider? time = null)
    {
        _http = http;
        _keys = keys;
        _subject = subject;
        _time = time ?? TimeProvider.System;
        // früh prüfen statt bei der ersten Nachricht
        VapidAuthorization.CreateJwt(keys, "https://example.invalid", subject, _time.GetUtcNow());
    }

    public async Task<PushResult> SendAsync(PushSubscription subscription, PushMessage message, CancellationToken ct = default)
    {
        HttpRequestMessage request;
        try { request = BuildRequest(subscription, message); }
        catch (Exception ex) when (ex is ArgumentException or FormatException or CryptographicException or UriFormatException)
        {
            return new PushResult(PushStatus.Failed, Detail: ex.Message);
        }

        using (request)
        {
            HttpResponseMessage response;
            try { response = await _http.SendAsync(request, ct).ConfigureAwait(false); }
            catch (HttpRequestException ex) { return new PushResult(PushStatus.RetryLater, Detail: ex.Message); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return new PushResult(PushStatus.RetryLater, Detail: "timeout"); }

            using (response)
            {
                var code = (int)response.StatusCode;
                if (response.IsSuccessStatusCode) return new PushResult(PushStatus.Delivered, code);
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) return new PushResult(PushStatus.Gone, code);

                var body = await ReadShortAsync(response, ct).ConfigureAwait(false);
                if (code == 429 || code >= 500) return new PushResult(PushStatus.RetryLater, code, body, RetryAfterOf(response));
                return new PushResult(PushStatus.Failed, code, body);
            }
        }
    }

    internal HttpRequestMessage BuildRequest(PushSubscription subscription, PushMessage message)
    {
        if (!Uri.TryCreate(subscription.Endpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("The endpoint must be an absolute https address.");
        var p256dh = Base64UrlText.Decode(subscription.P256dh);
        var auth = Base64UrlText.Decode(subscription.Auth);
        ValidateTopic(message.Topic);
        var ttl = (long)Math.Max(0, message.Ttl.TotalSeconds);

        var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.TryAddWithoutValidation("Authorization", VapidAuthorization.HeaderValue(_keys, endpoint, _subject, _time.GetUtcNow()));
        request.Headers.TryAddWithoutValidation("TTL", ttl.ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.TryAddWithoutValidation("Urgency", PushMessage.UrgencyText(message.Urgency));
        if (message.Topic is not null) request.Headers.TryAddWithoutValidation("Topic", message.Topic);

        if (message.Payload.Length > 0)
        {
            var body = WebPushEncryption.Encrypt(message.Payload, p256dh, auth);
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            request.Content.Headers.ContentEncoding.Add("aes128gcm");
        }
        return request;
    }

    private static void ValidateTopic(string? topic)
    {
        if (topic is null) return;
        if (topic.Length is 0 or > 32 || !topic.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new ArgumentException("The topic must be 1 to 32 characters from A-Z, a-z, 0-9, - and _.");
    }

    private TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        var ra = response.Headers.RetryAfter;
        if (ra is null) return null;
        if (ra.Delta is { } delta) return delta;
        if (ra.Date is { } date) return date - _time.GetUtcNow() is { } d && d > TimeSpan.Zero ? d : TimeSpan.Zero;
        return null;
    }

    private static async Task<string?> ReadShortAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return text.Length > 300 ? text[..300] : text;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException) { return null; }
    }
}
