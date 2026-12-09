using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Nt4Blazor.Prozess;

public sealed record ProzessWert(string Name, string Wert, DateTime Zeit, DateTime MaschinenZeit);

public sealed record ProzessMaschine(
    string Name,
    DateTime LetzterKontakt,
    string Adresse,
    TimeSpan UhrAbweichung,
    long Zeilen,
    IReadOnlyList<ProzessWert> Werte);

public sealed record ProzessErgebnis(long Ende, int Zeilen, int Ungueltig, long Doppelt);

// Receives process data from NT4PROZ.EXE.
//
// Body: one line per point in time, "YYYYMMDDhhmmssfff;Name=Wert;Name=Wert". The time is the machine clock.
// Header X-Nt4-Clock carries the machine clock at send time; the difference to the server clock
// corrects the times, because NT 4 machines often run with a wrong clock.
//
// Header X-Nt4-Buffer (buffer id) and X-Nt4-Offset (byte position of the body in the client buffer)
// let the server drop data it already has: if the OK got lost, the client sends the same bytes again.
//
// Storage: <DataRoot>/<MACHINE>/YYYYMMDD.csv (zeit;maschinenzeit;name;wert) plus the latest value per
// name in memory for the live page. A database can replace the CSV files later, the API stays the same.
public sealed partial class ProzessStore
{
    private readonly ProzessOptions _options;
    private readonly string _root;
    private readonly object _lock = new();
    private readonly Dictionary<string, MaschinenStand> _machines = new(StringComparer.OrdinalIgnoreCase);

    private sealed class MaschinenStand
    {
        public required string Name;
        public DateTime LetzterKontakt;
        public string Adresse = "";
        public TimeSpan UhrAbweichung;
        public long Zeilen;
        public string PufferId = "";
        public long PufferEnde;
        public readonly Dictionary<string, ProzessWert> Werte = new(StringComparer.Ordinal);
    }

    public ProzessStore(IOptions<ProzessOptions> options, IWebHostEnvironment env)
    {
        _options = options.Value;
        _root = Path.GetFullPath(Path.Combine(env.ContentRootPath, _options.DataRoot));
    }

    public int MaxBodyBytes => _options.MaxBodyBytes;

    [GeneratedRegex(@"^[A-Za-z0-9_.\-]{1,40}$")]
    private static partial Regex NameRegex();

    [GeneratedRegex(@"^[0-9A-Fa-f]{1,16}$")]
    private static partial Regex PufferIdRegex();

