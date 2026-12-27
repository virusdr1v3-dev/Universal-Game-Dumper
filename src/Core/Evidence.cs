using System.Text.RegularExpressions;

namespace GameDumper;

/// Checks the detected engine against the game's own files and writes down what was seen.
/// "sure": a file that only this engine makes was opened and read. "likely": names or texts point to it. "unsure": nothing does.
public static class Evidence
{
    public static void Check(Game g)
    {
        var l = g.Evidence; bool sure = false, likely = false; void Sure(string t) { l.Add(t); sure = true; } void Likely(string t) { l.Add(t); likely = true; } string N(string? p) => Path.GetFileName(p ?? "");
        bool Beside(string n) => g.Exe != null && File.Exists(Path.Combine(Path.GetDirectoryName(g.Exe)!, n));
        try
        {
            switch (g.Kind)
            {
                case Kind.UnityMono or Kind.UnityIl2Cpp:
                    if (g.Data != null && Directory.Exists(g.Data)) { var f = new[] { "globalgamemanagers", "data.unity3d", "mainData" }.FirstOrDefault(n => File.Exists(Path.Combine(g.Data, n))); if (f != null) { if (g.Version.Length > 0) Sure($"{f} says it was made with Unity {g.Version}"); else Likely($"{f} is there, but doesn't name a version"); } }
                    else if (g.Data != null) Likely("The app holds Unity's files");
                    if (Beside("UnityPlayer.dll")) Likely("UnityPlayer.dll is beside the exe");
                    if (g.Kind == Kind.UnityIl2Cpp && g.Archives.Count > 1)
                    {
                        if (File.Exists(g.Archives[0])) l.Add($"{N(g.Archives[0])} holds the game's C# as machine code (IL2CPP)");
                        var h = Bin.Head(g.Archives[1], 8); if (h.Length == 8) l.Add(BitConverter.ToUInt32(h) == 0xFAB11BAF ? $"global-metadata.dat is readable, version {BitConverter.ToInt32(h, 4)}" : "global-metadata.dat is encrypted or changed");
                    }
                    else if (g.Data != null && Directory.Exists(Path.Combine(g.Data, "Managed"))) l.Add("The Managed folder holds the game's C# as .NET DLLs (Mono)");
                    break;
                case Kind.Unreal:
                    foreach (var a in g.Archives.Take(40)) if (UnrealArchive(a)) { Sure($"{N(a)} is an Unreal archive"); break; }
                    if (!sure) Likely("Content/Paks holds .pak files, but none could be recognised"); if (g.Version.Length > 0) l.Add($"The exe names Unreal Engine {g.Version}"); l.Add($"{g.Archives.Count} {(g.Archives.Count == 1 ? "archive" : "archives")}{(g.NeedsKey ? ", some of them encrypted" : "")}"); break;
                case Kind.UnityWeb: Sure($"{N(g.Archives[0])} is a Unity web package"); l.Add(g.Archives[1].Length > 0 ? $"{N(g.Archives[1])} holds the code as WebAssembly" : "The code (.wasm) isn't beside it"); break;
                case Kind.OldUnreal: Sure($"{N(g.Archives[0])} is an Unreal package, version {BitConverter.ToUInt16(Bin.Head(g.Archives[0], 6), 4)}"); if (g.Archives.Count > 1) l.Add($"{g.Archives.Count} packages"); break;
                case Kind.Godot: Sure($"{N(g.Data)} holds a Godot pack{(g.Version.Length > 0 ? $", made with {g.Version}" : "")}{(g.NeedsKey ? ", encrypted" : "")}"); break;
                case Kind.GameMaker: Sure($"{N(g.Data)} begins with GameMaker's FORM header"); break;
                case Kind.Electron: if (g.Archives.Count > 0) { var h = Bin.Head(g.Archives[0], 16); if (h.Length == 16 && BitConverter.ToUInt32(h) == 4) Sure($"{N(g.Archives[0])} is an Electron archive"); else Likely($"{N(g.Archives[0])} is there, but its header isn't the usual one"); } else Likely("resources/app holds a package.json"); Web(g, Sure, l); break;
                case Kind.NwJs: Likely("NW.js files are beside the exe"); Web(g, Sure, l); break;
                case Kind.RpgMakerWeb: Sure(g.Engine.EndsWith("MZ") ? "js/rmmz_core.js, the engine's own script, is there" : "js/rpg_core.js, the engine's own script, is there"); break;
                case Kind.RpgMakerXp: if (g.Archives.Count > 0 && Bin.Head(g.Archives[0], 6).Starts("RGSSAD")) Sure($"{N(g.Archives[0])} is an RPG Maker archive"); else Likely("RPG Maker's RGSS DLL is there"); break;
                case Kind.RenPy: if (g.Archives.Any(a => Bin.Head(a, 4).Starts("RPA-"))) Sure($"{N(g.Archives.First(a => Bin.Head(a, 4).Starts("RPA-")))} is a Ren'Py archive"); if (Directory.Exists(Path.Combine(g.Root, "renpy"))) Sure("The renpy folder holds the engine itself"); else if (!sure) Likely("There are Ren'Py scripts"); break;
                case Kind.Source: Sure($"{N(g.Archives[0])} is a Valve archive (VPK)"); if (g.Engine == "Source 2") l.Add("Its files are Source 2 resources"); break;
                case Kind.IdTech: Sure($"{N(g.Archives[0])} is an id Tech archive"); break;
                case Kind.Bethesda: Sure($"{N(g.Archives[0])} is a Bethesda archive ({(Bin.Head(g.Archives[0], 4).Starts("BTDX") ? "BA2" : "BSA")})"); if (g.Archives.Count > 1) l.Add($"{g.Archives.Count} archives"); break;
                case Kind.Roblox: Sure(Bin.Head(g.Archives[0], 8).Starts("<roblox!") ? $"{N(g.Archives[0])} is a Roblox file, binary form" : $"{N(g.Archives[0])} is a Roblox file, XML form"); break;
                case Kind.Flash: Sure($"{N(g.Archives[0])} is a Flash movie, version {Bin.Head(g.Archives[0], 4)[3]}"); break;
                case Kind.HashLink: if (g.Archives[0].Length > 0) Sure($"{N(g.Archives[0])} is HashLink bytecode, version {Bin.Head(g.Archives[0], 4)[3]}"); if (g.Archives.Count > 1) Sure($"{N(g.Archives[1])} is a Heaps archive"); break;
                case Kind.Defold: Sure($"game.arci is a Defold archive, version {Defold.Version(Path.Combine(Path.GetDirectoryName(g.Data)!, "game.arci"))}"); break;
                case Kind.Kirikiri: Sure($"{N(g.Archives[0])} is a Kirikiri archive"); if (g.Archives.Count > 1) l.Add($"{g.Archives.Count} archives"); break;
                case Kind.Clickteam: Sure($"{N(g.Data)} holds a Clickteam game"); break;
                case Kind.Solar2D: Sure($"{N(g.Data)} is a Solar2D script archive"); break;
                case Kind.RpgMaker2000: Sure("RPG_RT.ldb is an RPG Maker database"); l.Add(g.Engine.EndsWith("2003") ? "It has the lists for side-view battles, which only the 2003 version writes" : "It has none of the lists that the 2003 version adds"); break;
                case Kind.Scratch: Likely($"{N(g.Data)} is a Scratch 3 project"); break;
                case Kind.Loose: Likely(g.Engine.Contains("OpenFL") ? "Lime, the base of OpenFL, is beside the exe" : "The files of this engine are beside the exe"); break;
                case Kind.Love: if (Directory.Exists(g.Data)) { Sure("main.lua lies in the app's assets"); break; } Likely(Path.GetExtension(g.Data) == ".love" ? $"{N(g.Data)} is a LÖVE package" : "love.dll is beside the exe"); break;
                case Kind.DotNet: Sure($"{N(g.Data)} is a .NET program"); if (g.Bundle > 0) l.Add("Its DLLs are packed inside the exe"); if (g.Engine.StartsWith("XNA")) l.Add("Its content is in .xnb files"); else if (g.Engine.Contains('(')) l.Add($"The {g.Engine.Split(' ')[0]} library is there"); break;
                case Kind.Java: Sure($"{N(g.Data)} is a Java archive"); JavaEngine(g, l); break;
                case Kind.PyInstaller: Sure($"{N(g.Data)} ends with PyInstaller's marker"); break;
                case Kind.Native when g.Engine == "Roblox": Sure($"{N(g.Exe)} is Roblox's own program. The games in it live on Roblox's servers, not in its folder"); break;
                case Kind.Native:
                    if (g.Engine.StartsWith("Cocos2d")) Likely("The Cocos2d-x DLL is beside the exe"); else if (g.Engine.StartsWith("Unity")) Likely("UnityPlayer.dll is there, but the data folder isn't");
                    else if (g.Exe != null && ProgramFacts.EngineInside(g.Exe) is { } e) { g.Engine = e.engine; Likely($"The exe contains the text \"{e.mark}\""); }
                    else l.Add("No known engine's files or texts were found");
                    break;
                case Kind.Unknown when l.Count > 0: likely = true; break;
                default: l.Add("The package holds no engine this program knows"); break;
            }
        }
        catch (Exception e) { l.Add("A check couldn't be finished: " + e.Message); }
        g.Confidence = sure ? "sure" : likely ? "likely" : "unsure";
    }

