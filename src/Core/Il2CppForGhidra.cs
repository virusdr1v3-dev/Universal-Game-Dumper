using System.Reflection;
using System.Text;
using LibCpp2IL;
using LibCpp2IL.BinaryStructures;
using LibCpp2IL.Metadata;
using LibCpp2IL.Reflection;

namespace GameDumper;

/// Writes down what the metadata knows (names, signatures, class layouts, strings) in a form the Ghidra script reads.
/// Type codes: v void, b bool, c char, i1..u8 integers, f4 f8 floats, p unknown pointer, pX pointer to class X, sX value type X, a+code array.
public static class Il2CppForGhidra
{
    public static int Write(LibCpp2IlContext lib, string dir)
    {
        Directory.CreateDirectory(dir); int selected = 0;
        var names = new Dictionary<Il2CppTypeDefinition, string>(); var used = new HashSet<string>();
        foreach (var t in lib.Metadata.typeDefs) { var n = Id(t.FullName ?? "type"); var u = n; for (int i = 2; !used.Add(u); i++) u = n + "_" + i; names[t] = u; }
        var own = lib.Metadata.imageDefinitions.Where(i => Managed.IsGameCode(i.Name ?? "")).ToHashSet();
        if (own.Count == 0) own = lib.Metadata.imageDefinitions.ToHashSet();

        using (var w = new StreamWriter(Path.Combine(dir, "types.tsv")))
            foreach (var t in lib.Metadata.typeDefs)
            {
                if (t.IsInterface || t.IsEnumType || t.GenericContainer != null) continue;
                try
                {
                    int head = t.IsValueType ? 16 : 0; var size = (long)t.RawSizes.instance_size - head; if (size <= 0 || size > 1 << 20) continue;
                    w.WriteLine($"T\t{names[t]}\t{size}\t{(t.IsValueType ? 1 : 0)}");
                    for (var b = t; b != null; b = b.IsValueType ? null : Base(b))
                    {
                        if (b.GenericContainer != null) break;
                        foreach (var f in b.FieldInfos ?? [])
                        {
                            bool st = (f.Attributes & FieldAttributes.Static) != 0; if ((f.Attributes & FieldAttributes.Literal) != 0 || st && b != t || f.FieldOffset < 0) continue;
                            w.WriteLine($"{(st ? "S" : "F")}\t{f.FieldOffset}\t{Code(f.Field.RawFieldType!)}\t{Id(f.Field.Name ?? "field")}");
                        }
                    }
                }
                catch { }
            }

        using (var w = new StreamWriter(Path.Combine(dir, "functions.tsv")))
            foreach (var image in lib.Metadata.imageDefinitions)
            {
                bool sel = own.Contains(image);
                foreach (var t in image.Types) foreach (var m in t.Methods ?? [])
                {
                    try
                    {
                        if (m.MethodPointer == 0) continue; var ps = new List<string>(); var ret = Code(m.RawReturnType!);
                        if (Big(ret, m.RawReturnType!)) { ps.Add("p" + ret[1..] + " result"); ret = "p" + ret[1..]; }
                        if (!m.IsStatic) ps.Add("p" + names[t] + " this");
                        foreach (var p in m.Parameters ?? []) { var c = Code(p.RawType); if (Big(c, p.RawType)) c = "p" + c[1..]; if (p.RawType.Byref == 1) c = c[0] is 'p' or 'a' ? "p" : "*" + c; ps.Add(c + " " + Id(string.IsNullOrEmpty(p.ParameterName) ? "arg" + ps.Count : p.ParameterName)); }
                        w.WriteLine($"{m.Rva:X}\t{(sel ? 1 : 0)}\t{t.FullName}\t{names[t]}\t{m.Name}\t{ret}\t{string.Join('|', ps)}"); if (sel) selected++;
                    }
                    catch { }
                }
            }

        using (var w = new StreamWriter(Path.Combine(dir, "globals.tsv")))
        {
            var raw = lib.Binary.GetRawBinaryContent(); int ptr = lib.Binary.PointerSizeBytes; var pe = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(raw.ToArray())).PEHeaders;
            foreach (var s in pe.SectionHeaders)
            {
                if ((s.SectionCharacteristics & System.Reflection.PortableExecutable.SectionCharacteristics.MemWrite) == 0) continue;
                for (int o = s.PointerToRawData; o + ptr <= Math.Min(raw.Length, s.PointerToRawData + s.SizeOfRawData); o += ptr)
                {
                    ulong v = ptr == 8 ? BitConverter.ToUInt64(raw[o..]) : BitConverter.ToUInt32(raw[o..]);
                    if (v == 0 || v > 0xFFFFFFFF || (v & 1) == 0 && lib.Metadata.MetadataVersion >= 27 || v < 0x20000000) continue;
                    var u = MetadataUsage.DecodeMetadataUsage(v, 0, lib); if (u is not { IsValid: true }) continue;
                    uint rva = (uint)(o - s.PointerToRawData + s.VirtualAddress);
                    try
                    {
                        switch (u.Type)
                        {
                            case MetadataUsageType.StringLiteral: w.WriteLine($"{rva:X}\tS\tStringLiteral_{u.RawValue}\t{Esc(u.AsLiteral())}"); break;
                            case MetadataUsageType.TypeInfo: { var d = u.AsType(); var c = Code(d); var n = c.Length > 1 && c[0] is 'p' or 's' ? c[1..] : Id(LibCpp2ILUtils.GetTypeReflectionData(d).ToString()); w.WriteLine($"{rva:X}\tT\t{n}_TypeInfo\t{(c[0] is 'p' or 's' ? c[1..] : "")}"); break; }
                            case MetadataUsageType.Type: w.WriteLine($"{rva:X}\tO\ttypeof_{Id(LibCpp2ILUtils.GetTypeReflectionData(u.AsType()).ToString())}\t"); break;
                            case MetadataUsageType.MethodDef: { var m = u.AsMethod(); w.WriteLine($"{rva:X}\tO\tMethod_{Id(m.DeclaringType!.Name + "_" + m.Name)}\t"); break; }
                            case MetadataUsageType.MethodRef: { var m = u.AsGenericMethodRef().BaseMethod; w.WriteLine($"{rva:X}\tO\tMethod_{Id(m.DeclaringType!.Name + "_" + m.Name)}\t"); break; }
                            case MetadataUsageType.FieldInfo: { var f = u.AsField(); w.WriteLine($"{rva:X}\tO\tField_{Id(f.Name ?? "")}\t"); break; }
                        }
                    }
                    catch { }
                }
            }
        }
        return selected;

