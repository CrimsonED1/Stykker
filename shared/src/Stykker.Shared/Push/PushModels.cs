using System.Text;

namespace Stykker.Shared.Push;

/// <summary>Eine Anmeldung des Browsers, so wie <c>PushSubscription.toJSON()</c> sie liefert (Schlüssel base64url).</summary>
public sealed record PushSubscription(string Endpoint, string P256dh, string Auth);

/// <summary>Wie eilig die Nachricht ist (RFC 8030, Header <c>Urgency</c>).</summary>
public enum PushUrgency { VeryLow, Low, Normal, High }

/// <summary>Eine Nachricht an eine Anmeldung. Der Inhalt darf höchstens <see cref="MaxPayloadBytes"/> Byte lang sein.</summary>
public sealed class PushMessage
{
    /// <summary>4096 Byte Record minus 16 Byte GCM-Tag, 1 Byte Trenner und 86 Byte Kopf (RFC 8291, Abschnitt 4).</summary>
    public const int MaxPayloadBytes = 3993;

    public PushMessage(byte[] payload) => Payload = payload;

    public PushMessage(string text) : this(Encoding.UTF8.GetBytes(text)) { }

    public byte[] Payload { get; }

    /// <summary>Wie lange der Push-Dienst die Nachricht aufheben darf, wenn das Gerät aus ist.</summary>
    public TimeSpan Ttl { get; init; } = TimeSpan.FromHours(24);

    public PushUrgency Urgency { get; init; } = PushUrgency.Normal;

    /// <summary>Optional: eine neue Nachricht mit gleichem Thema ersetzt eine wartende alte. Höchstens 32 Zeichen aus A-Z a-z 0-9 - _.</summary>
    public string? Topic { get; init; }

    internal static string UrgencyText(PushUrgency u) => u switch
    {
        PushUrgency.VeryLow => "very-low",
        PushUrgency.Low => "low",
        PushUrgency.High => "high",
        _ => "normal",
    };
}

public enum PushStatus
{
    /// <summary>Der Push-Dienst hat die Nachricht angenommen (2xx).</summary>
    Delivered,
    /// <summary>404 oder 410: die Anmeldung gilt nicht mehr und sollte gelöscht werden.</summary>
    Gone,
    /// <summary>429 oder 5xx: später noch einmal versuchen, ggf. nach <see cref="PushResult.RetryAfter"/>.</summary>
    RetryLater,
    /// <summary>Alles andere, auch ein Fehler vor dem Senden (ungültige Anmeldung, kein Netz).</summary>
    Failed,
}

public sealed record PushResult(PushStatus Status, int? StatusCode = null, string? Detail = null, TimeSpan? RetryAfter = null);