    static bool UnrealArchive(string f)
    {
        if (f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase)) return Bin.Head(f, 16).Starts("-==--==--==--==-");
        using var s = Bin.Open(f); int n = (int)Math.Min(s.Length, 512); s.Position = s.Length - n; var b = s.Bytes(n); return b.AsSpan().IndexOf(new byte[] { 0xE1, 0x12, 0x6F, 0x5A }) >= 0;
    }

    static readonly (string rx, string name)[] WebEngines =
    [
        (@"(^|/)c3runtime\.js$|(^|/)c3main\.js$", "Construct 3"), (@"(^|/)c2runtime\.js$", "Construct 2"), (@"(^|/)runtimegame\.js$|(^|/)gd\.js$", "GDevelop"), (@"(^|/)phaser[^/]*\.js$", "Phaser"), (@"(^|/)cocos-js/|(^|/)cocos2d-js[^/]*\.js$", "Cocos Creator"), (@"(^|/)playcanvas[^/]*\.js$|(^|/)__game-scripts\.js$", "PlayCanvas"), (@"(^|/)babylon[^/]*\.js$", "Babylon.js"),
        (@"(^|/)tyrano/", "TyranoScript"), (@"(^|/)[^/]+\.framework\.js(\.|$)", "Unity for the web"), (@"(^|/)ct\.js$", "ct.js"), (@"(^|/)melonjs[^/]*\.js$", "melonJS"), (@"(^|/)pixi[^/]*\.js$", "PixiJS"), (@"(^|/)three(\.module)?(\.min)?\.js$", "Three.js"), (@"(^|/)createjs[^/]*\.js$", "CreateJS"), (@"(^|/)kaboom[^/]*\.js$|(^|/)kaplay[^/]*\.js$", "Kaplay"),
    ];
    static void Web(Game g, Action<string> sure, List<string> l)
    {
        var names = g.Archives.Count > 0 ? Packs.AsarNames(g.Archives[0]) : Directory.Exists(g.Data) ? Directory.EnumerateFiles(g.Data, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6 }).Take(50_000).Select(f => Path.GetRelativePath(g.Data, f).Replace('\\', '/')) : Packs.ZipNames(g.Data!);
        var all = names.Where(n => !n.Contains("node_modules/")).ToList();
        foreach (var (rx, name) in WebEngines) if (all.FirstOrDefault(n => Regex.IsMatch(n, rx, RegexOptions.IgnoreCase)) is { } hit) { l.Add($"{hit} belongs to {name}"); if (!g.Engine.Contains('(')) g.Engine = $"{name} ({g.Engine})"; break; }
    }
    static void JavaEngine(Game g, List<string> l)
    {
        var n = Packs.ZipNames(g.Data!).ToList(); foreach (var (dir, name) in new[] { ("com/badlogic/gdx/", "LibGDX"), ("com/jme3/", "jMonkeyEngine"), ("net/minecraft/", "Minecraft"), ("org/newdawn/slick/", "Slick2D"), ("com/almasb/fxgl/", "FXGL"), ("org/lwjgl/", "LWJGL"), ("processing/core/", "Processing") })
            if (n.Any(x => x.StartsWith(dir))) { g.Engine = $"{name} (Java)"; l.Add($"The jar holds {dir.TrimEnd('/')}"); return; }
    }
}