        Il2CppTypeDefinition? Base(Il2CppTypeDefinition t) { try { return t.RawBaseType == null ? null : t.BaseType?.baseType; } catch { return null; } }

        bool Big(string code, Il2CppType t) { if (code[0] != 's') return false; try { var z = (long)Def(t)!.RawSizes.instance_size - 16; return z is not (1 or 2 or 4 or 8); } catch { return true; } }
        Il2CppTypeDefinition? Def(Il2CppType t) => LibCpp2ILUtils.GetTypeReflectionData(t).baseType;

        string Code(Il2CppType t)
        {
            switch (t.Type)
            {
                case Il2CppTypeEnum.IL2CPP_TYPE_VOID: return "v"; case Il2CppTypeEnum.IL2CPP_TYPE_BOOLEAN: return "b"; case Il2CppTypeEnum.IL2CPP_TYPE_CHAR: return "c";
                case Il2CppTypeEnum.IL2CPP_TYPE_I1: return "i1"; case Il2CppTypeEnum.IL2CPP_TYPE_U1: return "u1"; case Il2CppTypeEnum.IL2CPP_TYPE_I2: return "i2"; case Il2CppTypeEnum.IL2CPP_TYPE_U2: return "u2"; case Il2CppTypeEnum.IL2CPP_TYPE_I4: return "i4"; case Il2CppTypeEnum.IL2CPP_TYPE_U4: return "u4"; case Il2CppTypeEnum.IL2CPP_TYPE_I8: return "i8"; case Il2CppTypeEnum.IL2CPP_TYPE_U8: return "u8"; case Il2CppTypeEnum.IL2CPP_TYPE_R4: return "f4"; case Il2CppTypeEnum.IL2CPP_TYPE_R8: return "f8";
                case Il2CppTypeEnum.IL2CPP_TYPE_STRING or Il2CppTypeEnum.IL2CPP_TYPE_OBJECT or Il2CppTypeEnum.IL2CPP_TYPE_CLASS or Il2CppTypeEnum.IL2CPP_TYPE_VALUETYPE:
                    var d = Def(t); if (d == null) return "p"; if (d.IsEnumType) return Code(d.EnumUnderlyingType); if (d.IsInterface) return "p"; return (d.IsValueType ? "s" : "p") + names[d];
                case Il2CppTypeEnum.IL2CPP_TYPE_SZARRAY: { var e = LibCpp2ILUtils.GetTypeReflectionData(t).arrayType; return "a" + CodeOf(e); }
                case Il2CppTypeEnum.IL2CPP_TYPE_GENERICINST: { var g = Def(t); if (g == null) return "p"; return g.IsValueType ? "s?" : "p"; }
                default: return "p";
            }
        }
        string CodeOf(Il2CppTypeReflectionData? r)
        {
            if (r == null || r.isArray || r.isPointer || !r.isType || r.isGenericType || r.baseType == null) return "p";
            var d = r.baseType; if (d.IsEnumType) return Code(d.EnumUnderlyingType); if (d.IsInterface) return "p";
            var p = d.FullName switch { "System.Boolean" => "b", "System.Char" => "c", "System.SByte" => "i1", "System.Byte" => "u1", "System.Int16" => "i2", "System.UInt16" => "u2", "System.Int32" => "i4", "System.UInt32" => "u4", "System.Int64" => "i8", "System.UInt64" => "u8", "System.Single" => "f4", "System.Double" => "f8", _ => null };
            return p ?? (d.IsValueType ? "s" : "p") + names[d];
        }
    }

    static string Id(string s) { var b = new StringBuilder(s.Length); foreach (var c in s) b.Append(char.IsAsciiLetterOrDigit(c) || c == '_' ? c : c == '`' ? '_' : c > 127 && char.IsLetter(c) ? c : '_'); if (b.Length == 0 || char.IsDigit(b[0])) b.Insert(0, '_'); return b.Length > 180 ? b.ToString(0, 180) : b.ToString(); }
    static string Esc(string s) => (s.Length > 400 ? s[..400] + "…" : s).Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
}
