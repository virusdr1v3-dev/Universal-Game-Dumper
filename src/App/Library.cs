using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GameDumper.App;

/// Installed games, from the lists that Steam, Epic, GOG, itch and the Xbox app keep.
static class Library
{
    public static List<(string name, string path)> Installed()
    {
        var l = new List<(string, string)>();
        void Try(Action a) { try { a(); } catch { } }
        Try(() =>
        {
            var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string; if (steam == null) return;
            var vdf = File.ReadAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"));
            foreach (var root in Regex.Matches(vdf, "\"path\"\\s+\"(.+?)\"").Select(m => m.Groups[1].Value.Replace(@"\\", @"\")).Append(steam.Replace('/', '\\')).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var apps = Path.Combine(root, "steamapps"); if (!Directory.Exists(apps)) continue;
                foreach (var f in Directory.GetFiles(apps, "appmanifest_*.acf")) Try(() =>
                {
                    var t = File.ReadAllText(f); string V(string k) => Regex.Match(t, $"\"{k}\"\\s+\"(.*?)\"").Groups[1].Value;
                    var dir = Path.Combine(apps, "common", V("installdir")); if (V("appid") != "228980" && Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any()) l.Add((V("name"), dir));
                });
            }
        });
        Try(() =>
        {
            foreach (var f in Directory.GetFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests"), "*.item")) Try(() =>
            {
                using var d = JsonDocument.Parse(File.ReadAllText(f)); var r = d.RootElement; var dir = r.GetProperty("InstallLocation").GetString()!; if (Directory.Exists(dir)) l.Add((r.GetProperty("DisplayName").GetString()!, Path.GetFullPath(dir)));
            });
        });
        Try(() =>
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games"); if (k == null) return;
            foreach (var n in k.GetSubKeyNames()) Try(() => { using var g = k.OpenSubKey(n)!; if (g.GetValue("path") is string p && Directory.Exists(p)) l.Add((g.GetValue("gameName") as string ?? Path.GetFileName(p), p)); });
        });
        Try(() => { var itch = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"itch\apps"); if (Directory.Exists(itch)) foreach (var d in Directory.GetDirectories(itch)) if (!Path.GetFileName(d).StartsWith('.')) l.Add((Path.GetFileName(d), d)); });
        foreach (var dr in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed)) Try(() => { var x = Path.Combine(dr.Name, "XboxGames"); if (Directory.Exists(x)) foreach (var d in Directory.GetDirectories(x)) if (Directory.Exists(Path.Combine(d, "Content")) && Path.GetFileName(d) != "GameSave") l.Add((Path.GetFileName(d), Path.Combine(d, "Content"))); });
        return l.DistinctBy(x => x.Item2.TrimEnd('\\').ToLowerInvariant()).OrderBy(x => x.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string? IconOf(string? exe)
    {
        if (exe == null) return null;
        try { using var i = Icon.ExtractIcon(exe, 0, 48) ?? Icon.ExtractAssociatedIcon(exe); if (i == null) return null; using var b = i.ToBitmap(); using var m = new MemoryStream(); b.Save(m, System.Drawing.Imaging.ImageFormat.Png); return "data:image/png;base64," + Convert.ToBase64String(m.ToArray()); } catch { return null; }
    }
}
