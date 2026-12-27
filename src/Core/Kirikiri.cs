using System.IO.Compression;
using System.Text;

namespace GameDumper;

/// Kirikiri, the engine of many visual novels: .xp3 archives, scripts in odd encodings, and TLG pictures.
public static class Kirikiri
{
    static readonly byte[] Magic = [0x58, 0x50, 0x33, 0x0D, 0x0A, 0x20, 0x0A, 0x1A, 0x8B, 0x67, 0x01];
    public static bool Is(string f) => Bin.Head(f, 11).AsSpan().SequenceEqual(Magic);
    sealed record Item(string Name, List<(bool zip, long off, long real, long packed)> Parts, bool Hidden, uint Sum);

    public static void Run(Job job, Game g)
    {
        long hidden = 0; bool many = g.Archives.Count > 1;
        foreach (var a in g.Archives)
        {
            job.Step($"Content of {Path.GetFileName(a)}"); var top = many ? Path.GetFileNameWithoutExtension(a) + "/" : "";
            try
            {
                using var s = Bin.Open(a); var list = Index(s); long n = 0;
                foreach (var x in list)
                {
                    job.Progress(++n, list.Count); if (x.Name.Length > 260 || x.Name.Contains("$$$ This is a protected archive")) continue;
                    try
                    {
                        using var m = new MemoryStream(); foreach (var (zip, off, real, packed) in x.Parts) { s.Position = off; if (!zip) Job.Copy(s, m, real); else { using var z = new ZLibStream(new MemoryStream(s.Bytes(packed)), CompressionMode.Decompress); z.CopyTo(m); } } var b = m.ToArray();
                        // The archive keeps a checksum of the plain file, so a scrambled one gives itself away.
                        if (x.Sum != 0 && Adler(b) != x.Sum) { hidden++; job.Failed("file", $"{Path.GetFileName(a)}: {x.Name} is encrypted with the game's own method"); continue; }
                        Put(job, top + x.Name, b);
                    }
                    catch (Exception e) { job.Failed("file", x.Name, e); }
                }
            }
            catch (Exception e) { job.Failed("archive", Path.GetFileName(a), e); }
        }
        if (hidden > 0) job.Note($"{hidden:n0} files are encrypted with a method that only this game uses. They were left out.");
    }

    static void Put(Job job, string name, byte[] b)
    {
        if (job.Wants(Want.Files)) job.Write("Files/" + name, b, "files"); var ext = Path.GetExtension(name).ToLowerInvariant(); var kind = Loose.KindOf(name);
        if (ext is ".ks" or ".tjs" or ".asd" or ".ma" or ".func" || kind == Want.Data && ext is ".txt" or ".csv" or ".ini") { bool code = ext is not (".txt" or ".csv" or ".ini"); if (!job.Wants(code ? Want.Code : Want.Data)) return; if (b.Starts("TJS2100\0") || b.Starts("TJS2")) { job.Failed("script", name + " is compiled (TJS2 bytecode), which can't be turned back"); return; } job.Write((code ? "Code/" : "Data/") + name, Encoding.UTF8.GetBytes(Text(b)), code ? "scripts" : "data files"); }
        else if (kind == Want.Images && job.Wants(Want.Images)) { if (Textures.Odd.Contains(ext)) { try { Textures.Read(b, ext).Save(job.PathFor("Images/" + Path.ChangeExtension(name, ".png"))); job.Count("images"); } catch (Exception e) { job.Failed("image", name, e); } } else job.Write("Images/" + name, b, "images"); }
        else if (kind == Want.Audio && job.Wants(Want.Audio)) job.Write("Audio/" + name, b, "sounds"); else if (kind == Want.Data && job.Wants(Want.Data)) job.Write("Data/" + name, b, "data files");
    }

    /// Scripts are UTF-16, UTF-8, Japanese Shift-JIS, or put through one of Kirikiri's two simple scramblers.
    public static string Text(byte[] b)
    {
        if (b.Length >= 5 && b[0] == 0xFE && b[1] == 0xFE && b[3] == 0xFF && b[4] == 0xFE)
        {
            if (b[2] == 2) { var z = new MemoryStream(b, 21, b.Length - 21); using var d = new ZLibStream(z, CompressionMode.Decompress); using var o = new MemoryStream(); d.CopyTo(o); return Encoding.Unicode.GetString(o.ToArray()); }
            var t = b[5..]; for (int i = 0; i + 1 < t.Length; i += 2) { int c = t[i] | t[i + 1] << 8; if (b[2] == 0) { if (c >= 0x20) c ^= (c & 0xFE) << 8 ^ 1; } else if (b[2] == 1) c = (c & 0xAAAA) >> 1 | (c & 0x5555) << 1; else throw new NotSupportedException("Unknown script scrambler."); t[i] = (byte)c; t[i + 1] = (byte)(c >> 8); } return Encoding.Unicode.GetString(t);
        }
        if (b.Length > 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, b.Length - 2); if (b.Length > 3 && b[0] == 0xEF && b[1] == 0xBB) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
        try { return new UTF8Encoding(false, true).GetString(b); } catch { return Tools.Japanese.GetString(b); }
    }

    static List<Item> Index(Stream s)
    {
        s.Position = 11; long at = s.I64(); s.Position = at; var l = new List<Item>();
        while (true)
        {
            int flag = s.ReadByte(); if (flag < 0) break; byte[] b; if ((flag & 7) == 1) { long packed = s.I64(), real = s.I64(); using var z = new ZLibStream(new MemoryStream(s.Bytes(packed)), CompressionMode.Decompress); using var m = new MemoryStream(); z.CopyTo(m); b = m.ToArray(); } else if ((flag & 7) == 0) b = s.Bytes(s.I64()); else throw new InvalidDataException("The archive's index is of an unknown kind.");
            using var t = new MemoryStream(b);
            while (t.Position + 12 <= t.Length)
            {
                var id = Encoding.ASCII.GetString(t.Bytes(4)); long size = t.I64(), end = t.Position + size; if (id != "File") { t.Position = end; continue; } string name = ""; bool hide = false; uint sum = 0; var parts = new List<(bool, long, long, long)>();
                while (t.Position + 12 <= end) { var c = Encoding.ASCII.GetString(t.Bytes(4)); long cs = t.I64(), ce = t.Position + cs; if (c == "info") { hide = (t.U32() & 0x80000000) != 0; t.I64(); t.I64(); int n = t.U16(); name = Encoding.Unicode.GetString(t.Bytes(Math.Min(n * 2, ce - t.Position))); } else if (c == "segm") while (t.Position + 28 <= ce) { uint f = t.U32(); long o = t.I64(), r = t.I64(), p = t.I64(); parts.Add(((f & 7) == 1, o, r, p)); } else if (c == "adlr") sum = t.U32(); t.Position = ce; }
                t.Position = end; if (name.Length > 0) l.Add(new(name.Replace('\\', '/'), parts, hide, sum));
            }
            if ((flag & 0x80) == 0) break; s.Position = s.I64();
        }
        return l;
    }
    static uint Adler(byte[] b) { uint x = 1, y = 0; int i = 0; while (i < b.Length) { int e = Math.Min(b.Length, i + 3800); for (; i < e; i++) { x += b[i]; y += x; } x %= 65521; y %= 65521; } return y << 16 | x; }
}
