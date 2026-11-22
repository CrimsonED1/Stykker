using System.Text;
using System.Text.Json;

namespace Stykker.Shared.Push;

/// <summary>VAPID nach RFC 8292: ein JWT (ES256), das den Absender gegenüber dem Push-Dienst ausweist.</summary>
public static class VapidAuthorization
{
    /// <summary>RFC 8292 erlaubt höchstens 24 Stunden.</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromHours(24);

    /// <summary>Der Origin (Schema, Host, Port) des Endpunkts, wie ihn <c>aud</c> verlangt.</summary>
    public static string AudienceOf(Uri endpoint) => endpoint.GetLeftPart(UriPartial.Authority);

    /// <summary>Das signierte JWT. <paramref name="subject"/> ist eine <c>mailto:</c>- oder <c>https:</c>-Adresse des Betreibers.</summary>
    public static string CreateJwt(VapidKeys keys, string audience, string subject, DateTimeOffset now, TimeSpan? lifetime = null)
    {
        if (!subject.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && !subject.StartsWith("https:", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The subject must be a mailto: or https: address.", nameof(subject));
        var life = lifetime ?? TimeSpan.FromHours(12);
        if (life <= TimeSpan.Zero || life > MaxLifetime) throw new ArgumentOutOfRangeException(nameof(lifetime), "The lifetime must be between 0 and 24 hours.");

        var header = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["typ"] = "JWT", ["alg"] = "ES256" });
        var claims = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["aud"] = audience,
            ["exp"] = now.Add(life).ToUnixTimeSeconds(),
            ["sub"] = subject,
        });
        var signingInput = Base64UrlText.Encode(header) + "." + Base64UrlText.Encode(claims);
        var signature = keys.Sign(Encoding.ASCII.GetBytes(signingInput));
        return signingInput + "." + Base64UrlText.Encode(signature);
    }

    /// <summary>Der Wert für den Header <c>Authorization</c>: <c>vapid t=&lt;jwt&gt;, k=&lt;öffentlicher Schlüssel&gt;</c>.</summary>
    public static string HeaderValue(VapidKeys keys, Uri endpoint, string subject, DateTimeOffset now, TimeSpan? lifetime = null) =>
        $"vapid t={CreateJwt(keys, AudienceOf(endpoint), subject, now, lifetime)}, k={keys.PublicKey}";
}
