using Stykker.Pairing;

namespace Stykker.Pairing.Tests;

// Der Schalter "pairingRequired" in stykker.json: nur ein ausdrückliches false schaltet die Kopplung ab, für alle Module.
public sealed class PairingSwitchTests : IDisposable
{
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private string File(string text)
    {
        var file = Path.Combine(_folder.Root, "stykker.json");
        System.IO.File.WriteAllText(file, text);
        return file;
    }

    [Theory]
    [InlineData("""{ "pairingRequired": false }""", false)]
    [InlineData("""{ "pairingRequired": true }""", true)]
    [InlineData("""{ "modules": [] }""", true)]
    [InlineData("""{ "pairingRequired": "false" }""", true)]
    [InlineData("""{ "pairingRequired": 0 }""", true)]
    [InlineData("""{ "modules": [ { "id": "llm", "pairingRequired": false } ] }""", true)]
    [InlineData("""[ { "pairingRequired": false } ]""", true)]
    [InlineData("{ kaputt", true)]
    [InlineData("", true)]
    [InlineData("""{ /* Kommentar */ "pairingRequired": false, }""", false)]
    public void OnlyExplicitFalseTurnsPairingOff(string json, bool required) =>
        Assert.Equal(required, PairingSwitch.Read(File(json)));

    [Fact]
    public void MissingFile_PairingOn()
    {
        Assert.True(PairingSwitch.Read(Path.Combine(_folder.Root, "missing.json")));
        Assert.True(new PairingSwitch(Path.Combine(_folder.Root, "missing.json")).Required);
    }

    [Fact]
    public void Switch_FollowsFileWithoutRestart()
    {
        var file = File("""{ "pairingRequired": true }""");
        var sw = new PairingSwitch(file);
        Assert.True(sw.Required);
        System.IO.File.WriteAllText(file, """{ "pairingRequired": false, "x": 1 }""");
        Assert.False(sw.Required);
        System.IO.File.Delete(file);
        Assert.True(sw.Required);
    }

    [Fact]
    public void RemoteRole_WithoutPairing_IsAdminForEveryone()
    {
        var store = new PairingStore(Path.Combine(_folder.Root, "pairing.dat"));
        bool required = true;
        var service = new PairingService(store, pairingRequired: () => required);
        Assert.Null(service.RemoteRole(null, "sys"));
        Assert.Null(service.RemoteRole("unbekannt", "sys"));
        required = false;
        Assert.False(service.PairingRequired);
        Assert.Equal(PairingRoles.Admin, service.RemoteRole(null, "sys"));
        // RoleOf selbst bleibt die Rolle des Geräts
        Assert.Null(service.RoleOf(null, "sys"));
    }

    [Fact]
    public void Service_WithoutSwitch_RequiresPairing() =>
        Assert.True(new PairingService(new PairingStore(Path.Combine(_folder.Root, "pairing.dat"))).PairingRequired);
}
