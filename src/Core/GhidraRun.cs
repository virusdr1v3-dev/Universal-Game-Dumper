namespace GameDumper;

/// Machine code to C through the person's own Ghidra, without opening its window.
public static class GhidraRun
{
    public static void Il2Cpp(Job job, string binary, string tables) => Go(job, binary, tables, false);
    public static void Native(Job job, string binary)
    {
        // Ghidra looks for C++ classes itself, but that takes hours in a big exe. They're read here in a second and handed over.
        var dir = job.Keep("classes"); try { File.WriteAllLines(Path.Combine(dir, "virtuals.tsv"), GameDumper.Native.Virtuals(binary).Select(v => $"{v.rva:x}\t{v.owner.Replace('\t', ' ')}\t{v.index}")); } catch (Exception e) { job.Failed("class names for Ghidra", "", e); }
        Go(job, binary, dir, true);
    }

    /// Only the functions at these places, with much more time for each. Returns the C of those that worked, and why the others didn't.
    public static (Dictionary<long, string> good, Dictionary<long, string> bad) Again(Job job, string binary, string tables, bool analyse, IEnumerable<long> which)
    {
        if (analyse) File.WriteAllLines(Path.Combine(tables, "virtuals.tsv"), GameDumper.Native.Virtuals(binary).Select(v => $"{v.rva:x}\t{v.owner.Replace('\t', ' ')}\t{v.index}"));
        File.WriteAllLines(Path.Combine(tables, "only.tsv"), which.Select(a => a.ToString("x"))); using (Watch()) Go(job, binary, tables, analyse, true);
        var good = new Dictionary<long, string>(); var bad = new Dictionary<long, string>(); var dir = Path.GetDirectoryName(job.PathFor("Code/C/x"))!;
        foreach (var f in Directory.GetFiles(dir, "*.fixed")) { var at = Convert.ToInt64(Path.GetFileNameWithoutExtension(f), 16); var t = File.ReadAllText(f); (t.StartsWith(NoC) ? bad : good)[at] = t; }
        return (good, bad);
    }
    /// A huge function can take many gigabytes. Ghidra has no limit for that, so its helper is ended before the PC runs out of memory;
    /// Ghidra writes the function down as failed and goes on with the next.
    static IDisposable Watch() => new System.Threading.Timer(_ =>
    {
        try
        {
            var ids = new nint[1025]; if (!OperatingSystem.IsWindows() || !QueryInformationJobObject(0, 3, ids, ids.Length * nint.Size, 0) && (int)ids[0] == 0) return; int n = (int)(ids[0] >> 32);
            var s = new MemoryStatus { Length = 64 }; long free = GlobalMemoryStatusEx(ref s) ? (long)s.Free : long.MaxValue;
            var big = ids.Skip(1).Take(n).Select(i => { try { return System.Diagnostics.Process.GetProcessById((int)i); } catch { return null; } }).Where(p => p != null && p.ProcessName == "decompile").MaxBy(p => p!.PrivateMemorySize64);
            if (big != null && (big.PrivateMemorySize64 > 6L << 30 || free < 800L << 20 && big.PrivateMemorySize64 > 1L << 30)) big.Kill();
        }
        catch { }
    }, null, 2000, 1000);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct MemoryStatus { public uint Length, Load; public ulong Total, Free, PageTotal, PageFree, VirtualTotal, VirtualFree, Extended; }
    [System.Runtime.InteropServices.DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus s);
    /// With no job named, this asks about the one the program is in, which holds the programs it started.
    [System.Runtime.InteropServices.DllImport("kernel32")] static extern bool QueryInformationJobObject(nint job, int kind, nint[] list, int size, nint got);

    /// What stands in a .c file where a function couldn't be turned into C.
    public const string NoC = "// Couldn't be turned into C";

