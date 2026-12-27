using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;

namespace GameDumper;

/// Roblox places and models: every script, the object tree and all properties.
public static class Roblox
{
    sealed class Node { public string Class = ""; public Node? Parent; public List<Node> Kids = []; public SortedDictionary<string, object?> Props = new(StringComparer.Ordinal); public string Name => Props.GetValueOrDefault("Name") as string ?? Class; }

    public static void Run(Job job, Game g)
    {
        foreach (var f in g.Archives)
        {
            job.Step($"Reading {Path.GetFileName(f)}"); var head = Bin.Head(f, 8); List<Node> roots;
            if (head.Starts("<roblox!")) roots = Binary(job, f); else roots = Xml(f);
            var top = g.Archives.Count > 1 ? Path.GetFileNameWithoutExtension(f) + "/" : ""; Write(job, roots, top);
        }
    }

    static void Write(Job job, List<Node> roots, string top)
    {
        job.Step("Scripts and objects"); long n = 0, all = 0, hidden = 0, bytecode = 0; void CountAll(Node x) { all++; foreach (var k in x.Kids) CountAll(k); } foreach (var r in roots) CountAll(r);
        var assets = new SortedSet<string>(StringComparer.Ordinal); using var tree = new StreamWriter(job.PathFor($"Data/{top}tree.txt")); using var js = File.Create(job.PathFor($"Data/{top}properties.json")); using var w = new Utf8JsonWriter(js, new JsonWriterOptions { Encoder = Job.Json.Encoder, Indented = true }); w.WriteStartArray();
        void Go(Node x, string path, int depth)
        {
            job.Progress(++n, all); var name = Job.CleanName(x.Name); if (name.Length == 0) name = "_"; var at = path.Length > 0 ? path + "/" + name : name; tree.WriteLine($"{new string(' ', depth * 2)}{x.Name}{(x.Class == x.Name ? "" : $"  [{x.Class}]")}");
            if (x.Class is "Script" or "LocalScript" or "ModuleScript" && job.Wants(Want.Code))
            {
                var src = x.Props.GetValueOrDefault("Source");
                if (src is byte[] b) { if (b.Length > 0) { job.Write($"Code/{top}{at}.luauc", b, "compiled scripts"); bytecode++; } }
                else if (src is string { Length: > 0 } s)
                {
                    var ctx = x.Props.GetValueOrDefault("RunContext") is uint rc ? rc : 0; var kind = x.Class == "LocalScript" || x.Class == "Script" && ctx == 2 ? ".client" : x.Class == "Script" ? ".server" : "";
                    job.Write($"Code/{top}{at}{(x.Kids.Any(k => k.Class.EndsWith("Script")) ? "/init" : "")}{kind}.luau", s, "scripts");
                }
                else hidden++;
            }
            w.WriteStartObject(); w.WriteString("path", at); w.WriteString("class", x.Class);
            foreach (var (k, v) in x.Props) { if (k is "Name" or "Source" || v == null) continue; w.WritePropertyName(k); Value(w, v, x, assets); }
            w.WriteEndObject(); foreach (var k in x.Kids) Go(k, at, depth + 1);
        }
        foreach (var r in roots) Go(r, "", 0); w.WriteEndArray(); job.Count("objects", all);
        if (assets.Count > 0) { job.Write($"Data/{top}asset ids.txt", string.Join("\n", assets) + "\n"); job.Count("asset links", assets.Count); }
        if (hidden > 0) job.Note($"{hidden} {(hidden == 1 ? "script is" : "scripts are")} empty in the file. Places saved from the game client don't contain the server's scripts."); if (bytecode > 0) job.Note($"{bytecode} {(bytecode == 1 ? "script is" : "scripts are")} compiled Luau, not source.");
    }

