using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameDumper;

/// Clickteam Fusion 2 and 2.5 (Five Nights at Freddy's and many small games). The game sits behind the program, as numbered chunks.
/// The layout of the chunks was worked out by the CTFAK and Anaconda projects.
public sealed class Clickteam(Job job)
{
    // Where the game begins inside the exe, or -1.
    public static long Start(string path)
    {
        try
        {
            using var s = Bin.Open(path); var h = s.Bytes(Math.Min(4, s.Length)); if (h.Starts("PAMU") || h.Starts("PAME")) return 0; if (!h.Starts("MZ")) return -1; s.Position = 0;
            using var pe = new System.Reflection.PortableExecutable.PEReader(s, System.Reflection.PortableExecutable.PEStreamOptions.LeaveOpen); long end = pe.PEHeaders.SectionHeaders.Max(x => (long)x.PointerToRawData + x.SizeOfRawData); foreach (var x in pe.PEHeaders.SectionHeaders) if (x.Name == ".extra") end = x.PointerToRawData; if (end + 32 > s.Length) return -1;
            s.Position = end; var m = s.Bytes(8); if (m.Starts("PAMU") || m.Starts("PAME")) return end; return m[0] == 0x77 && m[1] == 0x77 && m[2] == 0x77 && m[3] == 0x77 && m[4] == 0x49 && m[5] == 0x87 ? end : -1;
        }
        catch { return -1; }
    }

    bool _wide; int _build; readonly byte[] _table = new byte[256]; bool _key, _plus; string _name = "", _copy = "", _editor = ""; long _seen, _all;
    sealed record Obj(int Id, string Name, int Type, List<(int image, string part)> Images, List<string> Texts);
    readonly Dictionary<int, Obj> _objs = []; readonly Dictionary<int, string> _titles = [], _byHandle = [];