    public static bool TryParseStamp(string? text, out DateTime time) =>
        DateTime.TryParseExact(text, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    // Measurement lines carry milliseconds (YYYYMMDDhhmmssfff); plain seconds are accepted too.
    private static readonly string[] LineStampFormats = ["yyyyMMddHHmmssfff", "yyyyMMddHHmmss"];

    private static bool TryParseLineStamp(string text, out DateTime time) =>
        DateTime.TryParseExact(text, LineStampFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    public ProzessErgebnis Accept(string machine, string remote, ReadOnlySpan<byte> body, string? clock,
                                  string? pufferId, long? offset)
    {
        var now = DateTime.Now;
        // The client clock only has whole seconds and the request takes a moment, so small differences
        // are noise. Only correct from 2 s on, then in whole seconds.
        var abweichung = TimeSpan.Zero;
        if (TryParseStamp(clock, out var clientNow) && Math.Abs((now - clientNow).TotalSeconds) >= 2)
            abweichung = TimeSpan.FromSeconds(Math.Round((now - clientNow).TotalSeconds));
        if (pufferId is not null && !PufferIdRegex().IsMatch(pufferId))
            pufferId = null;

        lock (_lock)
        {
            var stand = Stand(machine);
            // Keep the previous correction while the new one is within 2 s of it, so the corrected
            // times do not jump back and forth by a second between requests.
            if (stand.LetzterKontakt != default && (abweichung - stand.UhrAbweichung).Duration() < TimeSpan.FromSeconds(2))
                abweichung = stand.UhrAbweichung;
            stand.LetzterKontakt = now;
            stand.Adresse = remote;
            stand.UhrAbweichung = abweichung;

            // Skip what the server already has from this buffer.
            long doppelt = 0;
            if (pufferId is not null && offset is long start && start >= 0)
            {
                if (string.Equals(pufferId, stand.PufferId, StringComparison.OrdinalIgnoreCase) && start < stand.PufferEnde)
                    doppelt = Math.Min(stand.PufferEnde - start, body.Length);
            }
            var neu = body[(int)doppelt..];

            int zeilen = 0, ungueltig = 0;
            var csv = new Dictionary<string, StringBuilder>();
            foreach (var raw in Encoding.ASCII.GetString(neu).Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.Length == 0)
                    continue;
                if (!ParseLine(line, out var maschinenZeit, out var werte))
                {
                    ungueltig++;
                    continue;
                }
                zeilen++;
                var zeit = maschinenZeit + abweichung;
                var file = zeit.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".csv";
                if (!csv.TryGetValue(file, out var sb))
                    csv[file] = sb = new StringBuilder();
                foreach (var (name, wert) in werte)
                {
                    sb.Append(zeit.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append(';')
                      .Append(maschinenZeit.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append(';')
                      .Append(name).Append(';').Append(wert).Append("\r\n");
                    if (!stand.Werte.TryGetValue(name, out var alt) || alt.Zeit <= zeit)
                        stand.Werte[name] = new ProzessWert(name, wert, zeit, maschinenZeit);
                }
            }

            var dir = Path.Combine(_root, stand.Name);
            Directory.CreateDirectory(dir);
            foreach (var (file, sb) in csv)
            {
                var path = Path.Combine(dir, file);
                if (!File.Exists(path))
                    sb.Insert(0, "zeit;maschinenzeit;name;wert\r\n");
                File.AppendAllText(path, sb.ToString(), Encoding.ASCII);
            }
            stand.Zeilen += zeilen;

            long ende = 0;
            if (pufferId is not null && offset is long s)
            {
                ende = s + body.Length;
                stand.PufferId = pufferId;
                stand.PufferEnde = ende;
                File.WriteAllText(Path.Combine(dir, "stand.txt"), $"{pufferId};{ende}");
            }
            return new ProzessErgebnis(ende, zeilen, ungueltig, doppelt);
        }
    }

    // "YYYYMMDDhhmmssfff;Name=Wert;..." Invalid name/value pairs make the whole line invalid,
    // so a broken line never ends up half in the data.
    private static bool ParseLine(string line, out DateTime time, out List<(string, string)> werte)
    {
        werte = [];
        var parts = line.Split(';');
        if (!TryParseLineStamp(parts[0], out time))
            return false;
        for (int i = 1; i < parts.Length; i++)
        {
            int eq = parts[i].IndexOf('=');
            if (eq <= 0)
                return false;
            var name = parts[i][..eq];
            var wert = parts[i][(eq + 1)..];
            if (!NameRegex().IsMatch(name) || wert.Length > 120 || wert.Any(c => c < ' ' || c > '~'))
                return false;
            werte.Add((name, wert));
        }
        return werte.Count > 0;
    }

    private MaschinenStand Stand(string machine)
    {
        if (_machines.TryGetValue(machine, out var stand))
            return stand;
        stand = new MaschinenStand { Name = machine.ToUpperInvariant() };
        // Last acknowledged buffer position survives a server restart.
        var file = Path.Combine(_root, stand.Name, "stand.txt");
        if (File.Exists(file))
        {
            var p = File.ReadAllText(file).Split(';');
            if (p.Length == 2 && PufferIdRegex().IsMatch(p[0]) && long.TryParse(p[1], out var ende))
            {
                stand.PufferId = p[0];
                stand.PufferEnde = ende;
            }
        }
        _machines[machine] = stand;
        return stand;
    }

    public IReadOnlyList<ProzessMaschine> Machines()
    {
        lock (_lock)
        {
            return _machines.Values
                .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .Select(m => new ProzessMaschine(m.Name, m.LetzterKontakt, m.Adresse, m.UhrAbweichung, m.Zeilen,
                    m.Werte.Values.OrderBy(w => w.Name.StartsWith('_')).ThenBy(w => w.Name, StringComparer.OrdinalIgnoreCase).ToList()))
                .ToList();
        }
    }
}
