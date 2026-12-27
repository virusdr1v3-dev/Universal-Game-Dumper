using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;

namespace GameDumper;

public sealed record Fact(string Name, string Value);
public sealed record Part(string Name, string Kind, string File);

/// Facts about the main program, read from the file itself.
public static class ProgramFacts
{
    public static List<Fact> Read(string path)
    {
        var l = new List<Fact>(); void Add(string n, string? v) { if (!string.IsNullOrWhiteSpace(v)) l.Add(new(n, v)); }
        Add("File", Path.GetFileName(path)); Add("Size", $"{new FileInfo(path).Length / 1048576.0:0.0} MB");
        var h = Bin.Head(path, 64);
        try
        {
            if (h.Starts("MZ")) Pe(path, Add);
            else if (h.Length > 20 && h[0] == 0x7F && h[1] == 'E' && h[2] == 'L' && h[3] == 'F') Elf(path, Add);
            else if (h.Length > 8 && BitConverter.ToUInt32(h) is 0xFEEDFACF or 0xFEEDFACE or 0xCFFAEDFE or 0xBEBAFECA) MachO(path, Add);
            else Add("Format", "Not a program this can read");
        }
        catch (Exception e) { Add("Format", "Damaged or changed: " + e.Message); }
        return l;
    }

    static void Pe(string path, Action<string, string?> add)
    {
        using var f = Bin.Open(path); using var pe = new PEReader(f); var h = pe.PEHeaders; var o = h.PEHeader ?? throw new BadImageFormatException("no program header");
        add("Format", "Windows program (PE)");
        add("Processor", h.CoffHeader.Machine switch { Machine.Amd64 => "x64, 64-bit", Machine.I386 => pe.HasMetadata && (h.CorHeader!.Flags & CorFlags.Requires32Bit) == 0 ? "any (.NET)" : "x86, 32-bit", Machine.Arm64 => "ARM64, 64-bit", var m => m.ToString() });
        var names = h.SectionHeaders.Select(s => s.Name).ToList();
        string made = pe.HasMetadata ? ".NET, runtime " + pe.GetMetadataReaderVersion() : o.MajorLinkerVersion switch { 14 => $"Microsoft Visual C++ (linker 14.{o.MinorLinkerVersion}, 2015 or later)", >= 6 and < 14 => $"Microsoft Visual C++ (linker {o.MajorLinkerVersion}.{o.MinorLinkerVersion})", 2 => "GCC or Clang (MinGW)", _ => $"linker {o.MajorLinkerVersion}.{o.MinorLinkerVersion}" };
        if (names.Contains(".managed") || names.Contains("hydrated")) made = ".NET Native AOT"; else if (names.Contains(".itext") && names.Contains(".didata")) made = "Delphi or C++Builder";
        add("Made with", made);
        long end = h.SectionHeaders.Max(s => (long)s.PointerToRawData + s.SizeOfRawData); var cert = o.CertificateTableDirectory; if (cert.Size > 0) { try { add("Signed by", Regex.Match(System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path).Subject, "CN=\"?([^\",]+)").Groups[1].Value); } catch { add("Signed by", "a signature that can't be read"); } end = Math.Max(end, cert.RelativeVirtualAddress + cert.Size); }
        if (f.Length - end > 4096) { f.Position = end; var head = f.Bytes(4); add("Data after the program", $"{(f.Length - end) / 1048576.0:0.0} MB" + (head.Starts("PK") ? ", a zip" : "")); }
        foreach (var d in pe.ReadDebugDirectory()) if (d.Type == DebugDirectoryEntryType.CodeView) { try { var p = pe.ReadCodeViewDebugDirectoryData(d).Path; var beside = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileName(p.Replace('\\', '/'))); add("Debug symbols", Path.GetFileName(p.Replace('\\', '/')) + (File.Exists(beside) ? ", present beside the program" : ", not shipped")); } catch { } break; }
        var on = new List<string>(); if ((o.DllCharacteristics & DllCharacteristics.DynamicBase) != 0) on.Add("ASLR"); if ((o.DllCharacteristics & DllCharacteristics.NxCompatible) != 0) on.Add("DEP"); if (((int)o.DllCharacteristics & 0x4000) != 0) on.Add("CFG"); add("Windows protections", on.Count > 0 ? string.Join(", ", on) : "none");
        // Packed or encrypted code looks random: close to 8 bits per byte.
        if (Code(f, h) is { } c) add("Code section", $"{c.name}, {c.size / 1048576.0:0.0} MB, {(c.bits > 7.2 ? $"looks packed or encrypted ({c.bits:0.0} of 8 bits)" : $"not packed ({c.bits:0.0} of 8 bits)")}");
        add("Protection", Native.Protection(path));
    }
    static string GetMetadataReaderVersion(this PEReader pe) { try { unsafe { var m = pe.GetMetadata(); return new System.Reflection.Metadata.MetadataReader(m.Pointer, m.Length).MetadataVersion; } } catch { return "unknown"; } }

    /// The main code section. A protected program may not mark it as code, so its usual name counts too.
    static (string name, long size, double bits)? Code(Stream f, PEHeaders h)
    {
        var c = h.SectionHeaders.Where(s => s.SizeOfRawData > 0 && (s.Name == ".text" || (s.SectionCharacteristics & (SectionCharacteristics.MemExecute | SectionCharacteristics.ContainsCode)) != 0)).OrderByDescending(s => s.Name == ".text").ThenByDescending(s => s.SizeOfRawData).FirstOrDefault(); return c.SizeOfRawData > 0 ? (c.Name, c.SizeOfRawData, Entropy(f, c.PointerToRawData, c.SizeOfRawData)) : null;
    }
    /// True when the program's machine code is stored encrypted, so that there is nothing to read in the file.
    public static bool Encrypted(string? exe) { if (exe == null) return false; try { using var f = Bin.Open(exe); using var pe = new PEReader(f); return !pe.HasMetadata && Code(f, pe.PEHeaders) is { size: > 1 << 16, bits: > 7.8 }; } catch { return false; } }

    static double Entropy(Stream f, long at, long size)
    {
        var n = new long[256]; long all = 0; var b = new byte[1 << 16]; long step = Math.Max(1 << 16, size / 64);
        for (long o = 0; o < size; o += step) { f.Position = at + o; int r = f.Read(b, 0, (int)Math.Min(b.Length, size - o)); for (int i = 0; i < r; i++) n[b[i]]++; all += r; }
        double e = 0; foreach (var c in n) if (c > 0) { double p = (double)c / all; e -= p * Math.Log2(p); } return e;
    }

    static void Elf(string path, Action<string, string?> add)
    {
        using var e = ELFSharp.ELF.ELFReader.Load(path); add("Format", "Linux or Android program (ELF)"); add("Processor", $"{e.Machine}, {(e.Class == ELFSharp.ELF.Class.Bit64 ? "64" : "32")}-bit");
        if (e.TryGetSection(".comment", out var c)) add("Made with", Encoding.ASCII.GetString(c.GetContents()).Trim('\0').Split('\0')[0]);
        add("Function names", e.Sections.Any(s => s.Name == ".symtab") ? "kept in the file" : "removed, except those it offers to others"); if (e.Sections.Any(s => s.Name.StartsWith(".debug_info"))) add("Debug symbols", "inside the file");
    }
    static void MachO(string path, Action<string, string?> add)
    {
        add("Format", "macOS or iOS program (Mach-O)"); foreach (var m in ELFSharp.MachO.MachOReader.LoadFat(File.OpenRead(path), true)) add("Processor", m.Machine.ToString());
    }

    static readonly (string rx, string name, string kind)[] Known =
    [
        (@"^steam_api(64)?\.dll|^libsteam_api|^steamworks", "Steamworks", "store"), (@"^EOSSDK", "Epic Online Services", "store"), (@"^galaxy(64)?\.dll", "GOG Galaxy", "store"), (@"^(discord.*rpc|discord_game_sdk|discord_partner)", "Discord", "store"),
        (@"^easyanticheat|^EOSAntiCheat|^start_protected_game", "Easy Anti-Cheat", "anti-cheat"), (@"^BE(Service|Client|Launcher)|^battleye", "BattlEye", "anti-cheat"), (@"^(vgk|vanguard)", "Vanguard", "anti-cheat"), (@"^(xigncode|x3\.xem)", "XIGNCODE3", "anti-cheat"), (@"^GameGuard|^npgg", "GameGuard", "anti-cheat"), (@"^ACE-|^anticheatexpert", "Anti-Cheat Expert", "anti-cheat"), (@"^steamclient_loader|^denuvo", "Denuvo", "protection"),
        (@"^fmod(studio|ex|L|64)?.*\.dll|^libfmod", "FMOD", "sound"), (@"^AkSoundEngine|^wwise|\.bnk$", "Wwise", "sound"), (@"^(openal32|soft_oal|libopenal)", "OpenAL", "sound"), (@"^(cri_ware|cri_).*\.dll|\.(acb|awb)$", "CRIWARE", "sound"), (@"^bass\.dll", "BASS", "sound"),
        (@"^(physx|PhysX3)", "PhysX", "physics"), (@"^(bullet|libbullet)", "Bullet", "physics"), (@"^(hk|havok)", "Havok", "physics"), (@"^(box2d|libbox2d)", "Box2D", "physics"),
        (@"^(bink2?w(32|64)|binkw)", "Bink Video", "video"), (@"^(nvngx_dlss|sl\.dlss)", "NVIDIA DLSS", "graphics"), (@"^(ffx_|amd_fidelityfx)", "AMD FSR", "graphics"), (@"^libxess", "Intel XeSS", "graphics"), (@"^(D3D12Core)", "Direct3D 12", "graphics"), (@"^vulkan-1", "Vulkan", "graphics"), (@"^(glew32|glfw3|libglfw)", "OpenGL", "graphics"),
        (@"^(SDL2|SDL3|libSDL2)", "SDL", "base"), (@"^(lua5\d|lua51|luajit|liblua)", "Lua", "scripts"), (@"^python3?\d+\.dll", "Python", "scripts"), (@"^(v8|libnode|node)\.dll", "JavaScript (V8)", "scripts"), (@"^libcef", "Chromium (CEF)", "interface"), (@"^WebView2Loader", "Edge WebView2", "interface"), (@"^(Coherent|cohtml)", "Coherent UI", "interface"), (@"^(scaleform|GFx)", "Scaleform", "interface"), (@"^Qt[56]Core", "Qt", "interface"),
        (@"^(Photon|Fusion\.Runtime|Quantum\.)", "Photon", "network"), (@"^Mirror\.dll", "Mirror", "network"), (@"^FishNet", "FishNet", "network"), (@"^(sentry|crashpad)", "Sentry crash reports", "reports"), (@"^Firebase", "Firebase", "reports"), (@"^sqlite3", "SQLite", "data"),
        (@"^0Harmony|^BepInEx\.", "BepInEx (a mod loader)", "mods"), (@"^MelonLoader", "MelonLoader (a mod loader)", "mods"), (@"^Geode\.dll", "Geode (a mod loader)", "mods"), (@"^UE4SS", "UE4SS (a mod loader)", "mods"),
    ];
    static readonly (Regex rx, string name, string kind)[] KnownRx = Known.Select(k => (new Regex(k.rx, RegexOptions.IgnoreCase | RegexOptions.Compiled), k.name, k.kind)).ToArray();

    /// Other people's technology the game is built with, told by its files.
    public static List<Part> Parts(string root)
    {
        var l = new Dictionary<string, Part>(); int n = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 8 }))
            {
                if (++n > 150_000) break; var name = Path.GetFileName(f);
                if (!(name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".so") || name.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".acb", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".awb", StringComparison.OrdinalIgnoreCase))) continue;
                foreach (var (rx, nm, kind) in KnownRx) if (!l.ContainsKey(nm) && rx.IsMatch(name)) l[nm] = new(nm, kind, Path.GetRelativePath(root, f));
            }
        }
        catch { }
        return l.Values.OrderBy(p => p.Kind).ThenBy(p => p.Name).ToList();
    }

    // Texts that only the engine itself would contain. A word that a game could use in its story is not enough.
    static readonly (string text, string engine)[] Marks =
    [
        ("cocos2d::", "Cocos2d-x"), ("cocos2d-x-", "Cocos2d-x"), ("@cocos2d@@", "Cocos2d-x"), ("CryEngine/", "CryEngine"), ("CrySystem.dll", "CryEngine"), ("UnigineEngine", "Unigine"), ("Torque Game Engine", "Torque"), ("Ogre::Root", "OGRE"), ("Irrlicht Engine", "Irrlicht"),
        ("RenderWare Graphics", "RenderWare"), ("RwEngineInit", "RenderWare"), ("panda3d.core", "Panda3D"), ("raylib.com", "raylib"), ("INFO: Initializing raylib", "raylib"), ("Initializing raylib", "raylib"), ("dmengine", "Defold"), ("CoronaLabs", "Solar2D"), ("mmfs2.dll", "Clickteam Fusion"), ("bevy_app::", "Bevy (Rust)"), ("bevy_ecs::", "Bevy (Rust)"), ("ggez::", "ggez (Rust)"),
        ("Adventure Game Studio", "Adventure Game Studio"), ("hlboot.dat", "HashLink (Haxe)"), ("TVP(KIRIKIRI)", "Kirikiri"), ("Wolf RPG Editor", "Wolf RPG Editor"), ("NScripter", "NScripter"), ("Allegro 5", "Allegro"), ("rlgl: ", "raylib"), ("SFML/Graphics", "SFML"), ("sf::RenderWindow", "SFML"), ("Dear ImGui", "Own engine, with Dear ImGui"),
    ];
    /// For games without a known file layout: names of engines written inside the program.
    public static (string engine, string mark)? EngineInside(string exe)
    {
        try
        {
            using var f = Bin.Open(exe); var b = new byte[1 << 22]; int keep = 0, n; long seen = 0; var needles = Marks.Select(m => (Encoding.ASCII.GetBytes(m.text), m.engine, m.text)).ToArray(); int best = int.MaxValue;
            while ((n = f.Read(b, keep, b.Length - keep)) > 0 && seen < 160L << 20)
            {
                var s = b.AsSpan(0, keep + n); for (int i = 0; i < needles.Length && i < best; i++) if (s.IndexOf(needles[i].Item1) >= 0) { best = i; break; }
                int total = keep + n; keep = Math.Min(64, total); Buffer.BlockCopy(b, total - keep, b, 0, keep); seen += n;
            }
            return best == int.MaxValue ? null : (Marks[best].engine, Marks[best].text);
        }
        catch { return null; }
    }
}