    public void Run(string path)
    {
        long at = Start(path); if (at < 0) throw new DumpException("The game's data wasn't found behind the program."); using var s = Bin.Open(path); s.Position = at; job.Step("Content"); _all = s.Length;
        var h = s.Bytes(4); s.Position = at; if (h[0] == 0x77) Packed(s, at);
        var magic = Encoding.ASCII.GetString(s.Bytes(4)); if (magic is not ("PAMU" or "PAME")) throw new DumpException($"The game's data has an unknown beginning ({Regex.Replace(magic, @"[^\x20-\x7E]", ".")})."); _wide = magic == "PAMU"; int run = s.U16(); s.U16(); s.I32(); _build = s.I32(); job.Fact("Clickteam Fusion", $"build {_build}"); if (run == 0x207 || run < 0x300) throw new DumpException("This game was made with Multimedia Fusion 1.5 or older, which isn't supported.");
        var info = new Dictionary<string, object?>(); var frames = new List<object>(); long imagesAt = -1; int images = 0; var list = new List<(int id, int flag, long at, int size)>();
        while (s.Position + 8 <= s.Length) { int id = s.U16(), flag = s.U16(), size = s.I32(); if (size < 0 || s.Position + size > s.Length) break; list.Add((id, flag, s.Position, size)); s.Position += size; if (id == 0x7F7F) break; }
        byte[] Get((int id, int flag, long at, int size) c) { s.Position = c.at; return Open(s.Bytes(c.size), c.flag, c.id); }
        _plus = list.Any(c => c.id == 0x2253);
        // The names come first: they are what encrypted chunks are locked with.
        foreach (var c in list) try { switch (c.id) { case 0x2224: info["name"] = _name = Str(Get(c)); break; case 0x2225: info["author"] = Str(Get(c)); break; case 0x223B: info["copyright"] = _copy = Str(Get(c)); break; case 0x222E: info["project file"] = _editor = Str(Get(c)); break; case 0x222F: info["program file"] = Str(Get(c)); break; case 0x223A: info["about"] = Str(Get(c)); break; } } catch (Exception e) { job.Failed("chunk", $"0x{c.id:X4}", e); }
        MakeKey(); info["build"] = _build; long done = 0;
        foreach (var c in list)
        {
            _seen = c.at; job.Progress(c.at, _all); done += c.size;
            try
            {
                switch (c.id)
                {
                    case 0x2229 or 0x223F: Objects(Get(c)); break; case 0x3333: frames.Add(Frame(Get(c), frames.Count + 1)); break; case 0x2234: { var x = Extensions(Get(c)); if (x.Count > 0) info["extensions"] = x; break; }
                    case 0x2233: info["global texts"] = Strings(Get(c)); break; case 0x2238: if (job.Wants(Want.Data)) Binary(Get(c)); break;
                    case 0x6666: imagesAt = c.at; images = c.size; if (c.flag != 0) throw new NotSupportedException("The images are packed in a way that isn't supported."); break; case 0x6668: if (job.Wants(Want.Audio)) Sounds(s, c.at, c.size); break; case 0x6669: if (job.Wants(Want.Audio)) Music(Get(c)); break;
                    case 0x2253: Plus(Get(c), 0); break; case 0x2254: Plus(Get(c), 1); break; case 0x2256: Plus(Get(c), 2); break;
                }
            }
            catch (Exception e) { job.Failed("chunk", $"0x{c.id:X4}", e); }
        }
        if (_plus) PlusDone();
        if (imagesAt >= 0 && job.Wants(Want.Images)) Images(s, imagesAt, images);
        if (job.Wants(Want.Data)) { job.Write("Data/game.json", JsonSerializer.SerializeToUtf8Bytes(new { info, frames, objects = _objs.Values.OrderBy(o => o.Id).Select(o => new { id = o.Id, name = o.Name, type = Kind(o.Type), images = o.Images.Select(i => i.image).Distinct().ToArray(), texts = o.Texts.Count > 0 ? o.Texts : null }) }, Job.Json), "data files"); }
        job.Note("The game's events, which are its logic in Clickteam Fusion, aren't turned into anything readable.");
    }
    static string Kind(int t) => t switch { 0 => "quick backdrop", 1 => "backdrop", 2 => "active", 3 => "text", 4 => "question", 5 => "score", 6 => "lives", 7 => "counter", 8 => "formatted text", 9 => "sub-application", _ => $"extension {t}" };

    // ---- chunks ---------------------------------------------------------------------------------

    byte[] Open(byte[] b, int flag, int id)
    {
        switch (flag)
        {
            case 0: return b; case 1: return Inflate(b, 8); case 2: if (!_key) throw new InvalidDataException("It is encrypted."); Mix(b); return b;
            case 3: { if (!_key) throw new InvalidDataException("It is encrypted."); var r = b[4..]; if ((id & 1) == 1 && _build > 284) r[0] ^= (byte)(id & 255 ^ id >> 8); Mix(r); return Inflate(r, 4); }
            default: throw new NotSupportedException($"Chunk kind {flag} isn't supported.");
        }
    }
    static byte[] Inflate(byte[] b, int at, int n = -1) { using var z = new ZLibStream(new MemoryStream(b, at, n < 0 ? b.Length - at : n), CompressionMode.Decompress); using var m = new MemoryStream(); z.CopyTo(m); return m.ToArray(); }

