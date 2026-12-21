using System.Globalization;

namespace StykkerLlm.Core;

// Serverkarten: ein Server, der länger nichts erzeugt hat, schrumpft auf eine Zeile und klappt bei Arbeit von selbst auf.
// Dazu das Tempo der Effekte an der Karte (langsam, mittel, schnell), damit die Bewegung etwas über die t/s sagt.
public static class CardFold
{
    // So lange ohne Token gilt als Ruhe: kurze Pausen eines Agents zwischen zwei Anfragen sollen die Seite nicht springen lassen
    public static readonly TimeSpan QuietAfter = TimeSpan.FromMinutes(2);
    // Server eines Model-Hosts melden nur den Verlauf ohne Uhrzeit: dort zählen die Messwerte
    public const int QuietSamples = 120;

    // quietFor = Zeit seit der letzten Arbeit (ServerWatcher.QuietFor). Nach der Uhr statt nach Messwerten, weil Ollama und
    // LM Studio seltener abgefragt werden als llama.cpp; null = nicht bekannt, dann entscheidet der Verlauf
    public static bool IsQuiet(IReadOnlyList<double> history, bool idle, TimeSpan? quietFor = null)
    {
        if (quietFor is TimeSpan q) return idle && q >= QuietAfter;
        if (!idle || history.Count < QuietSamples) return false;
        for (int i = history.Count - QuietSamples; i < history.Count; i++) if (history[i] > 0) return false;
        return true;
    }

    // Die eine Zeile der ruhenden Karte: geladene Modelle (nur bei Servern mit mehreren) und der gehaltene Grafikspeicher
    public static string Summary(IEnumerable<string> models, double? vramGb)
    {
        var parts = models.Where(m => m.Length > 0).ToList();
        if (vramGb is double v && v >= 0.05) parts.Add(Strings.CardHolds(v));
        return parts.Count == 0 ? Strings.CardQuiet : string.Join(" · ", parts);
    }

    // 0 = steht, 1 = unter 20 t/s, 2 = unter 80 t/s, 3 = schneller. Stufen statt eines gleitenden Werts: eine Animation,
    // deren Dauer sich mit jedem Messwert ändert, springt
    public static int Pace(double tps) => tps <= 0 ? 0 : tps < 20 ? 1 : tps < 80 ? 2 : 3;
}

public static partial class Strings
{
    public const string CardQuiet = "idle";
    public static string CardHolds(double gb) => $"holds {gb.ToString("0.0", CultureInfo.InvariantCulture)} GB VRAM";
    public const string CardUnfold = "Show the whole card", CardFoldUp = "Back to one line (idle server)";
    public const string BtnQuit = "Quit";
    public const string CardMore = "All figures", CardLess = "Fewer figures";
    public const string CardMoreTip = "Show or hide the further figures on every server card (CPU, file, peak, tokens, prompt t/s, first token, clients)";
    public const string FxLabel = "Effects", FxTip = "Moving light in the browser: background, running edge on busy cards, sweeps. Off = calm page";
    public const string PhoneShow = "Show or hide this section";
    public const string PxChecksDefault = "Checks and images: default model";
    public const string PxChecksDefaultTip = "The safety check and image requests use the same model as everything else. Change it in the proxy settings.";
}
