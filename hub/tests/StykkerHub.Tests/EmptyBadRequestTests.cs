using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using StykkerHub.Server;

namespace StykkerHub.Tests;

// Eine leere 400 einer Schnittstelle bekommt { ok:false, message }, alles andere bleibt leer.
public class EmptyBadRequestTests
{
    private static async Task<string> Run(int status, string path)
    {
        var http = new DefaultHttpContext();
        http.Request.Path = path;
        http.Response.StatusCode = status;
        http.Response.Body = new MemoryStream();
        await EmptyBadRequest.WriteAsync(new StatusCodeContext(http, new StatusCodePagesOptions(), _ => Task.CompletedTask));
        http.Response.Body.Position = 0;
        return await new StreamReader(http.Response.Body).ReadToEndAsync();
    }

    [Theory]
    [InlineData("/api/hub/requests/approve")]
    [InlineData("/sys/api/process/end")]
    [InlineData("/meshshare/api/folder")]
    public async Task AnEmpty400OfAnApiGetsAMessage(string path)
    {
        using var json = JsonDocument.Parse(await Run(400, path));
        Assert.False(json.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(EmptyBadRequest.Message, json.RootElement.GetProperty("message").GetString());
    }

    [Theory]
    [InlineData(400, "/hub")]
    [InlineData(404, "/api/hub/devices/x")]
    [InlineData(403, "/sys/api/process/end")]
    public async Task OtherAnswersStayEmpty(int status, string path) => Assert.Equal("", await Run(status, path));
}
