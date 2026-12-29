using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

namespace GameDumper;

public static class Dumper
{
    public static void Run(string path, string outDir, Want want, string? key, string? mappings, Action<object> emit, bool resumable = false)
    {
        var clock = Stopwatch.StartNew(); string? temp = null;
        var g = Detect.Find(path); var job = new Job(outDir, want, key, mappings, emit);
        if (resumable) job.OpenBook(Mark(path, g)); Directory.CreateDirectory(job.Out); bool keep = resumable; foreach (var o in g.Options) if (o.Off == null && Enum.TryParse<Want>(o.Id, true, out var w)) job.Offered |= w;
        try
        {
            if (Path.GetExtension(path).ToLowerInvariant() is ".apk" or ".xapk" or ".apks" or ".apkm" or ".obb" or ".ipa") { var was = g; (g, temp) = Unpack(job, path, g.Name); if (g.Kind == Kind.Unknown) (g.Engine, g.Evidence, g.Confidence) = (was.Engine, was.Evidence, was.Confidence); else if (g.Evidence.Count == 0) Evidence.Check(g); }
            if (g.Kind == Kind.UnityWeb) { temp = job.Temp("web"); g = UnityWeb.Unpack(job, g, temp); }
            Stages(job, g, path, temp != null);
            if (g.Engine == "Unity for the web" && job.FailedCounts.ContainsKey("settings object")) job.Note("Web versions made with older Unity don't say which fields of a settings object are saved, so some of these objects were left out.");
            if (!Directory.EnumerateFileSystemEntries(job.Out).Any(f => Path.GetFileName(f) != "problems.txt")) throw new DumpException(job.Stages.FirstOrDefault(x => x.State is "failed" or "skipped")?.Detail ?? "Nothing was found that could be dumped.");
        }
        catch (DumpException) { keep = false; throw; }
        finally { job.CloseLog(); if (!keep) Job.Drop(job.Out + ".temp"); }

        emit(new { t = "step", name = "Writing the report" }); var main = g.Exe ?? (File.Exists(g.Data) && Path.GetExtension(g.Data) is ".dll" or ".so" ? g.Data : null);
        var facts = main != null && File.Exists(main) ? ProgramFacts.Read(main) : []; var parts = Directory.Exists(g.Root) && g.Exe != null ? ProgramFacts.Parts(g.Root) : [];
        long failed = job.FailedCounts.Values.Sum();
        if (failed > 0) job.Note($"{failed:n0} {(failed == 1 ? "item" : "items")} couldn't be read. {(failed == 1 ? "It is" : "They are")} listed in problems.txt.");
        var sum = new { name = g.Name, engine = g.Engine, version = g.Version, source = path, date = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), seconds = (long)job.Seconds, want = job.Want.ToString(), made = Version, counts = job.Counts.OrderByDescending(k => k.Value).ToDictionary(), problems = failed, notes = job.Notes.ToArray(),
            confidence = g.Confidence, evidence = g.Evidence, steps = job.Stages.Select(x => new { name = x.Name, state = x.State, detail = x.Detail, seconds = Math.Round(x.Seconds, 1) }).ToArray(),
            program = facts.Concat(job.Facts).Select(f => new[] { f.Name, f.Value }).ToArray(), parts = parts.Select(p => new[] { p.Name, p.Kind, p.File }).ToArray(), tools = Report.Tools() };
        File.WriteAllText(Path.Combine(job.Out, "dump.json"), JsonSerializer.Serialize(sum, Job.Json));
        File.WriteAllText(Path.Combine(job.Out, "report.md"), Report.Markdown(g, job, path, sum.date, sum.seconds, facts.Concat(job.Facts), parts));
        Job.Drop(job.Out + ".temp"); emit(new { t = "done", summary = sum });
    }
    /// The parts of a patch. Unlike a dump, one that finds nothing isn't an error.
    internal static void Read(Job job, Game g, string path)
    {
        string? temp = null;
        try
        {
            if (Path.GetExtension(path).ToLowerInvariant() is ".apk" or ".xapk" or ".apks" or ".apkm" or ".obb" or ".ipa") (g, temp) = Unpack(job, path, g.Name);
            if (g.Kind == Kind.UnityWeb) { temp = job.Temp("web"); g = UnityWeb.Unpack(job, g, temp); }
            Stages(job, g, path, temp != null);
        }
        finally { Job.Drop(job.Out + ".temp"); }
    }
    /// The version a dump was made with, for patches of a later one.
    public const string Version = "3.3.0";
    /// Which files a dump reads, with their sizes and dates.
    static string Mark(string path, Game g) => string.Join("\n", new[] { path, g.Exe, g.Data }.Concat(g.Archives).OfType<string>().Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Select(f => { var i = new FileInfo(f); return $"{f}|{i.Length}|{i.LastWriteTimeUtc.Ticks}"; }));

    internal static void Stages(Job job, Game g, string path, bool unpacked)
    {
        const Want content = Want.Images | Want.Audio | Want.Models | Want.Data, unity = content | Want.Sprites; bool exe = g.Exe != null && !Detect.IsManaged(g.Exe);
        void Exe() { if (exe) job.Stage("C++ classes, functions and text of the exe", Want.Code, () => Native.Run(job, g.Exe!)); }
        void C() { if (exe) job.Stage("Machine code as C (Ghidra)", Want.C, () => GhidraRun.Native(job, g.Exe!)); }
        void Banks(string root) { if (job.Wants(Want.Audio) && Directory.Exists(root) && SoundBanks.Find(root) is { Count: > 0 } l) job.Stage("Sound banks", Want.Audio, () => SoundBanks.Run(job, root, l, "Audio/Banks/", false)); }
        void Written() { var a = Path.Combine(job.Out, "Audio"); if (job.Wants(Want.Audio) && Directory.Exists(a) && SoundBanks.Find(a) is { Count: > 0 } l) job.Stage("Sound turned into WAV", Want.Audio, () => SoundBanks.Run(job, a, l, "Audio/", true), inPlace: true); }
        switch (g.Kind)
        {
            case Kind.UnityMono:
                var managed = Path.Combine(g.Data!, "Managed"); if (!Directory.Exists(managed)) managed = null;
                job.Stage("C# source", Want.Code | Want.Libraries, () => { if (managed != null) Managed.Folder(job, managed); else job.Skip("The Managed folder is missing, so there is no code to read."); });
                job.Stage("Images, sound, models and data", unity, () => Assets(job, g, managed)); Banks(g.Data!); break;
            case Kind.UnityIl2Cpp:
                string? dlls; var tables = job.Wants(Want.C) ? job.Keep("names") : null;
                if (job.OldDlls != null) job.Values["dlls"] = job.OldDlls; else if (job.Wants(Want.Code | Want.Data | Want.C)) job.Stage(job.Wants(Want.Code) ? "Classes, methods and DLLs" : "Names and layout of the classes", Want.None, () => { if (Il2Cpp.Run(job, g.Archives[0], g.Archives[1], g.Version, tables) is { } made) job.Values["dlls"] = Path.GetRelativePath(job.Out, made); }, "Read, for the parts below");
                dlls = job.Values.TryGetValue("dlls", out var rel) ? Path.Combine(job.Out, rel) : null;
                job.Stage("Machine code as C (Ghidra)", Want.C, () => { if (tables != null && File.Exists(Path.Combine(tables, "functions.tsv"))) GhidraRun.Il2Cpp(job, g.Archives[0], tables); else job.Skip("The names of the methods couldn't be read, so there was nothing to turn into C."); });
                job.Stage("Images, sound, models and data", unity, () => Assets(job, g, dlls)); if (dlls != null && !job.Wants(Want.Code) && job.OldDlls == null) { job.Counts.TryRemove("DLLs", out _); try { Directory.Delete(dlls, true); } catch { } }
                Banks(g.Data!); break;
            case Kind.Unreal: job.Stage("Content of the archives", content | Want.Files | Want.Code, () => Unreal.Run(job, g)); Written(); Exe(); C(); break;
            case Kind.OldUnreal: job.Stage("UnrealScript, images, sound and object lists", content | Want.Code, () => OldUnreal.Run(job, g)); Exe(); C(); break;
            case Kind.Godot: job.Stage("Scripts, images, sound and files", Want.All, () => Godot.Run(job, g)); break;
            case Kind.GameMaker: job.Stage("Code, sprites, sound and data", Want.All, () => GameMaker.Run(job, g)); break;
            case Kind.Electron or Kind.NwJs: job.Stage("JavaScript", Want.Code, () => WebCode.Run(job, g)); job.Stage("Original files", Want.Files, () => { if (g.Kind == Kind.Electron) Packs.Electron(job, g); else Packs.NwJs(job, g); }); job.Stage("Sprites cut from sheets", Want.Images, () => Packs.Sheets(job), "There are no sprite sheets"); break;
            case Kind.RpgMakerWeb: job.Stage("Scripts, images, sound and data", Want.All, () => Packs.RpgMakerWeb(job, g)); break;
            case Kind.RpgMakerXp: job.Stage("Scripts and files", Want.All, () => Packs.RpgMakerXp(job, g)); break;
            case Kind.RenPy: job.Stage("Files and scripts", Want.Files | Want.Code, () => { Packs.RenPy(job, g); if (job.Wants(Want.Code)) Packs.RenPyCode(job); }); break;
            case Kind.Source: if (g.Engine == "Source 2") job.Stage("Images, sound, models and data", content, () => Source2.Run(job, g)); if (g.Engine == "Source 2") job.Stage("Original files", Want.Files, () => Packs.Source(job, g)); else job.Stage("Original files and textures", Want.Files | Want.Images, () => { Packs.Source(job, g); if (job.Wants(Want.Images)) Packs.LooseVtf(job, g); }); Exe(); C(); break;
            case Kind.HashLink:
                if (g.Archives[0].Length > 0) job.Stage("Haxe source", Want.Code, () => HashLink.Code(job, g.Archives[0])); if (g.Archives.Count > 1) job.Stage("Images, sound and data", Want.Images | Want.Audio | Want.Data | Want.Files, () => HashLink.Paks(job, g.Archives.Skip(1).ToList())); break;
            case Kind.Defold: job.Stage("Scripts, images, sound and data", Want.All, () => Defold.Run(job, g)); break;
            case Kind.Kirikiri: job.Stage("Scripts, images, sound and data", Want.All, () => Kirikiri.Run(job, g)); break;
            case Kind.Clickteam: job.Stage("Images, sound, objects and frames", content | Want.Files, () => new Clickteam(job).Run(g.Data!)); break;
            case Kind.Solar2D: job.Stage("Scripts, images, sound and data", content | Want.Code, () => Solar2D.Run(job, g)); break;
            case Kind.RpgMaker2000: job.Stage("Database and maps", Want.Data, () => RpgMaker2000.Data(job, g)); job.Stage("Images and sound", Want.Images | Want.Audio, () => { var d = Path.GetDirectoryName(g.Data)!; Loose.Run(job, d, Loose.Files(d).Where(f => Loose.KindOf(f) is Want.Images or Want.Audio).ToList(), "Images and sound", null, false); }); break;
            case Kind.Scratch: job.Stage("Blocks, images, sound and data", content | Want.Code, () => Scratch.Run(job, g)); break;
            case Kind.Loose: job.Stage("Images, sound, scripts and data", content | Want.Code, () => Loose.Run(job, g.Root)); Banks(g.Root); Exe(); C(); break;
            case Kind.IdTech when g.Archives.Any(Doom.Is): job.Stage("Images, sound, maps and texts", content, () => Doom.Run(job, g)); job.Stage("Original files", Want.Files, () => Packs.IdTech(job, g)); Exe(); C(); break;
            case Kind.IdTech: job.Stage("Original files", Want.Files, () => Packs.IdTech(job, g)); Exe(); C(); break;
            case Kind.Bethesda: job.Stage("Original files", Want.Files, () => Bethesda.Run(job, g)); Exe(); C(); break;
            case Kind.Roblox: job.Stage("Scripts, objects and properties", Want.Code | Want.Data, () => Roblox.Run(job, g)); break;
            case Kind.Flash: job.Stage("Scripts, images, sound and data", content | Want.Code, () => Flash.Run(job, g)); break;
            case Kind.Love: job.Stage("Scripts, sprites and files", Want.Files | Want.Code | Want.Images, () => { if (Directory.Exists(g.Data)) Packs.LoveFolder(job, g.Data); else Packs.Love(job, g); }); break;
            case Kind.DotNet:
                var from = g.Data!; string? inside = null;
                try
                {
                    if (g.Bundle > 0) { inside = job.Temp("net"); job.Step("Taking the DLLs out of the exe"); Bundle.Extract(g.Exe!, g.Bundle, inside); from = Path.Combine(inside, Path.GetFileNameWithoutExtension(g.Exe) + ".dll"); if (!File.Exists(from)) from = Directory.EnumerateFiles(inside, "*.dll").Where(Detect.IsManaged).First(f => Managed.IsGameCode(Path.GetFileName(f))); }
                    job.Stage("C# source", Want.Code | Want.Libraries, () => { Managed.Assembly(job, from, Path.GetDirectoryName(from)!); if (File.Exists(g.Exe)) Managed.Folder(job, inside ?? Path.GetDirectoryName(from)!, from); });
                }
                finally { if (inside != null) Job.Drop(inside); }
                if (Xnb.Any(g.Root)) job.Stage("Images, sound and data (.xnb)", content, () => Xnb.Folder(job, g.Root)); Banks(g.Root); break;
            case Kind.Java: job.Stage("Java source", Want.Code, () => Packs.Java(job, g)); job.Stage("Other files", Want.Files, () => Packs.JavaFiles(job, g)); job.Stage("Sprites cut from sheets", Want.Images, () => Packs.Sheets(job), "There are no sprite sheets"); break;
            case Kind.PyInstaller: job.Stage("Python modules and data", Want.Files | Want.Code, () => Packs.PyInstaller(job, g)); job.Stage("Python source", Want.Code, () => Packs.PythonCode(job, Path.Combine(job.Out, "Files"))); if (!job.Wants(Want.Files)) Job.Drop(Path.Combine(job.Out, "Files")); break;
            case Kind.Unknown when unpacked:
                job.Stage("Java source of the app", Want.Code, () => Dex.Run(job, g.Root), "The app has no Java code");
                job.Stage("Images, sound and data", content | Want.Code, () => { var top = Directory.Exists(Path.Combine(g.Root, "assets")) ? Path.Combine(g.Root, "assets") : g.Root; Loose.Run(job, top); }); job.Stage("Files", Want.Files, () => { using var s = Bin.Open(path); job.Step("Files"); Packs.Zip(job, s, "Files"); }); break;
            default: Exe(); C(); if (g.Engine == "Cocos2d-x") job.Stage("Images, sound and data", content | Want.Code, () => Cocos.Run(job, g)); else if (g.Kind == Kind.Native && g.Exe?.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) != true && (Loose.Kinds(g.Root) & (content | Want.Code)) != 0) job.Stage("Files in the game's folder", content | Want.Code, () => Loose.Run(job, g.Root)); if (Loose.OwnFolder(g.Root)) Banks(g.Root); break;
        }
    }

    static void Assets(Job job, Game g, string? managed) { if (job.Wants(Want.Images | Want.Audio | Want.Models | Want.Data | Want.Sprites)) new UnityAssets(job, g.Data!, g.Version, managed).Run(); }

    /// Phone apps are zip files. Only the parts that matter are unpacked, to a temporary folder.
    static (Game, string) Unpack(Job job, string path, string name)
    {
        job.Step("Unpacking the app"); var temp = job.Temp("app");
        try
        {
            var root = Path.GetFullPath(temp) + Path.DirectorySeparatorChar;
            void Take(Stream s)
            {
                using var z = new ZipArchive(s, ZipArchiveMode.Read, true); long n = 0;
                foreach (var e in z.Entries)
                {
                    job.Progress(++n, z.Entries.Count); if (e.FullName.EndsWith('/')) continue;
                    if (e.FullName.EndsWith(".apk") || e.FullName.EndsWith(".obb")) { var t = Path.Combine(temp, Guid.NewGuid() + ".part"); e.ExtractToFile(t); using (var i = File.OpenRead(t)) Take(i); File.Delete(t); continue; }
                    var full = Path.GetFullPath(Path.Combine(temp, string.Join('/', e.FullName.Split('/').Select(Job.CleanName)))); if (!full.StartsWith(root)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!); e.ExtractToFile(full, true);
                }
            }
            using (var f = Bin.Open(path)) Take(f);
            // Big files are cut into name.split0, name.split1, …
            foreach (var first in Directory.EnumerateFiles(temp, "*.split0", SearchOption.AllDirectories).ToList())
            {
                var stem = first[..^1]; using var o = File.Create(first[..^7]);
                for (int i = 0; File.Exists(stem + i); i++) { using (var p = File.OpenRead(stem + i)) p.CopyTo(o); File.Delete(stem + i); }
            }
            var gg = Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories).FirstOrDefault(f => Path.GetFileName(f) is "globalgamemanagers" or "data.unity3d" or "mainData");
            if (gg != null)
            {
                var data = Path.GetDirectoryName(gg)!; string? Any(string n) => Directory.EnumerateFiles(temp, n, SearchOption.AllDirectories).OrderByDescending(f => f.Contains("arm64")).FirstOrDefault();
                var meta = Any("global-metadata.dat"); var bin = Any("libil2cpp.so") ?? Any("UnityFramework");
                return (new Game { Name = name, Root = temp, Engine = "Unity", Version = Detect.UnityVersion(gg), Data = data, Kind = meta != null ? Kind.UnityIl2Cpp : Kind.UnityMono, Archives = [bin ?? "", meta ?? ""] }, temp);
            }
            var gm = Directory.EnumerateFiles(temp, "game.*", SearchOption.AllDirectories).FirstOrDefault(f => Bin.Head(f, 4).Starts("FORM"));
            if (gm != null) return (new Game { Name = name, Root = temp, Engine = "GameMaker", Kind = Kind.GameMaker, Data = gm, Archives = [gm] }, temp);
            var assets = Path.Combine(temp, "assets"); if (File.Exists(Path.Combine(assets, "main.lua")) || File.Exists(Path.Combine(assets, "conf.lua"))) return (new Game { Name = name, Root = temp, Engine = "LÖVE", Kind = Kind.Love, Data = assets }, temp);
            if (File.Exists(Path.Combine(assets, "project.binary"))) return (Detect.Find(GodotPack.FromFolder(assets, temp, Path.Combine(temp, name + ".pck"))), temp);
            if (Detect.Inside(temp) is { Kind: not (Kind.Unknown or Kind.Native or Kind.Java or Kind.Loose or Kind.DotNet) } found) { found.Name = name; found.Exe = null; return (found, temp); }
            return (new Game { Name = name, Root = temp, Engine = "Mobile app", Kind = Kind.Unknown, Data = path }, temp);
        }
        catch { Job.Drop(temp); throw; }
    }
}
