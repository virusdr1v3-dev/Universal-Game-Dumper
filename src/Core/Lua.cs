using System.Collections.Concurrent;

namespace GameDumper;

/// Compiled Lua back to source: unluac for ordinary Lua, luajit-decompiler for LuaJIT.
public static class Lua
{
    /// "5.1" to "5.4", "JIT", or nothing when it isn't compiled Lua.
    public static string? Compiled(byte[] h) => h.Length < 5 || h[0] != 0x1B ? null : h[1] == 'L' && h[2] == 'J' ? "JIT" : h[1] == 'L' && h[2] == 'u' && h[3] == 'a' ? $"{h[4] >> 4}.{h[4] & 15}" : null;

    /// Replaces each compiled script by its source. The ones that can't be read stay as they are, beside the others.
    public static void Folder(Job job, List<string> files)
    {
        var plain = files.Where(f => Compiled(Bin.Head(f, 5)) is { } v && v != "JIT").ToList(); var jit = files.Where(f => Compiled(Bin.Head(f, 5)) == "JIT").ToList(); if (plain.Count + jit.Count == 0) return; job.Step("Compiled Lua scripts"); var temp = job.Temp("lua");
        try { if (plain.Count > 0) Plain(job, plain, temp); if (jit.Count > 0) Jit(job, jit, temp); } finally { Job.Drop(temp); }
    }
    static string Goal(string f) { var g = Path.ChangeExtension(f, ".lua"); return g; }
    static void Put(Job job, string f, string text) { var g = Goal(f); if (!g.Equals(f, StringComparison.OrdinalIgnoreCase)) File.Delete(f); File.WriteAllText(g, text); job.Count("decompiled scripts"); }

    static void Plain(Job job, List<string> files, string temp)
    {
        var jar = Tools.Own("unluac", "unluac.jar"); if (Tools.Java == null || !File.Exists(jar)) { job.Skip($"{files.Count:n0} scripts are compiled Lua. {(Tools.Java == null ? "Java is needed to turn them back into source, and it isn't installed" : "Their reader is missing from the program's tools folder")}."); return; }
        var list = Path.Combine(temp, "list.txt"); File.WriteAllLines(list, files.Select((f, i) => f + "\t" + Path.Combine(temp, i + ".lua"))); var why = new Dictionary<int, string>(); long n = 0;
        Tools.Run(Tools.Java, ["-Xss64m", "-cp", jar, "gd.Batch", list], l => { var p = l.Split('\t'); if (p.Length > 1 && p[0] is "ok" or "bad") { job.Progress(++n, files.Count); if (p[0] == "bad" && int.TryParse(p[1], out var i)) why[i] = p.Length > 2 ? p[2] : "unknown"; } }, temp);
        for (int i = 0; i < files.Count; i++) { var o = Path.Combine(temp, i + ".lua"); if (!why.ContainsKey(i) && File.Exists(o) && new FileInfo(o).Length > 0) Put(job, files[i], File.ReadAllText(o)); else job.Failed("compiled script", $"{Path.GetRelativePath(job.Out, files[i])}: {why.GetValueOrDefault(i, "the reader gave nothing back")}"); }
    }

    static void Jit(Job job, List<string> files, string temp)
    {
        var exe = Tools.Own("luajit", "luajit-decompiler.exe"); if (!OperatingSystem.IsWindows() || !File.Exists(exe)) { job.Skip($"{files.Count:n0} scripts are compiled LuaJIT, and their reader is missing from the program's tools folder."); return; }
        var from = Path.Combine(temp, "in"); var to = Path.Combine(temp, "out"); Directory.CreateDirectory(from); Directory.CreateDirectory(to); for (int i = 0; i < files.Count; i++) File.Copy(files[i], Path.Combine(from, i + ".luac")); long n = 0; var why = new ConcurrentDictionary<string, string>();
        // It only understands plain names, so it gets paths that start where it runs.
        Tools.Run(exe, ["in", "-o", "out", "-s", "-f"], l => { if (l.StartsWith("Input file:")) job.Progress(++n, files.Count); else if (l.StartsWith("Failed: ") && l.IndexOf('\t') is > 8 and var t) why[Path.GetFileNameWithoutExtension(l[8..t])] = l[(t + 1)..]; }, temp);
        for (int i = 0; i < files.Count; i++) { var o = Path.Combine(to, i + ".lua"); if (File.Exists(o) && new FileInfo(o).Length > 0 && !why.ContainsKey(i.ToString())) Put(job, files[i], File.ReadAllText(o)); else job.Failed("compiled script", $"{Path.GetRelativePath(job.Out, files[i])}: {why.GetValueOrDefault(i.ToString(), "the reader gave nothing back")}"); }
    }
}
