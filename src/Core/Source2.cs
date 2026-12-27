namespace GameDumper;

/// Source 2 resources through ValveResourceFormat, which runs as its own small program (tools/source2).
public static class Source2
{
    static string Dll => Tools.Own("source2", "source2.dll");
    public static bool Ready => File.Exists(Dll);
    public static bool Is(string vpk) { try { using var p = new ValvePak.Package(); p.Read(vpk); return p.Entries!.Keys.Any(k => k.EndsWith("_c")); } catch { return false; } }

    public static void Run(Job job, Game g)
    {
        if (!Ready) { job.Skip("The Source 2 reader is missing from the program's tools folder."); return; }
        var want = new List<string>(); if (job.Wants(Want.Images)) want.Add("images"); if (job.Wants(Want.Audio)) want.Add("audio"); if (job.Wants(Want.Models)) want.Add("models"); if (job.Wants(Want.Data)) want.Add("data");
        var kinds = new Dictionary<string, string> { ["images"] = "images", ["audio"] = "sounds", ["models"] = "models", ["data"] = "data files" };
        foreach (var a in g.Archives.Where(a => !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(a), @"_\d{3}\.vpk$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
        {
            job.Step($"Images, sound, models and data: {Path.GetFileName(a)}"); bool end = false; string last = "";
            var exe = Path.ChangeExtension(Dll, OperatingSystem.IsWindows() ? ".exe" : null)!; bool own = File.Exists(exe);
            string[] args = [a, job.Out, string.Join(',', want)];
            int code = Tools.Run(own ? exe : "dotnet", own ? args : [Dll, .. args], l =>
            {
                var p = l.Split(' ', 3); if (p[0] == "progress" && p.Length == 3) job.Progress(long.Parse(p[1]), long.Parse(p[2])); else if (p[0] == "made") job.Count(kinds.GetValueOrDefault(p[1], p[1])); else if (p[0] == "failed") job.Failed("resource", l[7..]); else if (p[0] == "finished") end = true; else if (l.Length > 0) last = l;
            });
            if (!end) job.Failed("archive", $"{Path.GetFileName(a)}: the reader stopped with code {code}. {last}");
        }
    }
}

/// Flash movies through JPEXS Free Flash Decompiler.
public static class Flash
{
    public static void Run(Job job, Game g)
    {
        var jar = Tools.Own("ffdec", "ffdec.jar"); if (!File.Exists(jar)) { job.Skip("The Flash decompiler is missing from the program's tools folder."); return; } if (Tools.Java == null) { job.Skip("Java isn't installed, and the Flash decompiler needs it."); return; }
        var kinds = new List<string>(); if (job.Wants(Want.Code)) kinds.Add("script"); if (job.Wants(Want.Images)) kinds.AddRange(["image", "shape"]); if (job.Wants(Want.Audio)) kinds.Add("sound"); if (job.Wants(Want.Data)) kinds.AddRange(["text", "binaryData", "font"]);
        var temp = job.Temp("swf"); long n = 0;
        try
        {
            foreach (var f in g.Archives)
            {
                var name = Path.GetFileNameWithoutExtension(f); job.Step($"Movie: {Path.GetFileName(f)}"); if (g.Archives.Count > 1) job.Progress(n, g.Archives.Count); n++; var to = Path.Combine(temp, "o" + n); string last = "";
                var env = new Dictionary<string, string> { ["APPDATA"] = temp, ["LOCALAPPDATA"] = temp };
                int code = Tools.Run(Tools.Java, ["-Djava.awt.headless=true", "-Djna.nosys=true", "-Xmx3G", "-Duser.home=" + temp, "-jar", jar, "-onerror", "ignore", "-timeout", "60", "-exportTimeout", "3600", "-format", "image:png_gif_jpeg,sound:mp3_wav,text:plain,shape:svg", "-export", string.Join(',', kinds), to, f], l =>
                {
                    var m = System.Text.RegularExpressions.Regex.Match(l, @"^Exported \w+ (\d+)/(\d+)"); if (m.Success) { if (g.Archives.Count == 1) job.Progress(long.Parse(m.Groups[1].Value), long.Parse(m.Groups[2].Value)); } else if (l.Contains("rror") || l.Contains("xception")) { last = l; }
                }, temp, env);
                if (!Directory.Exists(to)) { if (code != 0 || last.Length > 0) job.Failed("movie", $"{Path.GetFileName(f)}: {(last.Length > 0 ? last : "code " + code)}"); continue; }
                var top = g.Archives.Count > 1 ? name + "/" : "";
                foreach (var x in Directory.EnumerateFiles(to, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(to, x).Replace('\\', '/'); int s = rel.IndexOf('/'); if (s < 0) continue; var dir = rel[..s]; var rest = rel[(s + 1)..]; if (rest.StartsWith("-1.")) rest = "stream" + rest[2..];
                    var (where, count) = dir switch { "scripts" => ("Code/", "scripts"), "images" => ("Images/", "images"), "shapes" => ("Images/Shapes/", "shapes"), "sounds" => ("Audio/", "sounds"), "texts" => ("Data/Text/", "texts"), "fonts" => ("Data/Fonts/", "fonts"), _ => ($"Data/{dir}/", "data files") };
                    if (new FileInfo(x).Length == 0) continue; File.Move(x, job.PathFor(where + top + rest), true); job.Count(count);
                }
            }
        }
        finally { Job.Drop(temp); }
    }
}

/// Sound banks of FMOD, Wwise, CRIWARE and others, through vgmstream.
public static class SoundBanks
{
    static readonly HashSet<string> Kinds = new([".bank", ".fsb", ".wem", ".bnk", ".acb", ".awb", ".adx", ".hca", ".xwb", ".xma", ".at9", ".lwav"], StringComparer.OrdinalIgnoreCase);
    public static List<string> Find(string root) { try { return Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 12 }).Where(f => Kinds.Contains(Path.GetExtension(f))).ToList(); } catch { return []; } }

    /// Turns every bank under "root" into WAV. With "replace", files that were converted are deleted (used for files this program wrote itself).
    public static void Run(Job job, string root, List<string> files, string to, bool replace)
    {
        var exe = Tools.Own("vgmstream", OperatingSystem.IsWindows() ? "vgmstream-cli.exe" : "vgmstream-cli"); if (!File.Exists(exe)) { job.Skip("The sound reader (vgmstream) is missing from the program's tools folder."); return; }
        job.Step("Sound banks"); long n = 0; var temp = job.Temp("sound");
        try
        {
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Job.Threads }, f =>
            {
                var rel = Path.ChangeExtension(Path.GetRelativePath(root, f), null); var dir = Path.Combine(temp, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); string last = "";
                try
                {
                    Tools.Run(exe, ["-i", "-S", "0", "-o", Path.Combine(dir, "?04s ?n.wav"), f], l => { if (l.Contains("fail") || l.Contains("rror")) last = l; });
                    var made = Directory.GetFiles(dir); if (made.Length == 0) { if (!IsEmptyBank(f)) job.Failed("sound bank", $"{Path.GetRelativePath(root, f)}: {(last.Length > 0 ? last : "no sound could be read")}"); return; }
                    foreach (var w in made)
                    {
                        var name = Path.GetFileNameWithoutExtension(w); int sp = name.IndexOf(' '); var title = sp >= 0 ? name[(sp + 1)..].Trim() : ""; var goal = made.Length == 1 ? rel + ".wav" : $"{rel}/{(title.Length > 0 ? title : name.Trim())}.wav";
                        File.Move(w, job.PathFor(to + goal), true); job.Count("sounds");
                    }
                    if (replace) File.Delete(f);
                }
                catch (Exception e) { job.Failed("sound bank", rel, e); }
                finally { try { Directory.Delete(dir, true); } catch { } job.Progress(Interlocked.Increment(ref n), files.Count); }
            });
        }
        finally { Job.Drop(temp); }
    }
    /// A Wwise bank can hold only events. Without a DIDX block there is no sound in it, which isn't an error.
    static bool IsEmptyBank(string f) { if (!f.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase)) return false; try { using var s = Bin.Open(f); while (s.Position + 8 <= s.Length) { var t = System.Text.Encoding.ASCII.GetString(s.Bytes(4)); uint z = s.U32(); if (t == "DIDX") return z == 0; s.Position += z; } return true; } catch { return false; } }
}
