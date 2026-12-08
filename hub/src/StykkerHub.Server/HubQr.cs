namespace StykkerHub.Server;

// Prüfung der Adresse für den QR-Code (/api/hub/qr): null = in Ordnung, sonst die Meldung für die 400-Antwort.
public static class HubQr
{
    public static string? AddressProblem(string? address, IEnumerable<string> reachable)
    {
        if (string.IsNullOrWhiteSpace(address))
            return "Choose an address: add ?address= with one of this PC's addresses (see /api/hub/access).";
        return reachable.Contains(address, StringComparer.OrdinalIgnoreCase)
            ? null
            : "That address is not one of this PC's addresses.";
    }
}
