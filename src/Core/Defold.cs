using System.Buffers.Binary;
using System.Text;
using AssetsTools.NET.Texture;

namespace GameDumper;

/// Just enough of Google's protocol buffers: a message as a list of numbered fields.
public sealed class Proto
{
    readonly List<(int id, ulong num, byte[]? data)> _f = [];
    public Proto(byte[] b)
    {
        int i = 0; ulong V() { ulong r = 0; int s = 0; while (true) { byte c = b[i++]; r |= (ulong)(c & 127) << s; if (c < 128) return r; s += 7; if (s > 63) throw new InvalidDataException("Bad number."); } }
        while (i < b.Length)
        {
            ulong k = V(); int id = (int)(k >> 3); switch (k & 7) { case 0: _f.Add((id, V(), null)); break; case 1: _f.Add((id, BitConverter.ToUInt64(b, i), null)); i += 8; break; case 5: _f.Add((id, BitConverter.ToUInt32(b, i), null)); i += 4; break; case 2: int n = checked((int)V()); if (n < 0 || n > b.Length - i) throw new InvalidDataException("Bad length."); _f.Add((id, 0, b[i..(i + n)])); i += n; break; default: throw new InvalidDataException("Not a message."); }
        }
    }
    public long Num(int id, long or = 0) { foreach (var f in _f) if (f.id == id && f.data == null) return (long)f.num; return or; }
    public byte[]? Data(int id) { foreach (var f in _f) if (f.id == id && f.data != null) return f.data; return null; }
    public string Text(int id) => Encoding.UTF8.GetString(Data(id) ?? []);
    public IEnumerable<Proto> All(int id) => _f.Where(f => f.id == id && f.data != null).Select(f => new Proto(f.data!));
    /// Repeated numbers, written one by one or as one block.
    public List<long> Nums(int id)
    {
        var l = new List<long>(); foreach (var f in _f) if (f.id == id) { if (f.data == null) l.Add((long)f.num); else for (int i = 0; i < f.data.Length;) { ulong r = 0; int s = 0; byte c; do { c = f.data[i++]; r |= (ulong)(c & 127) << s; s += 7; } while (c >= 128); l.Add((long)r); } } return l;
    }
    public bool Has(int id) => _f.Any(f => f.id == id);
}