    void MakeKey()
    {
        IEnumerable<byte> K(string x) => x.SelectMany(c => new[] { (byte)c, (byte)(c >> 8) }).Where(v => v != 0); var k = (_build > 284 ? K(_name).Concat(K(_copy)).Concat(K(_editor)) : K(_editor).Concat(K(_name)).Concat(K(_copy))).Take(128).ToArray(); int n = k.Length; Array.Resize(ref k, 256);
        const byte magic = 54; byte last = magic, v34 = magic; for (int i = 0; i <= n; i++) { v34 = (byte)((v34 << 7) + (v34 >> 1)); k[i] ^= v34; last += (byte)(k[i] * ((v34 & 1) + 2)); } k[n + 1] = last;
        for (int i = 0; i < 256; i++) _table[i] = (byte)i; byte Turn(byte v) => (byte)(v << 7 | v >> 1); byte hash = magic, j = 0; int p = 0;
        for (int i = 0; i < 256; i++) { hash = Turn(hash); if (hash == k[p]) { hash = Turn(magic); p = 0; } j += (byte)((hash ^ k[p]) + _table[i]); (_table[i], _table[j]) = (_table[j], _table[i]); p++; } _key = true;
    }
    void Mix(byte[] b) { var t = (byte[])_table.Clone(); byte i = 0, j = 0; for (int k = 0; k < b.Length; k++) { i++; j += t[i]; (t[i], t[j]) = (t[j], t[i]); b[k] ^= t[(byte)(t[i] + t[j])]; } }

    static string Clean(string s) { int z = s.IndexOf('\0'); return z >= 0 ? s[..z] : s; }
    string Str(byte[] b, int at = 0) { if (at >= b.Length) return ""; return Clean(_wide ? Encoding.Unicode.GetString(b, at, (b.Length - at) & ~1) : Tools.Western.GetString(b, at, b.Length - at)); }
    string Next(byte[] b, ref int at) { var s = Str(b, at); at += (s.Length + 1) * (_wide ? 2 : 1); return s; }

    // ---- parts ----------------------------------------------------------------------------------

    void Packed(Stream s, long at)
    {
        s.Position = at + 12; uint size = s.U32(); s.Position = at + 28; int n = s.I32(); bool wide = true; { long save = s.Position; s.Position = at + size - 32; var m = s.Bytes(4); if (m.Starts("PAMU")) { } else if (m.Starts("PAME")) wide = false; s.Position = save; }
        var names = new List<string>();
        for (int i = 0; i < n; i++)
        {
            int len = s.U16(); var name = wide ? Encoding.Unicode.GetString(s.Bytes(len * 2)) : Tools.Western.GetString(s.Bytes(len)); s.I32(); int z = s.I32(); if (z < 0 || z > s.Length - s.Position) throw new InvalidDataException("The list of packed files is damaged."); var b = s.Bytes(z); names.Add(name);
            if (job.Wants(Want.Files)) try { job.Write("Files/" + name, b.Length > 2 && b[0] == 0x78 && b[1] == 0xDA ? Inflate(b, 0) : b, "files"); } catch (Exception e) { job.Failed("packed file", name, e); }
        }
        s.Position = at + size - 32;
    }

