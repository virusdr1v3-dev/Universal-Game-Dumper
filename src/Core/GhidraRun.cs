namespace GameDumper;

/// Machine code to C through the person's own Ghidra, without opening its window.
public static class GhidraRun
{
    public static void Il2Cpp(Job job, string binary, string tables) => Go(job, binary, tables, false);
    public static void Native(Job job, string binary)
    {
        // Ghidra looks for C++ classes itself, but that takes hours in a big exe. They're read here in a second and handed over.
        var dir = job.Temp("classes"); try { File.WriteAllLines(Path.Combine(dir, "virtuals.tsv"), GameDumper.Native.Virtuals(binary).Select(v => $"{v.rva:x}\t{v.owner.Replace('\t', ' ')}\t{v.index}")); } catch (Exception e) { job.Failed("class names for Ghidra", "", e); }
        Go(job, binary, dir, true);
    }

    static void Go(Job job, string binary, string tables, bool analyse)
    {
        var home = Tools.Ghidra ?? throw new DumpException("Ghidra isn't installed.");
        var temp = job.Temp("ghidra");
        var dir = Path.GetDirectoryName(job.PathFor("Code/C/x"))!; var tail = new Queue<string>(); long good = -1, bad = 0;
        job.Step(analyse ? "Ghidra: reading the program" : "Ghidra: opening the program (no percentage here, it can take a while)");
        try
        {
            var script = Path.Combine(temp, "script"); Directory.CreateDirectory(script);
            foreach (var n in new[] { "DumpC.java", "BeforeDump.java" }) using (var s = typeof(GhidraRun).Assembly.GetManifestResourceStream(n)!) using (var o = File.Create(Path.Combine(script, n))) s.CopyTo(o);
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
                    var step = p[0] switch { "types" => "Ghidra: building classes", "names" => "Ghidra: naming functions", "code" => "Ghidra: writing C", _ => null };
                    if (step != null) { if (step != last) { job.Step(step); last = step; } job.Progress(a, b); }
                    if (p[0] == "finished") { good = a; bad = b; }
                    return;
                }
                if (l.Contains("ERROR") || l.Contains("Exception")) { tail.Enqueue(l.Trim()); if (tail.Count > 12) tail.Dequeue(); }
            }, temp, env);
            if (good < 0) { foreach (var l in tail) job.Failed("Ghidra", l); throw new DumpException("Ghidra stopped before it was finished." + (tail.Count > 0 ? " Its last message: " + tail.Last() : $" (code {code})")); }
            job.Count("functions as C", good); if (bad > 0) { job.FailedMany("function as C", bad - 1); job.Failed("function as C", $"{bad} of them. Each is marked in its .c file, with the reason"); }
        }
        finally { Job.Drop(temp); }
    }
}
