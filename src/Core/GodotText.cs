using System.Globalization;
using System.Text;

namespace GameDumper;

/// Godot turns scenes and resources into its own binary form when a game is exported. This writes them as text again (.tscn and .tres), which Godot's editor can open.
public sealed class GodotText
{
    readonly MemoryStream _s; readonly string[] _names; readonly bool _wide, _named; readonly int _format, _major;
    readonly List<(string type, string path)> _ext = []; readonly List<(string id, long at)> _int = [];
    sealed record Raw(string Text); sealed record Obj(string Type, string Id, List<(string name, object? value)> Props);
    string Str() => Encoding.UTF8.GetString(_s.Bytes(_s.U32())).TrimEnd('\0');
    string Name() { uint i = _s.U32(); return (i & 0x80000000) != 0 ? Encoding.UTF8.GetString(_s.Bytes(i & 0x7FFFFFFF)).TrimEnd('\0') : i < _names.Length ? _names[i] : throw new InvalidDataException("Bad name."); }
    double Real() => _wide ? BitConverter.ToDouble(_s.Bytes(8)) : BitConverter.ToSingle(_s.Bytes(4));

    GodotText(byte[] b)
    {
        _s = new(GodotSound.Unpack(b)); if (!_s.Bytes(4).AsSpan().SequenceEqual("RSRC"u8)) { if (!b.Starts("RSCC")) throw new InvalidDataException("Not a Godot resource."); _s.Position = 0; }
        if (_s.U32() != 0) throw new NotSupportedException("Big-endian resource."); _s.U32(); _major = _s.I32(); _s.I32(); _format = _s.I32(); Str(); _s.I64(); uint flags = _s.U32(); _s.I64(); _named = (flags & 1) != 0; _wide = (flags & 4) != 0; if ((flags & 8) != 0) Str(); _s.Position += 44;
        _names = new string[_s.U32()]; for (int i = 0; i < _names.Length; i++) _names[i] = Str(); uint n = _s.U32(); for (int i = 0; i < n; i++) { var t = Str(); var p = Str(); if ((flags & 2) != 0) _s.I64(); _ext.Add((t, p)); }
        n = _s.U32(); for (int i = 0; i < n; i++) { var p = Str(); _int.Add((p.StartsWith("local://") ? p[8..] : p, _s.I64())); }
    }

    public static string Convert(byte[] b, out bool scene) { var g = new GodotText(b); return g.Write(out scene); }

