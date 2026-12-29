using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

using Patch_ = GameDumper.Patch;

namespace GameDumper.App;

sealed class MainWindow : Form
{
    readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(0x18, 0x18, 0x18) };
    static readonly string Home = Environment.GetEnvironmentVariable("GAMEDUMPER_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameDumper");
    static readonly string SettingsFile = Path.Combine(Home, "settings.json");
    static readonly JsonSerializerOptions Js = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    readonly string? _open; readonly bool _test; Settings _set = new();
    Run? _run; bool _stopping; string? _shown; TextView? _text; CancellationTokenSource? _search;

    sealed class Settings { public string? Out { get; set; } public List<string> Added { get; set; } = []; public Dictionary<string, string> Dumps { get; set; } = []; public int[]? Window { get; set; } public bool Max { get; set; } }

    public MainWindow(string? open, bool test)
    {
        _open = open; _test = test;
        Text = "Game Dumper"; BackColor = Color.FromArgb(0x18, 0x18, 0x18); MinimumSize = new Size(880, 580); ClientSize = new Size(1240, 780); StartPosition = FormStartPosition.CenterScreen;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }
        try { if (File.Exists(SettingsFile)) _set = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile)) ?? new(); } catch { }
        if (_set.Window is [var x, var y, var w, var h] && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(x + 60, y, w - 120, 40)))) { StartPosition = FormStartPosition.Manual; Bounds = new Rectangle(x, y, w, h); }
        if (_set.Max) WindowState = FormWindowState.Maximized;
        Controls.Add(_web); Load += async (_, _) => await Begin();
        FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing && !MayClose()) { e.Cancel = true; return; }
            var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds; _set.Window = [b.X, b.Y, b.Width, b.Height]; _set.Max = WindowState == FormWindowState.Maximized; Save();
        };
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); int on = 1; DwmSetWindowAttribute(Handle, 20, ref on, 4); int c = 0x181818; DwmSetWindowAttribute(Handle, 35, ref c, 4); }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);

    void Save() { try { Directory.CreateDirectory(Home); File.WriteAllText(SettingsFile, JsonSerializer.Serialize(_set, new JsonSerializerOptions { WriteIndented = true })); } catch { } }

    async Task Begin()
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Home, "web"), new CoreWebView2EnvironmentOptions(_test ? "--remote-debugging-port=9333" : ""));
            await _web.EnsureCoreWebView2Async(env);
        }
        catch (Exception e) { MessageBox.Show(this, "The window couldn't start because Microsoft Edge WebView2 is missing or damaged.\n\n" + e.Message, "Game Dumper", MessageBoxButtons.OK, MessageBoxIcon.Error); Close(); return; }
        var c = _web.CoreWebView2; var s = c.Settings; s.AreDefaultContextMenusEnabled = false; s.IsStatusBarEnabled = false; s.IsZoomControlEnabled = true; s.AreBrowserAcceleratorKeysEnabled = _test; s.AreDevToolsEnabled = _test; s.IsPasswordAutosaveEnabled = false; s.IsGeneralAutofillEnabled = false;
        c.SetVirtualHostNameToFolderMapping("app.local", Path.Combine(AppContext.BaseDirectory, "web"), CoreWebView2HostResourceAccessKind.Allow);
        c.AddWebResourceRequestedFilter("https://dump.local/*", CoreWebView2WebResourceContext.All); c.WebResourceRequested += Serve;
        c.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith("https://app.local/")) e.Cancel = true; }; c.NewWindowRequested += (_, e) => e.Handled = true;
        c.WebMessageReceived += OnMessage; c.Navigate("https://app.local/index.html");
    }

    void Send(object o) { var j = JsonSerializer.Serialize(o, Js); if (IsDisposed) return; BeginInvoke(() => { try { _web.CoreWebView2?.PostWebMessageAsJson(j); } catch { } }); }

    async void OnMessage(object? _, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith("https://app.local/")) return;
        var m = JsonNode.Parse(e.WebMessageAsJson)!; int id = (int?)m["id"] ?? 0; var a = m["args"]; string S(string k) => (string?)a?[k] ?? "";
        try
        {
            object? r = (string?)m["cmd"] switch
            {
                "start" => await Begun(),
                "detect" => await Task.Run(() => Look(S("path"))),
                "drop" => e.AdditionalObjects.OfType<CoreWebView2File>().Select(f => f.Path).FirstOrDefault(p => p.Length > 0),
                "add" => Add(S("path")), "forget" => Forget(S("path")),
                "pickExe" => PickExe(), "pickFolder" => PickFolder("Choose the game's folder", null), "pickOut" => PickOut(), "pickMap" => PickFile("Mappings (*.usmap)|*.usmap"),
                "dump" => Dump(S("path"), S("name"), a!["want"]!.AsArray().Select(x => (string)x!).ToArray(), S("key"), S("map"), (bool?)a["keep"] ?? false),
                "patch" => Patch(S("path"), S("key"), S("map")), "stop" => Stop(), "close" => CloseNow(S("how") == "stop"), "continue" => Continue(S("path")), "discard" => Discard(S("path")), "show" => Show(S("dir"), S("file")),
                "openDump" => await Task.Run(() => Summary(S("dir"))), "tree" => await Task.Run(() => Tree(S("dir"), S("sub"))),
                "text" => await Task.Run(() => OpenText(S("dir"), S("file"))), "lines" => await Task.Run(() => _text?.Read((int)a!["from"]!, Math.Min(2000, (int)a["count"]!))),
                "find" => await Task.Run(() => _text?.Find(S("q"), (int)a!["from"]!, (bool)a["back"]!)), "search" => await Search(S("dir"), S("q")),
                "copy" => Copy(S("text")), _ => throw new InvalidOperationException("Unknown request.")
            };
            Send(new { id, ok = true, value = r });
        }
        catch (DumpException x) { Send(new { id, ok = false, error = x.Message }); }
        catch (Exception x) { Send(new { id, ok = false, error = x.Message, odd = true }); }
    }

    // ---- games ---------------------------------------------------------------------------

    async Task<object> Begun()
    {
        var (work, left) = _run is { } r ? (Run.Load(r.File) ?? r, []) : Earlier(); if (work != null && _run == null) Follow(work); foreach (var x in left.Append(work)) if (x != null && !Library.Installed().Any(g => Same(g.path, x.Path)) && !_set.Added.Any(p => Same(p, x.Path)) && (File.Exists(x.Path) || Directory.Exists(x.Path))) { _set.Added.Add(x.Path); Save(); }
        return new { @out = OutRoot(), free = Free(OutRoot()), open = _open, games = await Task.Run(Games), left = left.Select(x => new { path = x.Path, left = Left(x) }).ToList(), work = work == null ? null : new { path = work.Path, step = work.Step, done = work.Done, total = work.Total, patch = work.Patch, elapsed = (long)work.Elapsed } };
    }
    object Games()
    {
        var found = Library.Installed(); var all = found.Concat(_set.Added.Where(p => (File.Exists(p) || Directory.Exists(p)) && !found.Any(f => Same(f.path, p))).Select(p => (Path.GetFileNameWithoutExtension(p.TrimEnd('\\')), p)));
        return all.Select(g => new { name = g.Item1, path = g.Item2, dump = DumpOf(g.Item2), added = _set.Added.Any(p => Same(p, g.Item2)) }).ToList();
    }
    static bool Same(string a, string b) => a.TrimEnd('\\').Equals(b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    string? DumpOf(string path) => _set.Dumps.FirstOrDefault(d => Same(d.Key, path)).Value is { } v && File.Exists(Path.Combine(v, "dump.json")) ? v : null;

    readonly ConcurrentDictionary<string, object> _seen = new(StringComparer.OrdinalIgnoreCase);
    object Look(string path) => _seen.GetOrAdd(path, p =>
    {
        var g = Detect.Find(p); var kind = g.Kind switch { Kind.UnityMono => "Mono", Kind.UnityIl2Cpp => "IL2CPP", _ => "" };
        return new { g.Name, engine = g.Engine, version = g.Version, flavour = kind, exe = g.Exe, root = g.Root, protection = g.Protection, needsKey = g.NeedsKey, unreal = g.Kind == Kind.Unreal, options = g.Options, confidence = g.Confidence, evidence = g.Evidence, icon = Library.IconOf(g.Exe) };
    });
    object? Add(string path) { path = path.Trim().Trim('"'); if (!_set.Added.Any(p => Same(p, path))) { _set.Added.Add(path); Save(); } return DumpOf(path); }
    object? Forget(string path) { _set.Added.RemoveAll(p => Same(p, path)); Save(); return null; }

    string? PickExe() => PickFile("Games|*.exe;*.apk;*.xapk;*.apks;*.pck;*.win;*.jar;*.dll;*.love;*.rpa;*.asar;*.vpk;*.pak;*.wad;*.rgss3a;*.rgss2a;*.rgssad;*.rbxl;*.rbxlx;*.rbxm;*.rbxmx;*.swf;*.bsa;*.ba2;*.u;*.upk;*.ccn;*.arcd;*.xp3;*.car;*.hl;*.dat;*.ldb;*.sb3|All files|*.*");
    string? PickFile(string filter) { using var d = new OpenFileDialog { Filter = filter, Title = "Choose a file", DereferenceLinks = true }; return d.ShowDialog(this) == DialogResult.OK ? d.FileName : null; }
    string? PickFolder(string title, string? at) { using var d = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true, InitialDirectory = at ?? "" }; return d.ShowDialog(this) == DialogResult.OK ? d.SelectedPath : null; }
    object? PickOut() { if (PickFolder("Choose where dumps are saved", OutRoot()) is not { } p) return null; _set.Out = p; Save(); return new { path = p, free = Free(p) }; }

    string OutRoot()
    {
        if (_set.Out is { Length: > 0 } o && Directory.Exists(Path.GetPathRoot(o))) return o;
        var d = DriveInfo.GetDrives().Where(x => x.IsReady && x.DriveType == DriveType.Fixed).OrderByDescending(x => x.AvailableFreeSpace).First(); return Path.Combine(d.Name, "Game Dumps");
    }
    static long Free(string p) { try { return new DriveInfo(Path.GetPathRoot(p)!).AvailableFreeSpace; } catch { return -1; } }

    // ---- the work ------------------------------------------------------------------------

    /// The folders where a dump can be going on: the present one, and those of earlier dumps.
    IEnumerable<string> Roots() => new[] { OutRoot() }.Concat(_set.Dumps.Values.Select(d => Path.GetDirectoryName(d.TrimEnd('\\')) ?? ""));
    static object Left(Run r) => new { parts = r.Parts, step = r.Step, done = r.Done, total = r.Total, when = r.Seen.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), dir = r.Part, error = r.Error };

    /// What was going on when the window opens: the dump that is still running, those that were cut off, and those that finished meanwhile.
    (Run? work, List<Run> left) Earlier()
    {
        Run? work = null; var left = new List<Run>();
        foreach (var r in Run.In(Roots()))
        {
            if (r.Now == "done") { Finished(r); continue; } if (r.Alive) { if (work == null) work = r; continue; }
            if (r.Now == "running") r.CutOff(null); if (r.CanGoOn) left.Add(r); else r.Discard();
        }
        return (work, left);
    }
    void Finished(Run r) { foreach (var k in _set.Dumps.Keys.Where(k => Same(k, r.Path)).ToList()) _set.Dumps.Remove(k); if (File.Exists(Path.Combine(r.Final, "dump.json"))) _set.Dumps[r.Path] = r.Final; Save(); r.Forget(); }

    object Dump(string path, string name, string[] want, string key, string map, bool keep)
    {
        if (_run != null) throw new DumpException("Another dump is running. Wait for it or stop it first.");
        if (want.Length == 0) throw new DumpException("Choose at least one thing to dump.");
        var root = OutRoot(); Directory.CreateDirectory(root); var clean = Job.CleanName(name) is { Length: > 0 } n ? n : "Game"; var final = Path.Combine(root, clean); var old = DumpOf(path); bool replace = old != null && !keep;
        bool Taken(string f) => File.Exists(f + Run.End) || Directory.Exists(f + ".part");
        if (replace && !Taken(old!)) final = old!; else for (int i = 2; Directory.Exists(final) || Taken(final); i++) final = Path.Combine(root, $"{clean} {i}");
        if (_text != null) { _text.Dispose(); _text = null; }
        var r = new Run { Path = path, Name = name, Final = final, Want = want, Key = Run.Lock(key), Map = map.Length > 0 ? map : null, Replace = replace }; r.Start(); Follow(r); return final;
    }
    object? Patch(string path, string key, string map)
    {
        if (_run != null) throw new DumpException("Another dump is running. Wait for it or stop it first.");
        var dir = DumpOf(path) ?? throw new DumpException("The dump isn't there any more."); if (File.Exists(dir + Run.End) || Directory.Exists(dir + ".part")) throw new DumpException("There is an unfinished dump beside this one. Finish it or start it over first.");
        if (_text != null) { _text.Dispose(); _text = null; }
        var r = new Run { Path = path, Name = Path.GetFileName(dir), Final = dir, Key = Run.Lock(key), Map = map.Length > 0 ? map : null, Patch = true }; r.Start(); Follow(r); return null;
    }
    Run Waiting(string path) => Run.In(Roots()).FirstOrDefault(r => Same(r.Path, path)) ?? throw new DumpException("The unfinished dump isn't there any more.");
    object? Continue(string path) { if (_run != null) throw new DumpException("Another dump is running. Wait for it or stop it first."); var r = Waiting(path); if (r.Alive) { Follow(r); return null; } if (!r.CanGoOn) throw new DumpException("There is nothing left of this dump to go on with. Start it over."); r.Start(); Follow(r); return null; }
    object? Discard(string path) { if (_run != null && Same(_run.Path, path)) throw new DumpException("This dump is running. Stop it first."); Waiting(path).Discard(); return null; }

    /// Tells the page what the working process writes down, until it ends.
    void Follow(Run run)
    {
        _run = run; _stopping = false; var file = run.File; var path = run.Path;
        Task.Run(async () =>
        {
            string step = ""; long done = -1, total = -1; int notes = 0, gone = 0; Run r = run;
            while (!IsDisposed)
            {
                await Task.Delay(300); if (Run.Load(file) is { } x) r = x; else if (Run.In([Path.GetDirectoryName(file)!]).FirstOrDefault(q => Same(q.Path, path)) is { } moved) { r = moved; file = r.File; }
                if (r.Step != step) { step = r.Step; done = total = -1; Send(new { ev = "work", path, m = new { t = "step", name = step } }); } if (r.Done != done || r.Total != total) { done = r.Done; total = r.Total; if (total > 0) Send(new { ev = "work", path, m = new { t = "progress", done, total } }); }
                for (; notes < r.Notes.Count; notes++) Send(new { ev = "work", path, m = new { t = "note", text = r.Notes[notes] } });
                if (r.Now == "running" && r.Alive) { gone = 0; continue; } if (r.Now == "running" && ++gone < 4) continue; break;
            }
            if (IsDisposed) return; BeginInvoke(() =>
            {
                _run = null; if (r.Now == "done") { Finished(r); Send(new { ev = "done", path, dir = r.Final, patch = r.Patch }); return; }
                var why = r.Now == "running" && !_stopping ? "The dump stopped by itself. The game may need more memory than this PC has free." : null; if (r.Now == "running") r.CutOff(why); var on = r.CanGoOn; var left = on ? Left(r) : null; var error = r.Error; if (r.Detail is { Length: > 0 } d) try { Directory.CreateDirectory(Home); File.WriteAllText(Path.Combine(Home, "last error.txt"), $"{DateTime.Now:u} {path}\n{d}"); } catch { }
                if (!on) Task.Run(r.Discard); Send(_stopping ? new { ev = "stopped", path, left } : new { ev = "failed", path, text = error, patch = r.Patch, left });
            });
        });
    }
    object? Stop() { if (_run is { } r) { _stopping = true; r.Stop(); } return null; }

    /// Closing while a dump is running: the page asks what to do with it, because it can go on alone.
    bool MayClose()
    {
        if (_closing || _run == null || _test || _web.CoreWebView2 == null) return true;
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal; Activate(); Send(new { ev = "closing" }); return false;
    }
    bool _closing;
    object? CloseNow(bool stop) { if (stop && _run is { } r) { _stopping = true; r.Stop(); } _closing = true; BeginInvoke(Close); return null; }

    // ---- looking at a dump ------------------------------------------------------------------

    static string Inside(string dir, string sub) { var root = Path.GetFullPath(dir).TrimEnd('\\'); var full = Path.GetFullPath(Path.Combine(root, sub)); if (!full.Equals(root, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) throw new DumpException("That file isn't in the dump."); return full; }

    object Summary(string dir)
    {
        var j = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "dump.json")))!; _shown = dir;
        j["canPatch"] = Patch_.Possible(j);
        // The window sorts the names of an object, so the counts travel as a list.
        j["counts"] = new JsonArray(j["counts"]!.AsObject().Select(k => (JsonNode)new JsonArray(k.Key, (long)k.Value!)).ToArray());
        return j;
    }

    /// Images and sound of the dump on screen, with the ranges a player asks for when it jumps.
    void Serve(object? _, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var env = _web.CoreWebView2.Environment;
        try
        {
            if (_shown == null) throw new FileNotFoundException();
            var f = Inside(_shown, Uri.UnescapeDataString(new Uri(e.Request.Uri).AbsolutePath.TrimStart('/')).Replace('/', '\\'));
            var type = Path.GetExtension(f).ToLowerInvariant() switch { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", ".gif" => "image/gif", ".bmp" => "image/bmp", ".ico" => "image/x-icon", ".svg" => "image/svg+xml", ".ogg" or ".opus" => "audio/ogg", ".wav" => "audio/wav", ".mp3" => "audio/mpeg", ".m4a" => "audio/mp4", ".flac" => "audio/flac", ".mp4" => "video/mp4", ".webm" => "video/webm", ".ogv" => "video/ogg", _ => throw new FileNotFoundException() };
            long size = new FileInfo(f).Length, from = 0, to = size - 1; var range = e.Request.Headers.Contains("Range") ? System.Text.RegularExpressions.Regex.Match(e.Request.Headers.GetHeader("Range"), @"bytes=(\d+)-(\d*)") : null;
            var head = $"Content-Type: {type}\r\nAccept-Ranges: bytes\r\nX-Content-Type-Options: nosniff";
            if (range is { Success: true }) { from = long.Parse(range.Groups[1].Value); if (range.Groups[2].Value.Length > 0) to = Math.Min(to, long.Parse(range.Groups[2].Value)); to = Math.Min(to, from + (8 << 20) - 1); if (from >= size) { e.Response = env.CreateWebResourceResponse(null, 416, "Range Not Satisfiable", $"Content-Range: bytes */{size}"); return; } }
            Stream s; using (var i = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { i.Position = from; var b = new byte[to - from + 1]; i.ReadExactly(b); s = new MemoryStream(b); }
            e.Response = range is { Success: true } ? env.CreateWebResourceResponse(s, 206, "Partial Content", head + $"\r\nContent-Length: {to - from + 1}\r\nContent-Range: bytes {from}-{to}/{size}") : env.CreateWebResourceResponse(s, 200, "OK", head + $"\r\nContent-Length: {size}");
        }
        catch { e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", ""); }
    }
    static object Tree(string dir, string sub)
    {
        var d = new DirectoryInfo(Inside(dir, sub)); static string Key(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\d+", m => m.Value.PadLeft(10, '0'));
        return d.GetDirectories().OrderBy(x => Key(x.Name), StringComparer.OrdinalIgnoreCase).Select(x => new { name = x.Name, dir = true, size = 0L }).Concat(d.GetFiles().OrderBy(x => Key(x.Name), StringComparer.OrdinalIgnoreCase).Select(x => new { name = x.Name, dir = false, size = x.Length })).ToList();
    }
    object OpenText(string dir, string file)
    {
        var f = Inside(dir, file); var size = new FileInfo(f).Length; if (!TextView.IsText(f)) return new { text = false, size };
        var t = new TextView(f); var old = _text; _text = t; old?.Dispose(); return new { text = true, size, lines = t.Lines, first = t.Read(0, 200) };
    }
    async Task<object?> Search(string dir, string q)
    {
        _search?.Cancel(); if (q.Length < 2) return null; var c = _search = new CancellationTokenSource(); var (names, hits, more) = await Task.Run(() => TextView.Search(dir, q, c.Token)); return c.IsCancellationRequested ? null : new { names, hits, more };
    }
    static object? Show(string dir, string file) { var f = Inside(dir, file); Process.Start("explorer.exe", File.Exists(f) ? $"/select,\"{f}\"" : $"\"{f}\"")?.Dispose(); return null; }
    static object? Copy(string t) { if (t.Length > 0) Clipboard.SetText(t); return null; }
}
