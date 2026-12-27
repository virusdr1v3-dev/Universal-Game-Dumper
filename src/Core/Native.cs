using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;

namespace GameDumper;

/// What a native Windows program gives away without decompiling it: classes, functions it imports and exports, text.
public static class Native
{
    /// Names the packer or DRM when its sections are visible. Null means none was seen, not that there is none.
    public static string? Protection(string exe)
    {
        try
        {
            using var f = Bin.Open(exe); using var pe = new PEReader(f); var s = pe.PEHeaders.SectionHeaders.Select(h => h.Name).ToList();
            bool Has(params string[] n) => s.Any(x => n.Any(y => x.StartsWith(y, StringComparison.OrdinalIgnoreCase)));
            if (Has(".byfron")) return "Hyperion (Byfron)"; if (Has(".vmp")) return "VMProtect"; if (Has(".themida", ".winlice")) return "Themida"; if (Has("UPX")) return "UPX"; if (Has(".enigma")) return "Enigma"; if (Has(".aspack", ".adata")) return "ASPack"; if (Has(".bind")) return "SteamStub"; if (Has(".arch") && Has(".srdata", ".xcode", ".xtext")) return "Denuvo"; if (Has(".mpress")) return "MPRESS";
        }
        catch { }
        return null;
    }

    public static void Run(Job job, string exe)
    {
        job.Step($"Program: {Path.GetFileName(exe)}");
        byte[] b = File.ReadAllBytes(exe); PEHeaders h;
        try { h = new PEReader(new MemoryStream(b)).PEHeaders; if (h.PEHeader == null) throw new BadImageFormatException(); }
        catch { job.Failed("program", exe); job.Note("The exe couldn't be read as a Windows program."); return; }
        var img = new Image(b, h); var to = "Native/" + Path.GetFileNameWithoutExtension(exe) + "/";
        if (Protection(exe) is { } prot) job.Note($"The exe is protected with {prot}, so class names and text inside it may be missing.");

        if (ProgramFacts.Encrypted(exe)) job.Note("The program's machine code is encrypted in the file and is only unlocked while it runs, so only its outer parts could be read: sections, imports and what text is left open.");

        var info = new StringBuilder();
        info.AppendLine($"File        {Path.GetFileName(exe)}").AppendLine($"Machine     {h.CoffHeader.Machine}").AppendLine($"Image base  0x{h.PEHeader.ImageBase:X}").AppendLine($"Entry point 0x{h.PEHeader.AddressOfEntryPoint:X}").AppendLine($"Built       {DateTimeOffset.FromUnixTimeSeconds((uint)h.CoffHeader.TimeDateStamp):yyyy-MM-dd} (as written in the file)").AppendLine().AppendLine("Section       Address     Size        In file");
        foreach (var s in h.SectionHeaders) info.AppendLine($"{s.Name,-12}  0x{s.VirtualAddress:X8}  0x{s.VirtualSize:X8}  0x{s.PointerToRawData:X8}");
        job.Write(to + "program.txt", info.ToString());
        try { Imports(job, img, to); } catch (Exception e) { job.Failed("imports", exe, e); }
        try { Exports(job, img, to); } catch (Exception e) { job.Failed("exports", exe, e); }
        job.Step("C++ classes"); try { Classes(job, img, to); } catch (Exception e) { job.Failed("classes", exe, e); }
        job.Step("Text in the program"); Strings(job, img, to);
    }

