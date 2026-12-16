using System.Globalization;

namespace StykkerLlm.Core;

// Profile aus der laufenden Karte (UI-Top-10, Platz 10): was sich gegen das Ursprungsprofil geändert hat („ctx 8k → 32k“,
// „-ngl 99 → 40“), welche Variante das nahelegt (fast, long context, low VRAM) und die Favoriten mit Tasten 1–9.
public sealed record ArgChange(string Flag, string? From, string? To)
{
    public string Text => From == null ? $"+ {Flag}{(To is { Length: > 0 } ? " " + To : "")}"
        : To == null ? $"− {Flag}"
        : $"{Flag} {From} → {To}";
}

public static class ProfileDiff
{
    // Kurzformen der häufigsten Schalter, damit „-c“ und „--ctx-size“ als derselbe gelten
    private static readonly Dictionary<string, string> Alias = new(StringComparer.Ordinal)
    {
        ["--ctx-size"] = "ctx", ["-c"] = "ctx", ["--n-gpu-layers"] = "-ngl", ["--gpu-layers"] = "-ngl", ["-ngl"] = "-ngl",
        ["--parallel"] = "-np", ["-np"] = "-np", ["--cache-type-k"] = "-ctk", ["-ctk"] = "-ctk", ["--cache-type-v"] = "-ctv", ["-ctv"] = "-ctv",
        ["--model"] = "-m", ["-m"] = "-m", ["--threads"] = "-t", ["-t"] = "-t", ["--flash-attn"] = "-fa", ["-fa"] = "-fa",
        ["--batch-size"] = "-b", ["-b"] = "-b", ["--ubatch-size"] = "-ub", ["-ub"] = "-ub",
    };

    // Schalter → Wert (null bei reinem Schalter); Reihenfolge bleibt
    public static List<(string Flag, string? Value)> Options(IReadOnlyList<string> args)
    {
        var list = new List<(string, string?)>();
        for (int i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (!a.StartsWith('-') || IsNumber(a)) continue;
            string flag = Alias.TryGetValue(a, out var al) ? al : a;
            string? val = i + 1 < args.Count && (!args[i + 1].StartsWith('-') || IsNumber(args[i + 1])) ? args[++i] : null;
            list.RemoveAll(o => o.Item1 == flag);
            list.Add((flag, val));
        }
        return list;
    }

    private static bool IsNumber(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    private static string Show(string flag, string? v) =>
        flag == "ctx" && int.TryParse(v, out var n) ? FitCalc.CtxText(n)
        : flag == "-m" && v != null ? ServerInfo.ModelName(v)
        : v ?? "";

    public static List<ArgChange> Of(IReadOnlyList<string> from, IReadOnlyList<string> to)
    {
        var a = Options(from); var b = Options(to);
        var res = new List<ArgChange>();
        foreach (var (f, v) in b)
        {
            var old = a.FirstOrDefault(o => o.Flag == f);
            if (old.Flag == null) res.Add(new ArgChange(f, null, Show(f, v)));
            else if (old.Value != v) res.Add(new ArgChange(f, Show(f, old.Value), Show(f, v)));
        }
        foreach (var (f, _) in a.Where(o => b.All(x => x.Flag != o.Flag))) res.Add(new ArgChange(f, Show(f, null), null));
        return res;
    }

    // Ursprungsprofil eines laufenden Servers ohne eigenes Profil: gleiches Programm und gleiches Modell, die wenigsten Unterschiede
    public static Profile? Origin(IEnumerable<Profile> profiles, string program, IReadOnlyList<string> args)
    {
        var model = LlamaServerArgs.Parse(args).Model;
        if (string.IsNullOrEmpty(model)) return null;
        return profiles.Where(p => string.Equals(p.Program, program, StringComparison.OrdinalIgnoreCase)
                                   && string.Equals(LlamaServerArgs.Parse(p.Args).Model, model, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => Of(p.Args, args).Count).FirstOrDefault();
    }

    public const string Fast = "fast", LongContext = "long context", LowVram = "low VRAM";
    public static readonly string[] Variants = [Fast, LongContext, LowVram];

    // Vorschlag aus der Änderung: mehr Kontext → long context; weniger GPU-Schichten, Experten auf der CPU oder ein
    // kleinerer KV-Typ → low VRAM; sonst (weniger Kontext, mehr Slots, Flash-Attention …) fast
    public static string Suggest(IReadOnlyList<string> from, IReadOnlyList<string> to)
    {
        var a = LlamaServerArgs.Parse(from); var b = LlamaServerArgs.Parse(to);
        if (b.Ctx is int cb && (a.Ctx is not int ca || cb > ca)) return LongContext;
        var ch = Of(from, to);
        if (b.Ngl is int nb && a.Ngl is int na && nb < na) return LowVram;
        if (ch.Any(c => c.Flag is "--n-cpu-moe" or "--cpu-moe" or "-ctk" or "-ctv" or "-ot" or "--override-tensor" && c.To != null)) return LowVram;
        return Fast;
    }

    public static string VariantName(string baseName, string variant)
    {
        var root = Variants.Aggregate(baseName, (n, v) => n.EndsWith(" · " + v, StringComparison.Ordinal) ? n[..^(v.Length + 3)] : n);
        return $"{root} · {variant}";
    }

    public const int MaxFavorites = 9;
}
