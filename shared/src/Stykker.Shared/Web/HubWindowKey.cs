using System.Security.Cryptography;
using System.Text;

namespace Stykker.Shared.Web;

// Der Ausweis des Hub-Fensters (StykkerHub.exe) gegenüber dem Hub-Server auf diesem PC. Der Server legt bei jedem Start
// einen neuen Schlüssel neben die Kopplung (pairing.dat, also im Benutzerprofil); das Fenster liest ihn und bekommt damit
// sein Gerät „This PC (hub)“ (Admin in LLM, das auch auf diesem PC ein Gerät verlangt). Eine Webseite im Browser kann
// die Datei nicht lesen – sie bekommt das Gerät also nicht, anders als mit einem Gerät für jeden Aufruf von /hub.
public static class HubWindowKey
{
    public const string DeviceName = "This PC (hub)";

    // Je Port eine Datei: ein Probelauf auf einem anderen Port überschreibt nicht den Schlüssel des echten Hubs.
    public static string FileFor(string pairingFile, int port) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pairingFile)) ?? ".", $"hub-window.{port}.key");

    public static string Create(string pairingFile, int port)
    {
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var file = FileFor(pairingFile, port);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, key);
        return key;
    }

    public static string? Read(string pairingFile, int port)
    {
        try
        {
            var text = File.ReadAllText(FileFor(pairingFile, port)).Trim();
            return text.Length == 0 ? null : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static bool Matches(string? given, string expected) =>
        !string.IsNullOrEmpty(given)
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(expected));
}
