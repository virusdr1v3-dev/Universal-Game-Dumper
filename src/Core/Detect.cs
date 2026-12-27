using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace GameDumper;

public enum Kind { Unknown, UnityMono, UnityIl2Cpp, Unreal, Godot, GameMaker, Electron, NwJs, RpgMakerWeb, RpgMakerXp, RenPy, Source, Love, DotNet, Java, PyInstaller, IdTech, Native, Roblox, OldUnreal, Flash, Bethesda, UnityWeb, HashLink, Defold, Kirikiri, Clickteam, Solar2D, RpgMaker2000, Scratch, Loose }

/// Off holds the reason when the option can't be used on this PC.
public sealed record Option(string Id, string Name, string About, bool On, string? Off = null);

/// What a game is made with and where its parts are. This is all the rest of the program needs.
public sealed class Game
{
    public string Name = "", Root = "", Engine = "", Version = "";
    public string? Exe;
    public Kind Kind;
    public string? Data;                 // engine's data folder or main archive
    public List<string> Archives = [];
    public bool NeedsKey;                // archives are encrypted
    public string? Protection;           // packer or DRM seen in the exe
    public List<Option> Options = [];
    public string Confidence = "unsure";  // sure, likely or unsure
    public List<string> Evidence = [];
    public long Bundle;                  // .NET program with its DLLs inside the exe: where their list starts
}

public static class Detect
{
    static readonly string[] Skip = ["_CommonRedist", "Redist", "Redistributables", "DirectX", "DotNet", "vcredist", "MonoBleedingEdge", "BepInEx", "node_modules", "EasyAntiCheat", "BattlEye", "__Installer", ".git", "D3D12", "locales", "swiftshader"];
    static readonly Regex NotTheGame = new(@"crash|handler|setup|install|unins|redist|vc_?redist|dxsetup|launcher|updater|helper|report|service|cleanup|notification|subprocess|cefprocess|easyanticheat|battleye|dotnet|touchup|config|settings|dedicated|server|benchmark|7z|ffmpeg|python|createdump|magick|^ucc\.|unrealed", RegexOptions.IgnoreCase);

