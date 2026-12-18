using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;

namespace StykkerHub.Server;

// Eine leere 400 einer Schnittstelle (kaputtes JSON, fehlender oder falscher Parameter: die Bindung von ASP.NET
// antwortet dann ohne Text) bekommt eine Meldung im Format der übrigen Antworten. Andere Antworten bleiben, wie sie sind.
public static class EmptyBadRequest
{
    public const string Message = "The request could not be read: check its parameters and its JSON body.";

    public static async Task WriteAsync(StatusCodeContext context)
    {
        var http = context.HttpContext;
        if (http.Response.StatusCode != StatusCodes.Status400BadRequest) return;
        if (http.Request.Path.Value?.Contains("/api/", StringComparison.OrdinalIgnoreCase) != true) return;
        http.Response.ContentType = "application/json; charset=utf-8";
        await http.Response.WriteAsJsonAsync(new { ok = false, message = Message });
    }
}