    void Objects(byte[] b)
    {
        int n = BitConverter.ToInt32(b), p = 4;
        for (int i = 0; i < n; i++)
        {
            int id = i, type = 0; string name = ""; byte[]? body = null; while (true) { int c = BitConverter.ToUInt16(b, p), f = BitConverter.ToUInt16(b, p + 2), z = BitConverter.ToInt32(b, p + 4); p += 8; if (c == 0x7F7F) { p += z; break; } var d = Open(b[p..(p + z)], f, c); p += z; if (c == 0x4444) { id = BitConverter.ToUInt16(d); type = BitConverter.ToInt16(d, 2); } else if (c == 0x4445) name = Str(d); else if (c == 0x4446) body = d; }
            _objs[id] = Read(id, name, type, body);
        }
    }
    Obj Read(int id, string name, int type, byte[]? b)
    {
        var o = new Obj(id, name.Trim(), type, [], []); if (b == null) return o;
        try
        {
            if (type == 1) o.Images.Add((BitConverter.ToInt16(b, 16), "")); else if (type == 0 && b.Length >= 18) { }
            else
            {
                // Two orders of the offsets are in use; the one that leads to something sensible is right.
                int[] anim = _plus || _build >= 284 ? [4, 6] : [6, 4], extra = _plus ? [14] : _build >= 284 ? [14, 10] : [12, 10];
                if (type == 2) foreach (var a in anim) { var l = Animations(b, BitConverter.ToUInt16(b, a)); if (l != null) { o.Images.AddRange(l); break; } }
                else if (type is 3 or 4) foreach (int sys in new[] { 34, 36, 32 }) { var t = Texts(b, BitConverter.ToUInt16(b, sys)); if (t != null) { o.Texts.AddRange(t); break; } }
                else if (type is >= 5 and <= 7) foreach (int sys in new[] { 34, 36, 32 }) { var t = Digits(b, BitConverter.ToUInt16(b, sys)); if (t != null) { o.Images.AddRange(t); break; } }
            }
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException) { }
        return o;
    }
    static readonly string[] Moves = ["stopped", "walking", "running", "appearing", "disappearing", "bouncing", "shooting", "jumping", "falling", "climbing", "crouching", "standing up"];
    static List<(int, string)>? Animations(byte[] b, int at)
    {
        if (at < 20 || at + 4 > b.Length) return null; int size = BitConverter.ToUInt16(b, at), n = BitConverter.ToUInt16(b, at + 2); if (n is 0 or > 1000 || at + 4 + n * 2 > b.Length) return null; var l = new List<(int, string)>();
        for (int i = 0; i < n; i++)
        {
            int a = BitConverter.ToUInt16(b, at + 4 + i * 2); if (a == 0) continue; a += at; if (a + 64 > b.Length) return null;
            for (int d = 0; d < 32; d++) { int q = BitConverter.ToUInt16(b, a + d * 2); if (q == 0) continue; q += a; if (q + 8 > b.Length) return null; int c = BitConverter.ToUInt16(b, q + 6); if (q + 8 + c * 2 > b.Length) return null; for (int k = 0; k < c; k++) l.Add((BitConverter.ToInt16(b, q + 8 + k * 2), $"{(i < Moves.Length ? Moves[i] : $"animation {i}")}{(d > 0 ? $" {d}" : "")} {k + 1:00}")); }
        }
        return l;
    }
    List<string>? Texts(byte[] b, int at)
    {
        if (at < 20 || at + 16 > b.Length) return null; int n = BitConverter.ToInt32(b, at + 12); if (n is < 0 or > 10000 || at + 16 + n * 4 > b.Length) return null; var l = new List<string>(); for (int i = 0; i < n; i++) { int o = at + BitConverter.ToInt32(b, at + 16 + i * 4); if (o < 0 || o + 8 > b.Length) return null; l.Add(Str(b, o + 8)); } return l;
    }
    static List<(int, string)>? Digits(byte[] b, int at)
    {
        if (at < 20 || at + 22 > b.Length) return null; int kind = BitConverter.ToUInt16(b, at + 14); if (kind is not (1 or 4)) return null; int n = BitConverter.ToUInt16(b, at + 20); if (n > 500 || at + 22 + n * 2 > b.Length) return null; const string sign = "0123456789-+.e"; return Enumerable.Range(0, n).Select(i => ((int)BitConverter.ToInt16(b, at + 22 + i * 2), n == 14 ? sign[i] switch { '-' => "minus", '+' => "plus", '.' => "point", var c => c.ToString() } : $"{i + 1:00}")).ToList();
    }

    // Fusion 2.5+ keeps the same facts in separate lists.
    readonly List<(int id, int type)> _ph = []; readonly List<string> _pn = []; readonly List<byte[]> _pp = [];
    void Plus(byte[] b, int kind)
    {
        int p = 0; if (kind == 0) for (; p + 16 <= b.Length; p += 16) _ph.Add((BitConverter.ToUInt16(b, p), BitConverter.ToInt16(b, p + 2))); else if (kind == 1) while (p < b.Length) _pn.Add(Next(b, ref p)); else { while (p + 8 <= b.Length) { int z = BitConverter.ToInt32(b, p + 4); p += 8; if (z < 0 || p + z > b.Length) break; _pp.Add(Inflate(b, p, z)); p += z; } }
    }
    void PlusDone() { for (int i = 0; i < _ph.Count; i++) _objs[_ph[i].id] = Read(_ph[i].id, i < _pn.Count ? _pn[i] : "", _ph[i].type, i < _pp.Count ? _pp[i] : null); }

