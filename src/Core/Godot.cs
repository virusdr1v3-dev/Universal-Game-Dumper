using System.Text;
using System.Text.Json;

namespace GameDumper;

/// Godot's .pck, on its own or at the end of the exe.
public sealed class GodotPack : IDisposable
{
    public string Version = ""; public int Major, Minor; public bool Encrypted;
    public readonly List<(string path, long offset, long size, bool encrypted)> Files = [];
    public FileStream Stream = null!;
    const uint Magic = 0x43504447; // GDPC

    public static GodotPack? Open(string path)
    {
        var s = Bin.Open(path);
        try
        {
            if (s.Length < 100) { s.Dispose(); return null; }
            long start = 0;
            if (s.U32() != Magic)
            {
                s.Position = s.Length - 12; long size = s.I64();
                if (s.U32() == Magic && size > 0 && size < s.Length) { start = s.Length - 12 - size; s.Position = start; if (s.U32() != Magic) { s.Dispose(); return null; } }
                else if (Section(s) is { } at) { start = at; s.Position = at; if (s.U32() != Magic) { s.Dispose(); return null; } }
                else { s.Dispose(); return null; }
            }
            var p = new GodotPack { Stream = s };
            uint fmt = s.U32(); p.Major = s.I32(); p.Minor = s.I32(); int patch = s.I32();
            p.Version = $"{p.Major}.{p.Minor}" + (patch > 0 ? "." + patch : "");
            uint flags = 0; long fileBase = 0;
            if (fmt >= 2) { flags = s.U32(); fileBase = s.I64(); }
            if (fmt >= 3 || fmt == 2 && (flags & 2) != 0) fileBase += start;
            if (fmt >= 3) { var dir = s.I64() + start; s.Position = dir; } else s.Position += 64;
            uint n = s.U32();
            if ((flags & 1) != 0) { p.Encrypted = true; return p; }
            if (n > 5_000_000) throw new InvalidDataException("Bad file count.");
            for (uint i = 0; i < n; i++)
            {
                var name = Encoding.UTF8.GetString(s.Bytes(s.U32())).TrimEnd('\0');
                long off = fileBase + s.I64(), size = s.I64(); s.Position += 16;
                uint ff = fmt >= 2 ? s.U32() : 0;
                if ((ff & 2) != 0) continue; // removed by a patch
                p.Files.Add((name, off, size, (ff & 1) != 0));
            }
            if (p.Files.Count > 0 && p.Files.Any(f => f.encrypted)) p.Encrypted = true;
            return p;
        }
        catch { s.Dispose(); throw; }
    }

    /// Android versions keep the pack's files as ordinary files. This puts them back into one pack, so that the rest works the same.
    public static string FromFolder(string dir, string root, string to)
    {
        int major = Directory.Exists(Path.Combine(dir, ".godot")) ? 4 : 3, minor = 0, patch = 0;
        foreach (var so in Directory.EnumerateFiles(root, "libgodot*.so", SearchOption.AllDirectories)) { var t = Encoding.Latin1.GetString(File.ReadAllBytes(so)); var m = System.Text.RegularExpressions.Regex.Match(t, @"\b([34])\.(\d+)(?:\.(\d+))?\.(?:stable|rc\d*|beta\d*)\b"); if (m.Success) { major = int.Parse(m.Groups[1].Value); minor = int.Parse(m.Groups[2].Value); if (m.Groups[3].Success) patch = int.Parse(m.Groups[3].Value); } break; }
        var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(f => (f, n: Encoding.UTF8.GetBytes("res://" + Path.GetRelativePath(dir, f).Replace('\\', '/')), z: new FileInfo(f).Length)).ToList(); long at = 88 + files.Sum(f => 4L + (f.n.Length + 3 & ~3) + 32);
        using var o = File.Create(to); using var w = new BinaryWriter(o); w.Write(Magic); w.Write(1); w.Write(major); w.Write(minor); w.Write(patch); w.Write(new byte[64]); w.Write(files.Count);
        foreach (var (f, n, z) in files) { int len = n.Length + 3 & ~3; w.Write(len); w.Write(n); w.Write(new byte[len - n.Length]); w.Write(at); w.Write(z); w.Write(new byte[16]); at += z; }
        foreach (var (f, _, _) in files) { using var i = File.OpenRead(f); w.Flush(); i.CopyTo(o); } return to;
    }