    string Write(out bool scene)
    {
        var all = new List<Obj>(); foreach (var (id, at) in _int) { _s.Position = at; var type = Str(); var p = new List<(string, object?)>(); uint k = _s.U32(); for (int i = 0; i < k; i++) { var name = Name(); p.Add((name, Value())); } all.Add(new(type, id, p)); } if (all.Count == 0) throw new InvalidDataException("It is empty.");
        var main = all[^1]; scene = main.Type == "PackedScene"; var o = new StringBuilder(); string form = _major >= 4 ? "3" : "2"; string Id(string i) => _major >= 4 ? Quote(i) : i;
        o.Append(scene ? $"[gd_scene load_steps={_ext.Count + all.Count} format={form}]\n" : $"[gd_resource type={Quote(main.Type)} load_steps={_ext.Count + all.Count} format={form}]\n"); if (_ext.Count > 0) o.Append('\n'); for (int i = 0; i < _ext.Count; i++) o.Append($"[ext_resource {(_major >= 4 ? $"type={Quote(_ext[i].type)} path={Quote(_ext[i].path)} id=\"{i + 1}\"" : $"path={Quote(_ext[i].path)} type={Quote(_ext[i].type)} id={i + 1}")}]\n");
        foreach (var r in all.SkipLast(1)) { o.Append($"\n[sub_resource type={Quote(r.Type)} id={Id(r.Id)}]\n"); foreach (var (n, v) in r.Props) o.Append($"{Key(n)} = {Text(v)}\n"); }
        if (scene) Scene(o, main); else { o.Append("\n[resource]\n"); foreach (var (n, v) in main.Props) o.Append($"{Key(n)} = {Text(v)}\n"); } return o.ToString();
    }

    void Scene(StringBuilder o, Obj main)
    {
        var b = ((List<object?>)main.Props.First(p => p.name == "_bundled").value!).Chunk(2).ToDictionary(p => (string)p[0]!, p => p[1]); var names = (string[])b["names"]!; var vars = (List<object?>)b["variants"]!; var r = (long[])b["nodes"]!; var c = (long[])b["conns"]!; var paths = b.TryGetValue("node_paths", out var np) ? ((List<object?>)np!).Select(x => ((Raw)x!).Text[10..^2]).ToList() : []; long count = (long)b["node_count"]!, conns = (long)b["conn_count"]!, ver = b.TryGetValue("version", out var vv) && vv is long l ? l : 1; int i = 0; var where = new List<string>();
        string Path(long id) => (id & 1 << 30) != 0 ? paths[(int)(id & 0xFFFFFF)] : where[(int)(id & 0xFFFFFF)];
        for (int n = 0; n < count; n++)
        {
            long parent = r[i++]; i++; long type = r[i++]; long ni = r[i++]; var name = names[ni & (1 << 18) - 1]; long index = (ni >> 18) - 1, inst = r[i++]; var line = new StringBuilder($"\n[node name={Quote(name)}"); if (type != 0x7FFFFFFF && type >= 0) line.Append($" type={Quote(names[type])}"); bool root = parent < 0 || parent == 0x7FFFFFFF; string up = root ? "" : Path(parent); if (!root) line.Append($" parent={Quote(up)}"); where.Add(root ? "." : up == "." ? name : up + "/" + name);
            int np1 = (int)r[i++]; var props = new List<(string, object?)>(); for (int p = 0; p < np1; p++) { long pn = r[i++]; long pv = r[i++]; props.Add((names[pn & (1 << 30) - 1], vars[(int)pv])); } int g = (int)r[i++]; var groups = new List<string>(); for (int p = 0; p < g; p++) groups.Add(names[r[i++]]);
            if (n == 0 && inst < 0 && b.TryGetValue("base_scene", out var bs) && bs is long bi && bi >= 0) inst = bi; if (index >= 0) line.Append($" index=\"{index}\""); if (groups.Count > 0) line.Append($" groups=[{string.Join(", ", groups.Select(Quote))}]"); if (inst >= 0) line.Append((inst & 1 << 30) != 0 ? $" instance_placeholder={Text(vars[(int)(inst & 0xFFFFFF)])}" : $" instance={Text(vars[(int)(inst & 0xFFFFFF)])}"); o.Append(line).Append("]\n"); foreach (var (pn, v) in props) o.Append($"{Key(pn)} = {Text(v)}\n");
        }
        i = 0; if (conns > 0) o.Append('\n');
        for (int n = 0; n < conns; n++)
        {
            var from = Path(c[i++]); var to = Path(c[i++]); var sig = names[c[i++]]; var met = names[c[i++]]; long flags = c[i++]; int binds = (int)c[i++]; var bl = new List<string>(); for (int k = 0; k < binds; k++) bl.Add(Text(vars[(int)c[i++]])); long un = ver >= 3 ? c[i++] : 0; o.Append($"[connection signal={Quote(sig)} from={Quote(from)} to={Quote(to)} method={Quote(met)}{(flags != 2 ? $" flags={flags}" : "")}{(un > 0 ? $" unbinds={un}" : "")}{(bl.Count > 0 ? $" binds= [{string.Join(", ", bl)}]" : "")}]\n");
        }
        if (b.TryGetValue("editable_instances", out var ed) && ed is List<object?> el) foreach (var x in el) o.Append($"\n[editable path={Quote(((Raw)x!).Text[10..^2])}]\n");
    }

    // ---- values -------------------------------------------------------------------------------

    byte[] Padded(uint n) { var r = _s.Bytes(n); _s.Position += (4 - n % 4) % 4; return r; }
    string F(double d) => _wide ? Num(d, true) : Num(d, false);
    static string Num(double d, bool wide) { if (double.IsNaN(d)) return "nan"; if (double.IsInfinity(d)) return d > 0 ? "inf" : "-inf"; var s = wide ? d.ToString("R", CultureInfo.InvariantCulture) : ((float)d).ToString("R", CultureInfo.InvariantCulture); return s.Replace("E", "e"); }
    string Reals(int n) => string.Join(", ", Enumerable.Range(0, n).Select(_ => F(Real())));
    string Ints(int n) => string.Join(", ", Enumerable.Range(0, n).Select(_ => _s.I32().ToString()));
    string Kind(string now, string old) => _major >= 4 ? now : old;

    object? Value()
    {
        uint t = _s.U32();
        switch (t)
        {
            case 1: return null; case 2: return _s.U32() != 0; case 3: return (long)_s.I32(); case 4: return (double)BitConverter.ToSingle(_s.Bytes(4)) is var f ? new Raw(Float(Num(f, false))) : null; case 5: return Str(); case 44: return new Raw("&" + Quote(Str()));
            case 10: return new Raw($"Vector2({Reals(2)})"); case 11: return new Raw($"Rect2({Reals(4)})"); case 12: return new Raw($"Vector3({Reals(3)})"); case 13: return new Raw($"Plane({Reals(4)})"); case 14: return new Raw($"{Kind("Quaternion", "Quat")}({Reals(4)})"); case 15: return new Raw($"AABB({Reals(6)})"); case 16: return new Raw($"Basis({Reals(9)})"); case 17: return new Raw($"{Kind("Transform3D", "Transform")}({Reals(12)})"); case 18: return new Raw($"Transform2D({Reals(6)})");
            case 20: return new Raw($"Color({string.Join(", ", Enumerable.Range(0, 4).Select(_ => Num(BitConverter.ToSingle(_s.Bytes(4)), false)))})");
            case 22: { int n = _s.U16(), sub = _s.U16(); bool abs = (sub & 0x8000) != 0; sub &= 0x7FFF; if (_format < 3) sub++; var a = Enumerable.Range(0, n).Select(_ => Name()).ToList(); var q = Enumerable.Range(0, sub).Select(_ => Name()).ToList(); return new Raw($"NodePath({Quote((abs ? "/" : "") + string.Join("/", a) + string.Concat(q.Select(x => ":" + x)))})"); }
            case 23: _s.U32(); return new Raw("RID()");
            case 24: { uint k = _s.U32(); if (k == 0) return null; if (k == 1) { var ty = Str(); var p = Str(); int i = _ext.FindIndex(e => e.path == p); if (i < 0) { _ext.Add((ty, p)); i = _ext.Count - 1; } return Ref("ExtResource", (i + 1).ToString()); } uint x = _s.U32(); if (k == 3) return Ref("ExtResource", (x + 1).ToString()); return Ref("SubResource", _named && x < _int.Count ? _int[(int)x].id : x.ToString()); }
            case 26: { uint n = _s.U32() & 0x7FFFFFFF; var d = new Dict(); for (uint i = 0; i < n * 2; i++) d.Add(Value()); return d; } case 30: { uint n = _s.U32() & 0x7FFFFFFF; var l = new List<object?>(); for (uint i = 0; i < n; i++) l.Add(Value()); return l; }
            case 31: { var b = Padded(_s.U32()); return _major >= 4 && _format >= 6 ? new Raw($"PackedByteArray(\"{System.Convert.ToBase64String(b)}\")") : new Raw($"{Kind("PackedByteArray", "PoolByteArray")}({string.Join(", ", b)})"); }
            case 32: { uint n = _s.U32(); var r = new long[n]; for (int i = 0; i < n; i++) r[i] = _s.I32(); return r; } case 33: { int n = _s.I32(); return new Raw($"{Kind("PackedFloat32Array", "PoolRealArray")}({string.Join(", ", Enumerable.Range(0, n).Select(_ => Num(BitConverter.ToSingle(_s.Bytes(4)), false)))})"); }
            case 34: { int n = _s.I32(); var a = new string[n]; for (int i = 0; i < n; i++) a[i] = Str(); return a; } case 35: { int n = _s.I32(); return new Raw($"{Kind("PackedVector3Array", "PoolVector3Array")}({Reals(n * 3)})"); } case 36: { int n = _s.I32(); return new Raw($"{Kind("PackedColorArray", "PoolColorArray")}({string.Join(", ", Enumerable.Range(0, n * 4).Select(_ => Num(BitConverter.ToSingle(_s.Bytes(4)), false)))})"); } case 37: { int n = _s.I32(); return new Raw($"{Kind("PackedVector2Array", "PoolVector2Array")}({Reals(n * 2)})"); }
            case 40: return _s.I64(); case 41: return new Raw(Float(Num(BitConverter.ToDouble(_s.Bytes(8)), true))); case 42: return new Raw("Callable()"); case 43: return new Raw("Signal()"); case 45: return new Raw($"Vector2i({Ints(2)})"); case 46: return new Raw($"Rect2i({Ints(4)})"); case 47: return new Raw($"Vector3i({Ints(3)})");
            case 48: { uint n = _s.U32(); return new Raw($"PackedInt64Array({string.Join(", ", Enumerable.Range(0, (int)n).Select(_ => _s.I64()))})"); } case 49: { int n = _s.I32(); return new Raw($"PackedFloat64Array({string.Join(", ", Enumerable.Range(0, n).Select(_ => Num(BitConverter.ToDouble(_s.Bytes(8)), true)))})"); }
            case 50: return new Raw($"Vector4({Reals(4)})"); case 51: return new Raw($"Vector4i({Ints(4)})"); case 52: return new Raw($"Projection({Reals(16)})"); case 53: { int n = _s.I32(); return new Raw($"PackedVector4Array({Reals(n * 4)})"); }
            default: throw new NotSupportedException($"Value kind {t} isn't supported.");
        }
    }
    sealed class Dict : List<object?>;
    object Ref(string kind, string id) => new Raw(_major >= 4 ? $"{kind}({Quote(id)})" : $"{kind}( {id} )");
    static string Float(string s) => s.Contains('.') || s.Contains('e') || s.Contains('n') ? s : s + ".0";
    static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    static string Key(string n) => n.Length > 0 && n.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '/' or ':') ? n : Quote(n);

    string Text(object? v) => v switch
    {
        null => "null", bool b => b ? "true" : "false", long l => l.ToString(), Raw r => r.Text, string s => Quote(s), long[] a => $"{Kind("PackedInt32Array", "PoolIntArray")}({string.Join(", ", a)})", string[] a => $"{Kind("PackedStringArray", "PoolStringArray")}({string.Join(", ", a.Select(Quote))})",
        Dict d => d.Count == 0 ? "{}" : "{\n" + string.Join(",\n", d.Chunk(2).Select(p => $"{Text(p[0])}: {Text(p[1])}")) + "\n}", List<object?> l => $"[{string.Join(", ", l.Select(Text))}]", _ => throw new NotSupportedException()
    };
}
