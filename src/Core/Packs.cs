using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameDumper;

/// The simpler containers: web games, RPG Maker, Ren'Py, Source, id Tech, LÖVE, Java and Python.
public static class Packs
{
    // ---- shared ---------------------------------------------------------------------------

    static void CopyTree(Job job, string from, string to, Func<string, bool>? keep = null)
    {
        var files = Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Where(f => keep == null || keep(f)).ToList(); long n = 0;
        foreach (var f in files)
        {
            try { using var i = Bin.Open(f); using var o = File.Create(job.PathFor(to + "/" + Path.GetRelativePath(from, f))); i.CopyTo(o); job.Count("files"); } catch (Exception e) { job.Failed("file", f, e); }
            job.Progress(++n, files.Count);
        }
    }

    public static void Zip(Job job, Stream s, string to, Func<string, bool>? keep = null)
    {
        using var z = new ZipArchive(ZipPart(s), ZipArchiveMode.Read, true); long n = 0;
        foreach (var e in z.Entries)
        {
            job.Progress(++n, z.Entries.Count);
            if (e.FullName.EndsWith('/') || keep != null && !keep(e.FullName)) continue;
            try { using var i = e.Open(); using var o = File.Create(job.PathFor(to + "/" + e.FullName)); i.CopyTo(o); job.Count("files"); } catch (Exception x) { job.Failed("file", e.FullName, x); }
        }
    }

    /// A zip glued to the end of an exe counts its positions from its own start, so the exe in front is hidden.
    static Stream ZipPart(Stream s)
    {
        int n = (int)Math.Min(s.Length, 66000); s.Position = s.Length - n; var b = s.Bytes(n); int i = b.AsSpan().LastIndexOf("PK\x05\x06"u8);
        if (i < 0 || i + 22 > n) throw new InvalidDataException("No zip found.");
        long dir = BitConverter.ToUInt32(b, i + 12), at = BitConverter.ToUInt32(b, i + 16), start = s.Length - n + i - dir - at;
        s.Position = 0; return start > 0 && at != uint.MaxValue ? new Part(s, start) : s;
    }
    sealed class Part(Stream s, long start) : Stream
    {
        long _p; public override bool CanRead => true; public override bool CanSeek => true; public override bool CanWrite => false; public override long Length => s.Length - start; public override long Position { get => _p; set => _p = value; }
        public override int Read(byte[] b, int o, int c) { s.Position = start + _p; int n = s.Read(b, o, c); _p += n; return n; }
        public override long Seek(long o, SeekOrigin w) => _p = w switch { SeekOrigin.Begin => o, SeekOrigin.Current => _p + o, _ => Length + o };
        public override void Flush() { } public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    // ---- Electron and NW.js ---------------------------------------------------------------

    public static void Electron(Job job, Game g)
    {
        job.Step("Files");
        if (g.Archives.Count == 0) { CopyTree(job, g.Data!, "Files", f => !f.Contains($"node_modules{Path.DirectorySeparatorChar}")); if (Directory.Exists(Path.Combine(g.Data!, "node_modules"))) job.Note("The node_modules folder (public libraries) was left out."); return; }
        bool libs = false;
        foreach (var a in g.Archives) libs |= Asar(job, a, g.Archives.Count > 1 ? "Files/" + Path.GetFileNameWithoutExtension(a) : "Files");
        if (libs) job.Note("The node_modules folder (public libraries) was left out.");
        if (job.Counts.GetValueOrDefault("compiled scripts") > 0) job.Note("Some scripts are compiled to V8 bytecode (.jsc). They were kept, but aren't readable source.");
    }

