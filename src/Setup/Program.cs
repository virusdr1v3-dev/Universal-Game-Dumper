using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;

namespace GameDumper.Setup;

/// Without arguments a window opens. For scripts:
///   "Game Dumper Setup.exe" --silent [--dir D] [--dumps D] [--extras all|none|java,ghidra,python] [--desktop]
///   Uninstall.exe --silent [--settings]
/// The log is written to %TEMP%\Game Dumper Setup.log; the exit code is 0 when everything worked.
static class Program
{
    [STAThread]
    static int Main(string[] a)
    {
        string After(string k) { int i = Array.IndexOf(a, k); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; } bool Has(string k) => a.Contains(k);
        if (!Environment.Is64BitOperatingSystem || Environment.OSVersion.Version.Major < 10) { if (!Has("--silent")) MessageBox.Show("Game Dumper needs 64-bit Windows 10 or 11.", "Game Dumper Setup"); return 3; }
        if (Installer.HasApp) return Has("--silent") ? Silent(After("--dir"), After("--dumps"), After("--extras") ?? "all", Has("--desktop")) : Open(() => new SetupWindow());

        // The uninstaller can't delete itself while it runs, so a copy in the temp folder does the work.
        var me = Assembly.GetExecutingAssembly().Location;
        if (After("--remove") is not { } dir)
        {
            var box = Path.Combine(Path.GetTempPath(), "GameDumperRemove-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(box); var copy = Path.Combine(box, "Uninstall.exe"); File.Copy(me, copy);
            Process.Start(new ProcessStartInfo(copy, $"--remove \"{Path.GetDirectoryName(me)}\" --wait {Process.GetCurrentProcess().Id} {string.Join(" ", a.Where(x => x is "--silent" or "--settings"))}") { UseShellExecute = false, WorkingDirectory = box }); return 0;
        }
        if (int.TryParse(After("--wait"), out var id)) try { Process.GetProcessById(id).WaitForExit(10000); } catch { }
        try { return Has("--silent") ? Logged(log => { var left = Installer.Remove(dir, Has("--settings"), _ => { }); foreach (var l in left) log("still there: " + l); log(left.Count == 0 ? "removed " + dir : "not everything could be removed"); return left.Count == 0 ? 0 : 2; }) : Open(() => new RemoveWindow(dir)); }
        finally { var box = Path.GetDirectoryName(me); if (Path.GetFileName(box).StartsWith("GameDumperRemove-")) Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c for /l %i in (1,1,30) do @(ping -n 2 127.0.0.1 >nul & rmdir /s /q \"{box}\" 2>nul & if not exist \"{box}\" exit)") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() }); }
    }

    static int Open(Func<Window> make) { var app = new Application(); app.DispatcherUnhandledException += (_, e) => { e.Handled = true; MessageBox.Show(e.Exception.Message, "Game Dumper Setup"); }; return app.Run(make()); }

    static int Silent(string dir, string dumps, string extras, bool desktop) => Logged(log =>
    {
        dir = Installer.Target(dir ?? Installer.DefaultDir()); dumps = Installer.Clean(dumps ?? Installer.DefaultDumps()); Installer.Check(dir); Installer.Check(dumps);
        Installer.PutApp(dir, dumps, _ => { }); log($"Game Dumper {Installer.Version} is in {dir}, dumps go to {dumps}"); int bad = 0; var all = Extra.All(); var pick = extras.Split(',');
        foreach (var x in all)
        {
            if (x.Find(dir) != null) { log($"{x.Name}: already here ({x.Found})"); continue; } if (extras != "all" && !pick.Contains(x.Id)) { log($"{x.Name}: not wanted"); continue; }
            var t = Stopwatch.StartNew(); try { Installer.PutExtra(x, dir, (_, _) => { }, CancellationToken.None).GetAwaiter().GetResult(); log($"{x.Name}: installed in {t.Elapsed.TotalSeconds:0} s ({x.Found})"); } catch (Exception e) { bad++; log($"{x.Name}: failed. {Installer.Words(e)}"); }
        }
        Installer.Point(dir, all); if (desktop) Shell.MakeLink(Installer.DesktopLink, Path.Combine(dir, Installer.Exe), "Takes games apart into files you can read"); return bad == 0 ? 0 : 2;
    });
    static int Logged(Func<Action<string>, int> work)
    {
        var lines = new List<string>(); void Log(string s) { lines.Add($"{DateTime.Now:HH:mm:ss} {s}"); try { File.WriteAllLines(Path.Combine(Path.GetTempPath(), "Game Dumper Setup.log"), lines); } catch { } }
        try { return work(Log); } catch (Exception e) { Log(e is Problem ? e.Message : e.ToString()); return 1; }
    }
}
