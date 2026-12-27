using System.Text;
using AssetsTools.NET.Texture;

namespace GameDumper;

/// Content of XNA, MonoGame and FNA games (.xnb): images, sound, fonts, and text.
public static class Xnb
{
    public static bool Any(string root) { try { return Directory.EnumerateFiles(root, "*.xnb", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6 }).Any(); } catch { return false; } }

    public static void Folder(Job job, string root)
    {
        var files = Directory.EnumerateFiles(root, "*.xnb", SearchOption.AllDirectories).ToList(); if (files.Count == 0) return; long n = 0; var other = new Dictionary<string, int>(); var gate = new object();
        job.Step("Images, sound and fonts");
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Job.Threads }, f =>
        {
            var rel = Path.ChangeExtension(Path.GetRelativePath(root, f).Replace('\\', '/'), null);
            try { var kind = One(job, File.ReadAllBytes(f), rel, Path.GetDirectoryName(f)!); if (kind != null) lock (gate) other[kind] = other.GetValueOrDefault(kind) + 1; } catch (Exception e) { job.Failed("content file", rel, e); }
            job.Progress(Interlocked.Increment(ref n), files.Count);
        });
        if (other.Count > 0) { job.Note($"{other.Values.Sum()} content files are of kinds that aren't converted: {string.Join(", ", other.OrderByDescending(o => o.Value).Take(6).Select(o => $"{o.Key} ({o.Value})"))}."); }
    }

    public static byte[] Unpack(byte[] b)
    {
        if (!b.Starts("XNB")) throw new InvalidDataException("Not an XNB file."); int flags = b[5]; if ((flags & 0xC0) == 0) return b[10..]; int total = BitConverter.ToInt32(b, 10); if (total < 0 || total > 1 << 30) throw new InvalidDataException("Bad size.");
        if ((flags & 0x40) != 0) { var o = new byte[total]; if (K4os.Compression.LZ4.LZ4Codec.Decode(b.AsSpan(14), o) < 0) throw new InvalidDataException("Bad LZ4 data."); return o; }
        var dec = new Xna.LzxDecoder(16); using var src = new MemoryStream(b) { Position = 14 }; using var dst = new MemoryStream(total);
        while (src.Position < b.Length && dst.Length < total)
        {
            int hi = src.ReadByte(), frame = 0x8000, block; if (hi == 0xFF) { hi = src.ReadByte(); frame = hi << 8 | src.ReadByte(); hi = src.ReadByte(); } block = hi << 8 | src.ReadByte(); if (block <= 0 || frame <= 0) break;
            long next = src.Position + block; if (dec.Decompress(src, block, dst, frame) != 0) throw new InvalidDataException("Bad LZX data."); src.Position = next;
        }
        return dst.ToArray();
    }

    /// Returns the type's name when it isn't one that can be converted.
    static string? One(Job job, byte[] file, string rel, string dir)
    {
        var s = new MemoryStream(Unpack(file)); var r = new BinaryReader(s); int k = r.Read7BitEncodedInt(); var readers = new string[k]; for (int i = 0; i < k; i++) { readers[i] = r.ReadString(); r.ReadInt32(); }
        int shared = r.Read7BitEncodedInt(); int t = r.Read7BitEncodedInt(); if (t == 0) return null; var name = Short(readers[t - 1]);
        switch (name)
        {
            case "Texture2DReader": if (job.Wants(Want.Images)) { var (px, w, h) = Texture(r); Png.Save(job.PathFor($"Images/{rel}.png"), px, w, h, false); job.Count("images"); } return null;
            case "SoundEffectReader": if (job.Wants(Want.Audio)) { var fmt = r.ReadBytes(r.ReadInt32()); var d = r.ReadBytes(r.ReadInt32()); job.Write($"Audio/{rel}.wav", Wav(fmt, d, file[3] == (byte)'x'), "sounds"); } return null;
            case "SongReader": if (job.Wants(Want.Audio)) { var p = r.ReadString().Replace('\\', '/'); var full = Path.Combine(dir, p); if (File.Exists(full)) { File.Copy(full, job.PathFor($"Audio/{rel}{Path.GetExtension(p)}"), true); job.Count("sounds"); } else job.Failed("song", $"{rel}: {p} is missing"); } return null;
            case "SpriteFontReader": if (job.Wants(Want.Images)) { if (r.Read7BitEncodedInt() is var q && q > 0 && Short(readers[q - 1]) == "Texture2DReader") { var (px, w, h) = Texture(r); Png.Save(job.PathFor($"Images/Fonts/{rel}.png"), px, w, h, false); job.Count("font sheets"); } } return null;
            case "EffectReader": if (job.Wants(Want.Data)) job.Write($"Data/Shaders/{rel}.fxb", r.ReadBytes(r.ReadInt32()), "shaders"); return null;
            case "StringReader": if (job.Wants(Want.Data)) job.Write($"Data/{rel}.txt", r.ReadString(), "text files"); return null;
            case "DictionaryReader" or "ListReader" or "ArrayReader":
                if (!job.Wants(Want.Data)) return null; var v = Generic(r, readers, readers[t - 1]); if (v == null) return name + " of its own types"; job.Write($"Data/{rel}.json", System.Text.Json.JsonSerializer.Serialize(v, Job.Json), "data files"); return null;
            default: return name;
        }
    }
    static string Short(string full) { var n = full.Split('`')[0].Split(',')[0]; return n[(n.LastIndexOf('.') + 1)..]; }

    /// Tables of plain values, such as the texts and item lists of many games.
    static object? Generic(BinaryReader r, string[] readers, string type)
    {
        var args = System.Text.RegularExpressions.Regex.Matches(type, @"\[(System\.(?:String|Int32|Single|Boolean|Int64|Double|Byte))\b").Select(m => m.Groups[1].Value).ToList(); var kind = Short(type);
        object? Read(string t) { if (t == "System.String") { int q = r.Read7BitEncodedInt(); return q == 0 ? null : r.ReadString(); } return t switch { "System.Int32" => r.ReadInt32(), "System.Single" => r.ReadSingle(), "System.Boolean" => r.ReadBoolean(), "System.Int64" => r.ReadInt64(), "System.Double" => r.ReadDouble(), _ => r.ReadByte() }; }
        if (kind == "DictionaryReader") { if (args.Count != 2) return null; int n = r.ReadInt32(); var d = new Dictionary<string, object?>(); for (int i = 0; i < n; i++) { var key = Read(args[0])?.ToString() ?? ""; d[key] = Read(args[1]); } return d; }
        if (args.Count != 1) return null; { int n = r.ReadInt32(); var l = new List<object?>(); for (int i = 0; i < n; i++) l.Add(Read(args[0])); return l; }
    }

    static (byte[], int, int) Texture(BinaryReader r)
    {
        int fmt = r.ReadInt32(), w = r.ReadInt32(), h = r.ReadInt32(), mips = r.ReadInt32(); var d = r.ReadBytes(r.ReadInt32());
        byte[] Dec(TextureFormat f) => TextureFile.DecodeManagedData(d, f, w, h, false) ?? throw new NotSupportedException("The image couldn't be decoded.");
        if (d.Length == 0 || w <= 0 || h <= 0) throw new InvalidDataException("Empty image."); byte[] Map(int size, Action<int, byte[], int> f) { var o = new byte[w * h * 4]; for (int i = 0; i < w * h; i++) f(i * size, o, i * 4); return o; } static byte X(int v, int bits) => (byte)(v * 255 / ((1 << bits) - 1));
        return (fmt switch
        {
            0 => d, 1 => Map(2, (i, o, k) => { int v = BitConverter.ToUInt16(d, i); o[k] = X(v >> 11, 5); o[k + 1] = X(v >> 5 & 63, 6); o[k + 2] = X(v & 31, 5); o[k + 3] = 255; }), 2 => Map(2, (i, o, k) => { int v = BitConverter.ToUInt16(d, i); o[k] = X(v >> 10 & 31, 5); o[k + 1] = X(v >> 5 & 31, 5); o[k + 2] = X(v & 31, 5); o[k + 3] = (byte)((v >> 15) * 255); }), 3 => Map(2, (i, o, k) => { int v = BitConverter.ToUInt16(d, i); o[k] = X(v >> 8 & 15, 4); o[k + 1] = X(v >> 4 & 15, 4); o[k + 2] = X(v & 15, 4); o[k + 3] = X(v >> 12, 4); }),
            4 or 28 => Dec(TextureFormat.DXT1), 5 => Dxt3(d, w, h), 6 or 32 => Dec(TextureFormat.DXT5), 12 => Map(1, (i, o, k) => { o[k] = o[k + 1] = o[k + 2] = 255; o[k + 3] = d[i]; }), _ => throw new NotSupportedException($"Image format {fmt} is not supported.")
        }, w, h);
    }

    public static byte[] Dxt3(byte[] d, int w, int h)
    {
        var o = new byte[w * h * 4]; int p = 0;
        for (int by = 0; by < h; by += 4) for (int bx = 0; bx < w; bx += 4, p += 16)
        {
            if (p + 16 > d.Length) return o; ulong a = BitConverter.ToUInt64(d, p); int c0 = BitConverter.ToUInt16(d, p + 8), c1 = BitConverter.ToUInt16(d, p + 10); uint ix = BitConverter.ToUInt32(d, p + 12); var c = new int[4, 3];
            void Set(int i, int v) { c[i, 0] = (v >> 11) * 255 / 31; c[i, 1] = (v >> 5 & 63) * 255 / 63; c[i, 2] = (v & 31) * 255 / 31; } Set(0, c0); Set(1, c1); for (int k = 0; k < 3; k++) { c[2, k] = (2 * c[0, k] + c[1, k]) / 3; c[3, k] = (c[0, k] + 2 * c[1, k]) / 3; }
            for (int i = 0; i < 16; i++) { int x = bx + i % 4, y = by + i / 4; if (x >= w || y >= h) continue; int q = (y * w + x) * 4, z = (int)(ix >> 2 * i & 3); o[q] = (byte)c[z, 0]; o[q + 1] = (byte)c[z, 1]; o[q + 2] = (byte)c[z, 2]; o[q + 3] = (byte)((int)(a >> 4 * i & 15) * 17); }
        }
        return o;
    }

    static byte[] Wav(byte[] fmt, byte[] d, bool big) { var m = new MemoryStream(); var w = new BinaryWriter(m); w.Write("RIFF"u8); w.Write(20 + fmt.Length + d.Length); w.Write("WAVEfmt "u8); w.Write(fmt.Length); w.Write(fmt); w.Write("data"u8); w.Write(d.Length); w.Write(d); return m.ToArray(); }
}
