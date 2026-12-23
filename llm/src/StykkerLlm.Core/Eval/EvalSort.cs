using System.Globalization;

namespace StykkerLlm.Core.Eval;

// Sortierung der Rangliste (/results): Klick auf einen Spaltenkopf sortiert, ein zweiter dreht die Richtung um.
// Zahlen werden als Zahlen verglichen, leere Werte (Strich in der Tabelle) stehen in beiden Richtungen am Ende.
// Bei Gleichstand bleibt die Rangfolge. Die Seite merkt die Wahl je Browser als Text (Key + ":asc|desc").
public sealed record EvalSort(string Key, bool Desc)
{
    public const string Rank = "rank", Model = "model", Engine = "engine", Machine = "machine", Total = "total",
        Ci = "ci", Runs = "runs", Full = "full", MinTask = "mintask", Tps = "tps", Cut = "cut", Time = "time", Last = "last";
    // Spalte je Kategorie oder Suite: "col:<Name>"
    public const string ColPrefix = "col:";

    public static readonly EvalSort Default = new(Rank, false);

    public static string Col(string name) => ColPrefix + name;

    public bool IsDefault => Key == Rank && !Desc;

    // Richtung beim ersten Klick: Noten, Tempo und Datum zuerst die höchsten; Zeiten, Spannen, Abbrüche und Text zuerst
    // die kleinsten (das Bessere oben bzw. A–Z)
    public static bool FirstDesc(string key) => key is Total or Runs or Full or Tps or Last || key.StartsWith(ColPrefix, StringComparison.Ordinal);

    // Klick auf eine Spalte: dieselbe Spalte dreht die Richtung um, eine neue beginnt mit ihrer ersten Richtung
    public EvalSort Click(string key) => key == Key ? this with { Desc = !Desc } : new EvalSort(key, FirstDesc(key));

    // Pfeil für den Kopf der sortierten Spalte, sonst leer
    public string Arrow(string key) => key != Key ? "" : Desc ? Strings.EvalSortDesc : Strings.EvalSortAsc;

    // aria-sort für den Kopf (Bildschirmleser)
    public string AriaSort(string key) => key != Key ? "none" : Desc ? "descending" : "ascending";

    public override string ToString() => Key + (Desc ? ":desc" : ":asc");

    // Gemerkter Text → Sortierung; Unbekanntes oder Leeres = Rangfolge
    public static EvalSort Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Default;
        int i = text.LastIndexOf(':');
        if (i <= 0) return Default;
        var key = text[..i];
        var dir = text[(i + 1)..];
        if (dir != "asc" && dir != "desc") return Default;
        bool known = key is Rank or Model or Engine or Machine or Total or Ci or Runs or Full or MinTask or Tps or Cut or Time or Last
                     || (key.StartsWith(ColPrefix, StringComparison.Ordinal) && key.Length > ColPrefix.Length);
        return known ? new EvalSort(key, dir == "desc") : Default;
    }

    // Reihenfolge der Zeilen als Indizes in rows (rows selbst bleibt in Rangfolge, damit der Rang je Zeile stimmt).
    // perSuite: die Spalten "col:" sind Suiten (sonst Kategorien) – wie auf der Seite.
    public IReadOnlyList<int> Order(IReadOnlyList<EvalRankRow> rows, bool perSuite)
    {
        var idx = Enumerable.Range(0, rows.Count).ToList();
        if (Key == Rank) { if (Desc) idx.Reverse(); return idx; }
        int dir = Desc ? -1 : 1;
        idx.Sort((a, b) =>
        {
            var (na, sa) = Value(rows[a], perSuite);
            var (nb, sb) = Value(rows[b], perSuite);
            bool ea = na == null && sa == null, eb = nb == null && sb == null;
            if (ea != eb) return ea ? 1 : -1;           // leer immer ans Ende, unabhängig von der Richtung
            int c = 0;
            if (!ea)
                c = na is double x && nb is double y ? x.CompareTo(y)
                    : string.Compare(sa, sb, CultureInfo.InvariantCulture, CompareOptions.IgnoreCase);
            return c != 0 ? dir * c : a.CompareTo(b);   // Gleichstand: Rangfolge
        });
        return idx;
    }

    // Wert einer Zelle: Zahl oder Text; (null, null) = leer (in der Tabelle ein Strich)
    private (double? Num, string? Text) Value(EvalRankRow r, bool perSuite)
    {
        static double? Pos(double v) => v > 0 ? v : null;
        static string? Txt(string s) => s.Length > 0 ? s : null;
        if (Key.StartsWith(ColPrefix, StringComparison.Ordinal))
        {
            var name = Key[ColPrefix.Length..];
            return ((perSuite ? r.PerSuite : r.Categories).TryGetValue(name, out var v) ? v : null, null);
        }
        return Key switch
        {
            Model => (null, Txt(r.Model + (r.Options.Length > 0 ? " " + r.Options : ""))),
            Engine => (null, Txt(r.Engine)),
            Machine => (null, Txt(r.Machine)),
            Total => (r.Total, null),
            Ci => (Pos(r.Se), null),
            Runs => (r.Runs, null),
            Full => (r.Answers > 0 ? r.FullPassPercent : null, null),
            MinTask => (Pos(r.MinutesPerTask), null),
            Tps => (Pos(r.GenTps), null),
            Cut => (Pos(r.Cut), null),   // 0 steht in der Tabelle als Strich, also leer
            Time => (Pos(r.Seconds), null),
            Last => (r.Last > DateTime.MinValue ? r.Last.Ticks : null, null),
            _ => (null, null),
        };
    }
}
