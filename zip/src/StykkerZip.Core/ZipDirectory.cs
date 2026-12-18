using System.Text;

namespace StykkerZip.Core;

/// Liest das zentrale Inhaltsverzeichnis eines geteilten ZIPs (.z01 … .zip).
/// 7-Zip nennt bei geteilten Archiven den Teil einer Datei nicht und gibt den Offset nur relativ zu diesem Teil an,
/// deshalb wird hier selbst gelesen: je Datei die Startposition im zusammengesetzten Strom und die belegte Länge.
public static class ZipDirectory
{
    static ZipDirectory() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    const uint EndSig = 0x06054b50, Zip64LocSig = 0x07064b50, Zip64EndSig = 0x06064b50, EntrySig = 0x02014b50;

    public static Dictionary<string, (long Start, long Length)> Read(IReadOnlyList<FileInfo> parts, long[] starts)
    {
        var last = parts[^1];
        var tail = ReadTail(last);
        int e = LastIndexOf(tail, EndSig);
        if (e < 0) throw new InvalidDataException("End of central directory not found.");

        long cdDisk = U16(tail, e + 6);
        long cdSize = U32(tail, e + 12), cdOff = U32(tail, e + 16);

        int loc = e - 20;
        if (loc >= 0 && U32(tail, loc) == Zip64LocSig)
        {
            int z64Disk = (int)U32(tail, loc + 4);
            long z64Off = (long)U64(tail, loc + 8);
            var rec = ReadGlobal(parts, starts, starts[Clamp(z64Disk, parts)] + z64Off, 56);
            if (U32(rec, 0) == Zip64EndSig)
            {
                cdDisk = U32(rec, 20);
                cdSize = (long)U64(rec, 40);
                cdOff = (long)U64(rec, 48);
            }
        }

        var cd = ReadGlobal(parts, starts, starts[Clamp(cdDisk, parts)] + cdOff, checked((int)cdSize));
        var result = new Dictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase);
        int p = 0;
        while (p + 46 <= cd.Length && U32(cd, p) == EntrySig)
        {
            int flags = U16(cd, p + 8);
            long comp = U32(cd, p + 20), uncomp = U32(cd, p + 24);
            int nl = U16(cd, p + 28), xl = U16(cd, p + 30), cl = U16(cd, p + 32);
            long disk = U16(cd, p + 34), rel = U32(cd, p + 42);
            var enc = (flags & 0x800) != 0 ? Encoding.UTF8 : Encoding.GetEncoding(437);
            string name = Normalize(enc.GetString(cd, p + 46, nl));

            // ZIP64-Extrafeld: nur die Werte mit Platzhalter, in fester Reihenfolge
            int x = p + 46 + nl, xe = x + xl;
            while (x + 4 <= xe)
            {
                int id = U16(cd, x), len = U16(cd, x + 2), q = x + 4;
                if (id == 1)
                {
                    if (uncomp == 0xFFFFFFFF) q += 8;
                    if (comp == 0xFFFFFFFF) { comp = (long)U64(cd, q); q += 8; }
                    if (rel == 0xFFFFFFFF) { rel = (long)U64(cd, q); q += 8; }
                    if (disk == 0xFFFF) disk = U32(cd, q);
                }
                x += 4 + len;
            }

            // Lokaler Kopf (30 Bytes + Name + Extra, geschätzt) und Daten
            if (name.Length > 0) result[name] = (starts[Clamp(disk, parts)] + rel, 30 + nl + xl + comp);
            p += 46 + nl + xl + cl;
        }
        return result;
    }

    /// Anzahl Teile laut ZIP-Ende (Nummer des letzten Datenträgers + 1), oder -1, wenn nicht lesbar.
    public static int ExpectedParts(FileInfo last)
    {
        try
        {
            var tail = ReadTail(last);
            int e = LastIndexOf(tail, EndSig);
            if (e < 0) return -1;
            long disk = U16(tail, e + 4);
            int loc = e - 20;
            if (disk == 0xFFFF && loc >= 0 && U32(tail, loc) == Zip64LocSig) disk = U32(tail, loc + 16) - 1;
            return (int)disk + 1;
        }
        catch (IOException) { return -1; }
    }

    public static string Normalize(string path) => path.Replace('\\', '/').TrimEnd('/');

    static int Clamp(long disk, IReadOnlyList<FileInfo> parts) => (int)Math.Min(disk, parts.Count - 1);

    static byte[] ReadTail(FileInfo f)
    {
        int n = (int)Math.Min(f.Length, 70000);
        return ReadAt(f, f.Length - n, n);
    }

    static byte[] ReadGlobal(IReadOnlyList<FileInfo> parts, long[] starts, long pos, int len)
    {
        var buf = new byte[len];
        int done = 0;
        for (int i = 0; i < parts.Count && done < len; i++)
        {
            long a = starts[i], b = a + parts[i].Length, at = pos + done;
            if (at < a || at >= b) continue;
            int n = (int)Math.Min(len - done, b - at);
            ReadAt(parts[i], at - a, n).CopyTo(buf, done);
            done += n;
        }
        if (done < len) throw new InvalidDataException("Central directory is incomplete (a part is too short?).");
        return buf;
    }

    static byte[] ReadAt(FileInfo f, long off, int len)
    {
        using var s = f.OpenRead();
        s.Position = off;
        var b = new byte[len];
        s.ReadExactly(b);
        return b;
    }

    static int LastIndexOf(byte[] b, uint sig)
    {
        for (int i = b.Length - 22; i >= 0; i--) if (U32(b, i) == sig) return i;
        return -1;
    }

    static int U16(byte[] b, int i) => b[i] | b[i + 1] << 8;
    static uint U32(byte[] b, int i) => BitConverter.ToUInt32(b, i);
    static ulong U64(byte[] b, int i) => BitConverter.ToUInt64(b, i);
}
