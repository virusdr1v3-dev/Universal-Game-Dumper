using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GameDumper.Setup;

/// A program that Game Dumper uses. Found on this PC, or fetched from its maker.
sealed class Extra
{
    public string Id, Name, What, Url, Sha; public long Size, Disk; public bool Needed;
    /// Where it is on this PC, or null.
    public string Found;
    public bool IsPack => Sha != null;

    public static Extra[] All() =>
    [
        new() { Id = "dotnet", Name = ".NET 10", What = "Game Dumper can't start without it", Needed = true, Size = 60_000_000, Disk = 230_000_000, Url = "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe" },
        new() { Id = "webview", Name = "WebView2", What = "Draws Game Dumper's window", Needed = true, Size = 2_000_000, Disk = 600_000_000, Url = "https://go.microsoft.com/fwlink/p/?LinkId=2124703" },
        new() { Id = "java", Name = "Java 25", What = "Java, Android and Flash code, compiled Lua, and Ghidra", Size = 141_295_462, Disk = 303_000_000, Sha = "849d380ab0a64d9098e7d3a2de28beb73841c3b255c8284f019ccd8748c5eb5b", Url = "https://github.com/adoptium/temurin25-binaries/releases/download/jdk-25.0.5.1%2B2/OpenJDK25U-jdk_x64_windows_hotspot_25.0.5.1_2.zip" },
        new() { Id = "ghidra", Name = "Ghidra 12.1", What = "Turns machine code into readable C", Size = 569_445_154, Disk = 906_000_000, Sha = "93a5d11a9ad510622acaaf908c556a7b9b764d338e78a7567f3689bf5081fd54", Url = "https://github.com/NationalSecurityAgency/ghidra/releases/download/Ghidra_12.1.3_build/ghidra_12.1.3_PUBLIC_20260817.zip" },
        new() { Id = "python", Name = "Python 3.13", What = "Compiled Ren'Py scripts", Size = 10_927_990, Disk = 25_000_000, Sha = "1ec066fb61ba5e8c73e29e048cd07c26850f74585e3a116005135b31b8004890", Url = "https://www.python.org/ftp/python/3.13.11/python-3.13.11-embed-amd64.zip" },
    ];
    public const string IdaPage = "https://hex-rays.com/ida-free";

    /// Looks for it on this PC. What an earlier setup put into the program's own folder counts too.
    public string Find(string dir)
    {
        try { return Found = Id switch { "dotnet" => DotNet(), "webview" => WebView(), "java" => Java(Own(dir)), "ghidra" => Ghidra(Own(dir)), _ => Python(Own(dir)) }; } catch { return Found = null; }
    }

    string Own(string dir) => Path.Combine(Installer.ExtrasIn(dir), Id);

    static string DotNet()
    {
        string root; using (var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64")) root = k?.GetValue("InstallLocation") as string;
        root ??= Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
        return Folders(Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App"), "10.*").FirstOrDefault(d => File.Exists(Path.Combine(d, "System.Windows.Forms.dll")));
    }
    static string WebView()
    {
        const string id = @"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
            using (var k = RegistryKey.OpenBaseKey(hive, view).OpenSubKey(@"SOFTWARE\" + id)) if (k?.GetValue("pv") is string v && v.Length > 0 && v != "0.0.0.0") return v;
        return null;
    }
    /// Ghidra needs a Java with a compiler, version 21 or later, so an older one doesn't count.
    static string Java(string own)
    {
        var all = new List<string> { own, Environment.GetEnvironmentVariable("JAVA_HOME") };
        all.AddRange(OnPath("java.exe").Select(p => Path.GetDirectoryName(Path.GetDirectoryName(p))));
        foreach (var root in new[] { Environment.GetEnvironmentVariable("ProgramW6432"), Path.Combine(Local, "Programs") }) foreach (var v in new[] { "Eclipse Adoptium", "Java", "Microsoft", "Zulu", "BellSoft", "Amazon Corretto" }) all.AddRange(Folders(Path.Combine(root ?? "", v), "*"));
        return all.FirstOrDefault(h => !string.IsNullOrEmpty(h) && File.Exists(Path.Combine(h, "bin", "javac.exe")) && File.Exists(Path.Combine(h, "bin", "java.exe")) && JavaVersion(h) >= 21);
    }
    static int JavaVersion(string home) { var f = Path.Combine(home, "release"); return File.Exists(f) && Regex.Match(File.ReadAllText(f), "JAVA_VERSION=\"(\\d+)") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0; }

    static string Ghidra(string own)
    {
        bool Ok(string d) => !string.IsNullOrEmpty(d) && File.Exists(Path.Combine(d, "support", "analyzeHeadless.bat"));
        foreach (var d in new[] { own, Environment.GetEnvironmentVariable("GHIDRA_INSTALL_DIR") }) if (Ok(d)) return d;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); var roots = new List<string> { home, Path.Combine(home, "Downloads"), Path.Combine(home, "Desktop"), Path.Combine(home, "Documents"), Path.Combine(home, "tools"), Environment.GetEnvironmentVariable("ProgramW6432") };
        foreach (var d in DriveInfo.GetDrives()) try { if (d.IsReady && d.DriveType == DriveType.Fixed) { roots.Add(d.Name); roots.Add(Path.Combine(d.Name, "Program Files")); roots.Add(Path.Combine(d.Name, "tools")); } } catch { }
        return roots.Where(r => r != null).Distinct().SelectMany(r => Folders(r, "ghidra*")).SelectMany(d => new[] { d }.Concat(Folders(d, "ghidra*"))).Where(Ok)
            .OrderByDescending(d => Version.TryParse(Regex.Match(Path.GetFileName(d), @"\d+(\.\d+)+").Value, out var v) ? v : new Version(0, 0)).FirstOrDefault();
    }
    static string Python(string dir)
    {
        var own = Path.Combine(dir, "python.exe"); if (File.Exists(own)) return own;
        if (OnPath("python.exe").FirstOrDefault(p => PyVersion(p) == 3) is { } a) return a;
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine }) using (var k = hive.OpenSubKey(@"SOFTWARE\Python\PythonCore")) if (k != null)
            foreach (var n in k.GetSubKeyNames().Where(n => n.StartsWith("3.")).OrderByDescending(n => n)) using (var i = k.OpenSubKey(n + @"\InstallPath")) if (i?.GetValue(null) is string p && File.Exists(Path.Combine(p, "python.exe"))) return Path.Combine(p, "python.exe");
        return Folders(Path.Combine(Local, "Programs", "Python"), "Python3*").Select(d => Path.Combine(d, "python.exe")).FirstOrDefault(File.Exists);
    }
    static int PyVersion(string exe) { try { return FileVersionInfo.GetVersionInfo(exe).FileMajorPart; } catch { return 0; } }

    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    // The python.exe and java.exe in WindowsApps only open the Store.
    static IEnumerable<string> OnPath(string exe) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Select(p => p.Trim().Trim('"')).Where(p => p.Length > 3 && p.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) < 0 && p.IndexOfAny(Path.GetInvalidPathChars()) < 0).Select(p => Path.Combine(p, exe)).Where(File.Exists);
    static IEnumerable<string> Folders(string d, string like) { try { return Path.IsPathRooted(d) && Directory.Exists(d) ? Directory.GetDirectories(d, like).OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase) : []; } catch { return []; } }
}
