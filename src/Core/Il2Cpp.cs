using System.Globalization;
using System.Reflection;
using System.Text;
using Cpp2IL.Core;
using Cpp2IL.Core.OutputFormats;
using LibCpp2IL;
using LibCpp2IL.BinaryStructures;
using LibCpp2IL.Logging;
using LibCpp2IL.Metadata;
using LibCpp2IL.Reflection;

namespace GameDumper;

/// Unity games whose C# was turned into machine code: names, layout and addresses come from global-metadata.dat.
public static class Il2Cpp
{
    sealed class Quiet : LogWriter { public override void Info(string m) { } public override void Warn(string m) { } public override void Error(string m) { } public override void Verbose(string m) { } }

    /// Returns the folder with the rebuilt DLLs, or null when the game could not be read.
    public static string? Run(Job job, string binary, string metadata, string unityVersion, string? tables)
    {
        if (!File.Exists(metadata)) { job.Skip("global-metadata.dat is missing, so class names can't be read."); return null; }
        if (!File.Exists(binary)) { job.Skip("GameAssembly.dll is missing, so classes can't be read."); return null; }
        if (Bin.Head(metadata, 4) is not [0xAF, 0x1B, 0xB1, 0xFA])
        {
            job.Skip("The game's class information (global-metadata.dat) is encrypted, so its classes can't be read from the files. Images and other content are not affected.");
            return null;
        }
        job.Step("Reading classes");
        LibLogger.Writer = new Quiet();
        LibCpp2IlContext lib;
        try
        {
            Cpp2IlApi.Init(Path.Combine(AppContext.BaseDirectory, "no-plugins"));
            Cpp2IlApi.InitializeLibCpp2Il(binary, metadata, AssetRipper.Primitives.UnityVersion.Parse(unityVersion));
            LibLogger.Writer = new Quiet();
            lib = Cpp2IlApi.CurrentAppContext!.LibCpp2IlContext;
        }
        catch (Exception e)
        {
            var why = e; while (why.InnerException != null) why = why.InnerException;
            job.Failed("il2cpp", Path.GetFileName(binary), why);
            job.Skip("The classes couldn't be read. The game may be protected, or made with a Unity version this program doesn't know yet.");
            return null;
        }

        if (job.Wants(Want.Code)) WriteCs(job, lib);
        if (tables != null) try { job.Step("Preparing names for Ghidra"); Directory.CreateDirectory(tables); Il2CppForGhidra.Write(lib, tables); } catch (Exception e) { job.Failed("names for Ghidra", "", e); }

        string? dlls = null;
        if (job.Wants(Want.Code) || job.Wants(Want.Data))
        {
            job.Step("Building DLLs for dnSpy and ILSpy");
            dlls = Path.GetDirectoryName(job.PathFor("Code/DLLs/x"))!;
            // Without this step the DLLs lack [SerializeField], and settings objects would be read wrongly.
            try { new Cpp2IL.Core.ProcessingLayers.AttributeAnalysisProcessingLayer().Process(Cpp2IlApi.CurrentAppContext!); } catch (Exception e) { job.Failed("attributes", "", e); }
            try { new AsmResolverDllOutputFormatDefault().DoOutput(Cpp2IlApi.CurrentAppContext!, dlls); job.Count("DLLs", Directory.GetFiles(dlls, "*.dll").Length); }
            catch (Exception e) { job.Failed("DLLs", "", e); if (Directory.GetFiles(dlls, "*.dll").Length == 0) dlls = null; }
        }
        Cpp2IlApi.ResetInternalState();
        GC.Collect();
        return dlls;
    }