/// Defold: game.arcd holds the content, game.arci says where each part is, and game.dmanifest knows the names.
public static class Defold
{
    static uint Be(byte[] b, int at) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(at));
    public static int Version(string arci) { var h = Bin.Head(arci, 4); return h.Length < 4 ? 0 : (int)Be(h, 0); }

    public static void Run(Job job, Game g)
    {
        var dir = Path.GetDirectoryName(g.Data)!; var index = File.ReadAllBytes(Path.Combine(dir, "game.arci")); int ver = (int)Be(index, 0); if (ver is < 4 or > 6) throw new DumpException($"This Defold archive is of version {ver}, which isn't supported. Versions 4 to 6 are.");
        int count = (int)Be(index, 16), at = (int)Be(index, 20), hashes = (int)Be(index, 24), hlen = (int)Be(index, 28);
        var places = new Dictionary<string, (long off, uint size, uint packed, uint flags)>();
        for (int i = 0; i < count; i++)
        {
            int e = at + i * 16; long off; uint flags; uint size, packed;
            if (ver == 6) { ulong o = BinaryPrimitives.ReadUInt64BigEndian(index.AsSpan(e)); off = (long)(o & (1UL << 60) - 1); flags = (uint)(o >> 60); size = Be(index, e + 8); packed = Be(index, e + 12); } else { off = Be(index, e); size = Be(index, e + 4); packed = Be(index, e + 8); flags = Be(index, e + 12); }
            places[Convert.ToHexString(index, hashes + i * 64, hlen)] = (off, size, packed, flags);
        }
        var man = new Proto(new Proto(File.ReadAllBytes(Path.Combine(dir, "game.dmanifest"))).Data(1) ?? throw new DumpException("game.dmanifest has no content.")); var list = man.All(3).ToList(); bool old = list.Count > 0 && list[0].Data(2) == null; // before 1.4 the name came first and the checksum third
        using var s = Bin.Open(g.Data!); var made = new Dictionary<string, byte[]>(); var texts = new List<string>(); long n = 0, away = 0; job.Step("Content");
        byte[]? Get(string url) => made.GetValueOrDefault(url);
        foreach (var r in list)
        {
            job.Progress(++n, list.Count); var url = r.Text(old ? 1 : 2).TrimStart('/'); if (url.Length == 0) url = "unnamed/" + ((ulong)r.Num(old ? 2 : 3)).ToString("x16");
            try
            {
                if (!places.TryGetValue(Convert.ToHexString(new Proto(r.Data(old ? 3 : 1)!).Data(1)!), out var p)) { away++; continue; }
                bool zip = (ver == 4 || (p.flags & 2) != 0) && p.packed != uint.MaxValue; s.Position = p.off; var b = s.Bytes(zip ? p.packed : p.size); if ((p.flags & 1) != 0) Xtea(b);
                if (zip) { var o = new byte[p.size]; if (K4os.Compression.LZ4.LZ4Codec.Decode(b, o) != p.size) throw new InvalidDataException((p.flags & 1) != 0 ? "It is encrypted with the game's own key." : "Bad LZ4 data."); b = o; }
                if (job.Wants(Want.Files)) job.Write("Files/" + url, b, "files"); var ext = Path.GetExtension(url); var stem = Path.ChangeExtension(url, null);
                switch (ext)
                {
                    case ".scriptc" or ".gui_scriptc" or ".render_scriptc" or ".luac" or ".editor_scriptc": if (job.Wants(Want.Code)) Script(job, b, stem + (ext == ".luac" ? ".lua" : ext[..^1])); break;
                    case ".oggc" or ".wavc" or ".opusc": if (job.Wants(Want.Audio)) job.Write("Audio/" + stem + ext[..^1], b, "sounds"); break;
                    case ".texturec": if (job.Wants(Want.Images)) made[url] = b; break;
                    case ".texturesetc" or ".t.texturesetc": if (job.Wants(Want.Images)) { made[url] = b; texts.Add(url); } break;
                    case ".ttf" or ".otf" or ".json" or ".txt" or ".xml" or ".csv" or ".lua" or ".spinejsonc" or ".rivc" or ".csvc": if (job.Wants(Want.Data)) job.Write("Data/" + url, b, "data files"); break;
                    case ".png" or ".jpg" or ".webp": if (job.Wants(Want.Images)) job.Write("Images/" + url, b, "images"); break;
                }
            }
            catch (Exception e) { job.Failed(Path.GetExtension(url).Trim('.') is { Length: > 0 } k ? k : "file", url, e); }
        }
        if (away > 0) job.Note($"{away} parts are named by the game but aren't in the archive. The game downloads them itself.");
        var proj = Path.Combine(dir, "game.projectc"); if (job.Wants(Want.Data) && File.Exists(proj)) { File.Copy(proj, job.PathFor("Data/game.project"), true); job.Count("data files"); }
        // Sheets with a list of their sprites are cut; every texture is also saved whole.
        if (job.Wants(Want.Images))
        {
            job.Step("Images"); n = 0; var sheets = made.Where(k => k.Key.EndsWith(".texturec")).ToList(); var sets = texts.Select(t => (t, p: new Proto(made[t]))).GroupBy(x => x.p.Text(1).TrimStart('/')).ToDictionary(x => x.Key, x => x.ToList());
            Parallel.ForEach(sheets, new ParallelOptions { MaxDegreeOfParallelism = Job.Threads }, k =>
            {
                try
                {
                    var pages = Texture(k.Value); var stem = Path.ChangeExtension(k.Key, null); for (int i = 0; i < pages.Count; i++) { pages[i].Save(job.PathFor($"Images/{stem}{(pages.Count > 1 ? $"_{i}" : "")}.png")); job.Count("images"); }
                    foreach (var (name, set) in sets.GetValueOrDefault(k.Key) ?? []) Cut(job, set, pages, $"Images/Sprites/{name.Replace(".a.texturesetc", "").Replace(".t.texturesetc", "").Replace(".texturesetc", "")}/");
                }
                catch (Exception e) { job.Failed("image", k.Key, e); }
                job.Progress(Interlocked.Increment(ref n), sheets.Count);
            });
        }
        if (job.Wants(Want.Code)) { var c = Path.Combine(job.Out, "Code"); if (Directory.Exists(c)) Lua.Folder(job, Directory.EnumerateFiles(c, "*", SearchOption.AllDirectories).Where(f => Lua.Compiled(Bin.Head(f, 5)) != null).ToList()); }
    }

    static void Script(Job job, byte[] b, string name)
    {
        var src = new Proto(new Proto(b).Data(1) ?? b); var t = src.Data(1); if (t is not { Length: > 0 }) t = src.Data(4) is { Length: > 0 } x ? x : src.Data(3) is { Length: > 0 } y ? y : src.Data(6); if (t is not { Length: > 0 }) throw new InvalidDataException("It holds no script."); job.Write("Code/" + (name.EndsWith(".lua") ? name : name + ".lua"), t, "scripts");
    }

    /// The engine's own scrambling. It is the same for every game and only hides the files from a casual look.
    static void Xtea(byte[] b)
    {
        var key = Encoding.ASCII.GetBytes("aQj8CScgNP4VsfXK"); var k = new uint[4]; for (int i = 0; i < 4; i++) k[i] = Be(key, i * 4); var block = new byte[8];
        for (int i = 0; i < b.Length; i += 8)
        {
            ulong c = (ulong)(i / 8); uint v0 = (uint)(c >> 32), v1 = (uint)c, sum = 0; for (int r = 0; r < 32; r++) { v0 += (v1 << 4 ^ v1 >> 5) + v1 ^ sum + k[sum & 3]; sum += 0x9E3779B9; v1 += (v0 << 4 ^ v0 >> 5) + v0 ^ sum + k[sum >> 11 & 3]; }
            BinaryPrimitives.WriteUInt64BigEndian(block, (ulong)v0 << 32 | v1); for (int j = 0; j < 8 && i + j < b.Length; j++) b[i + j] ^= block[j];
        }
    }

    static List<Pic> Texture(byte[] b)
    {
        // Since 1.10 the pixels follow the description; before, they were inside it.
        Proto t; byte[]? tail = null; int head = BitConverter.ToInt32(b, 0); if (head > 0 && head < b.Length - 4 && b[4] == 0x0A) { t = new Proto(b[4..(4 + head)]); tail = b[(4 + head)..]; } else t = new Proto(b);
        Exception? last = null; long skip = 0;
        foreach (var i in t.All(1))
        {
            bool now = tail != null || !i.Has(8) || i.Data(8) is not { Length: > 0 } || i.Has(12); int w = (int)i.Num(1), h = (int)i.Num(2), form = (int)i.Num(now ? 7 : 5), pack = (int)i.Num(now ? 10 : 9); var offs = i.Nums(now ? 8 : 6); var real = i.Nums(now ? 9 : 7); var zip = i.Nums(11); var data = now ? tail ?? i.Data(8)! : i.Data(8)!; long from = skip; skip += i.Num(13);
            try
            {
                int count = Math.Max(1, (int)t.Num(3)); var l = new List<Pic>(); long step = real.Count > 0 ? real[0] : 0; long off = from + (offs.Count > 0 ? offs[0] : 0);
                if (pack is 1 or 2) { l.Add(Textures.Plain(data[(int)off..(int)(off + (zip.Count > 0 && zip[0] > 0 ? zip[0] : data.Length - off))])); return Fix(l); }
                if (pack is 3 or 4) throw new NotSupportedException("It is packed with Basis Universal, which isn't supported.");
                var f = form switch { 0 => TextureFormat.R8, 1 => TextureFormat.RGB24, 2 => TextureFormat.RGBA32, 3 => TextureFormat.PVRTC_RGB2, 4 => TextureFormat.PVRTC_RGB4, 5 => TextureFormat.PVRTC_RGBA2, 6 => TextureFormat.PVRTC_RGBA4, 7 => TextureFormat.ETC_RGB4, 8 => TextureFormat.RGB565, 9 => TextureFormat.RGBA4444, 11 => TextureFormat.ETC2_RGBA8, 12 => TextureFormat.ASTC_RGBA_4x4, 13 => TextureFormat.DXT1, 14 => TextureFormat.DXT5, 15 => TextureFormat.BC4, 16 => TextureFormat.BC5, 17 => TextureFormat.BC7, 29 => TextureFormat.ASTC_RGBA_6x6, 32 => TextureFormat.ASTC_RGBA_8x8, _ => throw new NotSupportedException($"Texture kind {form} isn't supported.") };
                for (int p = 0; p < count; p++) { long a = off + p * step; if (step > 0 && a + step > data.Length) break; var px = TextureFile.DecodeManagedData(data[(int)a..(int)(step > 0 ? a + step : data.Length)], f, w, h, false, null); if (px == null || px.Length < w * h * 4) throw new InvalidDataException("The picture is cut off."); l.Add(new(w, h, px)); }
                return Fix(l);
            }
            catch (Exception e) { last = e; }
        }
        throw last ?? new InvalidDataException("It holds no picture.");
    }
    /// Defold stores colours already darkened by their transparency, and pictures upside down. Both are undone, the darkening only where it's certain.
    static List<Pic> Fix(List<Pic> l)
    {
        l = l.Select(p => { var o = new byte[p.Px.Length]; int line = p.W * 4; for (int y = 0; y < p.H; y++) Buffer.BlockCopy(p.Px, (p.H - 1 - y) * line, o, y * line, line); return new Pic(p.W, p.H, o); }).ToList();
        foreach (var p in l)
        {
            var b = p.Px; bool dark = true, seen = false; for (int i = 0; i < b.Length && dark; i += 4) { byte a = b[i + 3]; if (a == 255) continue; seen = true; if (b[i] > a + 1 || b[i + 1] > a + 1 || b[i + 2] > a + 1) dark = false; } if (!dark || !seen) continue;
            for (int i = 0; i < b.Length; i += 4) { int a = b[i + 3]; if (a is 0 or 255) continue; for (int c = 0; c < 3; c++) b[i + c] = (byte)Math.Min(255, (b[i + c] * 255 + a / 2) / a); }
        }
        return l;
    }

    static void Cut(Job job, Proto set, List<Pic> pages, string to)
    {
        // Two numberings of the fields are in use; the old one is from before 1.3.
        bool old = set.Has(18) && set.Data(18) != null && !set.Has(14); var uv = set.Data(old ? 18 : 14); int count = (int)set.Num(old ? 6 : 8); if (uv == null || uv.Length < count * 32) return; float F(int i) => BitConverter.ToSingle(uv, i * 4); var page = old ? [] : set.Nums(18); var frames = set.Nums(old ? 22 : 13); var names = new Dictionary<int, string>();
        foreach (var a in set.All(old ? 2 : 5)) { int from = (int)a.Num(4), end = (int)a.Num(5); for (int i = from; i < end && i < frames.Count; i++) names.TryAdd((int)frames[i], end - from > 1 ? $"{a.Text(1)}_{i - from + 1}" : a.Text(1)); }
        var geo = set.All(old ? 20 : 16).ToList(); var by = new Dictionary<int, List<Atlas.Region>>();
        for (int i = 0; i < count; i++)
        {
            int p = i < page.Count ? (int)page[i] : 0; if (p >= pages.Count) continue; int W = pages[p].W, H = pages[p].H; var x = Enumerable.Range(0, 4).Select(k => F(i * 8 + k * 2) * W).ToArray(); var y = Enumerable.Range(0, 4).Select(k => (1 - F(i * 8 + k * 2 + 1)) * H).ToArray(); int l = (int)Math.Round(x.Min()), t = (int)Math.Round(y.Min()), sw = (int)Math.Round(x.Max()) - l, sh = (int)Math.Round(y.Max()) - t; bool turn = i < geo.Count && geo[i].Num(5) != 0 || Math.Abs(x[0] - x[1]) > 0.5;
            if (!by.TryGetValue(p, out var list)) by[p] = list = []; list.Add(new(names.GetValueOrDefault(i, $"frame_{i + 1:0000}"), l, t, turn ? sh : sw, turn ? sw : sh, turn ? 1 : 0));
        }
        foreach (var (p, l) in by) Atlas.Cut(job, pages[p], l, to);
    }
}