    static long? Section(Stream s)
    {
        try
        {
            s.Position = 0;
            using var pe = new System.Reflection.PortableExecutable.PEReader(s, System.Reflection.PortableExecutable.PEStreamOptions.LeaveOpen);
            foreach (var h in pe.PEHeaders.SectionHeaders) if (h.Name == "pck") return h.PointerToRawData;
        }
        catch { }
        return null;
    }
    public void Dispose() => Stream.Dispose();
}

public static class Godot
{
    public static void Run(Job job, Game g)
    {
        using var p = GodotPack.Open(g.Data!) ?? throw new DumpException("The .pck couldn't be read.");
        if (p.Files.Count == 0 && p.Encrypted) throw new DumpException("This game's files are encrypted, including the list of names. They can't be read without its key.");
        var locked = p.Files.Count(f => f.encrypted);
        if (locked > 0) job.Note($"{locked} of {p.Files.Count} files are encrypted and were left out.");
        job.Step("Files, scripts and images");
        long n = 0; _was = [];
        // Small text files say which original each converted file was made from.
        foreach (var (path, off, size, enc) in p.Files) if (!enc && size < 1 << 20 && (path.EndsWith(".import") || path.EndsWith(".remap"))) { p.Stream.Position = off; foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(Encoding.UTF8.GetString(p.Stream.Bytes(size)), "path(?:\\.\\w+)?=\"res://([^\"]+)\"")) _was.TryAdd(m.Groups[1].Value, path[(path.StartsWith("res://") ? 6 : 0)..path.LastIndexOf('.')]); }
        foreach (var (path, off, size, enc) in p.Files)
        {
            job.Progress(++n, p.Files.Count);
            if (enc) continue;
            var rel = path.StartsWith("res://") ? path[6..] : path;
            try
            {
                var ext = Path.GetExtension(rel).ToLowerInvariant();
                if (job.Wants(Want.Files)) { p.Stream.Position = off; job.CopyRange(p.Stream, off, size, "Files/" + rel); job.Count("files"); }
                if (size > int.MaxValue) continue;
                byte[] Read() { p.Stream.Position = off; return p.Stream.Bytes(size); }
                switch (ext)
                {
                    case ".gd" when job.Wants(Want.Code): job.Write("Code/" + rel, Read(), "scripts"); break;
                    case ".cs" when job.Wants(Want.Code) && size > 0: job.Write("Code/" + rel, Read(), "scripts"); break;
                    case ".gdc" when job.Wants(Want.Code): job.Write("Code/" + rel[..^1], GodotScript.Decompile(Read(), p.Major, p.Minor), "scripts"); break;
                    case ".gde" when job.Wants(Want.Code): job.Note("Some scripts are encrypted (.gde) and can't be read without the game's key."); break;
                    case ".stex" or ".ctex" when job.Wants(Want.Images): Texture(job, rel, Read()); break;
                    case ".png" or ".webp" or ".jpg" or ".jpeg" or ".svg" when job.Wants(Want.Images): job.Write("Images/" + rel, Read(), "images"); break;
                    case ".ogg" or ".wav" or ".mp3" when job.Wants(Want.Audio): job.Write("Audio/" + rel, Read(), "sounds"); break;
                    case ".oggstr" or ".oggvorbisstr" or ".mp3str" or ".sample" when job.Wants(Want.Audio): Audio(job, rel, ext, Read()); break;
                    case ".scn" or ".res" when job.Wants(Want.Data): { var t = GodotText.Convert(Read(), out bool scene); var name = _was.TryGetValue(rel, out var w) ? w : rel; job.Write("Data/" + (Path.GetExtension(name).ToLowerInvariant() is ".tscn" or ".tres" or ".scn" or ".res" ? Path.ChangeExtension(name, null) : name) + (scene ? ".tscn" : ".tres"), Encoding.UTF8.GetBytes(t), scene ? "scenes" : "resources"); break; }
                    case ".tscn" or ".tres" or ".json" or ".csv" or ".cfg" or ".txt" when job.Wants(Want.Data): job.Write("Data/" + rel, Read(), ext == ".tscn" ? "scenes" : ext == ".tres" ? "resources" : "data files"); break;
                    case ".dll" when job.Wants(Want.Code) && !Path.GetFileName(rel).StartsWith("System") && !Path.GetFileName(rel).StartsWith("Godot"): Dll(job, rel, Read()); break;
                }
            }
            catch (Exception e) { job.Failed(Path.GetExtension(rel).TrimStart('.'), rel, e); }
        }
        // C# projects keep their DLLs in a folder beside the exe
        if (job.Wants(Want.Code))
            foreach (var d in Directory.EnumerateDirectories(g.Root, "data_*").Concat(Directory.EnumerateDirectories(g.Root, ".mono")))
                foreach (var dll in Directory.EnumerateFiles(d, "*.dll", SearchOption.AllDirectories).Where(f => File.Exists(Path.ChangeExtension(f, ".deps.json")) || Path.GetFileNameWithoutExtension(f).Equals(g.Name, StringComparison.OrdinalIgnoreCase)))
                    if (Detect.IsManaged(dll)) Managed.Assembly(job, dll, Path.GetDirectoryName(dll)!);
    }

    static void Dll(Job job, string rel, byte[] b)
    {
        var tmp = job.Temp("dll");
        try { var f = Path.Combine(tmp, Path.GetFileName(rel)); File.WriteAllBytes(f, b); if (Detect.IsManaged(f)) Managed.Assembly(job, f, tmp); } finally { Job.Drop(tmp); }
    }

    /// Imported names look like icon.png-0123…cdef.ctex; the part before the hash is the original.
    static Dictionary<string, string> _was = [];
    static string Stem(string rel) => _was.TryGetValue(rel, out var w) ? Path.ChangeExtension(w, null) : Path.GetFileNameWithoutExtension(Original(rel));
    static string Original(string rel)
    {
        var name = Path.GetFileName(rel); var m = System.Text.RegularExpressions.Regex.Match(name, @"^(.*)-[0-9a-f]{32}(\.\w+)*$");
        return m.Success ? m.Groups[1].Value : Path.GetFileNameWithoutExtension(name);
    }

    static void Texture(Job job, string rel, byte[] b)
    {
        var stem = Stem(rel);
        int at = Find(b, "RIFF"u8), png = Find(b, [0x89, 0x50, 0x4E, 0x47]);
        if (at >= 0 && b.Length > at + 12 && Encoding.ASCII.GetString(b, at + 8, 4) == "WEBP") { int len = BitConverter.ToInt32(b, at + 4) + 8; job.Write($"Images/{stem}.webp", b.AsSpan(at, Math.Min(len, b.Length - at)).ToArray(), "images"); return; }
        if (png >= 0) { int end = Find(b.AsSpan(png), "IEND"u8); job.Write($"Images/{stem}.png", b.AsSpan(png, end < 0 ? b.Length - png : Math.Min(end + 8, b.Length - png)).ToArray(), "images"); return; }
        // GPU formats: raw blocks after the header
        int w, h, fmt, start;
        if (b.Starts("GST2")) { w = BitConverter.ToUInt16(b, 40); h = BitConverter.ToUInt16(b, 42); fmt = BitConverter.ToInt32(b, 48); start = 52; }
        else if (b.Starts("GDST")) { w = BitConverter.ToUInt16(b, 4); h = BitConverter.ToUInt16(b, 8); var pw = BitConverter.ToUInt16(b, 6); var ph = BitConverter.ToUInt16(b, 10); fmt = BitConverter.ToInt32(b, 16) & 0xFFFFF; start = 20; if (pw != 0) w = pw; if (ph != 0) h = ph; }
        else throw new InvalidDataException("Not a texture this program knows.");
        var tf = fmt switch
        {
            2 => AssetsTools.NET.Texture.TextureFormat.R8, 4 => AssetsTools.NET.Texture.TextureFormat.RGB24, 5 => AssetsTools.NET.Texture.TextureFormat.RGBA32,
            17 => AssetsTools.NET.Texture.TextureFormat.DXT1, 19 => AssetsTools.NET.Texture.TextureFormat.DXT5, 20 => AssetsTools.NET.Texture.TextureFormat.BC4, 21 => AssetsTools.NET.Texture.TextureFormat.BC5, 22 => AssetsTools.NET.Texture.TextureFormat.BC7,
            _ => throw new NotSupportedException($"Image format {fmt} is not supported.")
        };
        var px = AssetsTools.NET.Texture.TextureFile.DecodeManagedData(b.AsSpan(start).ToArray(), tf, w, h, true) ?? throw new NotSupportedException("Couldn't decode.");
        Png.Save(job.PathFor($"Images/{stem}.png"), px, w, h); job.Count("images");
    }

    static void Audio(Job job, string rel, string ext, byte[] b)
    {
        var stem = Stem(rel);
        if (ext == ".mp3str") { int i = -1; for (int k = 0; k + 1 < b.Length; k++) if (b[k] == 'I' && b[k + 1] == 'D' && b[k + 2] == '3' || b[k] == 0xFF && (b[k + 1] & 0xE6) == 0xE2) { i = k; break; } if (i >= 0) { job.Write($"Audio/{stem}.mp3", b[i..], "sounds"); return; } }
        var (name, data) = GodotSound.Convert(b, ext);
        job.Write($"Audio/{stem}.{name}", data, "sounds");
    }
    static int Find(ReadOnlySpan<byte> b, ReadOnlySpan<byte> what) => b.IndexOf(what);
}