    static void WriteCs(Job job, LibCpp2IlContext lib)
    {
        job.Step("Writing classes");
        var images = lib.Metadata.imageDefinitions;
        long done = 0, total = lib.Metadata.typeDefs.Length, methods = 0, fields = 0;
        using var all = new StreamWriter(job.PathFor("Code/dump.cs"));
        using var names = new StreamWriter(job.PathFor("Code/Ghidra/methods.tsv"));
        for (int i = 0; i < images.Length; i++) all.WriteLine($"// Image {i}: {images[i].Name}");
        all.WriteLine();
        foreach (var image in images)
        {
            var asm = Path.GetFileNameWithoutExtension(image.Name ?? "unknown");
            using var one = new StreamWriter(job.PathFor($"Code/Classes/{asm}.cs"));
            var sb = new StringBuilder();
            foreach (var type in image.Types)
            {
                sb.Clear();
                try { Type(sb, type, names, ref methods, ref fields); }
                catch (Exception e) { job.Failed("class", type.FullName ?? "?", e); sb.AppendLine($"// This class couldn't be read: {type.FullName}\n"); }
                foreach (var chunk in sb.GetChunks()) { all.Write(chunk.Span); one.Write(chunk.Span); }
                job.Progress(++done, total);
            }
        }
        job.Count("classes", total); job.Count("methods", methods); job.Count("fields", fields);

        using (var res = typeof(Il2Cpp).Assembly.GetManifestResourceStream("ApplyNames.java"))
            if (res != null) { using var o = File.Create(job.PathFor("Code/Ghidra/ApplyNames.java")); res.CopyTo(o); }

        job.Step("Writing text used by the code");
        using var strings = new StreamWriter(job.PathFor("Code/strings.txt"));
        var lits = lib.Metadata.stringLiterals;
        for (uint i = 0; i < lits.Length; i++)
        {
            try { strings.WriteLine(lib.Metadata.GetStringLiteralFromIndex(i).Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n")); } catch { }
        }
        job.Count("strings", lits.Length);
    }

    static readonly Dictionary<string, string> Short = new()
    {
        ["System.Void"] = "void", ["System.Boolean"] = "bool", ["System.Int32"] = "int", ["System.UInt32"] = "uint", ["System.Int64"] = "long", ["System.UInt64"] = "ulong", ["System.Int16"] = "short", ["System.UInt16"] = "ushort",
        ["System.Byte"] = "byte", ["System.SByte"] = "sbyte", ["System.Single"] = "float", ["System.Double"] = "double", ["System.String"] = "string", ["System.Char"] = "char", ["System.Object"] = "object", ["System.Decimal"] = "decimal", ["System.IntPtr"] = "IntPtr", ["System.UIntPtr"] = "UIntPtr",
    };

    static string Bare(string? n) { n ??= "?"; var i = n.IndexOf('`'); return i < 0 ? n : n[..i]; }

    static string N(Il2CppTypeReflectionData? t)
    {
        if (t == null) return "?";
        var p = t.isPointer ? "*" : "";
        if (t.isArray) return N(t.arrayType) + "[" + new string(',', Math.Max(0, t.arrayRank - 1)) + "]" + p;
        if (!t.isType) return t.variableGenericParamName + p;
        var full = t.baseType!.FullName ?? "?";
        if (!t.isGenericType) return (Short.TryGetValue(full, out var s) ? s : TypeName(t.baseType)) + p;
        if (full == "System.Nullable`1" && t.genericParams.Length == 1) return N(t.genericParams[0]) + "?" + p;
        return TypeName(t.baseType) + "<" + string.Join(", ", t.genericParams.Select(N)) + ">" + p;
    }
    static string TypeName(Il2CppTypeDefinition t) => t.DeclaringType is { } d ? TypeName(d) + "." + Bare(t.Name) : Bare(t.Name);

    static string Value(object? v) => v switch
    {
        null => "null", string s => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\"",
        bool b => b ? "true" : "false", char c => char.IsControl(c) || char.IsSurrogate(c) ? $"'\\u{(int)c:x4}'" : c == '\'' ? "'\\''" : $"'{c}'",
        float f => f.ToString("R", CultureInfo.InvariantCulture) + "f", double d => d.ToString("R", CultureInfo.InvariantCulture),
        byte[] => "/* data */", IFormattable x => x.ToString(null, CultureInfo.InvariantCulture), _ => v.ToString() ?? "null"
    };

    static string Generics(Il2CppGenericContainer? c) { if (c == null) return ""; try { return "<" + string.Join(", ", c.GenericParameters.Select(p => p.Name)) + ">"; } catch { return ""; } }

    static void Type(StringBuilder sb, Il2CppTypeDefinition t, TextWriter names, ref long methods, ref long fieldCount)
    {
        var a = t.Attributes;
        sb.Append("// Namespace: ").AppendLine(Outer(t).Namespace);
        var vis = (a & TypeAttributes.VisibilityMask) switch
        {
            TypeAttributes.Public or TypeAttributes.NestedPublic => "public ", TypeAttributes.NestedPrivate => "private ", TypeAttributes.NestedFamily => "protected ", TypeAttributes.NestedFamORAssem => "protected internal ", _ => "internal "
        };
        var fields = t.FieldInfos ?? [];
        var baseName = t.RawBaseType == null ? null : N(t.BaseType);
        var isDelegate = baseName is "MulticastDelegate";
        sb.Append(vis);
        if (t.IsInterface) sb.Append("interface ");
        else if (t.IsEnumType) sb.Append("enum ");
        else if (t.IsValueType) sb.Append("struct ");
        else
        {
            if (t.IsAbstract && (a & TypeAttributes.Sealed) != 0) sb.Append("static ");
            else if (t.IsAbstract) sb.Append("abstract ");
            else if ((a & TypeAttributes.Sealed) != 0) sb.Append("sealed ");
            sb.Append("class ");
        }
        sb.Append(TypeName(t)).Append(Generics(t.GenericContainer));
        var bases = new List<string>();
        if (t.IsEnumType) { var u = N(LibCpp2ILUtils.GetTypeReflectionData(t.EnumUnderlyingType)); if (u != "int") bases.Add(u); }
        else
        {
            if (!t.IsValueType && baseName is not (null or "object")) bases.Add(baseName);
            if (!isDelegate) bases.AddRange((t.Interfaces ?? []).Select(N));
        }
        if (bases.Count > 0) sb.Append(" : ").Append(string.Join(", ", bases));
        sb.Append(" // TypeDefIndex: ").Append(t.TypeIndex.Value).AppendLine().AppendLine("{");

        bool any = false;
        if (t.IsEnumType)
        {
            foreach (var f in fields) if ((f.Attributes & FieldAttributes.Static) != 0) { sb.Append('\t').Append(f.Field.Name).Append(" = ").Append(Value(f.DefaultValue)).AppendLine(","); fieldCount++; }
            sb.AppendLine("}").AppendLine(); return;
        }
        if (fields.Length > 0)
        {
            sb.AppendLine("\t// Fields"); any = true;
            foreach (var f in fields)
            {
                fieldCount++;
                var fa = f.Attributes; var lit = (fa & FieldAttributes.Literal) != 0;
                sb.Append('\t').Append((fa & FieldAttributes.FieldAccessMask) switch { FieldAttributes.Public => "public ", FieldAttributes.Family => "protected ", FieldAttributes.Assembly => "internal ", FieldAttributes.FamORAssem => "protected internal ", _ => "private " });
                sb.Append(lit ? "const " : (fa & FieldAttributes.Static) != 0 ? "static " : "");
                if (!lit && (fa & FieldAttributes.InitOnly) != 0) sb.Append("readonly ");
                sb.Append(N(LibCpp2ILUtils.GetTypeReflectionData(f.Field.RawFieldType!))).Append(' ').Append(f.Field.Name);
                if (lit || f.DefaultValue is not null and not byte[]) sb.Append(" = ").Append(Value(f.DefaultValue));
                sb.Append(';');
                if (!lit) sb.Append(" // 0x").Append(f.FieldOffset.ToString("X"));
                sb.AppendLine();
            }
        }
        var props = t.Properties ?? [];
        if (props.Length > 0)
        {
            if (any) sb.AppendLine(); any = true; sb.AppendLine("\t// Properties");
            foreach (var p in props)
            {
                var m = p.Getter ?? p.Setter; if (m == null) continue;
                var type = p.Getter != null ? N(p.Getter.ReturnType) : p.Setter!.Parameters is { Length: > 0 } ps ? N(ps[^1].Type) : "?";
                sb.Append('\t').Append(Mods(m)).Append(type).Append(' ').Append(p.Name).Append(" { ").Append(p.Getter != null ? "get; " : "").Append(p.Setter != null ? "set; " : "").AppendLine("}");
            }
        }
        var ms = t.Methods ?? [];
        if (ms.Length > 0)
        {
            if (any) sb.AppendLine(); sb.AppendLine("\t// Methods");
            var full = t.FullName;
            foreach (var m in ms)
            {
                methods++;
                sb.AppendLine();
                var va = m.MethodPointer;
                if (va != 0)
                {
                    var rva = m.Rva;
                    sb.Append("\t// RVA: 0x").Append(rva.ToString("X")).Append(" Offset: 0x").Append(m.MethodOffsetInFile.ToString("X")).Append(" VA: 0x").Append(va.ToString("X"));
                    names.Write(rva.ToString("X")); names.Write('\t'); names.Write(full); names.Write("$$"); names.WriteLine(m.Name);
                }
                else sb.Append("\t// No address");
                if (m.slot != ushort.MaxValue) sb.Append(" Slot: ").Append(m.slot);
                sb.AppendLine();
                sb.Append('\t').Append(Mods(m)).Append(N(m.ReturnType)).Append(' ').Append(m.Name).Append(Generics(m.GenericContainer)).Append('(');
                var ps = m.Parameters ?? [];
                for (int i = 0; i < ps.Length; i++)
                {
                    var p = ps[i]; if (i > 0) sb.Append(", ");
                    if (p.RawType.Byref == 1) sb.Append((p.Attributes & ParameterAttributes.Out) != 0 ? "out " : (p.Attributes & ParameterAttributes.In) != 0 ? "in " : "ref ");
                    sb.Append(N(p.Type)).Append(' ').Append(string.IsNullOrEmpty(p.ParameterName) ? "param" + i : p.ParameterName);
                    if ((p.Attributes & ParameterAttributes.HasDefault) != 0) sb.Append(" = ").Append(Value(p.DefaultValue));
                }
                sb.Append(')').AppendLine(va == 0 && (m.Attributes & MethodAttributes.Abstract) != 0 ? ";" : " { }");
            }
        }
        sb.AppendLine("}").AppendLine();
    }
    static Il2CppTypeDefinition Outer(Il2CppTypeDefinition t) { while (t.DeclaringType is { } d) t = d; return t; }

    static string Mods(Il2CppMethodDefinition m)
    {
        if (m.DeclaringType!.IsInterface) return "";
        var a = m.Attributes;
        var s = (a & MethodAttributes.MemberAccessMask) switch { MethodAttributes.Public => "public ", MethodAttributes.Family => "protected ", MethodAttributes.Assembly => "internal ", MethodAttributes.FamORAssem => "protected internal ", _ => "private " };
        if ((a & MethodAttributes.Static) != 0) return s + "static ";
        if ((a & MethodAttributes.Virtual) == 0) return s;
        if ((a & MethodAttributes.NewSlot) == 0) return s + ((a & MethodAttributes.Final) != 0 ? "sealed override " : "override ");
        return s + ((a & MethodAttributes.Abstract) != 0 ? "abstract " : (a & MethodAttributes.Final) != 0 ? "" : "virtual ");
    }
}
