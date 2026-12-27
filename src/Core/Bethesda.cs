using System.IO.Compression;
using System.Text;
using K4os.Compression.LZ4.Streams;

namespace GameDumper;

/// Archives of Morrowind, Oblivion, Skyrim, Fallout 3 to 76 and Starfield (.bsa and .ba2).
public static class Bethesda
{
    public static void Run(Job job, Game g)
    {
        foreach (var a in g.Archives)
        {
            job.Step($"Files: {Path.GetFileName(a)}"); var to = "Files/" + (g.Archives.Count > 1 ? Path.GetFileNameWithoutExtension(a) + "/" : "");
            try { using var s = Bin.Open(a); var h = s.Bytes(4); if (h.Starts("BTDX")) Ba2(job, s, to); else if (h.Starts("BSA\0")) Bsa(job, s, to); else Morrowind(job, s, to); } catch (Exception e) { job.Failed("archive", Path.GetFileName(a), e); }
        }
    }
    static byte[] Zlib(byte[] b, long size) { using var z = new ZLibStream(new MemoryStream(b), CompressionMode.Decompress); var o = new byte[size]; z.ReadExactly(o); return o; }
    static byte[] Frame(byte[] b, long size) { using var z = LZ4Stream.Decode(new MemoryStream(b)); var o = new byte[size]; z.ReadExactly(o); return o; }
    static string Text(byte[] b) => Encoding.Latin1.GetString(b);

    static void Bsa(Job job, Stream s, string to)
    {
        uint ver = s.U32(); if (ver is not (103 or 104 or 105)) throw new NotSupportedException($"BSA version {ver} isn't known."); long dirAt = s.U32(); uint flags = s.U32(); int dirs = s.I32(), files = s.I32(); s.U32(); uint names = s.U32(); s.U32();
        if ((flags & 0x40) != 0) throw new NotSupportedException("Archives of the Xbox 360 version aren't supported.");
        s.Position = dirAt; var count = new int[dirs]; for (int i = 0; i < dirs; i++) { s.I64(); count[i] = s.I32(); if (ver == 105) { s.U32(); s.I64(); } else s.U32(); }
        var l = new List<(string dir, uint size, uint at)>(files);
        foreach (var c in count) { var dir = (flags & 1) != 0 ? Text(s.Bytes(s.ReadByte())).TrimEnd('\0') : ""; for (int i = 0; i < c; i++) { s.I64(); l.Add((dir, s.U32(), s.U32())); } }
        var nm = (flags & 2) != 0 ? Text(s.Bytes(names)).Split('\0') : []; long n = 0;
        for (int i = 0; i < l.Count; i++)
        {
            job.Progress(++n, l.Count); var (dir, size, at) = l[i]; var name = (dir.Length > 0 ? dir + "/" : "") + (i < nm.Length && nm[i].Length > 0 ? nm[i] : $"{i:000000}.bin");
            try
            {
                bool packed = (flags & 4) != 0 ^ (size & 0x40000000) != 0; s.Position = at; long len = size & 0x3FFFFFFF; if ((flags & 0x100) != 0 && ver >= 104) { int k = s.ReadByte(); s.Position += k; len -= k + 1; }
                byte[] b; if (packed) { uint full = s.U32(); var z = s.Bytes(len - 4); b = full == 0 ? [] : ver == 105 ? Frame(z, full) : Zlib(z, full); } else b = s.Bytes(len);
                job.Write(to + name, b, "files");
            }
            catch (Exception e) { job.Failed("file", name, e); }
        }
    }

    static void Morrowind(Job job, Stream s, string to)
    {
        long hash = s.U32(); int n = s.I32(); var l = new (uint z, uint o)[n]; for (int i = 0; i < n; i++) l[i] = (s.U32(), s.U32()); var off = new uint[n]; for (int i = 0; i < n; i++) off[i] = s.U32(); long names = s.Position, data = 12 + hash + 8L * n;
        for (int i = 0; i < n; i++) { job.Progress(i + 1, n); s.Position = names + off[i]; var name = s.CStr(); try { job.CopyRange(s, data + l[i].o, l[i].z, to + name); job.Count("files"); } catch (Exception e) { job.Failed("file", name, e); } }
    }

    static void Ba2(Job job, Stream s, string to)
    {
        uint ver = s.U32(); var type = Text(s.Bytes(4)); int n = s.I32(); long names = s.I64(); if (ver is 2 or 3) s.I64(); bool lz4 = ver == 3 && s.U32() == 3; if (type is not ("GNRL" or "DX10")) throw new NotSupportedException($"BA2 archives of type {type} aren't supported.");
        long at = s.Position; var name = new string[n]; if (names > 0) { s.Position = names; for (int i = 0; i < n; i++) name[i] = Encoding.UTF8.GetString(s.Bytes(s.U16())); } else for (int i = 0; i < n; i++) name[i] = $"{i:000000}"; s.Position = at;
        byte[] Part(long o, uint packed, uint full) { s.Position = o; if (packed == 0) return s.Bytes(full); var z = s.Bytes(packed); if (!lz4) return Zlib(z, full); var b = new byte[full]; if (K4os.Compression.LZ4.LZ4Codec.Decode(z, b) != full) throw new InvalidDataException("Bad LZ4 data."); return b; }
        for (int i = 0; i < n; i++)
        {
            job.Progress(i + 1, n);
            if (type == "GNRL") { s.Position = at + i * 36L + 16; long o = s.I64(); uint p = s.U32(), f = s.U32(); try { job.Write(to + name[i], Part(o, p, f), "files"); } catch (Exception e) { job.Failed("file", name[i], e); } continue; }
            s.Position = at; s.Position += 12; s.ReadByte(); int chunks = s.ReadByte(); s.U16(); int h = s.U16(), w = s.U16(), mips = s.ReadByte(), fmt = s.ReadByte(), cube = s.ReadByte(); s.ReadByte(); var c = new List<(long, uint, uint)>(); for (int k = 0; k < chunks; k++) { c.Add((s.I64(), s.U32(), s.U32())); s.I64(); } at = s.Position;
            try { using var o = new MemoryStream(); o.Write(Dds(w, h, mips, fmt, (cube & 1) != 0)); foreach (var (a, p, f) in c) o.Write(Part(a, p, f)); job.Write(to + name[i], o.ToArray(), "files"); } catch (Exception e) { job.Failed("file", name[i], e); }
        }
    }

    /// The archive leaves out the header that a .dds file begins with; this writes it again.
    static byte[] Dds(int w, int h, int mips, int fmt, bool cube)
    {
        var m = new MemoryStream(); var o = new BinaryWriter(m); int block = fmt is 71 or 72 or 80 or 81 ? 8 : 16; bool bc = fmt is >= 70 and <= 84 or >= 94 and <= 99;
        o.Write("DDS "u8); o.Write(124); o.Write(0x1007 | 0x20000 | (bc ? 0x80000 : 8)); o.Write(h); o.Write(w); o.Write(bc ? Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * block : w * 4); o.Write(1); o.Write(mips); for (int i = 0; i < 11; i++) o.Write(0);
        o.Write(32); o.Write(4); o.Write("DX10"u8); for (int i = 0; i < 5; i++) o.Write(0); o.Write(0x1000 | 0x400000 | 8); o.Write(cube ? 0xFE00 : 0); o.Write(0); o.Write(0); o.Write(0); o.Write(fmt); o.Write(3); o.Write(cube ? 4 : 0); o.Write(1); o.Write(0); return m.ToArray();
    }
}
