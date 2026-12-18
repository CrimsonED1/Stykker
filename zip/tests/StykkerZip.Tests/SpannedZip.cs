using System.IO.Compression;

namespace StykkerZip.Tests;

/// Baut ein echtes geteiltes ZIP (.z01, .z02, …, .zip) wie ein Packprogramm:
/// Datenträgernummern und relative Offsets im Inhaltsverzeichnis werden gesetzt.
public sealed class SpannedZip : IDisposable
{
    public string Dir { get; } = Directory.CreateTempSubdirectory("stykkerzip-").FullName;
    public string Main => Path.Combine(Dir, "t.zip");
    public string Part(int n) => Path.Combine(Dir, $"t.z{n:00}");

    /// 6 Dateien zu je 300 000 Bytes, ungepackt, Teile zu 700 000 Bytes:
    /// f1 0–300k, f2 300k–600k, f3 600k–900k (über der Grenze z01/z02), f4 900k–1.2M (nur z02), …
    public SpannedZip(int files = 6, int fileSize = 300_000, int partSize = 700_000)
    {
        var ms = new MemoryStream();
        var rnd = new Random(1);
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            for (int i = 1; i <= files; i++)
            {
                var b = new byte[fileSize];
                rnd.NextBytes(b);
                using var s = zip.CreateEntry($"f{i}.bin", CompressionLevel.NoCompression).Open();
                s.Write(b);
            }
        Split(ms.ToArray(), partSize);
    }

    void Split(byte[] data, int n)
    {
        int e = LastIndexOf(data, 0x06054b50);
        uint cdOff = BitConverter.ToUInt32(data, e + 16);
        int p = (int)cdOff;
        while (BitConverter.ToUInt32(data, p) == 0x02014b50)
        {
            int nl = U16(data, p + 28), xl = U16(data, p + 30), cl = U16(data, p + 32);
            uint off = BitConverter.ToUInt32(data, p + 42);
            Put16(data, p + 34, (int)(off / n));
            BitConverter.TryWriteBytes(data.AsSpan(p + 42), (uint)(off % n));
            p += 46 + nl + xl + cl;
        }
        int last = (data.Length - 1) / n;
        Put16(data, e + 4, last);
        Put16(data, e + 6, (int)(cdOff / n));
        BitConverter.TryWriteBytes(data.AsSpan(e + 16), (uint)(cdOff % n));
        for (int i = 0; i <= last; i++)
        {
            var chunk = data.AsSpan(i * n, Math.Min(n, data.Length - i * n)).ToArray();
            File.WriteAllBytes(i == last ? Main : Part(i + 1), chunk);
        }
    }

    public void FlipByte(string file, int at)
    {
        var b = File.ReadAllBytes(file);
        b[at] ^= 0xFF;
        File.WriteAllBytes(file, b);
    }

    public void Truncate(string file, int length)
    {
        using var s = File.Open(file, FileMode.Open);
        s.SetLength(length);
    }

    static int LastIndexOf(byte[] b, uint sig)
    {
        for (int i = b.Length - 22; i >= 0; i--) if (BitConverter.ToUInt32(b, i) == sig) return i;
        return -1;
    }

    static int U16(byte[] b, int i) => b[i] | b[i + 1] << 8;
    static void Put16(byte[] b, int i, int v) { b[i] = (byte)v; b[i + 1] = (byte)(v >> 8); }

    public void Dispose()
    {
        try { Directory.Delete(Dir, true); } catch (IOException) { }
    }
}
