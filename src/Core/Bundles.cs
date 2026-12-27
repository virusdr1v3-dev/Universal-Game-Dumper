using System.IO.Compression;

namespace GameDumper;

/// .NET programs published as a single exe carry their DLLs inside. This takes them out so they can be read.
public static class Bundle
{
    static readonly byte[] Mark = [0x8b, 0x12, 0x02, 0xb9, 0x6a, 0x61, 0x20, 0x38, 0x72, 0x7b, 0x93, 0x02, 0x14, 0xd7, 0xa0, 0x32, 0x13, 0xf5, 0xb9, 0xe6, 0xef, 0xae, 0x33, 0x18, 0xee, 0x3b, 0x2d, 0xce, 0x24, 0xb3, 0x6a, 0xae];
    public static long Header(string exe)
    {
        try
        {
            using var f = Bin.Open(exe); var b = new byte[1 << 22]; int keep = 0, n; long at = 0;
            while ((n = f.Read(b, keep, b.Length - keep)) > 0 && at < 200L << 20) { int all = keep + n, i = b.AsSpan(0, all).IndexOf(Mark); if (i >= 8) { long h = BitConverter.ToInt64(b, i - 8); return h > 0 && h < f.Length ? h : -1; } keep = Math.Min(48, all); Buffer.BlockCopy(b, all - keep, b, 0, keep); at += n; }
        }
        catch { }
        return -1;
    }
    public static int Extract(string exe, long header, string to)
    {
        using var f = Bin.Open(exe); f.Position = header; var r = new BinaryReader(f); uint major = r.ReadUInt32(); r.ReadUInt32(); int n = r.ReadInt32(); r.ReadString(); if (n is < 0 or > 100_000 || major is < 1 or > 6) throw new InvalidDataException("Unknown kind of single-file program."); if (major >= 2) { f.Position += 32; r.ReadUInt64(); }
        var l = new List<(long o, long s, long z, string p)>(); for (int i = 0; i < n; i++) { long o = r.ReadInt64(), s = r.ReadInt64(), z = major >= 6 ? r.ReadInt64() : 0; r.ReadByte(); l.Add((o, s, z, r.ReadString())); }
        var root = Path.GetFullPath(to) + Path.DirectorySeparatorChar; int k = 0;
        foreach (var (o, s, z, p) in l)
        {
            var full = Path.GetFullPath(Path.Combine(to, p.Replace('\\', '/'))); if (!full.StartsWith(root)) continue; Directory.CreateDirectory(Path.GetDirectoryName(full)!); f.Position = o; using var w = File.Create(full);
            if (z > 0) { var part = new MemoryStream(f.Bytes(z)); using var d = new DeflateStream(part, CompressionMode.Decompress); d.CopyTo(w); } else Job.Copy(f, w, s); k++;
        }
        return k;
    }
}
