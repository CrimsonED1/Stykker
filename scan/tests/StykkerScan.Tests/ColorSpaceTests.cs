using StykkerScan.Module;

namespace StykkerScan.Tests;

// Der Farbraum kommt aus dem SOF-Abschnitt; davor können andere Abschnitte und Füllbytes stehen
public class ColorSpaceTests
{
    private static readonly byte[] Soi = [0xFF, 0xD8];
    private static readonly byte[] App0 = [0xFF, 0xE0, 0x00, 0x06, 0x4A, 0x46, 0x49, 0x46];
    private static byte[] Sof(byte marker, int channels) => [0xFF, marker, 0x00, 0x0B, 0x08, 0x00, 0x02, 0x00, 0x02, (byte)channels, 0x01, 0x11, 0x00];
    private static readonly byte[] Eoi = [0xFF, 0xD9];

    [Theory]
    [InlineData(1, "DeviceGray")]
    [InlineData(3, "DeviceRGB")]
    public void The_channels_of_the_frame_decide(int channels, string expected) =>
        Assert.Equal(expected, PdfBuilder.ColorSpace([.. Soi, .. App0, .. Sof(0xC0, channels), .. Eoi]));

    [Fact]
    public void A_progressive_frame_counts_too() =>
        Assert.Equal("DeviceGray", PdfBuilder.ColorSpace([.. Soi, .. Sof(0xC2, 1), .. Eoi]));

    [Fact]
    public void Fill_bytes_before_a_marker_are_skipped() =>
        Assert.Equal("DeviceGray", PdfBuilder.ColorSpace([.. Soi, .. App0, 0xFF, 0xFF, .. Sof(0xC0, 1), .. Eoi]));

    [Fact]
    public void The_huffman_table_is_not_mistaken_for_a_frame() =>
        Assert.Equal("DeviceGray", PdfBuilder.ColorSpace([.. Soi, 0xFF, 0xC4, 0x00, 0x09, 0, 1, 1, 1, 1, 1, 1, .. Sof(0xC0, 1), .. Eoi]));

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0xFF, 0xD8 })]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x00, 0x00 })]
    public void A_broken_or_short_jpeg_falls_back_to_rgb(byte[] jpeg) =>
        Assert.Equal("DeviceRGB", PdfBuilder.ColorSpace(jpeg));
}