    byte[]? _palette;
    object Frame(byte[] b, int number)
    {
        int p = 0; string name = ""; int w = 0, h = 0; var on = new List<object>();
        while (p + 8 <= b.Length)
        {
            int c = BitConverter.ToUInt16(b, p), f = BitConverter.ToUInt16(b, p + 2), z = BitConverter.ToInt32(b, p + 4); p += 8; if (c == 0x7F7F || z < 0 || p + z > b.Length) break;
            try { if (c == 0x3337 && _palette == null) { var d = Open(b[p..(p + z)], f, c); if (d.Length >= 1028) _palette = d[4..1028]; } else if (c is 0x3334 or 0x3335 or 0x3338) { var d = Open(b[p..(p + z)], f, c); if (c == 0x3334) { w = BitConverter.ToInt32(d); h = BitConverter.ToInt32(d, 4); } else if (c == 0x3335) name = Str(d); else { int n = BitConverter.ToInt32(d); for (int i = 0; i < n && 4 + i * 20 + 20 <= d.Length; i++) { int q = 4 + i * 20, id = BitConverter.ToUInt16(d, q + 2); on.Add(new { id, name = _objs.TryGetValue(id, out var o) ? o.Name : null, x = BitConverter.ToInt32(d, q + 4), y = BitConverter.ToInt32(d, q + 8), layer = BitConverter.ToInt16(d, q + 16) }); } } } }
            catch (Exception e) { job.Failed("frame", $"{number}, chunk 0x{c:X4}", e); }
            p += z;
        }
        job.Count("frames"); return new { number, name, width = w, height = h, objects = on };
    }
    List<string> Extensions(byte[] b)
    {
        int n = BitConverter.ToUInt16(b), p = 4; var l = new List<string>(); for (int i = 0; i < n && p + 16 <= b.Length; i++) { int size = Math.Abs((int)BitConverter.ToInt16(b, p)); int q = p + 16; l.Add(Next(b, ref q)); if (size == 0) break; p += size; } return l;
    }
    List<string> Strings(byte[] b) { int n = BitConverter.ToInt32(b), p = 4; var l = new List<string>(); for (int i = 0; i < n && p < b.Length; i++) l.Add(Next(b, ref p)); return l; }
    void Binary(byte[] b)
    {
        int n = BitConverter.ToInt32(b), p = 4; for (int i = 0; i < n; i++) { int len = BitConverter.ToUInt16(b, p); p += 2; var name = _wide ? Encoding.Unicode.GetString(b, p, len * 2) : Tools.Western.GetString(b, p, len); p += len * (_wide ? 2 : 1); int z = BitConverter.ToInt32(b, p); p += 4; job.Write("Data/Embedded/" + Clean(name).Replace('\\', '/').Split('/')[^1], b[p..(p + z)], "data files"); p += z; }
    }