/// Compiled GDScript (.gdc) back to source. Token tables for Godot 3 come from GDRETools/gdsdecomp (MIT).
public static class GodotScript
{
    static readonly string[] T4 = ("EMPTY ANNOTATION IDENTIFIER CONSTANT < <= > >= == != and or not && || ! & | ~ ^ << >> + - * ** / % = += -= *= **= /= %= <<= >>= &= |= ^= if elif else for while break continue pass return match when " +
        "as assert await breakpoint class class_name const enum extends func in is namespace preload self signal static super trait var void yield [ ] { } ( ) , ; . .. : $ -> _ NEWLINE INDENT DEDENT PI TAU INF NAN VCS ` ? ERROR EOF").Split(' ');
    static readonly string[] T45 = T4.SelectMany(t => t == ".." ? new[] { "..", "..." } : [t]).ToArray();

    static readonly Lazy<Dictionary<string, (string[] f, string[] t)>> T3 = new(() =>
    {
        using var s = typeof(GodotScript).Assembly.GetManifestResourceStream("gdscript3.json")!; using var d = JsonDocument.Parse(s);
        return d.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (p.Value.GetProperty("f").EnumerateArray().Select(x => x.GetString()!).ToArray(), p.Value.GetProperty("t").EnumerateArray().Select(x => x.GetString()!).ToArray()));
    });

    public static string Decompile(byte[] b, int major, int minor)
    {
        if (!b.Starts("GDSC")) throw new InvalidDataException("Not a compiled script.");
        int ver = BitConverter.ToInt32(b, 4);
        return ver >= 100 ? V4(b, ver) : V3(b, ver, major, minor);
    }

    static string V4(byte[] b, int ver)
    {
        int raw = BitConverter.ToInt32(b, 8); byte[] c;
        if (raw == 0) c = b[12..]; else { using var z = new ZstdSharp.Decompressor(); c = z.Unwrap(b.AsSpan(12), raw).ToArray(); }
        var s = new MemoryStream(c);
        uint ids = s.U32(), consts = s.U32(), lines = s.U32(); if (ver < 101) s.U32(); uint toks = s.U32();
        var id = new string[ids];
        for (int i = 0; i < ids; i++) { var q = s.Bytes(s.U32() * 4L); for (int k = 0; k < q.Length; k++) q[k] ^= 0xB6; id[i] = Encoding.UTF32.GetString(q); }
        var con = new string[consts]; for (int i = 0; i < consts; i++) con[i] = Variant(s, 4);
        var ln = new Dictionary<uint, uint>(); var col = new Dictionary<uint, uint>();
        for (int i = 0; i < lines; i++) { var k = s.U32(); ln[k] = s.U32(); }
        for (int i = 0; i < lines; i++) { var k = s.U32(); col[k] = s.U32(); }
        var table = ver >= 101 ? T45 : T4;
        var o = new Writer(); bool started = false;
        for (uint i = 0; i < toks; i++)
        {
            int first = s.ReadByte(); uint v;
            if ((first & 0x80) != 0) { s.Position--; v = s.U32(); } else v = (uint)first;
            s.U32(); // end line
            int t = (int)(v & 0x7F); uint arg = v >> 8;
            var name = t < table.Length ? table[t] : throw new InvalidDataException($"Unknown token {t}.");
            if (ln.TryGetValue(i, out var line)) { o.Line((int)line, (int)Math.Max(1, col.GetValueOrDefault(i, 1u)) - 1, started); }
            started = true;
            if (name is "NEWLINE" or "INDENT" or "DEDENT" or "EMPTY" or "EOF" or "VCS") continue;
            if (name is "ANNOTATION" or "IDENTIFIER") o.Put(id[arg], name == "ANNOTATION" ? Tok.Annotation : Tok.Name);
            else if (name is "CONSTANT" or "ERROR") o.Put(con[arg], Tok.Value);
            else o.Put(name, Tok.Other);
        }
        return o.ToString();
    }

    static string V3(byte[] b, int ver, int major, int minor)
    {
        var rev = ver switch { 12 => "054a2ac", 13 => minor switch { >= 5 => "a7aad78", >= 2 => "5565f55", _ => "514a3fb" }, _ => throw new NotSupportedException($"Scripts of version {ver} (Godot 2 or a test version) are not supported.") };
        var (funcs, names) = T3.Value[rev];
        var s = new MemoryStream(b); s.Position = 8;
        uint ids = s.U32(), consts = s.U32(), lines = s.U32(), toks = s.U32();
        var id = new string[ids];
        for (int i = 0; i < ids; i++) { var q = s.Bytes(s.U32()); for (int k = 0; k < q.Length; k++) q[k] ^= 0xB6; id[i] = Encoding.UTF8.GetString(q).TrimEnd('\0'); }
        var con = new string[consts]; for (int i = 0; i < consts; i++) con[i] = Variant(s, 3);
        var ln = new Dictionary<uint, uint>(); for (int i = 0; i < lines; i++) { var k = s.U32(); ln[k] = s.U32() & 0xFFFFFF; }
        var o = new Writer(); int pending = 0; bool newline = true, any = false;
        for (uint i = 0; i < toks; i++)
        {
            int first = s.ReadByte(); uint v; if ((first & 0x80) != 0) { s.Position--; v = s.U32() & ~0x80u; } else v = (uint)first;
            var name = names[v & 0xFF]; uint arg = v >> 8;
            if (name == "NEWLINE") { pending = (int)arg; newline = true; any = true; o.Line(0, pending, true); continue; }
            if (name is "EMPTY" or "EOF" or "CURSOR" or "ERROR") continue;
            if (newline) { if (!any) o.Line(0, 0, false); newline = false; }
            else if (ln.ContainsKey(i) && i > 0 && false) { }
            switch (name)
            {
                case "IDENTIFIER": o.Put(id[arg], Tok.Name); break;
                case "CONSTANT": o.Put(con[arg], Tok.Value); break;
                case "BUILT_IN_TYPE": o.Put(TypeName((int)arg, 3), Tok.Name); break;
                case "BUILT_IN_FUNC": o.Put(funcs[arg], Tok.Name); break;
                default: o.Put(Text3(name), Tok.Other); break;
            }
        }
        return o.ToString();
    }

    static string Text3(string n) => n switch
    {
        "SELF" => "self", "OP_IN" => "in", "OP_EQUAL" => "==", "OP_NOT_EQUAL" => "!=", "OP_LESS" => "<", "OP_LESS_EQUAL" => "<=", "OP_GREATER" => ">", "OP_GREATER_EQUAL" => ">=", "OP_AND" => "and", "OP_OR" => "or", "OP_NOT" => "not",
        "OP_ADD" => "+", "OP_SUB" => "-", "OP_MUL" => "*", "OP_DIV" => "/", "OP_MOD" => "%", "OP_SHIFT_LEFT" => "<<", "OP_SHIFT_RIGHT" => ">>", "OP_ASSIGN" => "=", "OP_ASSIGN_ADD" => "+=", "OP_ASSIGN_SUB" => "-=", "OP_ASSIGN_MUL" => "*=", "OP_ASSIGN_DIV" => "/=", "OP_ASSIGN_MOD" => "%=",
        "OP_ASSIGN_SHIFT_LEFT" => "<<=", "OP_ASSIGN_SHIFT_RIGHT" => ">>=", "OP_ASSIGN_BIT_AND" => "&=", "OP_ASSIGN_BIT_OR" => "|=", "OP_ASSIGN_BIT_XOR" => "^=", "OP_BIT_AND" => "&", "OP_BIT_OR" => "|", "OP_BIT_XOR" => "^", "OP_BIT_INVERT" => "~",
        "PR_FUNCTION" => "func", "BRACKET_OPEN" => "[", "BRACKET_CLOSE" => "]", "CURLY_BRACKET_OPEN" => "{", "CURLY_BRACKET_CLOSE" => "}", "PARENTHESIS_OPEN" => "(", "PARENTHESIS_CLOSE" => ")", "COMMA" => ",", "SEMICOLON" => ";", "PERIOD" => ".", "QUESTION_MARK" => "?", "COLON" => ":", "DOLLAR" => "$", "FORWARD_ARROW" => "->",
        "CONST_PI" => "PI", "CONST_TAU" => "TAU", "CONST_INF" => "INF", "CONST_NAN" => "NAN", "WILDCARD" => "_",
        _ when n.StartsWith("CF_") || n.StartsWith("PR_") => n[3..].ToLowerInvariant(), _ => throw new InvalidDataException("Unknown token " + n)
    };

    static readonly string[] Types3 = "Nil bool int float String Vector2 Rect2 Vector3 Transform2D Plane Quat AABB Basis Transform Color NodePath RID Object Dictionary Array PoolByteArray PoolIntArray PoolRealArray PoolStringArray PoolVector2Array PoolVector3Array PoolColorArray".Split(' ');
    static readonly string[] Types4 = "Nil bool int float String Vector2 Vector2i Rect2 Rect2i Vector3 Vector3i Transform2D Vector4 Vector4i Plane Quaternion AABB Basis Transform3D Projection Color StringName NodePath RID Object Callable Signal Dictionary Array PackedByteArray PackedInt32Array PackedInt64Array PackedFloat32Array PackedFloat64Array PackedStringArray PackedVector2Array PackedVector3Array PackedColorArray PackedVector4Array".Split(' ');
    static string TypeName(int t, int major) { var a = major >= 4 ? Types4 : Types3; return t < a.Length ? a[t] : "?" + t; }

    static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t") + "\"";
    static string Num(double d) { if (double.IsNaN(d)) return "NAN"; if (double.IsInfinity(d)) return d > 0 ? "INF" : "-INF"; var s = d.ToString("R", System.Globalization.CultureInfo.InvariantCulture); return s.Contains('.') || s.Contains('E') ? s.Replace("E+", "e").Replace("E", "e") : s + ".0"; }
    static string Num(float d) { if (!float.IsFinite(d)) return Num((double)d); var s = d.ToString("R", System.Globalization.CultureInfo.InvariantCulture); return s.Contains('.') || s.Contains('E') ? s.Replace("E+", "e").Replace("E", "e") : s + ".0"; }

    static string Str(Stream s) { int n = s.I32(); var t = Encoding.UTF8.GetString(s.Bytes(n)); s.Position += (4 - n % 4) % 4; return t; }

    static string Variant(Stream s, int major)
    {
        uint head = s.U32(); var type = TypeName((int)(head & 0xFF), major); bool wide = (head & 0x10000) != 0;
        string Floats(int n) => string.Join(", ", Enumerable.Range(0, n).Select(_ => wide ? Num(BitConverter.ToDouble(s.Bytes(8))) : Num(BitConverter.ToSingle(s.Bytes(4)))));
        switch (type)
        {
            case "Nil": return "null";
            case "bool": return s.U32() != 0 ? "true" : "false";
            case "int": return wide ? s.I64().ToString() : s.I32().ToString();
            case "float": return wide ? Num(BitConverter.ToDouble(s.Bytes(8))) : Num(BitConverter.ToSingle(s.Bytes(4)));
            case "String": return Quote(Str(s));
            case "StringName": return "&" + Quote(Str(s));
            case "NodePath":
            {
                uint n = s.U32(); if ((n & 0x80000000) == 0) throw new NotSupportedException("Old NodePath."); n &= 0x7FFFFFFF;
                uint sub = s.U32(), fl = s.U32(); var parts = new List<string>(); var subs = new List<string>();
                for (int i = 0; i < n; i++) parts.Add(Str(s)); for (int i = 0; i < sub; i++) subs.Add(Str(s));
                var p = ((fl & 1) != 0 ? "/" : "") + string.Join("/", parts) + string.Concat(subs.Select(x => ":" + x));
                return (major >= 4 ? "^" : "@") + Quote(p);
            }
            case "Vector2": return $"Vector2({Floats(2)})"; case "Vector3": return $"Vector3({Floats(3)})"; case "Vector4": return $"Vector4({Floats(4)})";
            case "Rect2": return $"Rect2({Floats(4)})"; case "Color": wide = false; return $"Color({Floats(4)})"; case "Quat" or "Quaternion" or "Plane": return $"{type}({Floats(4)})";
            case "Vector2i": return $"Vector2i({s.I32()}, {s.I32()})"; case "Vector3i": return $"Vector3i({s.I32()}, {s.I32()}, {s.I32()})";
            case "Array": { uint n = s.U32() & 0x7FFFFFFF; var l = new List<string>(); for (int i = 0; i < n; i++) l.Add(Variant(s, major)); return "[" + string.Join(", ", l) + "]"; }
            case "Dictionary": { uint n = s.U32() & 0x7FFFFFFF; var l = new List<string>(); for (int i = 0; i < n; i++) l.Add(Variant(s, major) + ": " + Variant(s, major)); return "{" + string.Join(", ", l) + "}"; }
            default: throw new NotSupportedException($"Constant of type {type} is not supported.");
        }
    }

    enum Tok { Start, Name, Value, Annotation, Other }

    /// Puts tokens back on lines with the spacing people use.
    sealed class Writer
    {
        readonly StringBuilder _sb = new(); string _prev = ""; Tok _kind = Tok.Start; int _line = 1; bool _unary; readonly Stack<string> _open = new();
        public void Line(int line, int indent, bool started)
        {
            if (line > 0) { bool cont = started && _open.Count == 0 && false; while (_line < line) { _sb.Append(cont ? "\\\n" : "\n"); _line++; } }
            else if (started) _sb.Append('\n');
            // Godot 4 stores the column: one tab counts as four
            _sb.Append('\t', line > 0 ? (indent + 3) / 4 : indent); _prev = ""; _kind = Tok.Start; _unary = false;
        }
        static bool Word(string s) => s.Length > 0 && (char.IsLetterOrDigit(s[^1]) || s[^1] is '_' or '"');
        static readonly HashSet<string> Keyword = ["if", "elif", "else", "for", "while", "match", "when", "return", "and", "or", "not", "in", "is", "as", "var", "const", "func", "class", "class_name", "extends", "enum", "signal", "static", "await", "export", "onready", "setget", "remote", "master", "puppet", "assert", "yield", "preload", "breakpoint", "break", "continue", "pass", "tool", "void", "super", "self", "trait", "namespace", "sync", "slave", "remotesync", "mastersync", "puppetsync"];
        static readonly HashSet<string> Binary = ["<", "<=", ">", ">=", "==", "!=", "&&", "||", "&", "|", "^", "<<", ">>", "+", "-", "*", "**", "/", "%", "=", "+=", "-=", "*=", "**=", "/=", "%=", "<<=", ">>=", "&=", "|=", "^=", "->"];
        public void Put(string s, Tok kind)
        {
            bool space = false;
            if (_kind != Tok.Start)
            {
                bool prevOperand = _kind is Tok.Name or Tok.Value || _prev is ")" or "]" or "}" or "self" or "super" or "PI" or "TAU" or "INF" or "NAN" or "_";
                bool op = kind == Tok.Other && Binary.Contains(s), kw = kind == Tok.Other && Keyword.Contains(s);
                bool prevOp = _kind == Tok.Other && Binary.Contains(_prev), prevKw = _kind == Tok.Other && Keyword.Contains(_prev) && _prev is not ("self" or "super" or "preload" or "yield" or "assert" or "void");
                if (s is "," or ")" or "]" or "}" or ";" or "." or ":" && kind == Tok.Other || s == "=" && _prev == ":") space = false;
                else if (_prev is "(" or "[" or "." or "$" or "!" or "~" or "{" && _kind == Tok.Other) space = false;
                else if (s == "(") space = prevOp || prevKw && _prev is not ("func" or "export") || _prev is "," or ":" ;
                else if (s == "[") space = prevOp || prevKw || _prev is "," or ":";
                else if (op) space = true;
                else if (prevOp) space = !_unary;
                else if (_prev is "," or ":" or ";" or ")" or "]" or "}") space = true;
                else space = kw || prevKw || (Word(_prev) && Word(s)) || Word(_prev) || _kind == Tok.Annotation;
                if (_prev == "$" ) space = false;
                if (_inPath && (s == "/" || _prev == "/")) space = false;
                _unary = op && (s is "-" or "+") && !prevOperand;
                if (s == "%" && !prevOperand) _unary = true;
                if (_inPath && !(s == "/" || _prev is "/" or "$")) _inPath = false;
            }
            else _unary = s is "-" or "+" or "%";
            if (s == "$") _inPath = true;
            if (space) _sb.Append(' ');
            if (s == "=" && _prev == ":") _sb.Insert(_sb.Length - 1, ' ');
            _sb.Append(s);
            if (kind == Tok.Other) { if (s is "(" or "[" or "{") _open.Push(s); else if (s is ")" or "]" or "}" && _open.Count > 0) _open.Pop(); }
            _prev = s; _kind = kind;
        }
        bool _inPath;
        public override string ToString() => _sb.ToString().TrimEnd() + "\n";
    }
}