    static void Value(Utf8JsonWriter w, object v, Node x, SortedSet<string> assets)
    {
        switch (v)
        {
            case string s: if (s.Contains("rbxassetid://") || s.Contains("roblox.com/asset")) assets.Add(s); w.WriteStringValue(s.Length > 20000 ? s[..20000] + "…" : s); break;
            case bool b: w.WriteBooleanValue(b); break; case long l: w.WriteNumberValue(l); break; case uint u: w.WriteNumberValue(u); break; case int i: w.WriteNumberValue(i); break;
            case float f: if (float.IsFinite(f)) w.WriteNumberValue(f); else w.WriteStringValue(f.ToString(CultureInfo.InvariantCulture)); break; case double d: if (double.IsFinite(d)) w.WriteNumberValue(d); else w.WriteStringValue(d.ToString(CultureInfo.InvariantCulture)); break;
            case float[] a: w.WriteStartArray(); foreach (var q in a) if (float.IsFinite(q)) w.WriteNumberValue(q); else w.WriteStringValue(q.ToString(CultureInfo.InvariantCulture)); w.WriteEndArray(); break;
            case byte[] y: w.WriteStringValue($"{y.Length} bytes of data"); break; case Node n: w.WriteStringValue("→ " + Full(n)); break; default: w.WriteStringValue(v.ToString()); break;
        }
    }
    static string Full(Node n) { var p = n.Name; for (int i = 0; (n = n.Parent!) != null && i < 200; i++) p = n.Name + "/" + p; return p; }

    // ---- binary (.rbxl, .rbxm) -------------------------------------------------------------

    static List<Node> Binary(Job job, string path)
    {
        using var s = Bin.Open(path); s.Position = 32; var types = new Dictionary<uint, (string name, int[] ids)>(); var nodes = new Dictionary<int, Node>(); var shared = new List<byte[]>(); var roots = new List<Node>(); var later = new List<(Node, string, int)>();
        while (s.Position + 16 <= s.Length)
        {
            var kind = Encoding.ASCII.GetString(s.Bytes(4)).TrimEnd('\0'); uint packed = s.U32(), size = s.U32(); s.U32(); if (kind == "END") break;
            if (size > 1u << 30) throw new InvalidDataException("Bad chunk size.");
            byte[] b; if (packed == 0) b = s.Bytes(size); else { var c = s.Bytes(packed); if (c.Length > 4 && c[0] == 0x28 && c[1] == 0xB5 && c[2] == 0x2F && c[3] == 0xFD) { using var z = new ZstdSharp.Decompressor(); b = z.Unwrap(c, (int)size).ToArray(); } else { b = new byte[size]; if (K4os.Compression.LZ4.LZ4Codec.Decode(c, b) != size) throw new InvalidDataException("Bad LZ4 data."); } }
            var r = new R(b);
            switch (kind)
            {
                case "SSTR": r.U32(); for (uint n = r.U32(); n > 0; n--) { r.P += 16; shared.Add(r.Raw()); } break;
                case "INST": { uint id = r.U32(); var name = r.Str(); r.P++; int n = (int)r.U32(); var ids = r.Refs(n); types[id] = (name, ids); foreach (var i in ids) nodes[i] = new Node { Class = name }; break; }
                case "PROP":
                {
                    if (!types.TryGetValue(r.U32(), out var t)) break; var prop = r.Str(); if (r.P >= b.Length) break; byte ty = b[r.P++];
                    try { var v = Values(r, ty, t.ids.Length, shared, prop); for (int i = 0; i < v.Length; i++) { if (ty == 0x13) later.Add((nodes[t.ids[i]], prop, (int)v[i]!)); else nodes[t.ids[i]].Props[prop] = v[i]; } }
                    catch (Exception e) { job.Failed("property", $"{t.name}.{prop} (type 0x{ty:x2})", e); }
                    break;
                }
                case "PRNT": { r.P++; int n = (int)r.U32(); var kid = r.Refs(n); var par = r.Refs(n); for (int i = 0; i < n; i++) { if (!nodes.TryGetValue(kid[i], out var k)) continue; if (par[i] != -1 && nodes.TryGetValue(par[i], out var p) && p != k) { k.Parent = p; p.Kids.Add(k); } else roots.Add(k); } break; }
            }
        }
        foreach (var (n, p, id) in later) if (nodes.TryGetValue(id, out var to)) n.Props[p] = to;
        return roots;
    }