    void Sounds(Stream s, long at, int size)
    {
        s.Position = at; int n = s.I32(); long end = at + size; job.Step("Sound");
        for (int i = 0; i < n && s.Position < end; i++)
        {
            string name = $"sound {i + 1}"; long id = s.U32() - 1L; s.I32(); s.I32(); int real = s.I32(); int flags = s.I32(); s.I32(); int len = s.I32(); byte[] b = (flags & 0xFF) != 33 ? s.Bytes(s.I32()) : s.Bytes(real); job.Progress(i + 1, n);
            try { if ((flags & 0xFF) != 33) b = Inflate(b, 0); int skip = len * (_wide ? 2 : 1); name = Clean(_wide ? Encoding.Unicode.GetString(b, 0, skip) : Tools.Western.GetString(b, 0, skip)).Trim(); var d = b[skip..]; job.Write($"Audio/{(name.Length > 0 ? name : $"sound {id}")}{(d.Starts("RIFF") ? ".wav" : d.Starts("fLaC") ? ".flac" : d.Starts("OggS") ? ".ogg" : d.Starts("ID3") || d.Length > 1 && d[0] == 0xFF ? ".mp3" : d.Starts("FORM") ? ".aif" : d.Starts("IMPM") ? ".it" : d.Starts("Extended") ? ".xm" : ".bin")}", d, "sounds"); } catch (Exception e) { job.Failed("sound", name, e); }
        }
    }
    void Music(byte[] b)
    {
        int n = BitConverter.ToInt32(b), p = 4; for (int i = 0; i < n && p + 12 < b.Length; i++) { int id = BitConverter.ToInt32(b, p), z = BitConverter.ToInt32(b, p + 8); p += 12; var d = Inflate(b, p, z); p += z; int len = BitConverter.ToInt32(d, 20), skip = 24 + len * (_wide ? 2 : 1); var name = Clean(_wide ? Encoding.Unicode.GetString(d, 24, len * 2) : Tools.Western.GetString(d, 24, len)); job.Write($"Audio/{(name.Length > 0 ? name : $"music {id}")}.mid", d[skip..], "sounds"); }
    }

    // ---- images ---------------------------------------------------------------------------------