/// Programs of other people that Game Dumper can work with, when they're installed.
public static class Tools
{
    static readonly Lazy<string?> _ghidra = new(FindGhidra), _java = new(FindJava), _python = new(FindPython);
    public static string? Ghidra => _ghidra.Value; public static string? Java => _java.Value; public static string? Python => _python.Value;
    public static string GhidraVersion { get { try { return File.ReadAllLines(Path.Combine(Ghidra!, "Ghidra", "application.properties")).First(l => l.StartsWith("application.version=")).Split('=')[1]; } catch { return ""; } } }
    /// Old Japanese and Western text, which .NET only knows after being told.
    public static readonly System.Text.Encoding Japanese = Old(932), Western = Old(1252);
    static System.Text.Encoding Old(int n) { System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance); return System.Text.Encoding.GetEncoding(n); }
    /// A tool that comes with this program.
    public static string Own(string folder, string file) => Path.Combine(AppContext.BaseDirectory, "tools", folder, file);
    static string Exe(string n) => OperatingSystem.IsWindows() ? n + ".exe" : n;

    /// Where the installer put a tool. It leaves an install.json in the program's folder.
    static string? Placed(string what)
    {
        foreach (var d in new[] { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "..") }) try { var f = Path.Combine(d, "install.json"); if (File.Exists(f)) return System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(f))?[what]?.GetValue<string>(); } catch { }
        return null;
    }
    static string? FindGhidra()
    {
        bool Ok(string? d) => d != null && File.Exists(Path.Combine(d, "support", OperatingSystem.IsWindows() ? "analyzeHeadless.bat" : "analyzeHeadless"));
        if (Placed("ghidra") is { } g && Ok(g)) return g;
        var env = Environment.GetEnvironmentVariable("GHIDRA_INSTALL_DIR"); if (Ok(env)) return env;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new List<string> { home, Path.Combine(home, "Downloads"), Path.Combine(home, "Desktop"), Path.Combine(home, "Documents"), Path.Combine(home, "tools"), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) };
        foreach (var d in DriveInfo.GetDrives()) try { if (d.IsReady && d.DriveType == DriveType.Fixed) { roots.Add(d.Name); roots.Add(Path.Combine(d.Name, "Program Files")); roots.Add(Path.Combine(d.Name, "tools")); } } catch { }
        var found = new List<string>();
        foreach (var r in roots.Distinct()) try { foreach (var d in Directory.EnumerateDirectories(r, "ghidra*")) { if (Ok(d)) found.Add(d); else foreach (var s in Directory.EnumerateDirectories(d, "ghidra*")) if (Ok(s)) found.Add(s); } } catch { }
        return found.OrderByDescending(d => Regex.Match(Path.GetFileName(d), @"\d+(\.\d+)+") is { Success: true } m && Version.TryParse(m.Value, out var v) ? v : new Version(0, 0)).FirstOrDefault();
    }
    static string? OnPath(string n) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(p => p.Length > 0 && !p.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)).Select(p => Path.Combine(p.Trim('"'), n)).FirstOrDefault(File.Exists);
    static string? FindJava()
    {
        if (Placed("java") is { } j && Path.Combine(j, "bin", Exe("java")) is var own && File.Exists(own)) return own;
        var h = Environment.GetEnvironmentVariable("JAVA_HOME"); if (h is { Length: > 0 } && File.Exists(Path.Combine(h, "bin", Exe("java")))) return Path.Combine(h, "bin", Exe("java"));
        if (OnPath(Exe("java")) is { } p) return p; var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var v in new[] { "Eclipse Adoptium", "Java", "Microsoft", "Zulu", "BellSoft" }) try { foreach (var d in Directory.EnumerateDirectories(Path.Combine(pf, v)).OrderDescending()) if (File.Exists(Path.Combine(d, "bin", Exe("java")))) return Path.Combine(d, "bin", Exe("java")); } catch { }
        return null;
    }
    static string? FindPython()
    {
        if (Placed("python") is { } own && File.Exists(own)) return own; if (OnPath(Exe("python")) is { } p) return p; if (OnPath(Exe("python3")) is { } q) return q;
        try { return Directory.EnumerateDirectories(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python"), "Python3*").OrderDescending().Select(d => Path.Combine(d, "python.exe")).FirstOrDefault(File.Exists); } catch { return null; }
    }

    /// Runs a program and hands every line to the caller. Returns the exit code.
    public static int Run(string exe, IEnumerable<string> args, Action<string> line, string? dir = null, IDictionary<string, string>? env = null)
    {
        var i = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = dir ?? "" };
        foreach (var a in args) i.ArgumentList.Add(a); if (env != null) foreach (var (k, v) in env) i.Environment[k] = v;
        using var p = System.Diagnostics.Process.Start(i)!; p.StandardInput.Close(); var gate = new object();
        void On(object _, System.Diagnostics.DataReceivedEventArgs e) { if (e.Data != null) lock (gate) line(e.Data); }
        p.OutputDataReceived += On; p.ErrorDataReceived += On; p.BeginOutputReadLine(); p.BeginErrorReadLine(); p.WaitForExit(); return p.ExitCode;
    }
}