    sealed class R(byte[] b)
    {
        public int P;
        public uint U32() { P += 4; return BitConverter.ToUInt32(b, P - 4); } public float F32() { P += 4; return BitConverter.ToSingle(b, P - 4); } public byte U8() => b[P++]; public ushort U16() { P += 2; return BitConverter.ToUInt16(b, P - 2); }
        public byte[] Raw() { int n = (int)U32(); if (n < 0 || n > b.Length - P) throw new InvalidDataException("Bad text length."); P += n; return b[(P - n)..P]; } public string Str() => Encoding.UTF8.GetString(Raw());
        public uint[] Inter(int n) { var r = new uint[n]; for (int i = 0; i < n; i++) r[i] = (uint)(b[P + i] << 24 | b[P + n + i] << 16 | b[P + 2 * n + i] << 8 | b[P + 3 * n + i]); P += 4 * n; return r; }
        public int[] Ints(int n) => Inter(n).Select(x => (int)(x >> 1) ^ -(int)(x & 1)).ToArray(); public float[] Floats(int n) => Inter(n).Select(x => BitConverter.UInt32BitsToSingle(x >> 1 | x << 31)).ToArray();
        public int[] Refs(int n) { var r = Ints(n); for (int i = 1; i < n; i++) r[i] += r[i - 1]; return r; }
        public long[] Longs(int n) { var r = new long[n]; for (int i = 0; i < n; i++) { ulong x = 0; for (int k = 0; k < 8; k++) x = x << 8 | b[P + k * n + i]; r[i] = (long)(x >> 1) ^ -(long)(x & 1); } P += 8 * n; return r; }
    }

    static readonly HashSet<string> BinaryProps = ["AttributesSerialize", "Tags", "PhysicsData", "SmoothGrid", "PhysicsGrid", "MeshData", "MeshData2", "ChildData", "ChildData2", "MaterialColors", "ClusterGridV3"];

    static object?[] Values(R r, byte type, int n, List<byte[]> shared, string prop)
    {
        var o = new object?[n]; object?[] Each(Func<object?> f) { for (int i = 0; i < n; i++) o[i] = f(); return o; } object?[] Cols(int k) { var c = Enumerable.Range(0, k).Select(_ => r.Floats(n)).ToArray(); for (int i = 0; i < n; i++) { int q = i; o[i] = c.Select(x => x[q]).ToArray(); } return o; }
        switch (type)
        {
            case 0x01: return Each(() => { var b = r.Raw(); if (BinaryProps.Contains(prop)) return b.Length == 0 ? null : b; return b.AsSpan().IndexOf((byte)0) >= 0 && prop != "Source" ? b : Encoding.UTF8.GetString(b); });
            case 0x02: return Each(() => r.U8() != 0); case 0x03: return r.Ints(n).Select(x => (object?)x).ToArray(); case 0x04: return r.Floats(n).Select(x => (object?)x).ToArray(); case 0x05: return Each(() => { var d = BitConverter.Int64BitsToDouble((long)(r.U32() | (ulong)r.U32() << 32)); return d; });
            case 0x06: { var a = r.Floats(n); var b = r.Ints(n); for (int i = 0; i < n; i++) o[i] = new[] { a[i], (float)b[i] }; return o; }
            case 0x07: { var a = r.Floats(n); var b = r.Floats(n); var c = r.Ints(n); var d = r.Ints(n); for (int i = 0; i < n; i++) o[i] = new[] { a[i], c[i], b[i], d[i] }; return o; }
            case 0x08: return Each(() => new[] { r.F32(), r.F32(), r.F32(), r.F32(), r.F32(), r.F32() }); case 0x09 or 0x0A: return Each(() => (uint)r.U8()); case 0x0B or 0x12: return r.Inter(n).Select(x => (object?)x).ToArray();
            case 0x0C or 0x0E: return Cols(3); case 0x0D: return Cols(2); case 0x18: return Cols(4);
            case 0x10: return CFrames();
            case 0x13: return r.Refs(n).Select(x => (object?)x).ToArray(); case 0x14: return Each(() => new float[] { (short)r.U16(), (short)r.U16(), (short)r.U16() });
            case 0x15: return Each(() => { int k = (int)r.U32(); return Enumerable.Range(0, k * 3).Select(_ => r.F32()).ToArray(); }); case 0x16: return Each(() => { int k = (int)r.U32(); return Enumerable.Range(0, k * 5).Select(_ => r.F32()).ToArray(); }); case 0x17: return Each(() => new[] { r.F32(), r.F32() });
            case 0x19: return Each(() => { var f = r.U8(); if ((f & 1) == 0) return null; return Enumerable.Range(0, (f & 2) != 0 ? 6 : 5).Select(_ => r.F32()).ToArray(); });
            case 0x1A: { var c = new byte[3][]; for (int k = 0; k < 3; k++) { c[k] = new byte[n]; for (int i = 0; i < n; i++) c[k][i] = r.U8(); } for (int i = 0; i < n; i++) o[i] = $"#{c[0][i]:X2}{c[1][i]:X2}{c[2][i]:X2}"; return o; }
            case 0x1B or 0x21: return r.Longs(n).Select(x => (object?)x).ToArray(); case 0x1C: return r.Inter(n).Select(x => (object?)(x < shared.Count ? shared[(int)x] : null)).ToArray(); case 0x1D: return Each(() => r.Raw());
            case 0x1E: { r.U8(); var c = CFrames(); if (r.U8() == 2) for (int i = 0; i < n; i++) if (r.U8() == 0) c[i] = null; return c; }
            case 0x1F: return Each(() => null); case 0x20: return Each(() => { var f = r.Str(); int wt = r.U16(); r.U8(); r.Str(); return $"{f} {wt}"; });
            case 0x22: { var k = r.Ints(n); int u = (int)r.U32(); var uris = Enumerable.Range(0, u).Select(_ => r.Str()).ToArray(); int q = 0; for (int i = 0; i < n; i++) o[i] = k[i] == 1 && q < u ? uris[q++] : null; return o; }
            default: throw new NotSupportedException("Unknown kind of value.");
        }
        object?[] CFrames() { var rot = new float[n][]; for (int i = 0; i < n; i++) { byte id = r.U8(); rot[i] = id == 0 ? Enumerable.Range(0, 9).Select(_ => r.F32()).ToArray() : Turn(id); } var x = r.Floats(n); var y = r.Floats(n); var z = r.Floats(n); var c = new object?[n]; for (int i = 0; i < n; i++) c[i] = new[] { x[i], y[i], z[i] }.Concat(rot[i]).ToArray(); return c; }
    }
    /// The 24 right-angle rotations are stored as one number: which way two of the axes point.
    static float[] Turn(byte id) { int a = (id - 1) / 6, b = (id - 1) % 6; float[] N(int f) { var v = new float[3]; v[f % 3] = f < 3 ? 1 : -1; return v; } var x = N(a); var y = N(b); float[] z = [x[1] * y[2] - x[2] * y[1], x[2] * y[0] - x[0] * y[2], x[0] * y[1] - x[1] * y[0]]; return [x[0], y[0], z[0], x[1], y[1], z[1], x[2], y[2], z[2]]; }

