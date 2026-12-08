using StykkerHub.Server;

namespace StykkerHub.Tests;

// Der QR-Code nimmt nur eine eigene Adresse; ohne Adresse sagt die 400-Antwort, was fehlt.
public class HubQrTests
{
    private static readonly string[] Names = ["127.0.0.1", "pc.example"];

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void AMissingAddressSaysWhatIsMissing(string? address) =>
        Assert.StartsWith("Choose an address", HubQr.AddressProblem(address, Names));

    [Fact]
    public void AForeignAddressIsRefused() =>
        Assert.Equal("That address is not one of this PC's addresses.", HubQr.AddressProblem("192.0.2.10", Names));

    [Fact]
    public void AnOwnAddressIsFineInAnyCase() => Assert.Null(HubQr.AddressProblem("PC.Example", Names));
}
