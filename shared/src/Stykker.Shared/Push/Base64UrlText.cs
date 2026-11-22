using System.Buffers.Text;

namespace Stykker.Shared.Push;

/// <summary>base64url ohne Auffüllung, wie es Browser und die Web-Push-RFCs benutzen. Nimmt auch Werte mit "=" an.</summary>
internal static class Base64UrlText
{
    public static string Encode(ReadOnlySpan<byte> data) => Base64Url.EncodeToString(data);

    public static byte[] Decode(string text) => Base64Url.DecodeFromChars(text.TrimEnd('='));
}