    // ---- xml (.rbxlx, .rbxmx) ----------------------------------------------------------------

    static List<Node> Xml(string path)
    {
        var d = new XmlDocument { XmlResolver = null }; using (var r = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, CheckCharacters = false })) d.Load(r);
        if (d.DocumentElement?.Name != "roblox") throw new DumpException("That isn't a Roblox place or model."); var roots = new List<Node>();
        Node Item(XmlElement e, Node? parent)
        {
            var n = new Node { Class = e.GetAttribute("class"), Parent = parent };
            foreach (XmlNode c in e.ChildNodes)
            {
                if (c is not XmlElement x) continue; if (x.Name == "Item") { n.Kids.Add(Item(x, n)); continue; } if (x.Name != "Properties") continue;
                foreach (XmlNode q in x.ChildNodes) if (q is XmlElement p)
                {
                    var name = p.GetAttribute("name"); if (name.Length == 0) continue; var kids = p.ChildNodes.OfType<XmlElement>().ToList(); var t = p.InnerText;
                    n.Props[name] = kids.Count > 0 ? p.Name is "Content" ? t.Trim() : string.Join(", ", kids.Select(k => $"{k.Name} {k.InnerText.Trim()}")) : p.Name switch { "bool" => t == "true", "int" or "int64" or "token" => long.TryParse(t, out var l) ? (p.Name == "token" ? (uint)l : l) : t, "float" or "double" => double.TryParse(t, CultureInfo.InvariantCulture, out var f) ? f : t, "BinaryString" or "SharedString" => t.Trim().Length == 0 ? null : t.Trim(), "Ref" => null, _ => t };
                }
            }
            return n;
        }
        foreach (XmlNode c in d.DocumentElement.ChildNodes) if (c is XmlElement { Name: "Item" } e) roots.Add(Item(e, null)); return roots;
    }
}