    sealed class Image(byte[] b, PEHeaders h)
    {
        public readonly byte[] B = b; public readonly PEHeaders H = h; public readonly bool X64 = h.PEHeader!.Magic == PEMagic.PE32Plus; public readonly ulong Base = h.PEHeader.ImageBase; public int Ptr => X64 ? 8 : 4;
        public int Off(long rva) { foreach (var s in H.SectionHeaders) if (rva >= s.VirtualAddress && rva < s.VirtualAddress + (long)s.SizeOfRawData) { var o = rva - s.VirtualAddress + s.PointerToRawData; return o < B.Length ? (int)o : -1; } return -1; }
        public uint U32(int o) => o < 0 || o + 4 > B.Length ? 0 : BitConverter.ToUInt32(B, o);
        public ulong P(int o) => o < 0 || o + Ptr > B.Length ? 0 : X64 ? BitConverter.ToUInt64(B, o) : BitConverter.ToUInt32(B, o);
        public string Str(int o) { if (o < 0) return ""; int e = o; while (e < B.Length && B[e] != 0 && e - o < 4096) e++; return Encoding.Latin1.GetString(B, o, e - o); }
        public bool Code(long rva) { foreach (var s in H.SectionHeaders) if (rva >= s.VirtualAddress && rva < s.VirtualAddress + Math.Max(s.VirtualSize, s.SizeOfRawData)) return (s.SectionCharacteristics & SectionCharacteristics.MemExecute) != 0; return false; }
    }

    static void Imports(Job job, Image i, string to)
    {
        var d = i.H.PEHeader!.ImportTableDirectory; if (d.Size == 0) return; var sb = new StringBuilder(); long n = 0;
        for (int o = i.Off(d.RelativeVirtualAddress); o >= 0 && i.U32(o + 12) != 0; o += 20)
        {
            sb.AppendLine(i.Str(i.Off(i.U32(o + 12)))); uint t = i.U32(o) != 0 ? i.U32(o) : i.U32(o + 16);
            for (int p = i.Off(t); p >= 0; p += i.Ptr) { ulong v = i.P(p); if (v == 0) break; bool ord = (v >> (i.X64 ? 63 : 31)) != 0; sb.Append("    ").AppendLine(ord ? "#" + (v & 0xFFFF) : Demangle(i.Str(i.Off((long)v) + 2))); n++; }
        }
        job.Write(to + "imports.txt", sb.ToString()); job.Count("functions it uses", n);
    }

    static void Exports(Job job, Image i, string to)
    {
        var d = i.H.PEHeader!.ExportTableDirectory; if (d.Size == 0) return; int o = i.Off(d.RelativeVirtualAddress); if (o < 0) return;
        uint n = i.U32(o + 24); int fn = i.Off(i.U32(o + 28)), nm = i.Off(i.U32(o + 32)), or = i.Off(i.U32(o + 36)); if (n == 0 || n > 2_000_000) return;
        var sb = new StringBuilder();
        for (int k = 0; k < n; k++) sb.AppendLine($"0x{i.U32(fn + BitConverter.ToUInt16(i.B, or + k * 2) * 4):X8}  {Demangle(i.Str(i.Off(i.U32(nm + k * 4))))}");
        job.Write(to + "exports.txt", sb.ToString()); job.Count("functions it offers", n);
    }