    static void Go(Job job, string binary, string tables, bool analyse, bool again = false)
    {
        var home = Tools.Ghidra ?? throw new DumpException("Ghidra isn't installed.");
        var real = job.Temp("ghidra"); var links = new List<string>(); var temp = Plain(real, links); tables = Plain(tables, links);
        var dir = Path.GetDirectoryName(job.PathFor("Code/C/x"))!; Directory.CreateDirectory(dir); dir = Plain(dir, links); var tail = new Queue<string>(); long good = -1, bad = 0;
        job.Step(analyse ? "Ghidra: reading the program" : "Ghidra: opening the program (no percentage here, it can take a while)");
        try
        {
            var script = Path.Combine(temp, "script"); Directory.CreateDirectory(script);
            foreach (var n in new[] { "DumpC.java", "BeforeDump.java" }) using (var s = typeof(GhidraRun).Assembly.GetManifestResourceStream(n)!) using (var o = File.Create(Path.Combine(script, n))) s.CopyTo(o);
            if (IsPlain(Path.GetFileName(binary))) binary = Path.Combine(Plain(Path.GetDirectoryName(binary)!, links), Path.GetFileName(binary)); else { var copy = Path.Combine(temp, "program" + Path.GetExtension(binary)); File.Copy(binary, copy); binary = copy; }
            // Leave the PC usable: no more memory than half of it, and little more than what is free now.
            var mem = GC.GetGCMemoryInfo(); double total = mem.TotalAvailableMemoryBytes / 1073741824.0, free = total - mem.MemoryLoadBytes / 1073741824.0; int gb = (int)Math.Clamp(Math.Min(total / 2, free + 1.5), 3, 12), threads = (int)Math.Clamp(free * 2, 1, Job.Threads);
            var args = new List<string> { temp, "p", "-import", binary, "-scriptPath", script, "-postScript", "DumpC.java", tables, dir, "-deleteProject", "-max-cpu", threads.ToString() };
            if (!analyse) args.Insert(4, "-noanalysis"); else args.InsertRange(4, ["-preScript", "BeforeDump.java"]);
            var env = new Dictionary<string, string> { ["MAXMEM"] = gb + "G" };
            if (Tools.Java is { } j) env["JAVA_HOME"] = Path.GetDirectoryName(Path.GetDirectoryName(j))!;
            var last = "";
            int code = Tools.Run(Path.Combine(home, "support", OperatingSystem.IsWindows() ? "analyzeHeadless.bat" : "analyzeHeadless"), args, l =>
            {
                if (l.StartsWith("@@"))
                {
                    var p = l[2..].Split(' '); long a = long.Parse(p[1]), b = long.Parse(p[2]);
                    var step = p[0] switch { "types" => "Ghidra: building classes", "names" => "Ghidra: naming functions", "code" => again ? "Ghidra: writing the missing functions (up to 15 minutes)" : "Ghidra: writing C", _ => null };
                    if (step != null) { if (step != last) { job.Step(step); last = step; } job.Progress(a, b); }
                    if (p[0] == "finished") { good = a; bad = b; }
                    return;
                }
                if (l.Contains("ERROR") || l.Contains("Exception")) { tail.Enqueue(l.Trim()); if (tail.Count > 12) tail.Dequeue(); }
            }, temp, env);
            if (good < 0) { foreach (var l in tail) job.Failed("Ghidra", l); throw new DumpException("Ghidra stopped before it was finished." + (tail.Count > 0 ? " Its last message: " + tail.Last() : $" (code {code})")); }
            if (again) return; job.Count("functions as C", good); if (bad > 0) { job.FailedMany("function as C", bad - 1); job.Failed("function as C", $"{bad} of them. Each is marked in its .c file, with the reason"); }
        }
        finally { Job.Drop(real); foreach (var l in links.Concat(links.Select(l => Path.GetDirectoryName(l)!).Distinct()).Concat(links.Select(l => Path.GetDirectoryName(Path.GetDirectoryName(l))!).Distinct()).ToList()) try { Directory.Delete(l); } catch { } } // the folders only when empty
    }

    // Ghidra starts through a batch file, and Java reads its orders in the old Windows encoding: a path with, say, Japanese letters
    // arrives broken. Such a folder gets a second name in plain letters for as long as Ghidra runs. Windows calls that a junction.
    static bool IsPlain(string s) => s.All(c => c is >= ' ' and <= '~' and not ('%' or '!'));
    static string Plain(string folder, List<string> links)
    {
        if (!OperatingSystem.IsWindows() || IsPlain(folder)) return folder;
        var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Game Dumper", "links"); var link = Path.Combine(home, Guid.NewGuid().ToString("N")[..12]);
        try
        {
            Directory.CreateDirectory(home); foreach (var old in Directory.GetDirectories(home)) if (Directory.GetCreationTimeUtc(old) < DateTime.UtcNow.AddDays(-2)) try { Directory.Delete(old); } catch { }
            Directory.CreateDirectory(link); Join(link, Path.GetFullPath(folder)); links.Add(link); return link;
        }
        catch { try { Directory.Delete(link); } catch { } return folder; }
    }
    static void Join(string link, string to)
    {
        byte[] full = System.Text.Encoding.Unicode.GetBytes(@"\??\" + to), shown = System.Text.Encoding.Unicode.GetBytes(to); var b = new MemoryStream(); var w = new BinaryWriter(b);
        w.Write(0xA0000003u); w.Write((ushort)(12 + full.Length + shown.Length)); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)full.Length); w.Write((ushort)(full.Length + 2)); w.Write((ushort)shown.Length); w.Write(full); w.Write((ushort)0); w.Write(shown); w.Write((ushort)0);
        using var h = CreateFileW(link, 0x40000000, 7, 0, 3, 0x02200000, 0); if (h.IsInvalid || !DeviceIoControl(h, 0x900A4, b.ToArray(), (int)b.Length, 0, 0, out _, 0)) throw new IOException("no junction");
    }
    [System.Runtime.InteropServices.DllImport("kernel32", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)] static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, nint sec, uint how, uint flags, nint template);
    [System.Runtime.InteropServices.DllImport("kernel32", SetLastError = true)] static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, byte[] data, int n, nint outp, int on, out int got, nint o);
}