    void Images(Stream s, long at, int size)
    {
        job.Step("Images"); foreach (var o in _objs.Values) foreach (var (i, part) in o.Images) if (o.Name.Length > 0) _byHandle.TryAdd(i, part.Length > 0 ? $"{Regex.Replace(o.Name, @"[\\/]", "-")}/{part}" : Regex.Replace(o.Name, @"[\\/]", "-"));
        s.Position = at; int n = s.I32(); long end = at + size; long k = 0; var work = new List<(int id, byte[] raw)>();
        void Flush() { Parallel.ForEach(work, new ParallelOptions { MaxDegreeOfParallelism = Job.Threads }, w => { try { var p = _plus ? PlusImage(w.raw) : Image(Inflate(w.raw, 0)); if (p != null) { p.Save(job.PathFor($"Images/{_byHandle.GetValueOrDefault(w.id, $"Other/{w.id}")}.png")); job.Count("images"); } } catch (Exception e) { job.Failed("image", $"{w.id} {_byHandle.GetValueOrDefault(w.id)}", e); } job.Progress(Interlocked.Increment(ref k), n); }); work.Clear(); }
        for (int i = 0; i < n && s.Position + 12 < end; i++)
        {
            int id = s.I32() - (_build >= 284 || _plus ? 1 : 0); byte[] raw; if (_plus) { long a = s.Position; s.Position += 12; int z = s.I32(); s.Position = a; raw = s.Bytes(16 + 20 + z); } else { s.I32(); raw = s.Bytes(s.I32()); } work.Add((id, raw)); if (work.Count >= 256) Flush();
        }
        Flush();
    }
    Pic? Image(byte[] b)
    {
        int size = BitConverter.ToInt32(b, 8), w = BitConverter.ToUInt16(b, 12), h = BitConverter.ToUInt16(b, 14), mode = b[16], flags = b[17]; var clear = (b[28], b[29], b[30]); var d = b[32..]; if (w == 0 || h == 0) return null; if ((flags & 8) != 0) d = Inflate(d, 4); else if ((flags & 7) != 0) d = Unpack(d, w, h, mode, flags); return Pixels(d, w, h, mode, (flags & 16) != 0, (flags & 128) != 0, clear);
    }
    Pic? PlusImage(byte[] b)
    {
        int size = BitConverter.ToInt32(b, 12), w = BitConverter.ToUInt16(b, 16), h = BitConverter.ToUInt16(b, 18), mode = b[20], flags = b[21]; if (w == 0 || h == 0) return null; var o = new byte[BitConverter.ToInt32(b, 36)]; if (K4os.Compression.LZ4.LZ4Codec.Decode(b.AsSpan(40, Math.Min(size - 4, b.Length - 40)), o) != o.Length) throw new InvalidDataException("Bad LZ4 data."); return Pixels(o, w, h, mode, (flags & 16) != 0, (flags & 128) != 0, (b[32], b[33], b[34]));
    }
    /// Blue, green, red per pixel, each line filled up to an even length; the transparency follows after the picture.
    Pic Pixels(byte[] d, int w, int h, int mode, bool alpha, bool full, (byte r, byte g, byte b) clear)
    {
        int size = mode switch { 4 => 3, 6 or 7 => 2, 8 => 4, 3 => 1, _ => throw new NotSupportedException($"Image kind {mode} isn't supported.") }; if (size == 1 && _palette == null) throw new NotSupportedException("It has 256 colours, and the game's palette wasn't found."); int line = w * size; if (size != 4 && line % 2 != 0) line += size == 3 ? 3 : 1; if (d.Length < line * h) throw new InvalidDataException("The picture is cut off."); var o = new byte[w * h * 4];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            int p = y * line + x * size, q = (y * w + x) * 4; byte r, g, b, a = 255; if (size == 2) { int v = d[p] | d[p + 1] << 8; if (mode == 6) (r, g, b) = ((byte)((v >> 10 & 31) * 255 / 31), (byte)((v >> 5 & 31) * 255 / 31), (byte)((v & 31) * 255 / 31)); else (r, g, b) = ((byte)((v >> 11) * 255 / 31), (byte)((v >> 5 & 63) * 255 / 63), (byte)((v & 31) * 255 / 31)); } else if (size == 1) { int c = d[p] * 4; (r, g, b) = (_palette![c], _palette[c + 1], _palette[c + 2]); } else (b, g, r) = (d[p], d[p + 1], d[p + 2]);
            if (size == 4 && (alpha || full)) a = d[p + 3]; else if (!alpha && r == clear.r && g == clear.g && b == clear.b) a = 0; o[q] = r; o[q + 1] = g; o[q + 2] = b; o[q + 3] = a;
        }
        int at = line * h, step = (w + 3) & ~3; if (alpha && size != 4) { if (d.Length < at + step * h - (step - w)) throw new InvalidDataException("The transparency is cut off."); for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) o[(y * w + x) * 4 + 3] = d[at + y * step + x]; }
        return new(w, h, o);
    }
    /// Run-length packing of older builds: a count, then one pixel to repeat, or with the top bit set as many pixels as they are.
    static byte[] Unpack(byte[] d, int w, int h, int mode, int flags)
    {
        int size = mode switch { 4 => 3, 6 or 7 => 2, 8 => 4, 3 => 1, _ => throw new NotSupportedException($"Image kind {mode} isn't supported.") }; int line = w * size; if (size != 4 && line % 2 != 0) line += size == 3 ? 3 : 1; int per = line / size, all = per * h, i = 0, p = 0; var o = new List<byte>(line * h + ((w + 3) & ~3) * h);
        while (i < all && p < d.Length) { int c = d[p++]; if (c == 0) break; if (c > 128) { c -= 128; o.AddRange(d[p..(p + c * size)]); p += c * size; } else { var one = d[p..(p + size)]; p += size; for (int k = 0; k < c; k++) o.AddRange(one); } i += c; } while (o.Count < line * h) o.Add(0);
        if ((flags & 16) != 0) { int step = (w + 3) & ~3, need = step * h; i = 0; while (i < need && p < d.Length) { int c = d[p++]; if (c == 0) break; if (c > 128) { c -= 128; o.AddRange(d[p..(p + c)]); p += c; } else { for (int k = 0; k < c; k++) o.Add(d[p]); p++; } i += c; } } return o.ToArray();
    }
}