    /// MSVC leaves a description of every class with virtual functions (RTTI). This follows it back to names, parents and tables.
    static SortedDictionary<string, (List<string> bases, List<(uint off, uint vt, List<uint> fn)> tables)> ReadClasses(Image i)
    {
        var data = i.H.SectionHeaders.Where(s => (s.SectionCharacteristics & SectionCharacteristics.MemExecute) == 0 && s.SizeOfRawData > 0 && !s.Name.StartsWith(".rsrc") && !s.Name.StartsWith(".reloc")).ToList();
        var col = new Dictionary<ulong, (uint td, uint chd, uint off)>();
        foreach (var s in data) for (int o = (s.PointerToRawData + 3) & ~3, e = Math.Min(i.B.Length, s.PointerToRawData + s.SizeOfRawData) - 24; o < e; o += 4)
        {
            uint sig = BitConverter.ToUInt32(i.B, o); if (sig != (i.X64 ? 1u : 0u)) continue;
            uint rva = (uint)(o - s.PointerToRawData + s.VirtualAddress), td, chd;
            if (i.X64) { if (BitConverter.ToUInt32(i.B, o + 20) != rva) continue; td = BitConverter.ToUInt32(i.B, o + 12); chd = BitConverter.ToUInt32(i.B, o + 16); }
            else { ulong t = BitConverter.ToUInt32(i.B, o + 12), c = BitConverter.ToUInt32(i.B, o + 16); if (t <= i.Base || c <= i.Base) continue; td = (uint)(t - i.Base); chd = (uint)(c - i.Base); }
            int to2 = i.Off(td); if (to2 < 0 || to2 + i.Ptr * 2 + 4 > i.B.Length || i.B[to2 + i.Ptr * 2] != '.' || i.B[to2 + i.Ptr * 2 + 1] != '?' || i.B[to2 + i.Ptr * 2 + 2] != 'A') continue;
            col[i.Base + rva] = (td, chd, BitConverter.ToUInt32(i.B, o + 4));
        }
        var names = new Dictionary<uint, string>(); string Name(uint td) => names.TryGetValue(td, out var n) ? n : names[td] = ClassName(i.Str(i.Off(td) + i.Ptr * 2));
        var classes = new SortedDictionary<string, (List<string> bases, List<(uint off, uint vt, List<uint> fn)> tables)>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in data) for (int o = (s.PointerToRawData + i.Ptr - 1) / i.Ptr * i.Ptr, e = Math.Min(i.B.Length, s.PointerToRawData + s.SizeOfRawData) - i.Ptr; o < e; o += i.Ptr)
        {
            if (!col.TryGetValue(i.P(o), out var c)) continue;
            var fn = new List<uint>();
            for (int p = o + i.Ptr; p < e + i.Ptr; p += i.Ptr) { ulong v = i.P(p); if (v <= i.Base || v - i.Base > uint.MaxValue || !i.Code((long)(v - i.Base)) || p > o + i.Ptr && col.ContainsKey(v)) break; fn.Add((uint)(v - i.Base)); }
            var name = Name(c.td);
            if (!classes.TryGetValue(name, out var k))
            {
                var bases = new List<string>(); int ch = i.Off(c.chd); uint nb = i.U32(ch + 8); int arr = i.Off(i.X64 ? i.U32(ch + 12) : i.U32(ch + 12) - (uint)i.Base);
                // The list is depth-first; "contained" says how many entries belong to each parent, so direct parents are found by skipping those.
                for (uint q = 1; q < nb && nb < 1000 && arr >= 0;) { uint r = i.U32(arr + (int)q * 4); int bo = i.Off(i.X64 ? r : r - (uint)i.Base); if (bo < 0) break; uint bt = i.U32(bo); bases.Add(Name(i.X64 ? bt : bt - (uint)i.Base)); q += i.U32(bo + 4) + 1; }
                classes[name] = k = (bases, []);
            }
            k.tables.Add((c.off, (uint)(o + i.Ptr - s.PointerToRawData + s.VirtualAddress), fn));
        }
        return classes;
    }

    /// Virtual functions with the class that brings them in: the one nearest the root of its family that has the function.
    public static List<(uint rva, string owner, int index)> Virtuals(string exe)
    {
        byte[] b = File.ReadAllBytes(exe); var c = ReadClasses(new Image(b, new PEReader(new MemoryStream(b)).PEHeaders)); var depth = new Dictionary<string, int>();
        int Depth(string n, int k) { if (k > 40 || !c.TryGetValue(n, out var x) || x.bases.Count == 0) return 0; if (depth.TryGetValue(n, out var d)) return d; return depth[n] = 1 + x.bases.Max(y => Depth(y, k + 1)); }
        var o = new Dictionary<uint, (string, int)>(); foreach (var (n, k) in c.OrderBy(x => Depth(x.Key, 0))) foreach (var t in k.tables.Where(t => t.off == 0)) for (int q = 0; q < t.fn.Count; q++) o.TryAdd(t.fn[q], (n, q));
        return o.Select(x => (x.Key, x.Value.Item1, x.Value.Item2)).OrderBy(x => x.Key).ToList();
    }

    static void Classes(Job job, Image i, string to)
    {
        var classes = ReadClasses(i); if (classes.Count == 0) { job.Note("No C++ class names were found in the exe."); return; }
        using var w = new StreamWriter(job.PathFor(to + "classes.txt")); long total = 0;
        w.WriteLine($"// {classes.Count} classes. Addresses are relative to the start of the program (RVA).\n");
        foreach (var (n, (bases, tables)) in classes)
        {
            w.WriteLine($"class {n}{(bases.Count > 0 ? " : " + string.Join(", ", bases) : "")}\n{{");
            foreach (var (off, vt, fn) in tables.OrderBy(t => t.off)) { w.WriteLine($"    // vtable 0x{vt:X}{(off > 0 ? $", at offset 0x{off:X}" : "")}, {fn.Count} functions"); for (int q = 0; q < fn.Count; q++) w.WriteLine($"    virtual [{q}] 0x{fn[q]:X}"); total += fn.Count; }
            w.WriteLine("}\n");
        }
        job.Count("C++ classes", classes.Count); job.Count("virtual functions", total);
    }

    static void Strings(Job job, Image i, string to)
    {
        using var w = new StreamWriter(job.PathFor(to + "strings.txt")); long n = 0; var seen = new HashSet<string>(); var sb = new StringBuilder();
        foreach (var s in i.H.SectionHeaders)
        {
            if ((s.SectionCharacteristics & SectionCharacteristics.MemExecute) != 0 || s.Name.StartsWith(".reloc") || s.Name.StartsWith(".pdata")) continue;
            int a = s.PointerToRawData, e = Math.Min(i.B.Length, a + s.SizeOfRawData); bool Ok(byte c) => c is >= 32 and < 127 or 9;
            for (int o = a; o < e;)
            {
                int k = o; while (k < e && Ok(i.B[k])) k++;
                if (k - o >= 5 && (k == e || i.B[k] == 0)) { Put(Encoding.ASCII.GetString(i.B, o, k - o)); o = k + 1; continue; }
                int u = o; while (u + 1 < e && Ok(i.B[u]) && i.B[u + 1] == 0) u += 2;
                if (u - o >= 10) { Put(Encoding.Unicode.GetString(i.B, o, u - o)); o = u; continue; }
                o = Math.Max(k, o + 1);
            }
        }
        void Put(string t) { if (t.Any(char.IsLetter) && seen.Add(t)) { w.WriteLine(t); n++; } }
        job.Count("strings", n);
    }

    [DllImport("dbghelp.dll", CharSet = CharSet.Ansi)] static extern uint UnDecorateSymbolName(string name, StringBuilder o, int max, uint flags);
    static readonly object Dbg = new();
    static string Undecorate(string s, uint flags) { if (!OperatingSystem.IsWindows()) return s; var sb = new StringBuilder(4096); lock (Dbg) return UnDecorateSymbolName(s, sb, sb.Capacity, flags) > 0 ? sb.ToString() : s; }
    static string Demangle(string s) => s.StartsWith('?') ? Undecorate(s, 0x2) : s;
    static string ClassName(string raw)
    {
        // ".?AVFoo@Bar@@" means class Bar::Foo
        var m = raw.Length > 4 ? raw[4..] : raw;
        if (!m.Contains("?$") && m.EndsWith("@@") && !m.Contains('?')) return string.Join("::", m[..^2].Split('@').Reverse());
        var u = Undecorate("??_R0?" + raw[2..] + "@8", 0x1000);
        return u.Replace("class ", "").Replace("struct ", "").Replace("enum ", "").Replace("::`RTTI Type Descriptor'", "").Replace(" `RTTI Type Descriptor'", "").Trim() is { Length: > 0 } x && !x.StartsWith("??") ? x : m;
    }
}
