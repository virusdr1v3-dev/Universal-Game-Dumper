using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace GameDumper.Setup;

/// Something the person can do something about, in words they can read.
sealed class Problem : Exception { public Problem(string m) : base(m) { } }

/// What was put where. Game Dumper reads the paths, the uninstaller the rest.
sealed class Record
{
    public string version { get; set; } public string dumps { get; set; } public string ghidra { get; set; } public string java { get; set; } public string python { get; set; }
    public List<string> extras { get; set; } = []; public List<string> files { get; set; } = [];
    public const string Name = "install.json";
    public static Record Read(string dir) { try { return new JavaScriptSerializer { MaxJsonLength = 1 << 26 }.Deserialize<Record>(File.ReadAllText(Path.Combine(dir, Name))); } catch { return null; } }
    public void Write(string dir) => File.WriteAllText(Path.Combine(dir, Name), new JavaScriptSerializer { MaxJsonLength = 1 << 26 }.Serialize(this));
}

static class Installer
{
    public const string Exe = "Game Dumper.exe", Remover = "Uninstall.exe", RegKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\GameDumper";
    static readonly Assembly Me = typeof(Installer).Assembly;
    public static readonly string Version = Me.GetName().Version.ToString(3);
    public static bool HasApp => Me.GetManifestResourceInfo("app.zip") != null;
    static string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
    /// Game Dumper's own settings. The variable is there so that a test leaves the real ones alone.
    public static readonly string Home = Environment.GetEnvironmentVariable("GAMEDUMPER_HOME") ?? Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "GameDumper");
    public static readonly string StartLink = Path.Combine(Folder(Environment.SpecialFolder.Programs), "Game Dumper.lnk"), DesktopLink = Path.Combine(Folder(Environment.SpecialFolder.DesktopDirectory), "Game Dumper.lnk");

    // ---- where things go
    /// The folder of an earlier installation, or null.
    public static string Earlier() { using var k = Registry.CurrentUser.OpenSubKey(RegKey); return k?.GetValue("InstallLocation") is string d && File.Exists(Path.Combine(d, Exe)) ? d : null; }
    public static string EarlierVersion(string dir) => Record.Read(dir)?.version ?? "";
    public static string DefaultDir() => Earlier() ?? Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Programs", "Game Dumper");
    public static string DefaultDumps()
    {
        try { if (Settings().TryGetValue("Out", out var o) && o is string s && s.Length > 0) return s; } catch { }
        if (Earlier() is { } e && Record.Read(e)?.dumps is { Length: > 0 } r) return r;
        return Path.Combine(DriveInfo.GetDrives().Where(x => x.IsReady && x.DriveType == DriveType.Fixed).OrderByDescending(x => x.AvailableFreeSpace).First().Name, "Game Dumps");
    }
    /// A folder that holds other things gets a folder of its own inside, so nothing is mixed up.
    public static string Target(string typed)
    {
        var d = Clean(typed); var root = Path.GetPathRoot(d).TrimEnd('\\'); var mine = File.Exists(Path.Combine(d + "\\", Exe));
        return !mine && (d.TrimEnd('\\') == root || Directory.Exists(d) && Directory.EnumerateFileSystemEntries(d).Any()) ? Path.Combine(d + "\\", "Game Dumper") : d;
    }
    public static string Clean(string typed)
    {
        var t = Environment.ExpandEnvironmentVariables((typed ?? "").Trim().Trim('"')); if (t.Length == 0) throw new Problem("Choose a folder.");
        try { if (t.Length < 3 || t[1] != ':' || t[2] is not ('\\' or '/')) throw new Problem("Give the whole path, for example D:\\Game Dumper."); t = Path.GetFullPath(t); if (t.IndexOfAny(['<', '>', '"', '|', '?', '*'], 2) >= 0 || t.IndexOf(':', 2) >= 0) throw new Problem("A folder's name can't contain < > \" | ? * or :"); } catch (Exception e) when (e is not Problem) { throw new Problem("Windows can't use that as a folder."); }
        if (!Directory.Exists(Path.GetPathRoot(t))) throw new Problem($"There is no drive {t.Substring(0, 2)} on this PC.");
        return t.Length > 3 ? t.TrimEnd('\\') : t;
    }
    /// Where the extras go: beside the program. Ghidra doesn't start from a path with letters like ä or 漢, so then it's a folder of their own in ProgramData.
    public static string ExtrasIn(string dir)
    {
        if (dir.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'Z' or >= 'a' and <= 'z' or ' ' or '.' or '_' or '-' or ':' or '\\')) return Path.Combine(dir, "extras");
        using var h = SHA256.Create(); var id = BitConverter.ToString(h.ComputeHash(System.Text.Encoding.UTF8.GetBytes(dir.ToLowerInvariant())), 0, 4).Replace("-", "").ToLowerInvariant();
        return Path.Combine(Folder(Environment.SpecialFolder.CommonApplicationData), "Game Dumper", "extras-" + id);
    }
    /// Only this person may change what lies in ProgramData, since it is run later.
    static void MakeExtras(string box)
    {
        if (Directory.Exists(box)) return; if (!box.StartsWith(Folder(Environment.SpecialFolder.CommonApplicationData), StringComparison.OrdinalIgnoreCase)) { Directory.CreateDirectory(box); return; }
        var s = new DirectorySecurity(); s.SetAccessRuleProtection(true, false);
        foreach (var who in new[] { WindowsIdentity.GetCurrent().User, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) }) s.AddAccessRule(new FileSystemAccessRule(who, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        Directory.CreateDirectory(Path.GetDirectoryName(box)); Directory.CreateDirectory(box, s);
    }
    public static long Free(string p) { try { return new DriveInfo(Path.GetPathRoot(p)).AvailableFreeSpace; } catch { return -1; } }
    public static long AppSize() { if (!HasApp) return 0; using var z = App(); return z.Entries.Sum(e => e.Length); }
    static ZipArchive App() => new(Me.GetManifestResourceStream("app.zip"), ZipArchiveMode.Read);
    /// Tries the folder out before anything is copied. Leaves nothing behind.
    public static void Check(string dir)
    {
        var made = new List<string>(); for (var d = dir; d != null && !Directory.Exists(d); d = Path.GetDirectoryName(d)) made.Add(d);
        try { Directory.CreateDirectory(dir); var t = Path.Combine(dir, ".try" + Guid.NewGuid().ToString("N")); File.WriteAllText(t, ""); File.Delete(t); }
        catch (UnauthorizedAccessException) { throw new Problem("Windows only lets an administrator write there. Choose another folder."); }
        catch (Exception e) { throw new Problem("That folder can't be used: " + e.Message); }
        finally { foreach (var d in made) try { Directory.Delete(d); } catch { } }
    }
    /// A copy of this very installation that is open. Its files can't be replaced.
    public static bool Running(string dir) => Process.GetProcessesByName("Game Dumper").Any(p => { try { return p.MainModule.FileName.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase); } catch { return false; } });

    // ---- the program
    public static void PutApp(string dir, string dumps, Action<double> at)
    {
        if (Running(dir)) throw new Problem("Game Dumper is open. Close it, then try again.");
        var old = Record.Read(dir); var fresh = Path.Combine(dir, ".new"); Wipe(fresh); Directory.CreateDirectory(dir);
        List<string> files;
        try
        {
            using (var z = App()) files = Unpack(z, fresh, at, default);
            using (var s = Me.GetManifestResourceStream(Remover)) if (s != null) { using (var o = File.Create(Path.Combine(fresh, Remover))) s.CopyTo(o); files.Add(Remover); }
            foreach (var f in files) { var to = Path.Combine(dir, f); if (File.Exists(to)) try { using (File.Open(to, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } } catch (IOException) { throw new Problem($"{f} is in use. Close the program that has it open, then try again."); } }
            foreach (var f in files) { var to = Long(Path.Combine(dir, f)); Directory.CreateDirectory(Path.GetDirectoryName(to)); if (File.Exists(to)) { File.SetAttributes(to, FileAttributes.Normal); File.Delete(to); } File.Move(Long(Path.Combine(fresh, f)), to); }
        }
        finally { Wipe(fresh); }
        // Files that the earlier version had and this one doesn't.
        if (old != null) Delete(dir, old.files.Except(files, StringComparer.OrdinalIgnoreCase));
        Directory.CreateDirectory(dumps); Remember(dumps);
        new Record { version = Version, dumps = dumps, files = files, extras = old?.extras ?? [], ghidra = old?.ghidra, java = old?.java, python = old?.python }.Write(dir);
        Register(dir, files.Sum(f => new FileInfo(Path.Combine(dir, f)).Length)); Shell.MakeLink(StartLink, Path.Combine(dir, Exe), "Takes games apart into files you can read");
    }
    static void Register(string dir, long size)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RegKey); var un = '"' + Path.Combine(dir, Remover) + '"';
        foreach (var (n, v) in new (string, object)[] { ("DisplayName", "Game Dumper"), ("DisplayVersion", Version), ("Publisher", "virusdr1v3-dev"), ("DisplayIcon", Path.Combine(dir, Exe)), ("InstallLocation", dir), ("UninstallString", un), ("QuietUninstallString", un + " --silent"), ("URLInfoAbout", "https://github.com/virusdr1v3-dev/Universal-Game-Dumper"), ("InstallDate", DateTime.Now.ToString("yyyyMMdd")), ("EstimatedSize", (int)(size / 1024)), ("NoModify", 1), ("NoRepair", 1) }) k.SetValue(n, v);
    }
    static Dictionary<string, object> Settings() { var f = Path.Combine(Home, "settings.json"); return File.Exists(f) ? new JavaScriptSerializer { MaxJsonLength = 1 << 26 }.Deserialize<Dictionary<string, object>>(File.ReadAllText(f)) ?? [] : []; }
    /// The dumps folder goes into Game Dumper's settings, where it can be changed later. The other settings stay as they are.
    static void Remember(string dumps) { try { var s = Settings(); s["Out"] = dumps; Directory.CreateDirectory(Home); File.WriteAllText(Path.Combine(Home, "settings.json"), new JavaScriptSerializer { MaxJsonLength = 1 << 26 }.Serialize(s)); } catch { } }

    // ---- the extras
    /// Fetches one extra and puts it in place. The first number is how far it is, the text what it is doing.
    public static async Task PutExtra(Extra x, string dir, Action<double, string> at, CancellationToken stop)
    {
        var box = x.IsPack ? ExtrasIn(dir) : Path.Combine(Path.GetTempPath(), "GameDumperSetup-" + Guid.NewGuid().ToString("N")); if (x.IsPack) MakeExtras(box); else Directory.CreateDirectory(box);
        var file = Path.Combine(box, x.Id + (x.IsPack ? ".zip" : ".exe"));
        try
        {
            await Fetch(x, file, (n, all) => at(x.IsPack ? .6 * n / all : .5 * n / all, $"{n / 1000000:n0} of {Math.Max(1, all / 1000000):n0} MB"), stop);
            if (x.IsPack)
            {
                at(.6, "Checking"); if (await Task.Run(() => Hash(file)) != x.Sha) throw new Problem("The download arrived damaged.");
                var part = Path.Combine(box, "." + x.Id); var to = Path.Combine(box, x.Id); Wipe(part);
                try { await Task.Run(() => { using (var z = new ZipArchive(File.OpenRead(file), ZipArchiveMode.Read)) Unpack(z, part, d => at(.6 + .4 * d, $"Unpacking, {d:p0}"), stop); }); if (x.Id == "python") foreach (var p in Directory.GetFiles(part, "*._pth")) File.Delete(p); Wipe(to); Settle(part, to); } finally { Wipe(part); }
            }
            else
            {
                at(.5, "Checking"); if (!Shell.SignedByMicrosoft(file)) throw new Problem("The download doesn't carry Microsoft's signature, so it wasn't started.");
                at(.55, x.Id == "dotnet" ? "Installing. Windows asks for permission" : "Installing");
                using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) // nobody swaps it between the check and the start
                {
                    var i = new ProcessStartInfo(file, x.Id == "dotnet" ? "/install /quiet /norestart" : "/silent /install") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden }; if (x.Id == "dotnet") i.Verb = "runas";
                    int code; try { using var p = Process.Start(i); code = await Task.Run(() => { p.WaitForExit(); return p.ExitCode; }); } catch (Win32Exception e) when (e.NativeErrorCode == 1223) { throw new Problem("Windows' permission was refused."); }
                    if (code is 1602 or 1223) throw new Problem("Windows' permission was refused."); if (code is not (0 or 1638 or 1641 or 3010)) throw new Problem($"Its installer stopped with code {code}.");
                }
            }
            if (x.Find(dir) == null) throw new Problem("It was installed, but can't be found afterwards.");
            if (x.IsPack) { var r = Record.Read(dir); if (!r.extras.Contains(x.Id)) r.extras.Add(x.Id); r.Write(dir); }
        }
        finally { try { File.Delete(file); if (x.IsPack) Directory.Delete(box); else Directory.Delete(box, true); } catch { } }
    }
    /// Writes down where Ghidra, Java and Python are, so Game Dumper doesn't have to look.
    public static void Point(string dir, IEnumerable<Extra> all) { var r = Record.Read(dir); if (r == null) return; foreach (var x in all) switch (x.Id) { case "java": r.java = x.Found; break; case "ghidra": r.ghidra = x.Found; break; case "python": r.python = x.Found; break; } r.Write(dir); }

    static readonly HttpClient Net = Client();
    static HttpClient Client() { ServicePointManager.SecurityProtocol = SecurityProtocolType.SystemDefault; var p = WebRequest.DefaultWebProxy; if (p != null) p.Credentials = CredentialCache.DefaultNetworkCredentials; var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; c.DefaultRequestHeaders.UserAgent.ParseAdd("GameDumperSetup/" + Version); return c; }
    /// A download that goes on where it stopped when the connection drops.
    static async Task Fetch(Extra x, string file, Action<long, long> at, CancellationToken stop)
    {
        try { File.Delete(file); } catch { }
        for (int tries = 0; ; tries++)
        {
            long have = File.Exists(file) ? new FileInfo(file).Length : 0;
            try
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop); idle.CancelAfter(30000);
                var q = new HttpRequestMessage(HttpMethod.Get, x.Url); if (have > 0) q.Headers.Range = new RangeHeaderValue(have, null);
                using var a = await Net.SendAsync(q, HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
                if (!a.IsSuccessStatusCode) throw new HttpRequestException($"The server answered {(int)a.StatusCode}."); if (a.StatusCode != HttpStatusCode.PartialContent) have = 0;
                long all = have + (a.Content.Headers.ContentLength ?? Math.Max(1, x.Size - have));
                using (var from = await a.Content.ReadAsStreamAsync().ConfigureAwait(false)) using (var to = new FileStream(file, have > 0 ? FileMode.Append : FileMode.Create)) using (idle.Token.Register(a.Dispose))
                {
                    var b = new byte[1 << 17]; int n; var last = Stopwatch.StartNew();
                    while ((n = await from.ReadAsync(b, 0, b.Length, idle.Token).ConfigureAwait(false)) > 0) { to.Write(b, 0, n); have += n; idle.CancelAfter(30000); if (last.ElapsedMilliseconds > 80) { at(have, all); last.Restart(); } }
                }
                if (a.Content.Headers.ContentLength != null && have < all) throw new IOException("The connection was cut."); return;
            }
            catch (Exception e) when (!stop.IsCancellationRequested && !Full(e)) { if (tries < 4) { await Task.Delay(1000 << tries, stop).ConfigureAwait(false); continue; } throw new Problem("The download failed. Check the internet connection. (" + Deepest(e) + ")"); }
            catch when (stop.IsCancellationRequested) { throw new OperationCanceledException(); }
        }
    }
    static string Deepest(Exception e) { if (e is OperationCanceledException or ObjectDisposedException) return "no answer for 30 seconds"; while (e.InnerException != null) e = e.InnerException; return e.Message.TrimEnd('.'); }
    static bool Full(Exception e) => e is IOException && (e.HResult & 0xFFFF) is 0x70 or 0x27;
    public static string Words(Exception e) => Full(e) ? "The drive is full." : e is Problem ? e.Message : e.Message;
    static string Hash(string f) { using var s = File.OpenRead(f); using var h = SHA256.Create(); return BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant(); }

    // ---- files
    static string Long(string p) => p.StartsWith(@"\\") ? p : @"\\?\" + p;
    /// Unpacks a zip without the one folder that everything in it lies in. Returns the files.
    static List<string> Unpack(ZipArchive z, string to, Action<double> at, CancellationToken stop)
    {
        var all = z.Entries.Where(e => !e.FullName.EndsWith("/")).ToList(); var top = all[0].FullName.Split('/')[0] + "/"; if (all.Any(e => !e.FullName.StartsWith(top))) top = "";
        long sum = Math.Max(1, all.Sum(e => e.Length)), done = 0; var files = new List<string>(); var b = new byte[1 << 17]; var last = Stopwatch.StartNew(); Directory.CreateDirectory(Long(to));
        foreach (var e in all)
        {
            stop.ThrowIfCancellationRequested(); var rel = e.FullName.Substring(top.Length).Replace('/', '\\'); if (rel.Split('\\').Any(p => p is ".." or "") || rel.Contains(":")) throw new Problem("The package holds a file that wants to go outside its folder.");
            var f = Long(Path.Combine(to, rel)); Directory.CreateDirectory(Path.GetDirectoryName(f));
            using (var i = e.Open()) using (var o = File.Create(f)) { int n; while ((n = i.Read(b, 0, b.Length)) > 0) { o.Write(b, 0, n); done += n; if (last.ElapsedMilliseconds > 80) { stop.ThrowIfCancellationRequested(); at((double)done / sum); last.Restart(); } } }
            try { File.SetLastWriteTime(f, e.LastWriteTime.DateTime); } catch { } files.Add(rel);
        }
        at(1); return files;
    }
    /// A virus scanner can hold on to a new folder for a moment.
    static void Settle(string from, string to) { for (int i = 0; ; i++) try { Directory.Move(Long(from), Long(to)); return; } catch (IOException) when (i < 20) { Thread.Sleep(500); } catch (UnauthorizedAccessException) when (i < 20) { Thread.Sleep(500); } }
    public static void Wipe(string d)
    {
        if (!Directory.Exists(Long(d))) return;
        for (int i = 0; ; i++) try { foreach (var f in Directory.EnumerateFiles(Long(d), "*", SearchOption.AllDirectories)) if ((File.GetAttributes(f) & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(Long(d), true); return; } catch (Exception e) when (i < 6 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(300); }
    }
    /// Deletes the listed files inside the folder, and the folders that are empty afterwards. Returns what couldn't go.
    static List<string> Delete(string dir, IEnumerable<string> files)
    {
        var left = new List<string>(); var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var root = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
        foreach (var f in files)
        {
            string p; try { p = Path.GetFullPath(Path.Combine(dir, f)); } catch { continue; } if (!p.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            try { if (File.Exists(p)) { File.SetAttributes(p, FileAttributes.Normal); File.Delete(p); } } catch { left.Add(f); }
            for (var d = Path.GetDirectoryName(p); d.Length > root.Length; d = Path.GetDirectoryName(d)) dirs.Add(d);
        }
        foreach (var d in dirs.OrderByDescending(d => d.Length)) try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }
        return left;
    }

    // ---- taking it away again
    /// Removes what the setup put there and nothing else. Returns the files that couldn't be removed.
    public static List<string> Remove(string dir, bool settings, Action<double> at)
    {
        var r = Record.Read(dir) ?? throw new Problem("install.json is missing, so it isn't known which files belong to Game Dumper. Delete the folder by hand."); if (Running(dir)) throw new Problem("Game Dumper is open. Close it, then try again.");
        int n = 0; var left = new List<string>(); var box = ExtrasIn(dir);
        foreach (var x in r.extras.Where(x => x is "java" or "ghidra" or "python")) { try { Wipe(Path.Combine(box, x)); } catch { left.Add(Path.Combine(box, x)); } at(.8 * ++n / r.extras.Count); }
        try { Directory.Delete(box); if (!box.StartsWith(dir + "\\")) Directory.Delete(Path.GetDirectoryName(box)); } catch { }
        left.AddRange(Delete(dir, r.files)); at(.95);
        foreach (var l in new[] { StartLink, DesktopLink }) if (Shell.LinkTarget(l) is { } t && t.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) try { File.Delete(l); } catch { left.Add(l); }
        if (settings) try { Wipe(Home); } catch { left.Add(Home); }
        using (var k = Registry.CurrentUser.OpenSubKey(RegKey)) if (string.Equals(k?.GetValue("InstallLocation") as string, dir, StringComparison.OrdinalIgnoreCase)) Registry.CurrentUser.DeleteSubKeyTree(RegKey, false);
        if (left.Count == 0) try { File.Delete(Path.Combine(dir, Record.Name)); if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch { }
        at(1); return left;
    }
}
