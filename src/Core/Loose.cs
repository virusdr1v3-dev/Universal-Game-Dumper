using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace GameDumper;

/// Games that keep their content as ordinary files in a folder. Sorts them, turns unusual pictures into PNG, cuts sprite sheets and reads compiled scripts.
public static class Loose
{
    static readonly HashSet<string> Pictures = Set(".png .jpg .jpeg .webp .bmp .gif .svg .tif .tiff"), Films = Set(".mp4 .webm .ogv .avi .wmv .bik .bk2 .mov .mkv .mpg .mpeg .m4v"), Sounds = Set(".ogg .mp3 .wav .m4a .flac .opus .mid .midi .xm .mod .it .s3m .aac .wma .aif .aiff .mus .oga"), Shapes = Set(".obj .fbx .gltf .glb .dae .stl .ply .3ds .md2 .md3 .md5mesh .iqm .b3d .x"),
        Scripts = Set(".lua .luac .luau .js .mjs .py .pyc .rb .nut .as .angelscript .hx .hxc .hscript .hxs .wren .gd .ts .cs .tjs .ks .ash .asc .fnl .moon .pl .tcl .sq .glua .lub .lu"),
        Texts = Set(".json .json5 .xml .txt .csv .tsv .ini .cfg .conf .yaml .yml .toml .plist .fnt .tmx .tsx .tmj .tsj .ldtk .csb .db .sqlite .sqlite3 .ttf .otf .ttc .woff .woff2 .atlas .glsl .hlsl .frag .vert .fs .vs .fx .shader .fsh .vsh .properties .lang .po .mo .md .html .htm .css .srt .vtt .skel .def .lst .script .dat .lvl .map .level .scn .ron .spv .nfo .reg .url .bin".Replace(" .dat", "").Replace(" .bin", "").Replace(" .map", "").Replace(" .url", "").Replace(" .reg", ""));
    static HashSet<string> Set(string s) => new(s.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
    static readonly EnumerationOptions Deep = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 24 };
    static readonly Regex NotContent = new(@"(^|/)(_CommonRedist|redist|redistributables|directx|dotnet|vcredist|bepinex|node_modules|easyanticheat|battleye|__installer|\.git|d3d12|locales|swiftshader|crashes|logs?|saves?|savegames|screenshots|licenses?|third[-_ ]?party|jre|jdk|runtime|python\d*|shadercache|cache|gpucache)/|(^|/)(readme|changelog|license|licence|copying|credits|unins\d+|steam_appid|output_log|crash)[^/]*$|\.log$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static Want KindOf(string f)
    {
        var e = Path.GetExtension(f); return e.Length == 0 ? Want.None : Pictures.Contains(e) || Films.Contains(e) || Textures.Odd.Contains(e) ? Want.Images : Sounds.Contains(e) ? Want.Audio : Shapes.Contains(e) ? Want.Models : Scripts.Contains(e) ? Want.Code : Texts.Contains(e) ? Want.Data : Want.None;
    }

    /// A program that lies on the desktop or in Downloads has no folder of its own; the files around it aren't the game's.
    public static bool OwnFolder(string root)
    {
        root = Path.GetFullPath(root).TrimEnd('\\', '/'); if (Path.GetDirectoryName(root) == null) return false; string P(Environment.SpecialFolder f) => Environment.GetFolderPath(f).TrimEnd('\\', '/');
        var home = P(Environment.SpecialFolder.UserProfile); var not = new[] { home, P(Environment.SpecialFolder.DesktopDirectory), P(Environment.SpecialFolder.MyDocuments), P(Environment.SpecialFolder.Windows), P(Environment.SpecialFolder.System), P(Environment.SpecialFolder.SystemX86), P(Environment.SpecialFolder.ProgramFiles), P(Environment.SpecialFolder.ProgramFilesX86), P(Environment.SpecialFolder.LocalApplicationData), P(Environment.SpecialFolder.ApplicationData), Path.Combine(home, "Downloads"), Path.Combine(home, "Desktop"), Path.Combine(home, "Documents") };
        return !not.Contains(root, StringComparer.OrdinalIgnoreCase);
    }

    public static List<string> Files(string root) { try { return Directory.EnumerateFiles(root, "*", Deep).Take(300_000).Where(f => KindOf(f) != Want.None && !NotContent.IsMatch(Path.GetRelativePath(root, f).Replace('\\', '/'))).ToList(); } catch { return []; } }
    static readonly ConcurrentDictionary<string, Want> _seen = new();
    /// What kinds of content lie openly in the folder.
    public static Want Kinds(string root) => _seen.GetOrAdd(root, r => { if (!OwnFolder(r)) return Want.None; var w = Want.None; foreach (var f in Files(r)) w |= KindOf(f); return w; });

    /// Copies the content of a folder into the dump, sorted by kind. "place" can change where a file goes.
    public static void Run(Job job, string root, List<string>? files = null, string step = "Images, sound and data", Func<string, string>? place = null, bool sheets = true)
    {
        files ??= Files(root); job.Step(step); long n = 0; var code = new ConcurrentBag<string>();
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Job.Threads }, f =>
        {
            var rel = Path.GetRelativePath(root, f).Replace('\\', '/'); if (place != null) rel = place(rel); try { One(job, f, rel, code); } catch (Exception e) { job.Failed("file", rel, e); } job.Progress(Interlocked.Increment(ref n), files.Count);
        });
        if (sheets && job.Wants(Want.Images)) { var set = files.ToHashSet(); Atlas.Folder(job, root, "Images/Sprites", set.Contains); }
        if (!code.IsEmpty) Lua.Folder(job, code.ToList());
    }

    static void One(Job job, string f, string rel, ConcurrentBag<string> code)
    {
        var kind = KindOf(f); if (kind == Want.None || !job.Wants(kind)) return; var ext = Path.GetExtension(f);
        if (Textures.Odd.Contains(ext))
        {
            try { var p = Textures.Read(File.ReadAllBytes(f), ext); p.Save(job.PathFor("Images/" + (rel.EndsWith(".pvr.ccz", StringComparison.OrdinalIgnoreCase) ? rel[..^8] : Path.ChangeExtension(rel, null)) + ".png")); job.Count("images"); }
            catch (Exception e) { job.Failed("image", rel, e); }
            return;
        }
        var (to, what) = kind switch { Want.Images => Films.Contains(ext) ? ("Videos/", "videos") : ("Images/", "images"), Want.Audio => ("Audio/", "sounds"), Want.Models => ("Models/", "models"), Want.Code => ("Code/", "scripts"), _ => ("Data/", "data files") };
        var path = job.PathFor(to + rel); File.Copy(f, path, true); File.SetAttributes(path, FileAttributes.Normal); job.Count(what); if (kind == Want.Code && Lua.Compiled(Bin.Head(path, 5)) != null) code.Add(path);
    }
}
