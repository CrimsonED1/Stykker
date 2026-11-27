using System.Text.Json;

namespace Stykker.Pairing;

// Ob ein Gerät von außen gekoppelt sein muss: "pairingRequired" in der obersten Ebene von stykker.json, für alle Module
// zusammen (Hub, SYS, die Weiterleitungen der Zentrale, StykkerLLM). Vorgabe an. Nur ein ausdrückliches false schaltet
// die Kopplung ab: dann ist jeder Admin, der durch Netzschalter und Host-Prüfung kommt. Die zwei bleiben immer: ohne
// Netzschalter antwortet nur dieser PC, und ein fremder Host-Kopf wird abgewiesen.
// Die Datei wird neu gelesen, wenn sich Änderungszeit oder Länge ändern: das Umschalten wirkt ohne Neustart.
public sealed class PairingSwitch
{
    public const string Field = "pairingRequired";

    private readonly object _gate = new();
    private readonly string _file;
    private DateTime _stamp = DateTime.MaxValue;
    private long _length = -2;
    private bool _required = true;

    public PairingSwitch(string? file) => _file = string.IsNullOrEmpty(file) ? HostNames.DefaultFile() : file;

    public string FilePath => _file;

    public bool Required
    {
        get
        {
            lock (_gate)
            {
                FileInfo info;
                try { info = new FileInfo(_file); info.Refresh(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return _required; }
                var stamp = info.Exists ? info.LastWriteTimeUtc : DateTime.MinValue;
                var length = info.Exists ? info.Length : -1;
                if (stamp != _stamp || length != _length)
                {
                    _required = Read(_file);
                    _stamp = stamp;
                    _length = length;
                }
                return _required;
            }
        }
    }

    // Der Wert aus der Datei. Ohne Datei, ohne Feld, mit kaputtem JSON oder einem Wert, der kein false ist: an.
    // (Ein Lesefehler schaltet die Kopplung nie ab.)
    public static bool Read(string? file)
    {
        if (string.IsNullOrEmpty(file)) return true;
        try
        {
            if (!File.Exists(file)) return true;
            using var document = JsonDocument.Parse(File.ReadAllText(file),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return From(document.RootElement);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return true; }
    }

    public static bool From(JsonElement root) =>
        !(root.ValueKind == JsonValueKind.Object
          && root.TryGetProperty(Field, out var value)
          && value.ValueKind == JsonValueKind.False);
}
