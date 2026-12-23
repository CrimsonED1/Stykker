using System.Text;

namespace StykkerLlm.Core;

// Meldungen der Webseite fürs Protokoll (POST /api/pagelog, stale.js): eine Zeile, gekürzt und begrenzt je Minute,
// damit eine kaputte oder fremde Seite das Protokoll nicht füllt
public sealed class PageLog
{
    public const int MaxChars = 1800, MaxPerMinute = 10;
    private readonly Queue<DateTime> _recent = new();

    // null = nichts schreiben (leer oder zu viele)
    public string? Line(string? body, DateTime now)
    {
        var text = OneLine(body);
        if (text.Length == 0) return null;
        lock (_recent)
        {
            while (_recent.Count > 0 && (now - _recent.Peek()).TotalMinutes >= 1) _recent.Dequeue();
            if (_recent.Count >= MaxPerMinute) return null;
            _recent.Enqueue(now);
        }
        return "page out of date: " + text;
    }

    public static string OneLine(string? body)
    {
        var sb = new StringBuilder();
        foreach (var c in body ?? "")
        {
            if (sb.Length >= MaxChars) break;
            bool gap = char.IsWhiteSpace(c) || char.IsControl(c);
            if (!gap) sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString().TrimEnd();
    }
}
