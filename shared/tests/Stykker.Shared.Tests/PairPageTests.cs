using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Stykker.Pairing;
using Stykker.Shared.Web;

namespace Stykker.Shared.Tests;

// /pair im echten HTTP-Lauf. X-Forwarded-For macht die Anfrage von 127.0.0.1 zu einer von außen (TrustLocalProxy).
// Anlass: eine App auf dem Home-Bildschirm, auf /pair angelegt, fragte bei jedem Öffnen wieder nach einem Code.
public sealed class PairPageTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "stykker-pair-" + Guid.NewGuid().ToString("N"));
    private PairingService _pairing = null!;
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _pairing = new PairingService(new PairingStore(Path.Combine(_dir, "devices.json")));
        _pairing.SetRemote(true);
        (_app, _http) = await Start(new PairingGateOptions("hud", "StykkerHub", Home: "/hub", Manifest: "/manifest.webmanifest"));
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
        Directory.Delete(_dir, true);
    }

    private async Task<(WebApplication, HttpClient)> Start(PairingGateOptions options)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        PairingGate.Use(app, _pairing, options);
        app.MapGet("/hub", () => "hub");
        await app.StartAsync();
        return (app, new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) });
    }

    private static async Task<(HttpStatusCode Status, string? To, string Body)> Get(HttpClient http, string path, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Forwarded-For", "192.0.2.7");
        if (token != null) request.Headers.Add("Cookie", $"{PairingGate.CookieName}={token}");
        using var response = await http.SendAsync(request);
        return (response.StatusCode, response.Headers.Location?.ToString(), await response.Content.ReadAsStringAsync());
    }

    private string Paired(string module = "hud") => _pairing.Pair(_pairing.Code, "Safari on iPhone", "192.0.2.7", module)!.Value.Token;

    [Theory]
    [InlineData("/pair", "hud")]
    [InlineData("/pair?code=000000", "hud")]   // ein alter Code in der Adresse
    [InlineData("/pair", "llm")]                // an StykkerLLM angemeldet: dasselbe Cookie, dieselbe Ablage
    public async Task A_paired_device_goes_home_instead_of_seeing_the_sign_in_page(string path, string module)
    {
        var token = Paired(module);
        var (status, to, _) = await Get(_http, path, token);
        Assert.Equal((HttpStatusCode.Redirect, "/hub"), (status, to));
        Assert.Equal("hub", (await Get(_http, "/hub", token)).Body);   // kein Kreis
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-token")]
    public async Task Other_devices_still_see_it_and_an_app_added_there_starts_at_the_hub(string? token)
    {
        var (status, _, body) = await Get(_http, "/pair", token);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Enter the code from your PC", body);
        Assert.Contains("<link rel=\"manifest\" href=\"/manifest.webmanifest\">", body);
    }

    [Fact]
    public async Task A_removed_device_has_to_sign_in_again()
    {
        var token = Paired();
        _pairing.RemoveToken(token);
        Assert.Equal("/pair", (await Get(_http, "/hub", token)).To);
        Assert.Equal(HttpStatusCode.OK, (await Get(_http, "/pair", token)).Status);
    }

    [Fact]
    public async Task Without_a_manifest_the_page_names_none()
    {
        var (app, http) = await Start(new PairingGateOptions("sys", "StykkerSYS"));
        await using (app)
        using (http)
            Assert.DoesNotContain("rel=\"manifest\"", (await Get(http, "/pair", null)).Body);
    }
}
