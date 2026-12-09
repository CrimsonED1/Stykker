using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Nt4Blazor.Components.Lite;
using Nt4Blazor.Dnc;

namespace Nt4Blazor.Prozess;

// Process data from NT4PROZ.EXE (plain text, like the DNC API).
//
//   POST /nt4/api/data          lines "YYYYMMDDhhmmssfff;Name=Wert;...", answer "OK <end> <lines> <invalid>"
//                               headers X-Nt4-Machine, X-Nt4-Token, X-Nt4-Clock, X-Nt4-Buffer, X-Nt4-Offset
//   GET  /nt4/api/data/latest   latest values as text, one line per value: MASCHINE;Name;Wert;YYYYMMDDhhmmss
//   GET  /nt4/daten             live page (static HTML with refresh, works on NT 4 and Windows 11)
public static class ProzessRoutes
{
    private const string Ascii = "text/plain; charset=us-ascii";

    public static void Map(WebApplication app)
    {
        app.MapPost("/nt4/api/data", async (HttpRequest request, DncStore keys, ProzessStore store) =>
        {
            if (!keys.TryAuthenticate(request, out var machine))
                return Results.Text("FEHLER Kein Zugang (Maschine oder Schluessel)\r\n", Ascii, statusCode: StatusCodes.Status401Unauthorized);

            var max = store.MaxBodyBytes;
            if (request.ContentLength > max)
                return Results.Text("FEHLER Zu viele Daten auf einmal\r\n", Ascii, statusCode: StatusCodes.Status413PayloadTooLarge);
            var buffer = new byte[max + 1];
            int read = 0, n;
            while (read < buffer.Length && (n = await request.Body.ReadAsync(buffer.AsMemory(read))) > 0)
                read += n;
            if (read > max)
                return Results.Text("FEHLER Zu viele Daten auf einmal\r\n", Ascii, statusCode: StatusCodes.Status413PayloadTooLarge);

            long? offset = long.TryParse(request.Headers["X-Nt4-Offset"].ToString(), NumberStyles.None,
                CultureInfo.InvariantCulture, out var o) ? o : null;
            var pufferId = request.Headers["X-Nt4-Buffer"].ToString();
            var remote = request.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "?";

            var result = store.Accept(machine, remote, buffer.AsSpan(0, read), request.Headers["X-Nt4-Clock"].ToString(),
                pufferId.Length > 0 ? pufferId : null, offset);
            return Results.Text($"OK {result.Ende} {result.Zeilen} {result.Ungueltig}\r\n", Ascii);
        });

        app.MapGet("/nt4/api/data/latest", (string? m, ProzessStore store) =>
        {
            var sb = new StringBuilder();
            foreach (var machine in store.Machines())
            {
                if (m is not null && !string.Equals(m, machine.Name, StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (var w in machine.Werte)
                    sb.Append(machine.Name).Append(';').Append(w.Name).Append(';').Append(w.Wert).Append(';')
                      .Append(w.Zeit.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)).Append("\r\n");
            }
            return Results.Text(sb.ToString(), Ascii);
        });

        app.MapGet("/nt4/daten", (string? m) => new RazorComponentResult<ProzessPage>(new { Maschine = m }));
    }
}