    public static Game Find(string path)
    {
        path = Path.GetFullPath(path.Trim().Trim('"'));
        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) throw new DumpException("That is a shortcut. Choose the game's .exe or its folder instead.");
        string? picked = null; string root;
        if (File.Exists(path))
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            var g = SingleFile(path, ext);
            if (g != null) return Finish(g);
            if (ext == ".exe") picked = path;
            root = Path.GetDirectoryName(path)!;
            root = ClimbUp(root);
        }
        else if (Directory.Exists(path)) root = ClimbUp(path);
        else throw new DumpException("That file or folder doesn't exist.");

        if (Path.GetPathRoot(root) == root) throw new DumpException("That is a whole drive. Choose the game's own folder.");
        var game = Scan(root, picked) ?? throw new DumpException("There is no game in that folder. Choose the folder that holds the game's .exe.");
        return Finish(game);
    }

    /// An exe deep inside a game (Unreal's Binaries\Win64, Unity's Data folder) still means the whole game.
    static string ClimbUp(string dir)
    {
        var d = new DirectoryInfo(dir);
        for (var p = d; p?.Parent != null; p = p.Parent)
            if (p.Name.Equals("Binaries", StringComparison.OrdinalIgnoreCase) && p.Parent.Parent != null && Directory.Exists(Path.Combine(p.Parent.FullName, "Content")))
                return Directory.Exists(Path.Combine(p.Parent.Parent.FullName, "Engine")) ? p.Parent.Parent.FullName : p.Parent.FullName;
        if (d.Name.EndsWith("_Data", StringComparison.OrdinalIgnoreCase) && d.Parent != null) return d.Parent.FullName;
        if (d.Name.Equals("Managed", StringComparison.OrdinalIgnoreCase) && d.Parent?.Parent != null) return d.Parent.Parent.FullName;
        if (d.Name.Equals("Paks", StringComparison.OrdinalIgnoreCase) && d.Parent?.Parent != null) return d.Parent.Parent.FullName;
        return dir;
    }

    static Game? SingleFile(string path, string ext)
    {
        var name = Path.GetFileNameWithoutExtension(path); var root = Path.GetDirectoryName(path)!;
        Game G(Kind k, string engine, string ver = "") => new() { Name = name, Root = root, Kind = k, Engine = engine, Version = ver, Data = path, Archives = [path] };
        switch (ext)
        {
            case ".apk" or ".xapk" or ".apks" or ".apkm" or ".obb" or ".ipa": return Mobile(path);
            case ".pck": return Godot(path, name, root) ?? throw new DumpException("That .pck file isn't a Godot game.");
            case ".win" or ".ios" or ".unx" or ".droid": return G(Kind.GameMaker, "GameMaker");
            case ".asar": return G(Kind.Electron, "Electron");
            case ".love": return G(Kind.Love, "LÖVE");
            case ".jar": return G(Kind.Java, "Java");
            case ".rpa": return G(Kind.RenPy, "Ren'Py");
            case ".rgssad" or ".rgss2a" or ".rgss3a": return G(Kind.RpgMakerXp, "RPG Maker XP, VX or Ace");
            case ".vpk": return G(Kind.Source, Source2.Is(path) ? "Source 2" : "Source");
            case ".wad": return G(Kind.IdTech, "id Tech");
            case ".rbxl" or ".rbxm" or ".rbxlx" or ".rbxmx": return Encoding.Latin1.GetString(Bin.Head(path, 1024)).Contains("<roblox") ? G(Kind.Roblox, "Roblox") : throw new DumpException("That isn't a Roblox place or model.");
            case ".sb3": return G(Kind.Scratch, "Scratch");
            case ".xp3": return Kirikiri.Is(path) ? G(Kind.Kirikiri, "Kirikiri") : throw new DumpException("That .xp3 file is damaged or protected.");
            case ".ccn": return Clickteam.Start(path) >= 0 ? G(Kind.Clickteam, "Clickteam Fusion") : throw new DumpException("That .ccn file isn't of a kind this program can read.");
            case ".car": return Solar2D.Is(path) ? G(Kind.Solar2D, "Solar2D") : throw new DumpException("That .car file isn't a Solar2D game.");
            case ".arcd" or ".arci" or ".dmanifest": return Defold(root, name = Path.GetFileName(root)) ?? throw new DumpException("The other parts of this Defold game (game.arcd, game.arci, game.dmanifest) aren't beside it.");
            case ".hl" or ".dat": if (!HashLink.IsCode(path)) { if (ext == ".dat") return null; throw new DumpException("That .hl file isn't a HashLink program."); } var paks = Directory.EnumerateFiles(root, "*.pak").Where(HashLink.IsPak).ToList(); return new Game { Name = name == "hlboot" ? Path.GetFileName(root) : name, Root = root, Kind = Kind.HashLink, Engine = paks.Count > 0 ? "Heaps (HashLink)" : "HashLink (Haxe)", Data = path, Archives = [path, .. paks] };
            case ".ldb": return Rpg2000(path) is { } r2 ? r2 : throw new DumpException("That .ldb file isn't an RPG Maker database.");
            case ".swf": return IsFlash(path) ? G(Kind.Flash, "Flash") : throw new DumpException("That .swf file is damaged or protected.");
            case ".bsa" or ".ba2": return IsBethesda(path) ? G(Kind.Bethesda, "Creation Engine") : throw new DumpException("That archive's type isn't known.");
            case ".u" or ".upk" or ".utx" or ".uax" or ".unr" or ".usx" or ".umx" or ".ut2": return OldUnreal.Is(path) ? G(Kind.OldUnreal, "Unreal Engine 1 to 3") : throw new DumpException("That isn't an Unreal package.");
            case ".pak" or ".utoc" or ".ucas":
                var h = Bin.Head(path, 4);
                if (h.Starts("PACK")) return G(Kind.IdTech, "id Tech"); if (HashLink.IsPak(path)) return new Game { Name = name, Root = root, Kind = Kind.HashLink, Engine = "Heaps (Haxe)", Data = path, Archives = ["", path] };
                var up = new DirectoryInfo(root); while (up != null && !up.Name.Equals("Content", StringComparison.OrdinalIgnoreCase)) up = up.Parent;
                if (up?.Parent != null) return null; // a game folder: scan it
                return new Game { Name = name, Root = root, Kind = Kind.Unreal, Engine = "Unreal Engine", Data = root, Archives = UnrealArchives(root) };
            case ".dll": return IsManaged(path) ? G(Kind.DotNet, ".NET") : new Game { Name = name, Root = root, Kind = Kind.Native, Engine = "Native code", Exe = path };
            case ".exe" or ".pak_": return null;
            default:
                if (ext is ".zip" or ".rar" or ".7z") throw new DumpException("That is a compressed archive. Extract it first, then choose the game's folder.");
                return null;
        }
    }

    static IEnumerable<string> Walk(string root, int depth)
    {
        var queue = new Queue<(string, int)>(); queue.Enqueue((root, 0));
        while (queue.Count > 0)
        {
            var (d, n) = queue.Dequeue();
            string[] files, dirs;
            try { files = Directory.GetFiles(d); dirs = n < depth ? Directory.GetDirectories(d) : []; } catch { continue; }
            foreach (var f in files) yield return f;
            foreach (var s in dirs) if (!Skip.Contains(Path.GetFileName(s), StringComparer.OrdinalIgnoreCase)) queue.Enqueue((s, n + 1));
        }
    }

    static Game? Scan(string root, string? picked)
    {
        var files = Walk(root, 5).Take(120_000).ToList();
        if (files.Count == 0) return null;
        string Rel(string f) => Path.GetRelativePath(root, f).Replace('\\', '/');
        int Depth(string f) => Rel(f).Count(c => c == '/');
        bool Named(string f, string n) => Path.GetFileName(f).Equals(n, StringComparison.OrdinalIgnoreCase);
        bool Ext(string f, string e) => f.EndsWith(e, StringComparison.OrdinalIgnoreCase);
        IEnumerable<string> ByExt(string e) => files.Where(f => Ext(f, e)).OrderBy(Depth);
        string? First(string n) => files.Where(f => Named(f, n)).OrderBy(Depth).FirstOrDefault();

        var exe = picked ?? MainExe(files, Depth, root);
        var game = new Game { Root = root, Exe = exe, Name = NiceName(root, exe) };

        // Unity: a *_Data folder with globalgamemanagers, data.unity3d or mainData
        var unity = files.Where(f => Named(f, "globalgamemanagers") || Named(f, "data.unity3d") || Named(f, "mainData")).OrderBy(Depth)
            .ThenBy(f => exe != null && Path.GetFileName(Path.GetDirectoryName(f)!).Equals(Path.GetFileNameWithoutExtension(exe) + "_Data", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
        if (picked != null)
        {
            var own = unity.FirstOrDefault(f => Path.GetDirectoryName(f)!.Equals(Path.Combine(Path.GetDirectoryName(picked)!, Path.GetFileNameWithoutExtension(picked) + "_Data"), StringComparison.OrdinalIgnoreCase));
            if (own != null) unity = [own];
        }
        if (unity.Count > 0)
        {
            var data = Path.GetDirectoryName(unity[0])!;
            game.Data = data; game.Engine = "Unity"; game.Version = UnityVersion(unity[0]);
            var meta = Path.Combine(data, "il2cpp_data", "Metadata", "global-metadata.dat");
            var bin = new[] { Path.Combine(Path.GetDirectoryName(data)!, "GameAssembly.dll"), Path.Combine(Path.GetDirectoryName(data)!, "GameAssembly.so") }.FirstOrDefault(File.Exists);
            if (bin != null || File.Exists(meta)) { game.Kind = Kind.UnityIl2Cpp; game.Archives = [bin ?? "", File.Exists(meta) ? meta : ""]; }
            else game.Kind = Kind.UnityMono;
            var pair = Path.Combine(Path.GetDirectoryName(data)!, Regex.Replace(Path.GetFileName(data), "_Data$", "", RegexOptions.IgnoreCase) + ".exe");
            if (picked == null && File.Exists(pair)) { game.Exe = pair; game.Name = NiceName(root, pair); }
            var info = Path.Combine(data, "app.info");
            if (File.Exists(info)) { var l = File.ReadAllLines(info); if (l.Length > 1 && l[1].Trim().Length > 1) game.Name = l[1].Trim(); }
            return game;
        }

        if (UnityWeb.Find(files) is { } web) { game.Kind = Kind.UnityWeb; game.Engine = "Unity for the web"; game.Archives = [web.data, web.wasm ?? "", web.script ?? ""]; game.Data = Path.GetDirectoryName(web.data); return game; }

        // Unreal: Content\Paks with .pak or .utoc files
        var ue = files.Where(f => (Ext(f, ".pak") || Ext(f, ".utoc")) && Rel("/" + f).Length > 0 && Regex.IsMatch(Rel(f), @"(^|/)Content/Paks/", RegexOptions.IgnoreCase)).OrderBy(Depth).ToList();
        if (ue.Count > 0)
        {
            var paks = ue[0]; while (!Path.GetFileName(paks).Equals("Paks", StringComparison.OrdinalIgnoreCase)) paks = Path.GetDirectoryName(paks)!;
            game.Kind = Kind.Unreal; game.Engine = "Unreal Engine"; game.Data = paks; game.Archives = UnrealArchives(paks);
            var ship = files.Where(f => Ext(f, ".exe") && f.Contains($"Binaries{Path.DirectorySeparatorChar}Win", StringComparison.OrdinalIgnoreCase) && !NotTheGame.IsMatch(Path.GetFileName(f))).OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
            game.Exe = ship ?? exe; game.Version = UnrealVersion(game.Exe);
            return game;
        }

        // Unreal 1 to 3: packages that lie open in the folder
        var old = files.Where(f => OldPackage.IsMatch(f) && OldUnreal.Is(f)).ToList();
        if (old.Count > 0)
        {
            game.Kind = Kind.OldUnreal; game.Archives = old.OrderBy(f => Ext(f, ".u") ? 0 : 1).ThenBy(f => f, StringComparer.OrdinalIgnoreCase).ToList(); game.Data = root;
            game.Engine = old.Any(f => Ext(f, ".upk")) ? "Unreal Engine 3" : "Unreal Engine 1 or 2"; return game;
        }

        // Bethesda
        var beth = files.Where(f => (Ext(f, ".bsa") || Ext(f, ".ba2")) && IsBethesda(f)).ToList();
        if (beth.Count > 0) { game.Kind = Kind.Bethesda; game.Engine = beth.Any(f => Ext(f, ".ba2")) ? "Creation Engine" : "Gamebryo or Creation Engine"; game.Archives = beth; game.Data = root; return game; }

        // Engines whose own files give them away at once
        if (files.Where(f => Named(f, "game.arcd")).OrderBy(Depth).FirstOrDefault() is { } arcd && Defold(Path.GetDirectoryName(arcd)!, game.Name) is { } df) { df.Exe = exe; df.Root = root; return df; }
        if (files.Where(f => (Named(f, "hlboot.dat") || Ext(f, ".hl")) && HashLink.IsCode(f)).OrderBy(Depth).FirstOrDefault() is { } hl)
        { game.Kind = Kind.HashLink; game.Data = hl; game.Archives = [hl, .. files.Where(f => Ext(f, ".pak") && HashLink.IsPak(f))]; game.Engine = game.Archives.Count > 1 ? "Heaps (HashLink)" : "HashLink (Haxe)"; return game; }
        if (files.Where(f => Ext(f, ".xp3") && Kirikiri.Is(f)).ToList() is { Count: > 0 } xp3) { game.Kind = Kind.Kirikiri; game.Engine = "Kirikiri"; game.Data = root; game.Archives = xp3; return game; }
        if (files.Where(f => Ext(f, ".car") && Solar2D.Is(f)).OrderBy(Depth).FirstOrDefault() is { } car) { game.Kind = Kind.Solar2D; game.Engine = "Solar2D"; game.Data = car; game.Archives = [car]; return game; }
        if (files.Where(f => Named(f, "RPG_RT.ldb")).OrderBy(Depth).FirstOrDefault() is { } ldb && Rpg2000(ldb) is { } r2k) { r2k.Name = game.Name; r2k.Exe = exe; r2k.Root = root; return r2k; }
        if (exe != null && Clickteam.Start(exe) > 0) { game.Kind = Kind.Clickteam; game.Engine = "Clickteam Fusion"; game.Data = exe; game.Archives = [exe]; return game; }
        if (files.Where(f => Ext(f, ".ccn") && Clickteam.Start(f) >= 0).OrderBy(Depth).FirstOrDefault() is { } ccn) { game.Kind = Kind.Clickteam; game.Engine = "Clickteam Fusion"; game.Data = ccn; game.Archives = [ccn]; return game; }
        if (First("lime.ndll") != null || First("lime.hdll") != null || files.Any(f => Rel(f).EndsWith("manifest/default.json", StringComparison.OrdinalIgnoreCase)))
        { game.Kind = Kind.Loose; game.Engine = files.Any(f => Rel(f).Contains("assets/flixel/", StringComparison.OrdinalIgnoreCase)) ? "HaxeFlixel (OpenFL)" : "OpenFL (Haxe)"; game.Data = root; return game; }

        // Godot: a .pck beside the exe or inside it
        foreach (var p in ByExt(".pck").Where(f => Depth(f) <= 2)) if (Godot(p, game.Name, root) is { } gd) { gd.Exe = exe; return gd; }
        if (exe != null && Godot(exe, game.Name, root) is { } embedded) { embedded.Exe = exe; return embedded; }

        // GameMaker
        var gm = new[] { "data.win", "game.unx", "game.ios", "game.droid" }.Select(First).FirstOrDefault(f => f != null && Bin.Head(f, 4).Starts("FORM"));
        if (gm != null) { game.Kind = Kind.GameMaker; game.Engine = "GameMaker"; game.Data = gm; game.Archives = [gm]; return game; }

        // Ren'Py
        if (Directory.Exists(Path.Combine(root, "renpy")) || ByExt(".rpa").Any() || ByExt(".rpyc").Any())
        { game.Kind = Kind.RenPy; game.Engine = "Ren'Py"; game.Archives = ByExt(".rpa").ToList(); game.Data = Directory.Exists(Path.Combine(root, "game")) ? Path.Combine(root, "game") : root; return game; }

        // RPG Maker MV and MZ (also inside NW.js), XP, VX, Ace
        var core = First("rpg_core.js") ?? First("rmmz_core.js");
        if (core != null)
        {
            game.Kind = Kind.RpgMakerWeb; game.Engine = Named(core, "rmmz_core.js") ? "RPG Maker MZ" : "RPG Maker MV";
            game.Data = Path.GetDirectoryName(Path.GetDirectoryName(core)!)!; return game;
        }
        var rgss = files.Where(f => Ext(f, ".rgssad") || Ext(f, ".rgss2a") || Ext(f, ".rgss3a")).OrderBy(Depth).FirstOrDefault();
        if (rgss != null || files.Any(f => Regex.IsMatch(Path.GetFileName(f), @"^RGSS\d+.*\.dll$", RegexOptions.IgnoreCase)))
        { game.Kind = Kind.RpgMakerXp; game.Engine = (rgss ?? "") switch { var x when Ext(x, "3a") => "RPG Maker VX Ace", var x when Ext(x, "2a") => "RPG Maker VX", _ => "RPG Maker XP" }; game.Data = rgss ?? root; game.Archives = rgss == null ? [] : [rgss]; return game; }

        // Electron and NW.js
        var asar = ByExt(".asar").Where(f => !f.Contains("node_modules") && !Named(f, "electron.asar") && !Named(f, "default_app.asar")).OrderByDescending(f => new FileInfo(f).Length).ToList();
        var appDir = Path.Combine(root, "resources", "app");
        if (asar.Count > 0 || File.Exists(Path.Combine(appDir, "package.json")))
        { game.Kind = Kind.Electron; game.Engine = "Electron"; game.Archives = asar; game.Data = asar.Count > 0 ? asar[0] : appDir; return game; }
        if (First("nw.dll") != null || First("package.nw") != null || First("nw_elf.dll") != null)
        { game.Kind = Kind.NwJs; game.Engine = "NW.js"; game.Data = First("package.nw") ?? (File.Exists(Path.Combine(root, "package.json")) ? root : exe); return game; }

        // Source, LÖVE, id Tech
        var vpk = ByExt(".vpk").Where(f => Bin.Head(f, 4) is [0x34, 0x12, 0xAA, 0x55]).ToList();
        if (vpk.Count > 0) { game.Kind = Kind.Source; game.Engine = First("engine2.dll") != null || vpk.Any(Source2.Is) ? "Source 2" : "Source"; game.Archives = vpk; game.Data = root; return game; }
        var love = ByExt(".love").FirstOrDefault() ?? (First("love.dll") != null ? exe : null);
        if (love != null) { game.Kind = Kind.Love; game.Engine = "LÖVE"; game.Data = love; game.Archives = [love]; return game; }
        var quake = files.Where(f => Ext(f, ".pak") && Bin.Head(f, 4).Starts("PACK") || Ext(f, ".wad") && Bin.Head(f, 4) is var w && (w.Starts("IWAD") || w.Starts("PWAD")) || Ext(f, ".pk3") || Ext(f, ".pk4")).ToList();
        if (quake.Count > 0) { game.Kind = Kind.IdTech; game.Engine = "id Tech"; game.Archives = quake; game.Data = root; return game; }

        // .NET, Python, Java
        if (exe != null)
        {
            var dll = Path.ChangeExtension(exe, ".dll");
            var managed = IsManaged(exe) ? exe : File.Exists(dll) && IsManaged(dll) ? dll : null;
            if (managed != null)
            {
                game.Kind = Kind.DotNet; game.Data = managed; game.Archives = [managed];
                game.Engine = files.Any(f => Path.GetFileName(f).StartsWith("MonoGame.Framework", StringComparison.OrdinalIgnoreCase)) ? "MonoGame (.NET)" : files.Any(f => Path.GetFileName(f).StartsWith("FNA", StringComparison.OrdinalIgnoreCase) && Ext(f, ".dll")) ? "FNA (.NET)" : files.Any(f => Ext(f, ".xnb")) ? "XNA (.NET)" : ".NET";
                return game;
            }
            if (Bundle.Header(exe) is > 0 and var at) { game.Kind = Kind.DotNet; game.Data = exe; game.Archives = [exe]; game.Bundle = at; game.Engine = files.Any(f => Ext(f, ".xnb")) ? "MonoGame (.NET)" : ".NET"; return game; }
            if (Packs.PyInstallerCookie(exe) >= 0) { game.Kind = Kind.PyInstaller; game.Engine = "Python (PyInstaller)"; game.Data = exe; game.Archives = [exe]; return game; }
        }
        var jar = ByExt(".jar").Where(f => Depth(f) <= 3).OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
        if (jar != null && (exe == null || files.Any(f => Named(f, "jvm.dll")) || Depth(jar) == 0)) { game.Kind = Kind.Java; game.Engine = "Java"; game.Data = jar; game.Archives = [jar]; return game; }

        // Flash: movies in the folder, or one at the end of a projector exe
        var swf = files.Where(f => Ext(f, ".swf") && IsFlash(f)).OrderBy(Depth).ThenByDescending(f => new FileInfo(f).Length).ToList();
        if (swf.Count > 0) { game.Kind = Kind.Flash; game.Engine = First("Adobe AIR.dll") != null ? "Flash (Adobe AIR)" : "Flash"; game.Archives = swf; game.Data = root; return game; }
        var rbx = files.Where(f => Regex.IsMatch(f, @"\.rbx[lm]x?$", RegexOptions.IgnoreCase)).ToList();
        if (exe == null && rbx.Count > 0) { game.Kind = Kind.Roblox; game.Engine = "Roblox"; game.Archives = rbx; game.Data = root; return game; }

        if (exe == null) return null;
        game.Kind = Kind.Native; game.Data = root;
        if (Regex.IsMatch(Path.GetFileName(exe), "^Roblox(Player|Studio)", RegexOptions.IgnoreCase)) { game.Engine = "Roblox"; game.Name = Path.GetFileNameWithoutExtension(exe); return game; }
        game.Engine = First("libcocos2d.dll") != null || files.Any(f => Path.GetFileName(f).StartsWith("cocos2d", StringComparison.OrdinalIgnoreCase)) ? "Cocos2d-x" : First("UnityPlayer.dll") != null ? "Unity, without its data" : "Own engine";
        return game;
    }

    static readonly Regex OldPackage = new(@"\.(u|upk|utx|uax|unr|usx|umx|ut2|ukx)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static bool IsFlash(string f) { var h = Bin.Head(f, 4); return h.Length == 4 && (h[0] is (byte)'F' or (byte)'C' or (byte)'Z') && h[1] == 'W' && h[2] == 'S' && h[3] is > 0 and < 60; }
    static bool IsBethesda(string f) { var h = Bin.Head(f, 4); return h.Starts("BSA\0") || h.Starts("BTDX") || h is [0, 1, 0, 0]; }

    static Game? Defold(string dir, string name) => File.Exists(Path.Combine(dir, "game.arcd")) && File.Exists(Path.Combine(dir, "game.arci")) && File.Exists(Path.Combine(dir, "game.dmanifest")) ? new() { Name = name, Root = dir, Kind = Kind.Defold, Engine = "Defold", Data = Path.Combine(dir, "game.arcd"), Archives = [Path.Combine(dir, "game.arcd")] } : null;
    /// Only the 2003 version writes the lists for its side-view battles into the database.
    static Game? Rpg2000(string ldb)
    {
        try
        {
            var b = File.ReadAllBytes(ldb); int p = 0; int Ber() { int v = 0; byte c; do { c = b[p++]; v = v << 7 | c & 127; } while (c >= 128); return v; } int n = Ber(); if (n != 11 || System.Text.Encoding.ASCII.GetString(b, p, n) != "LcfDataBase") return null; p += n; bool side = false; while (p < b.Length) { int id = Ber(); if (id == 0) break; int z = Ber(); if (id is 0x1D or 0x1E) side = true; p += z; }
            return new() { Name = Path.GetFileName(Path.GetDirectoryName(ldb)!), Root = Path.GetDirectoryName(ldb)!, Kind = Kind.RpgMaker2000, Engine = side ? "RPG Maker 2003" : "RPG Maker 2000", Version = "", Data = ldb, Archives = [ldb] };
        }
        catch { return null; }
    }

    static string? MainExe(List<string> files, Func<string, int> depth, string root)
    {
        var exes = files.Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToList();
        var good = exes.Where(f => !NotTheGame.IsMatch(Path.GetFileName(f))).ToList();
        var folder = Squash(Path.GetFileName(root));
        return (good.Count > 0 ? good : exes).OrderBy(depth).ThenByDescending(f => Squash(Path.GetFileNameWithoutExtension(f)) == folder).ThenByDescending(f => new FileInfo(f).Length).FirstOrDefault();
    }
    static string Squash(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    static string NiceName(string root, string? exe)
    {
        try { if (exe != null && FileVersionInfo.GetVersionInfo(exe).ProductName is { } p && p.Trim().Length > 2 && !Regex.IsMatch(p, "BootstrapPackagedGame|Unreal|Electron|nwjs|Microsoft|Godot|LÖVE", RegexOptions.IgnoreCase)) return p.Trim(); } catch { }
        return Path.GetFileName(root.TrimEnd('\\', '/'));
    }

    public static string UnityVersion(string file)
    {
        var h = Bin.Head(file, 4096);
        var m = Regex.Match(Encoding.Latin1.GetString(h), @"\b(\d{1,4}\.\d+\.\d+[abcfpx]\d+)");
        return m.Success ? m.Groups[1].Value : "";
    }

    static string UnrealVersion(string? exe)
    {
        if (exe == null) return "";
        try
        {
            var v = FileVersionInfo.GetVersionInfo(exe);
            var m = Regex.Match(v.ProductVersion ?? "", @"UE(\d)\+Release-(\d+\.\d+)"); if (m.Success) return m.Groups[2].Value;
            if (v.FileMajorPart is 4 or 5 && v.FileMinorPart < 40) return $"{v.FileMajorPart}.{v.FileMinorPart}";
        }
        catch { }
        try
        {
            using var f = Bin.Open(exe); var buf = new byte[1 << 22]; int keep = 0, n;
            while ((n = f.Read(buf, keep, buf.Length - keep)) > 0)
            {
                var s = Encoding.Latin1.GetString(buf, 0, keep + n).Replace("\0", "");
                var m = Regex.Match(s, @"\+\+UE[45]\+Release-(\d\.\d+)"); if (m.Success) return m.Groups[1].Value;
                int total = keep + n; keep = Math.Min(256, total); Buffer.BlockCopy(buf, total - keep, buf, 0, keep);
            }
        }
        catch { }
        return "";
    }

    static List<string> UnrealArchives(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Where(f => f.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase)).ToList();

    static Game? Godot(string file, string name, string root)
    {
        try
        {
            var p = GodotPack.Open(file); if (p == null) return null;
            using (p) return new Game { Name = name, Root = root, Kind = Kind.Godot, Engine = "Godot", Version = p.Version, Data = file, Archives = [file], NeedsKey = p.Encrypted };
        }
        catch { return null; }
    }

    public static Game? Inside(string root) => Scan(root, null);
    static Game Mobile(string path)
    {
        using var z = System.IO.Compression.ZipFile.OpenRead(path);
        var names = z.Entries.Select(e => e.FullName).ToList();
        var g = new Game { Name = Path.GetFileNameWithoutExtension(path), Root = Path.GetDirectoryName(path)!, Data = path, Archives = [path] };
        bool Has(string s) => names.Any(n => n.Contains(s, StringComparison.OrdinalIgnoreCase));
        if (Has("global-metadata.dat")) (g.Kind, g.Engine) = (Kind.UnityIl2Cpp, "Unity for mobile");
        else if (Has("Managed/Assembly-CSharp.dll")) (g.Kind, g.Engine) = (Kind.UnityMono, "Unity for mobile");
        else if (names.Any(n => n.EndsWith(".apk") || n.EndsWith(".obb"))) (g.Kind, g.Engine) = (Kind.UnityIl2Cpp, "Mobile app in several parts");
        else if (Has("game.droid") || Has("game.ios")) (g.Kind, g.Engine) = (Kind.GameMaker, "GameMaker for mobile");
        else
        {
            (g.Kind, g.Engine) = (Kind.Unknown, "Mobile app");
            foreach (var (lib, engine) in new[] { ("libUE4.so", "Unreal Engine 4"), ("libUnreal.so", "Unreal Engine 5"), ("libgodot_android", "Godot"), ("libcocos2d", "Cocos2d-x"), ("libcocos.so", "Cocos Creator"), ("libyoyo.so", "GameMaker"), ("libgdx.so", "LibGDX"), ("libcorona.so", "Solar2D"), ("liblove.so", "LÖVE"), ("libflutter.so", "Flutter") })
                if (names.FirstOrDefault(n => n.Contains(lib, StringComparison.OrdinalIgnoreCase)) is { } hit) { g.Engine = engine + " for mobile"; g.Evidence.Add($"{hit} is inside"); break; }
        }
        return g;
    }

    public static bool IsManaged(string path)
    {
        try { using var f = Bin.Open(path); using var pe = new System.Reflection.PortableExecutable.PEReader(f); return pe.HasMetadata; } catch { return false; }
    }

    static Game Finish(Game g)
    {
        if (g.Exe != null) g.Protection = Native.Protection(g.Exe);
        if (g.Kind == Kind.UnityIl2Cpp && g.Archives.Count > 1 && g.Archives[1] is { Length: > 0 } meta && !(Bin.Head(meta, 4) is [0xAF, 0x1B, 0xB1, 0xFA])) g.Protection ??= "encrypted metadata";
        if (g.Kind == Kind.Unreal) try { g.NeedsKey = g.Archives.Any(Unreal.LooksEncrypted); } catch { }
        Evidence.Check(g);
        g.Options = OptionsFor(g);
        return g;
    }

    static List<Option> OptionsFor(Game g)
    {
        Option Code(string about, bool on = true) => new("code", "Code", about, on);
        Option Images(string about = "PNG, and the videos as they are", bool on = true) => new("images", "Images", about, on);
        Option Audio(string about = "OGG and WAV") => new("audio", "Audio", about, true);
        Option Data(string about) => new("data", "Game data", about, true);
        Option Files(string about, bool on) => new("files", "Original files", about, on);
        var libs = new Option("libraries", "Engine and library code", "C# source of the DLLs that aren't the game's own. Takes much longer", false);
        var sprites = new Option("sprites", "Sprites", "Each one cut out of its atlas, PNG. A big 2D game can have tens of thousands", false);
        var ghidra = Tools.Ghidra == null ? "Needs Ghidra, which wasn't found on this PC" : Tools.Java == null ? "Needs Java, which wasn't found on this PC" : null;
        Option C(string about) => new("c", "Machine code as C", about, false, ghidra);
        bool locked = g.Exe != null && !IsManaged(g.Exe) && ProgramFacts.Encrypted(g.Exe); if (locked) ghidra = $"The code is encrypted{(g.Protection != null ? " by " + g.Protection : "")}, so there is nothing for Ghidra to read";
        var exe = C("Every function of the exe through Ghidra. Can take hours for a big game");
        Option[] Exe() => g.Exe != null && !IsManaged(g.Exe) ? [exe] : [];
        // A game with its own engine often keeps its content as ordinary files, or its sound in common banks.
        Option[] Plain()
        {
            bool dll = g.Exe?.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) == true; var w = dll ? Want.None : Loose.Kinds(g.Root); bool banks = !dll && Loose.OwnFolder(g.Root) && SoundBanks.Find(g.Root).Count > 0; var l = new List<Option> { Code("C++ classes, functions the exe uses and offers, and its text"), exe };
            if ((w & Want.Images) != 0) l.Add(Images("The pictures in its folder, unusual kinds as PNG")); if ((w & Want.Audio) != 0 || banks) l.Add(Audio(banks ? "Its sound banks as WAV, and loose sound files" : "The sound files in its folder")); if ((w & Want.Models) != 0) l.Add(new("models", "Models", "The model files in its folder", true)); if ((w & Want.Data) != 0) l.Add(Data("Settings, levels and texts in its folder")); return [.. l];
        }
        return g.Kind switch
        {
            Kind.UnityMono => [Code("C# source, one file per class"), libs, Images(), sprites, Audio(), new("models", "Models", "OBJ", true), Data("Text, settings and values, as JSON")],
            Kind.UnityIl2Cpp => [Code("Classes, fields and methods with their addresses, dump.cs and DLLs"), C("What the methods do, one file per class, through Ghidra. Takes minutes to an hour"), Images(), sprites, Audio(), new("models", "Models", "OBJ", true), Data("Text, settings and values, as JSON")],
            Kind.UnityWeb => [Code("Classes, fields and methods, dump.cs and DLLs"), Images(), sprites, Audio(), new("models", "Models", "OBJ", true), Data("Text, settings and values, as JSON")],
            Kind.Unreal => [Code("Blueprints, and C++ class names from the exe"), .. Exe(), Images(), Audio("WAV, or as the game stores it"), new("models", "Models", "glTF, without materials", true), Data("Tables, settings and values, as JSON"), Files("Everything in the .pak files. Can be very large", false)],
            Kind.Godot => [Code("GDScript source"), Images("PNG and WebP"), Audio("OGG, MP3 and WAV"), Data("Scenes and resources, as the text files Godot's editor uses"), Files("Everything in the .pck", true)],
            Kind.GameMaker => [Code("GML source"), Images("Sprites and backgrounds, PNG"), Audio(), Data("Text, objects and rooms")],
            Kind.Electron or Kind.NwJs => [Code("JavaScript, with squeezed scripts laid out to be readable"), Images("Sprites, cut out of their sheets"), Files("The game's whole web folder: scripts, images, sound", true)],
            Kind.Roblox => [Code("Luau scripts, in the game's own tree"), Data("Every object and its properties, and links to its assets")],
            Kind.OldUnreal => [Code("UnrealScript source"), Images("PNG. Unreal 1 and 2 only"), Audio(), Data("A list of everything in each package"), .. Exe()],
            Kind.Flash => [Code("ActionScript source"), Images("Pictures, and shapes as SVG"), Audio("MP3 and WAV"), Data("Text and embedded files")],
            Kind.HashLink => [.. g.Archives[0].Length > 0 ? new[] { Code("Haxe source, one file per class") } : [], .. g.Archives.Count > 1 ? new[] { Images("PNG, also cut out of the sprite sheets"), Audio("OGG, MP3 and WAV"), Data("The game's tables, levels and settings"), Files("Everything in the .pak files", false) } : []],
            Kind.Defold => [Code("Lua source"), Images("PNG, also cut out of the sprite sheets"), Audio("OGG and WAV"), Data("Settings and texts"), Files("Everything in the archive, in the engine's own form", false)],
            Kind.Kirikiri => [Code("Scripts, as ordinary text"), Images("PNG, also from the engine's TLG pictures"), Audio("As the game stores it"), Data("Texts and tables"), Files("Everything in the archives", false)],
            Kind.Clickteam => [Images("PNG, named after the objects that use them"), Audio("WAV, OGG and MP3"), Data("Frames, objects and texts, as JSON"), Files("The engine's DLLs and extensions packed into the exe", false)],
            Kind.Solar2D => [Code("Lua source"), Images("PNG"), Audio("As the game stores it"), Data("Settings and texts")],
            Kind.RpgMaker2000 => [Images("PNG, also from the engine's XYZ pictures"), Audio("WAV, MIDI and MP3"), Data("Database and maps, as XML")],
            Kind.Scratch => [Code("The blocks, written out as text"), Images("Costumes, as SVG and PNG"), Audio("WAV and MP3"), Data("The whole project, as JSON")],
            Kind.Loose => [Code("Scripts, and what can be read in the exe"), .. Exe(), Images("PNG, also cut out of the sprite sheets"), Audio("As the game stores it"), Data("Levels, settings and texts")],
            Kind.Bethesda => [Files("Everything in the archives", true), Code("C++ class names from the exe", false), .. Exe()],
            Kind.RpgMakerWeb => [Code("JavaScript and plugins"), Images("Decrypted PNG"), Audio("Decrypted OGG and M4A"), Data("Maps, items and events, as JSON")],
            Kind.RpgMakerXp => [Code("Ruby scripts"), Files("Everything in the archive", true)],
            Kind.RenPy => [Code("Ren'Py scripts, also the compiled ones") with { Off = Tools.Python == null ? "Needs Python, which wasn't found on this PC" : null, On = Tools.Python != null }, Files("Everything in the .rpa archives", true)],
            Kind.Source when g.Engine == "Source 2" && Source2.Ready => [Images("PNG"), Audio(), new("models", "Models", "glTF", true), Data("Scripts, settings and maps' data, as text"), Files("Everything in the archives, as it is. Can be very large", false), Code("C++ class names from the exe", false), .. Exe()],
            Kind.Source => [Files("Everything in the archives", true), Images("The VTF textures as PNG"), Code("C++ class names from the exe", false), .. Exe()],
            Kind.IdTech when g.Archives.Any(Doom.Is) => [Images("PNG, with wall textures put together"), Audio("WAV, and the music as MIDI"), Data("Maps and texts"), Files("Every part of the .wad files, as it is", false), Code("C++ class names from the exe", false), .. Exe()],
            Kind.IdTech => [Files("Everything in the archives", true), Code("C++ class names from the exe", false), .. Exe()],
            Kind.Love => [Code("Lua source, also from compiled scripts"), Images("Sprites, cut out of their sheets"), Files("Everything: scripts, images and sound", true)],
            Kind.DotNet when Xnb.Any(g.Root) => [Code("C# source, one file per class"), libs, Images("PNG"), Audio("WAV and OGG"), Data("Texts, tables and shaders")],
            Kind.DotNet => [Code("C# source, one file per class"), libs],
            Kind.Java => [Code("Java source"), Images("Sprites, cut out of their sheets"), Files("Everything else in the .jar", true)],
            Kind.PyInstaller => [Code("Python source, as far as it can be turned back"), Files("Compiled modules and data", true)],
            Kind.Unknown => [Code("Java source of the app, and its scripts"), Images("PNG"), Audio("As the app stores it"), Data("Settings and texts"), Files("Everything in the app", true)],
            _ when g.Engine == "Cocos2d-x" => [Code("C++ classes, functions the exe uses and offers, and its text"), exe, Images("PNG, also cut out of the sprite sheets"), Audio("As the game stores it"), Data("Levels, settings and texts")],
            _ => [.. Plain()]
        };
    }
}