    static bool Asar(Job job, string path, string to)
    {
        using var s = Bin.Open(path);
        if (s.U32() != 4) throw new DumpException("The .asar file couldn't be read. It may be protected.");
        uint head = s.U32(); s.U32(); var json = s.Bytes(s.U32()); long start = 8 + head; bool libs = false;
        using var d = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 512 });
        var list = new List<(string p, JsonElement e)>();
        void Go(JsonElement dir, string at)
        {
            foreach (var f in dir.GetProperty("files").EnumerateObject())
            {
                if (f.Name == "node_modules") { libs = true; continue; }
                var p = at.Length > 0 ? at + "/" + f.Name : f.Name;
                if (f.Value.TryGetProperty("files", out _)) Go(f.Value, p); else list.Add((p, f.Value));
            }
        }
        Go(d.RootElement, ""); long n = 0;
        foreach (var (p, e) in list)
        {
            job.Progress(++n, list.Count);
            try
            {
                if (e.TryGetProperty("link", out _)) continue;
                if (p.EndsWith(".jsc", StringComparison.OrdinalIgnoreCase)) job.Count("compiled scripts");
                if (e.TryGetProperty("unpacked", out var u) && u.GetBoolean())
                {
                    var real = Path.Combine(path + ".unpacked", p.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(real)) { File.Copy(real, job.PathFor(to + "/" + p), true); job.Count("files"); }
                    continue;
                }
                job.CopyRange(s, start + long.Parse(e.GetProperty("offset").GetString()!, CultureInfo.InvariantCulture), e.GetProperty("size").GetInt64(), to + "/" + p); job.Count("files");
            }
            catch (Exception x) { job.Failed("file", p, x); }
        }
        return libs;
    }

    public static IEnumerable<string> AsarNames(string path)
    {
        using var s = Bin.Open(path); if (s.U32() != 4) return []; s.U32(); s.U32(); using var d = JsonDocument.Parse(s.Bytes(s.U32()), new JsonDocumentOptions { MaxDepth = 512 }); var l = new List<string>();
        void Go(JsonElement dir, string at) { foreach (var f in dir.GetProperty("files").EnumerateObject()) { if (f.Name == "node_modules") continue; if (f.Value.TryGetProperty("files", out _)) Go(f.Value, at + f.Name + "/"); else l.Add(at + f.Name); } }
        Go(d.RootElement, ""); return l;
    }
    public static List<(string, Func<byte[]>)> AsarFiles(string path, List<IDisposable> close)
    {
        var s = Bin.Open(path); close.Add(s); var l = new List<(string, Func<byte[]>)>(); if (s.U32() != 4) return l; uint head = s.U32(); s.U32(); using var d = JsonDocument.Parse(s.Bytes(s.U32()), new JsonDocumentOptions { MaxDepth = 512 }); long start = 8 + head;
        void Go(JsonElement dir, string at)
        {
            foreach (var f in dir.GetProperty("files").EnumerateObject())
            {
                if (f.Name == "node_modules") continue; var p = at + f.Name; if (f.Value.TryGetProperty("files", out _)) { Go(f.Value, p + "/"); continue; } if (f.Value.TryGetProperty("link", out _) || !f.Value.TryGetProperty("size", out var z)) continue; long size = z.GetInt64();
                if (f.Value.TryGetProperty("unpacked", out var u) && u.GetBoolean()) { var real = Path.Combine(path + ".unpacked", p.Replace('/', Path.DirectorySeparatorChar)); if (File.Exists(real)) l.Add((p, () => File.ReadAllBytes(real))); continue; }
                long off = long.Parse(f.Value.GetProperty("offset").GetString()!, CultureInfo.InvariantCulture); l.Add((p, () => { s.Position = start + off; return s.Bytes(size); }));
            }
        }
        Go(d.RootElement, ""); return l;
    }
    public static List<(string, Func<byte[]>)> ZipFiles(Stream s, List<IDisposable> close)
    {
        var z = new ZipArchive(ZipPart(s), ZipArchiveMode.Read, true); close.Add(z); return z.Entries.Where(e => !e.FullName.EndsWith('/')).Select(e => (e.FullName, (Func<byte[]>)(() => { using var i = e.Open(); using var m = new MemoryStream(); i.CopyTo(m); return m.ToArray(); }))).ToList();
    }
    public static IEnumerable<string> ZipNames(string path) { try { using var s = Bin.Open(path); using var z = new ZipArchive(ZipPart(s), ZipArchiveMode.Read, true); return z.Entries.Select(e => e.FullName).ToList(); } catch { return []; } }

    public static void NwJs(Job job, Game g)
    {
        job.Step("Files");
        if (Directory.Exists(g.Data)) CopyTree(job, g.Data, "Files", f => !Regex.IsMatch(Path.GetFileName(f), @"\.(dll|pak|exe|dat|bin)$", RegexOptions.IgnoreCase) && !f.Contains("node_modules") && !f.Contains($"locales{Path.DirectorySeparatorChar}"));
        else using (var s = Bin.Open(g.Data!)) { try { Zip(job, s, "Files"); } catch (InvalidDataException) { throw new DumpException("The game's web files weren't found inside the exe."); } }
    }

    // ---- RPG Maker ------------------------------------------------------------------------

    public static void RpgMakerWeb(Job job, Game g)
    {
        var root = g.Data!; byte[]? key = null;
        var sys = Path.Combine(root, "data", "System.json");
        try { if (File.Exists(sys)) { using var d = JsonDocument.Parse(File.ReadAllText(sys)); if (d.RootElement.TryGetProperty("encryptionKey", out var k) && k.GetString() is { Length: 32 } h) key = Convert.FromHexString(h); } }
        catch (Exception e) { job.Failed("data", "System.json", e); }
        job.Step("Files");
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToList(); long n = 0;
        foreach (var f in files)
        {
            job.Progress(++n, files.Count);
            var rel = Path.GetRelativePath(root, f).Replace('\\', '/'); var ext = Path.GetExtension(f).ToLowerInvariant();
            try
            {
                var (kind, name) = ext switch
                {
                    ".rpgmvp" or ".png_" => (Want.Images, Path.ChangeExtension(rel, ".png")), ".rpgmvo" or ".ogg_" => (Want.Audio, Path.ChangeExtension(rel, ".ogg")), ".rpgmvm" or ".m4a_" => (Want.Audio, Path.ChangeExtension(rel, ".m4a")),
                    ".png" or ".webp" or ".jpg" => (Want.Images, rel), ".ogg" or ".m4a" or ".wav" => (Want.Audio, rel), ".js" => (Want.Code, rel), ".json" when rel.StartsWith("data/") => (Want.Data, rel), _ => (Want.None, rel)
                };
                if (kind == Want.None || !job.Wants(kind)) continue;
                var b = File.ReadAllBytes(f);
                if (ext is ".rpgmvp" or ".rpgmvo" or ".rpgmvm" || ext.EndsWith('_'))
                {
                    if (b.Length < 32) throw new InvalidDataException("Too short.");
                    b = b[16..];
                    if (key != null) for (int i = 0; i < 16; i++) b[i] ^= key[i];
                    else if (kind == Want.Images) new byte[] { 0x89, 0x50, 0x4E, 0x47, 13, 10, 26, 10, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 }.CopyTo(b, 0);
                    else throw new InvalidDataException("The key is missing from System.json.");
                }
                job.Write(kind switch { Want.Images => "Images/", Want.Audio => "Audio/", Want.Code => "Code/", _ => "Data/" } + (kind == Want.Data ? rel[5..] : name), b, kind switch { Want.Images => "images", Want.Audio => "sounds", Want.Code => "scripts", _ => "data files" });
            }
            catch (Exception e) { job.Failed("file", rel, e); }
        }
    }

    public static void RpgMakerXp(Job job, Game g)
    {
        byte[]? scripts = null;
        if (g.Archives.Count > 0)
        {
            job.Step("Files");
            using var s = Bin.Open(g.Archives[0]); if (!s.Bytes(6).Starts("RGSSAD")) throw new DumpException("The archive couldn't be read."); s.ReadByte(); int ver = s.ReadByte();
            var list = new List<(string n, long o, int z, uint k)>();
            if (ver == 3)
            {
                uint k = s.U32() * 9 + 3;
                while (true)
                {
                    uint o = s.U32() ^ k; if (o == 0) break; int z = (int)(s.U32() ^ k); uint fk = s.U32() ^ k; int nl = (int)(s.U32() ^ k);
                    var nb = s.Bytes(nl); for (int i = 0; i < nl; i++) nb[i] ^= (byte)(k >> 8 * (i % 4)); list.Add((Encoding.UTF8.GetString(nb), o, z, fk));
                }
            }
            else
            {
                uint k = 0xDEADCAFE; uint Next() { var o = k; k = k * 7 + 3; return o; }
                while (s.Position < s.Length - 8)
                {
                    int nl = (int)(s.U32() ^ Next()); var nb = s.Bytes(nl); for (int i = 0; i < nl; i++) nb[i] ^= (byte)Next();
                    int z = (int)(s.U32() ^ Next()); list.Add((Encoding.UTF8.GetString(nb), s.Position, z, k)); s.Position += z;
                }
            }
            long n = 0;
            foreach (var (name, o, z, key) in list)
            {
                job.Progress(++n, list.Count);
                try
                {
                    s.Position = o; var b = s.Bytes(z); uint k = key;
                    for (int i = 0; i < b.Length; i++) { b[i] ^= (byte)(k >> 8 * (i % 4)); if (i % 4 == 3) k = k * 7 + 3; }
                    if (Regex.IsMatch(name, @"Scripts\.r[xv]data2?$", RegexOptions.IgnoreCase)) scripts = b;
                    if (job.Wants(Want.Files)) job.Write("Files/" + name, b, "files");
                }
                catch (Exception e) { job.Failed("file", name, e); }
            }
        }
        else if (job.Wants(Want.Files)) { job.Step("Files"); CopyTree(job, g.Root, "Files", f => !Regex.IsMatch(f, @"\.(exe|dll)$", RegexOptions.IgnoreCase)); }
        scripts ??= Directory.EnumerateFiles(g.Root, "Scripts.r*data*", SearchOption.AllDirectories).Select(File.ReadAllBytes).FirstOrDefault();
        if (scripts == null || !job.Wants(Want.Code)) return;
        job.Step("Scripts");
        try
        {
            int i = 0;
            if (new RubyMarshal(scripts).Read() is List<object?> all) foreach (var x in all) if (x is List<object?> { Count: >= 3 } t && t[1] is byte[] nm && t[2] is byte[] zl)
            {
                using var z = new ZLibStream(new MemoryStream(zl), CompressionMode.Decompress); using var ms = new MemoryStream(); z.CopyTo(ms); var name = Encoding.UTF8.GetString(nm);
                if (ms.Length > 0) job.Write($"Code/{i:000} {(name.Trim().Length == 0 ? "untitled" : name.Replace('/', '-'))}.rb", ms.ToArray(), "scripts"); i++;
            }
        }
        catch (Exception e) { job.Failed("scripts", "Scripts", e); }
    }

    /// Just enough of Ruby's Marshal format to read the script list.
    sealed class RubyMarshal(byte[] b)
    {
        int _p = 2; readonly List<object?> _objs = []; readonly List<string> _syms = [];
        int Int() { int c = (sbyte)b[_p++]; if (c == 0) return 0; if (c > 4) return c - 5; if (c < -4) return c + 5; int r = c > 0 ? 0 : -1; int n = Math.Abs(c); for (int i = 0; i < n; i++) { if (c < 0) r &= ~(0xFF << 8 * i); r |= b[_p++] << 8 * i; } return r; }
        public object? Read()
        {
            switch ((char)b[_p++])
            {
                case '0': return null; case 'T': return true; case 'F': return false; case 'i': return Int();
                case '"': { int n = Int(); var s = b[_p..(_p + n)]; _p += n; _objs.Add(s); return s; }
                case ':': { int n = Int(); var s = Encoding.UTF8.GetString(b, _p, n); _p += n; _syms.Add(s); return s; }
                case ';': return _syms[Int()]; case '@': return _objs[Int()];
                case '[': { int n = Int(); var l = new List<object?>(n); _objs.Add(l); for (int i = 0; i < n; i++) l.Add(Read()); return l; }
                case 'I': { var v = Read(); int n = Int(); for (int i = 0; i < n; i++) { Read(); Read(); } return v; }
                case 'l': { _p++; int n = Int(); _p += n * 2; _objs.Add(null); return 0; }
                default: throw new NotSupportedException("Unexpected Ruby data.");
            }
        }
    }

    // ---- Ren'Py ---------------------------------------------------------------------------

    static readonly Regex RenScript = new(@"\.rpy(m?)c?$|\.rpym$", RegexOptions.IgnoreCase);
    public static void RenPy(Job job, Game g)
    {
        job.Step("Files"); bool files = job.Wants(Want.Files), code = job.Wants(Want.Code);
        void Put(string name, Action<Stream> write)
        {
            bool script = RenScript.IsMatch(name); if (!files && !(code && script)) return; using var m = script ? new MemoryStream() : null;
            if (m != null) { write(m); if (files) { m.Position = 0; using var o = File.Create(job.PathFor("Files/" + name)); m.CopyTo(o); } if (code) job.Write("Code/" + name, m.ToArray()); } else { using var o = File.Create(job.PathFor("Files/" + name)); write(o); }
            if (files) job.Count("files");
        }
        foreach (var a in g.Archives)
        {
            try
            {
                using var s = Bin.Open(a); var line = new StringBuilder(); int c; while ((c = s.ReadByte()) is not (-1 or '\n')) line.Append((char)c);
                var h = line.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (!h[0].StartsWith("RPA-")) throw new InvalidDataException($"Archive type {h[0]} isn't known.");
                long at = Convert.ToInt64(h[1], 16), key = 0; foreach (var k in h[0] == "RPA-3.2" ? h.Skip(3) : h.Skip(2)) key ^= Convert.ToInt64(k, 16);
                s.Position = at; using var z = new ZLibStream(s, CompressionMode.Decompress, true); using var ms = new MemoryStream(); z.CopyTo(ms);
                var index = (Dictionary<object, object?>)new Pickle(ms.ToArray()).Load()!; long n = 0;
                foreach (var (k, v) in index)
                {
                    job.Progress(++n, index.Count); var name = k as string ?? Encoding.UTF8.GetString((byte[])k);
                    try
                    {
                        Put(name, o =>
                        {
                            foreach (var part in (List<object?>)v!)
                            {
                                var t = (List<object?>)part!; long off = Convert.ToInt64(t[0]) ^ key, len = Convert.ToInt64(t[1]) ^ key;
                                var pre = t.Count > 2 ? t[2] switch { byte[] b => b, string x => Encoding.Latin1.GetBytes(x), _ => [] } : []; o.Write(pre); s.Position = off; Job.Copy(s, o, len - pre.Length);
                            }
                        });
                    }
                    catch (Exception e) { job.Failed("file", name, e); }
                }
            }
            catch (Exception e) { job.Failed("archive", Path.GetFileName(a), e); }
        }
        var loose = Directory.EnumerateFiles(g.Data!, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".rpa", StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(Path.GetRelativePath(g.Data!, f), @"(^|[\\/])(saves|cache)[\\/]")).ToList(); long q = 0;
        foreach (var f in loose) { job.Progress(++q, loose.Count); try { Put(Path.GetRelativePath(g.Data!, f).Replace('\\', '/'), o => { using var i = Bin.Open(f); i.CopyTo(o); }); } catch (Exception e) { job.Failed("file", f, e); } }
    }

    /// Compiled Ren'Py scripts back to source, through unrpyc.
    public static void RenPyCode(Job job)
    {
        var dir = Path.Combine(job.Out, "Code"); if (!Directory.Exists(dir)) return; bool Source(string f) => File.Exists(f[..^1]);
        foreach (var f in Directory.EnumerateFiles(dir, "*c", SearchOption.AllDirectories).Where(f => RenScript.IsMatch(f) && Source(f)).ToList()) File.Delete(f);
        List<string> Left() => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Where(f => Regex.IsMatch(f, @"\.rpym?c$", RegexOptions.IgnoreCase)).ToList(); var todo = Left(); long had = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).LongCount() - todo.Count; if (had > 0) job.Count("scripts", had); if (todo.Count == 0) return;
        var tool = Tools.Own("unrpyc", "unrpyc.py"); if (Tools.Python == null || !File.Exists(tool)) { job.Skip($"{todo.Count} scripts exist only in compiled form (.rpyc). {(Tools.Python == null ? "Python is needed to turn them back into source, and it isn't installed." : "The reader for them is missing from the program's tools folder.")}"); return; }
        job.Step("Compiled scripts"); string last = ""; long n = 0;
        Tools.Run(Tools.Python, ["-E", "-s", tool, dir], l => { if (Regex.Match(l, @"\((\d+)/(\d+)\)") is { Success: true } m) job.Progress(long.Parse(m.Groups[1].Value), long.Parse(m.Groups[2].Value)); else if (l.Contains("ecompiling")) job.Progress(++n, todo.Count); else if (l.Contains("Error") || l.Contains("error")) last = l.Trim(); }, dir, new Dictionary<string, string> { ["PYTHONDONTWRITEBYTECODE"] = "1", ["PYTHONIOENCODING"] = "utf-8" });
        long ok = 0; foreach (var f in todo) if (File.Exists(f[..^1]) && new FileInfo(f[..^1]).Length > 0) { ok++; File.Delete(f); } else job.Failed("compiled script", $"{Path.GetRelativePath(dir, f)}: {last}"); if (ok > 0) job.Count("scripts", ok);
    }

    /// Reads the plain data (lists, numbers, text) a Ren'Py index is made of. It never runs anything.
    sealed class Pickle(byte[] b)
    {
        int _p; readonly Stack<object?> _st = new(); readonly Dictionary<int, object?> _memo = []; static readonly object Mark = new();
        string Line() { int s = _p; while (b[_p] != '\n') _p++; return Encoding.UTF8.GetString(b, s, _p++ - s); }
        byte[] Take(long n) { var r = b[_p..(int)(_p + n)]; _p += (int)n; return r; }
        List<object?> ToMark() { var l = new List<object?>(); while (_st.Pop() is var x && !ReferenceEquals(x, Mark)) l.Add(x); l.Reverse(); return l; }
        void SetAll(List<object?> kv) { var d = (Dictionary<object, object?>)_st.Peek()!; for (int i = 0; i + 1 < kv.Count; i += 2) d[kv[i]!] = kv[i + 1]; }
        static object Long(byte[] x) { var v = new System.Numerics.BigInteger(x); return v >= long.MinValue && v <= long.MaxValue ? (object)(long)v : v; }
        public object? Load()
        {
            while (true)
            {
                byte op = b[_p++];
                switch (op)
                {
                    case 0x80: _p++; break; case 0x95: _p += 8; break; case (byte)'.': return _st.Pop(); case (byte)'(': _st.Push(Mark); break;
                    case (byte)'}': _st.Push(new Dictionary<object, object?>()); break; case (byte)']': _st.Push(new List<object?>()); break; case (byte)')': _st.Push(new List<object?>()); break;
                    case (byte)'d': { var l = ToMark(); _st.Push(new Dictionary<object, object?>()); SetAll(l); break; } case (byte)'l' or (byte)'t': _st.Push(ToMark()); break;
                    case (byte)'a': { var x = _st.Pop(); ((List<object?>)_st.Peek()!).Add(x); break; } case (byte)'e': { var l = ToMark(); ((List<object?>)_st.Peek()!).AddRange(l); break; }
                    case (byte)'s': { var v = _st.Pop(); var k = _st.Pop(); SetAll([k, v]); break; } case (byte)'u': SetAll(ToMark()); break;
                    case 0x85: { var x = _st.Pop(); _st.Push(new List<object?> { x }); break; } case 0x86: { var y = _st.Pop(); var x = _st.Pop(); _st.Push(new List<object?> { x, y }); break; } case 0x87: { var z = _st.Pop(); var y = _st.Pop(); var x = _st.Pop(); _st.Push(new List<object?> { x, y, z }); break; }
                    case (byte)'N': _st.Push(null); break; case 0x88: _st.Push(true); break; case 0x89: _st.Push(false); break;
                    case (byte)'K': _st.Push((long)b[_p++]); break; case (byte)'M': _st.Push((long)BitConverter.ToUInt16(Take(2))); break; case (byte)'J': _st.Push((long)BitConverter.ToInt32(Take(4))); break;
                    case 0x8A: { int n = b[_p++]; _st.Push(Long(Take(n))); break; } case 0x8B: { int n = BitConverter.ToInt32(Take(4)); _st.Push(Long(Take(n))); break; }
                    case (byte)'I': { var s = Line(); _st.Push(s == "01" ? true : s == "00" ? false : long.Parse(s)); break; } case (byte)'L': _st.Push(long.Parse(Line().TrimEnd('L'))); break;
                    case (byte)'S' or (byte)'V': _st.Push(Line().Trim('\'', '"')); break;
                    case (byte)'U' or (byte)'C': { int n = b[_p++]; _st.Push(Take(n)); break; } case (byte)'T' or (byte)'B': { int n = BitConverter.ToInt32(Take(4)); _st.Push(Take(n)); break; } case 0x8E: { long n = BitConverter.ToInt64(Take(8)); _st.Push(Take(n)); break; }
                    case (byte)'X': { int n = BitConverter.ToInt32(Take(4)); _st.Push(Encoding.UTF8.GetString(Take(n))); break; } case 0x8C: { int n = b[_p++]; _st.Push(Encoding.UTF8.GetString(Take(n))); break; }
                    case (byte)'q': _memo[b[_p++]] = _st.Peek(); break; case (byte)'r': _memo[BitConverter.ToInt32(Take(4))] = _st.Peek(); break; case (byte)'p': _memo[int.Parse(Line())] = _st.Peek(); break; case 0x94: _memo[_memo.Count] = _st.Peek(); break;
                    case (byte)'h': _st.Push(_memo[b[_p++]]); break; case (byte)'j': _st.Push(_memo[BitConverter.ToInt32(Take(4))]); break; case (byte)'g': _st.Push(_memo[int.Parse(Line())]); break;
                    case (byte)'0': _st.Pop(); break;
                    // Python 3 writes bytes in the old format as a call to _codecs.encode; only that and bytes() are understood.
                    case (byte)'c': { var m = Line(); _st.Push("call " + m + "." + Line()); break; } case 0x93: { var n = _st.Pop(); var m = _st.Pop(); _st.Push($"call {m}.{n}"); break; }
                    case (byte)'R':
                    {
                        var a = (List<object?>)_st.Pop()!; var f = _st.Pop() as string;
                        _st.Push(f switch { "call _codecs.encode" => Encoding.Latin1.GetBytes((string)a[0]!), "call __builtin__.bytes" or "call builtins.bytes" when a.Count == 0 => Array.Empty<byte>(), _ => throw new NotSupportedException("The archive's index contains code.") }); break;
                    }
                    default: throw new NotSupportedException($"The archive's index uses something unexpected (0x{op:x2}).");
                }
            }
        }
    }

    // ---- Source, id Tech, LÖVE --------------------------------------------------------------

    public static void Source(Job job, Game g)
    {
        // Numbered parts (_000.vpk) belong to a _dir.vpk
        var dirs = g.Archives.Where(a => !Regex.IsMatch(Path.GetFileName(a), @"_\d{3}\.vpk$", RegexOptions.IgnoreCase)).ToList();
        foreach (var a in dirs)
        {
            job.Step($"Files: {Path.GetFileName(a)}");
            try
            {
                using var p = new ValvePak.Package(); p.Read(a); var all = p.Entries!.Values.SelectMany(x => x).ToList(); long n = 0;
                var to = "Files/" + (dirs.Count > 1 ? Path.GetFileNameWithoutExtension(a).Replace("_dir", "") + "/" : "");
                foreach (var e in all) { job.Progress(++n, all.Count); bool vtf = e.TypeName == "vtf" && job.Wants(Want.Images); if (!vtf && !job.Wants(Want.Files)) continue; try { p.ReadEntry(e, out var b, false); if (job.Wants(Want.Files)) job.Write(to + e.GetFullPath(), b, "files"); if (vtf) try { Textures.Read(b).Save(job.PathFor("Images/" + (dirs.Count > 1 ? Path.GetFileNameWithoutExtension(a).Replace("_dir", "") + "/" : "") + Path.ChangeExtension(e.GetFullPath(), ".png"))); job.Count("images"); } catch (Exception x) { job.Failed("image", e.GetFullPath(), x); } } catch (Exception x) { job.Failed("file", e.GetFullPath(), x); } }
            }
            catch (Exception e) { job.Failed("archive", Path.GetFileName(a), e); }
        }
    }

    /// Source games also keep textures as ordinary files, outside the archives.
    public static void LooseVtf(Job job, Game g)
    {
        var l = Directory.EnumerateFiles(g.Root, "*.vtf", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).ToList(); if (l.Count == 0) return; job.Step("Loose textures"); long n = 0;
        Parallel.ForEach(l, new ParallelOptions { MaxDegreeOfParallelism = Job.Threads }, f => { var rel = Path.GetRelativePath(g.Root, f); try { Textures.Read(File.ReadAllBytes(f)).Save(job.PathFor("Images/" + Path.ChangeExtension(rel, ".png"))); job.Count("images"); } catch (Exception e) { job.Failed("image", rel, e); } job.Progress(Interlocked.Increment(ref n), l.Count); });
    }

    public static void IdTech(Job job, Game g)
    {
        foreach (var a in g.Archives)
        {
            job.Step($"Files: {Path.GetFileName(a)}"); var to = "Files/" + (g.Archives.Count > 1 ? Path.GetFileNameWithoutExtension(a) + "/" : "");
            try
            {
                using var s = Bin.Open(a); var h = Encoding.ASCII.GetString(s.Bytes(4)); s.Position = 4;
                if (h.StartsWith("PK")) { s.Position = 0; Zip(job, s, to.TrimEnd('/')); continue; }
                int x = s.I32(), y = s.I32(); var list = new List<(string, long, long)>();
                if (h == "PACK") { s.Position = x; for (int i = 0; i < y / 64; i++) { var n = Encoding.ASCII.GetString(s.Bytes(56)).Split('\0')[0]; list.Add((n, s.U32(), s.U32())); } }
                else if (h is "IWAD" or "PWAD") { s.Position = y; for (int i = 0; i < x; i++) { long o = s.U32(), z = s.U32(); var n = Encoding.ASCII.GetString(s.Bytes(8)).Split('\0')[0]; if (z > 0) list.Add(($"{i:00000} {n}.lmp", o, z)); } }
                else throw new InvalidDataException("Not an id Tech archive.");
                long k = 0; foreach (var (n, o, z) in list) { job.Progress(++k, list.Count); try { job.CopyRange(s, o, z, to + n); job.Count("files"); } catch (Exception e) { job.Failed("file", n, e); } }
            }
            catch (Exception e) { job.Failed("archive", Path.GetFileName(a), e); }
        }
    }

    public static void Love(Job job, Game g)
    {
        job.Step("Files"); var temp = job.Temp("love");
        try
        {
            using (var s = Bin.Open(g.Data!)) try { using var z = new ZipArchive(ZipPart(s), ZipArchiveMode.Read, true); long n = 0; foreach (var e in z.Entries) { job.Progress(++n, z.Entries.Count); if (e.FullName.EndsWith('/')) continue; try { var t = Path.Combine(temp, string.Join('/', e.FullName.Split('/').Select(Job.CleanName))); Directory.CreateDirectory(Path.GetDirectoryName(t)!); using var i = e.Open(); using var o = File.Create(t); i.CopyTo(o); } catch (Exception x) { job.Failed("file", e.FullName, x); } } } catch (InvalidDataException) { throw new DumpException("The game's files weren't found inside the exe."); }
            LoveFolder(job, temp);
        }
        finally { Job.Drop(temp); }
    }
    /// The scripts, readable; the sprites, cut out; and everything as it was.
    public static void LoveFolder(Job job, string root)
    {
        if (job.Wants(Want.Files)) CopyTree(job, root, "Files"); if (job.Wants(Want.Code)) Loose.Run(job, root, Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".lua" or ".luac" or ".fnl" or ".moon" || Lua.Compiled(Bin.Head(f, 5)) != null && Loose.KindOf(f) == Want.Code).ToList(), "Scripts", null, false); if (job.Wants(Want.Images)) Atlas.Folder(job, root, "Images/Sprites");
    }
    /// Sprite sheets of games whose files were just unpacked.
    public static void Sheets(Job job) { var d = Path.Combine(job.Out, "Files"); if (!Directory.Exists(d)) { job.Skip("This needs the original files, which weren't chosen."); return; } Atlas.Folder(job, d, "Images/Sprites", f => !f.Contains("node_modules")); }

    // ---- Java -----------------------------------------------------------------------------

    public static void JavaFiles(Job job, Game g) { job.Step("Files"); using var s = Bin.Open(g.Data!); Zip(job, s, "Files", n => !n.EndsWith(".class")); }

    public static void Java(Job job, Game g) => JavaSource(job, g.Data!);
    public static void JavaSource(Job job, string jar)
    {
        var tool = Path.Combine(AppContext.BaseDirectory, "vineflower.jar"); var java = Tools.Java;
        if (!File.Exists(tool)) { job.Skip("vineflower.jar is missing beside the program, so the code couldn't be turned back into source."); return; }
        if (java == null) { job.Skip("Java isn't installed, so the code couldn't be turned back into source."); return; }
        job.Step("Code"); int total; using (var z = ZipFile.OpenRead(jar)) total = z.Entries.Count(e => e.FullName.EndsWith(".class") && !e.FullName.Contains('$'));
        var dir = Path.GetDirectoryName(job.PathFor("Code/x"))!;
        var psi = new System.Diagnostics.ProcessStartInfo(java) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var x in new[] { "-Xmx3G", "-jar", tool, "--folder", "--log-level=info", jar, dir }) psi.ArgumentList.Add(x);
        using var p = System.Diagnostics.Process.Start(psi)!; long n = 0; string last = "";
        void On(string? l) { if (l == null) return; if (l.Contains("Decompiling class")) job.Progress(Math.Min(++n, total), total); else if (l.Contains("ERROR")) last = l; }
        p.OutputDataReceived += (_, e) => On(e.Data); p.ErrorDataReceived += (_, e) => On(e.Data); p.BeginOutputReadLine(); p.BeginErrorReadLine(); p.WaitForExit();
        var made = Directory.EnumerateFiles(dir, "*.java", SearchOption.AllDirectories).LongCount(); job.Count("code files", made);
        if (p.ExitCode != 0 || made == 0) job.Failed("code", jar + " " + last);
    }

    // ---- PyInstaller ----------------------------------------------------------------------

    static readonly byte[] Cookie = [0x4D, 0x45, 0x49, 0x0C, 0x0B, 0x0A, 0x0B, 0x0E];
    public static long PyInstallerCookie(string exe)
    {
        try { using var s = Bin.Open(exe); int n = (int)Math.Min(s.Length, 1 << 16); s.Position = s.Length - n; var b = s.Bytes(n); int i = b.AsSpan().LastIndexOf(Cookie); return i < 0 ? -1 : s.Length - n + i; } catch { return -1; }
    }
    static int Be(Stream s) => System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(s.I32());

    public static void PyInstaller(Job job, Game g)
    {
        job.Step("Files"); using var s = Bin.Open(g.Data!); long c = PyInstallerCookie(g.Data!); s.Position = c + 8;
        int pkg = Be(s), toc = Be(s), tocLen = Be(s), py = Be(s); long end = s.Position + 64; if (end > s.Length) end = c + 24;
        long start = c + 88 - pkg; // cookie is 88 bytes since PyInstaller 2.1
        s.Position = start + toc; var list = new List<(string, long, int, int, bool, char)>(); long stop = s.Position + tocLen;
        while (s.Position < stop) { long at = s.Position; int len = Be(s); int off = Be(s), z = Be(s), raw = Be(s); bool comp = s.ReadByte() == 1; char t = (char)s.ReadByte(); var n = Encoding.UTF8.GetString(s.Bytes(len - 18)).TrimEnd('\0'); list.Add((n, start + off, z, raw, comp, t)); s.Position = at + len; }
        byte[] magic = []; long k = 0;
        byte[] Get((string, long, int, int, bool, char) e) { s.Position = e.Item2; var b = s.Bytes(e.Item3); if (!e.Item5) return b; using var zs = new ZLibStream(new MemoryStream(b), CompressionMode.Decompress); using var ms = new MemoryStream(); zs.CopyTo(ms); return ms.ToArray(); }
        var pyz = list.Where(e => e.Item6 is 'z' or 'Z').ToList(); foreach (var e in pyz) { var b = Get(e); if (b.Starts("PYZ\0")) magic = b[4..8]; }
        byte[] Pyc(byte[] code) => [.. magic, .. new byte[py >= 307 || py < 100 && py >= 37 ? 12 : py >= 303 ? 8 : 4], .. code];
        foreach (var e in list)
        {
            job.Progress(++k, list.Count);
            try
            {
                var b = Get(e);
                if (e.Item6 is 's' or 'm' or 'M') job.Write($"Files/{e.Item1}.pyc", b.Length > 4 && magic.Length == 4 && b.AsSpan(0, 4).SequenceEqual(magic) ? b : Pyc(b), "Python modules");
                else if (e.Item6 is 'z' or 'Z') Pyz(job, b, Pyc);
                else if (e.Item6 != 'o') job.Write("Files/" + e.Item1, b, "files");
            }
            catch (Exception x) { job.Failed("file", e.Item1, x); }
        }
    }
    // Python's own modules, and packages everybody uses. They are the same in every program.
    static readonly HashSet<string> PyLibs = new("__future__ _abc _collections_abc _compat_pickle _compression _markupbase _osx_support _py_abc _pydatetime _pydecimal _pyio _pylong _pyrepl _sitebuiltins _strptime _sysconfigdata _threading_local _weakrefset _aix_support _bootsubprocess _colorize _ios_support _opcode_metadata _opcode abc aifc antigravity argparse array ast asynchat asyncio asyncore base64 bdb bisect bz2 cProfile calendar cgi cgitb chunk cmd code codecs codeop collections colorsys compileall compression concurrent configparser contextlib contextvars copy copyreg crypt csv ctypes curses dataclasses datetime dbm decimal difflib dis distutils doctest email encodings ensurepip enum filecmp fileinput fnmatch formatter fractions ftplib functools genericpath getopt getpass gettext glob graphlib gzip hashlib heapq hmac html http idlelib imaplib imghdr imp importlib inspect io ipaddress json keyword lib2to3 linecache locale logging lzma mailbox mailcap mimetypes modulefinder multiprocessing netrc nntplib ntpath nturl2path numbers opcode operator optparse os pathlib pdb pickle pickletools pipes pkgutil platform plistlib poplib posixpath pprint profile pstats pty py_compile pyclbr pydoc pydoc_data queue quopri random re reprlib rlcompleter runpy sched secrets selectors shelve shlex shutil signal site smtpd smtplib sndhdr socket socketserver sqlite3 sre_compile sre_constants sre_parse ssl stat statistics string stringprep struct subprocess sunau symbol symtable sysconfig tabnanny tarfile telnetlib tempfile test textwrap this threading timeit tkinter token tokenize tomllib trace traceback tracemalloc tty turtle turtledemo types typing unittest urllib uu uuid venv warnings wave weakref webbrowser wsgiref xdrlib xml xmlrpc zipapp zipfile zipimport zoneinfo nt annotationlib pygame numpy PIL scipy pandas matplotlib setuptools pkg_resources _distutils_hack pip wheel requests urllib3 certifi charset_normalizer idna cffi pycparser cryptography OpenGL pyglet arcade kivy moderngl glcontext pymunk pytweening win32com win32comext pythoncom pywintypes pywin PyQt5 PyQt6 PySide2 PySide6 cv2 packaging six dateutil pytz yaml attr attrs altgraph jaraco more_itertools importlib_metadata zipp typing_extensions platformdirs panda3d direct ursina psutil jinja2 markupsafe lxml bs4 aiohttp websockets".Split(' '), StringComparer.Ordinal);
    static bool PyLib(string rel) { var n = rel.StartsWith("modules/") ? rel[8..] : rel; var top = n.Split('/', '.')[0]; return PyLibs.Contains(top) || top.StartsWith("pyi") || top.StartsWith("_pyinstaller") || top == "PyInstaller" || top.StartsWith("struct"); }

    /// Compiled Python back to source, through depyo. The result is there to be read; it isn't exact enough to run.
    public static void PythonCode(Job job, string root)
    {
        var exe = Tools.Own("depyo", OperatingSystem.IsWindows() ? "depyo.exe" : "depyo"); if (!File.Exists(exe)) { job.Skip("The Python reader (depyo) is missing from the program's tools folder."); return; }
        var all = Directory.Exists(root) ? Directory.EnumerateFiles(root, "*.pyc", SearchOption.AllDirectories).ToList() : []; string Rel(string f) => Path.GetRelativePath(root, f).Replace('\\', '/'); var mine = all.Where(f => job.Wants(Want.Libraries) || !PyLib(Rel(f))).ToList(); long left = all.Count - mine.Count, n = 0, half = 0; if (mine.Count == 0) return; job.Step("Python source"); var temp = job.Temp("python");
        try
        {
            int groups = Math.Min(Job.Threads, Math.Max(1, mine.Count / 4)); Parallel.For(0, groups, k =>
            {
                var part = Enumerable.Range(0, mine.Count).Where(i => i % groups == k).ToList(); var list = Path.Combine(temp, k + ".txt"); File.WriteAllLines(list, part.Select(i => mine[i] + "\t" + Path.Combine(temp, i + ".py"))); var state = new Dictionary<int, (string kind, string why)>();
                Tools.Run(exe, [list], l => { var p = l.Split('\t'); if (p.Length > 1 && int.TryParse(p[1], out var i) && i < part.Count) { state[part[i]] = (p[0], p.Length > 2 ? p[2] : ""); job.Progress(Interlocked.Increment(ref n), mine.Count); } }, temp);
                foreach (var i in part)
                {
                    var rel = Rel(mine[i]); var name = "Code/" + (rel.StartsWith("modules/") ? rel[8..] : rel)[..^1]; var made = Path.Combine(temp, i + ".py"); var (kind, why) = state.GetValueOrDefault(i, ("bad", "the reader gave nothing back")); if (kind == "bad" || !File.Exists(made)) { job.Failed("Python module", $"{rel}: {why}"); continue; }
                    job.Write(name, File.ReadAllBytes(made), "Python source files"); if (kind == "part") { Interlocked.Increment(ref half); job.Failed("part of a Python module", $"{rel}: {why}. Its exact instructions are in the .pyasm file beside it"); if (File.Exists(made + "asm")) job.Write(name + "asm", File.ReadAllBytes(made + "asm")); }
                }
            });
        }
        finally { Job.Drop(temp); }
        job.Note("The Python source is worked out from compiled code. It is good to read, but not exact enough to run as it is."); if (left > 0) job.Note($"{left:n0} modules of Python itself and of well-known packages were kept compiled, not turned into source.");
    }
    static void Pyz(Job job, byte[] b, Func<byte[], byte[]> pyc)
    {
        var list = (List<object?>)new PyMarshal(b, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(8))).Read()!;
        foreach (var x in list)
        {
            var t = (List<object?>)x!; var name = t[0] as string ?? "?"; var v = (List<object?>)t[1]!; int kind = Convert.ToInt32(v[0]), pos = Convert.ToInt32(v[1]), len = Convert.ToInt32(v[2]); if (len == 0 || kind == 3) continue;
            try { using var z = new ZLibStream(new MemoryStream(b, pos, len), CompressionMode.Decompress); using var ms = new MemoryStream(); z.CopyTo(ms); job.Write($"Files/modules/{name.Replace('.', '/')}{(kind == 1 ? "/__init__" : "")}.pyc", pyc(ms.ToArray()), "Python modules"); } catch (Exception e) { job.Failed("module", name, e); }
        }
    }
    sealed class PyMarshal(byte[] b, int p)
    {
        readonly List<object?> _refs = [];
        int I() { p += 4; return BitConverter.ToInt32(b, p - 4); }
        string S(int n) { p += n; return Encoding.UTF8.GetString(b, p - n, n); }
        public object? Read()
        {
            int c = b[p++]; bool flag = (c & 0x80) != 0; int slot = _refs.Count; if (flag) _refs.Add(null);
            object? r = (char)(c & 0x7F) switch
            {
                'N' => null, 'T' => true, 'F' => false, 'i' => I(), 'u' or 's' or 't' or 'a' or 'A' => S(I()), 'z' or 'Z' => S(b[p++]), 'r' => _refs[I()],
                '(' or '[' => Many(I()), ')' => Many(b[p++]), '{' => Dict(), var x => throw new NotSupportedException($"Unexpected Python data '{x}'.")
            };
            if (flag) _refs[slot] = r; return r;
        }
        List<object?> Many(int n) { var l = new List<object?>(n); for (int i = 0; i < n; i++) l.Add(Read()); return l; }
        List<object?> Dict() { var l = new List<object?>(); while (b[p] != '0') l.Add(new List<object?> { Read(), Read() }); p++; return l; }
    }
}
