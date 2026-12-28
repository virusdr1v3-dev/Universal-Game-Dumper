using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Shell;
using IoPath = System.IO.Path;
using Path = System.Windows.Shapes.Path;

namespace GameDumper.Setup;

/// What the setup and the uninstaller have in common: the look, and small builders for its parts.
class Frame : Window
{
    protected static readonly ResourceDictionary Look = (ResourceDictionary)XamlReader.Load(typeof(Frame).Assembly.GetManifestResourceStream("Look.xaml"));
    static readonly FontFamily Mono = new(new Uri("pack://application:,,,/"), "./fonts/#Geist Mono, Consolas");
    protected readonly ContentControl Body = new() { Focusable = false }; protected readonly StackPanel Foot = new() { Orientation = Orientation.Horizontal }; protected readonly TextBlock Note = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
    protected readonly Grid Main = new();

    protected Frame(string title, double w, double h)
    {
        Title = title; Resources.MergedDictionaries.Add(Look); Background = B("side"); Foreground = B("text"); FontFamily = new FontFamily(new Uri("pack://application:,,,/"), "./fonts/#Geist, Segoe UI"); FontSize = 14; UseLayoutRounding = true;
        Width = w; Height = Math.Min(h, SystemParameters.WorkArea.Height); ResizeMode = ResizeMode.CanMinimize; WindowStartupLocation = WindowStartupLocation.CenterScreen; AutomationProperties.SetName(this, title);
        SourceInitialized += (_, _) => Shell.DarkTitle(new WindowInteropHelper(this).Handle);
        Main.Background = B("bg"); Main.RowDefinitions.Add(new()); Main.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Main.Children.Add(new ScrollViewer { Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Padding = new Thickness(40, 32, 40, 20) });
        var foot = new DockPanel { LastChildFill = true, MinHeight = 38 }; DockPanel.SetDock(Foot, Dock.Right); foot.Children.Add(Foot); Note.Foreground = B("dim"); Note.Margin = new Thickness(0, 0, 16, 0); foot.Children.Add(Note);
        var line = new Border { BorderBrush = B("line"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(40, 16, 40, 16), Child = foot }; Grid.SetRow(line, 1); Main.Children.Add(line);
    }
    protected static Brush B(string k) => (Brush)Look[k];
    protected static bool Moves => SystemParameters.ClientAreaAnimation;

    protected static TextBlock T(string s, string color = "text", double size = 14, FontWeight? w = null, bool mono = false)
    { var t = new TextBlock { Text = s, Foreground = B(color), FontSize = size, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.45 }; if (w != null) t.FontWeight = w.Value; if (mono) t.FontFamily = Mono; return t; }
    protected static StackPanel Stack(params UIElement[] c) { var s = new StackPanel(); foreach (var x in c) s.Children.Add(x); return s; }
    protected static FrameworkElement Head(string title, string text) { var h = T(title, "strong", 22, FontWeights.SemiBold); var p = T(text, "dim"); p.Margin = new Thickness(0, 6, 0, 0); return Stack(h, p); }
    protected static Button Btn(string text, Action go, bool main = false) { var b = new Button { Content = text, Style = (Style)Look[main ? "main" : "button"], IsDefault = main, MinWidth = main ? 104 : 0 }; b.Click += (_, _) => go(); return b; }
    protected void Buttons(params Button[] b) { Foot.Children.Clear(); foreach (var x in b) { x.Margin = new Thickness(Foot.Children.Count > 0 ? 10 : 0, 0, 0, 0); Foot.Children.Add(x); } }
    protected void Say(string s, string color = "dim") { Note.Text = s; Note.Foreground = B(color); }

    protected static FrameworkElement Glyph(string data, string color, double size = 18)
    {
        var c = new Canvas { Width = 24, Height = 24 }; c.Children.Add(new Path { Data = Geometry.Parse(data), Stroke = B(color), StrokeThickness = 1.9, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round });
        return new Viewbox { Width = size, Height = size, Child = c, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    }
    protected const string Tick = "M20 6 9 17l-5-5", Alert = "m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3 M12 9v4 M12 17h.01", Ring = "M21 12a9 9 0 1 1-18 0a9 9 0 0 1 18 0", Loader = "M21 12a9 9 0 1 1-6.219-8.56", Minus = "M5 12h14";
    protected static FrameworkElement Spinner()
    {
        var i = Glyph(Loader, "text"); var r = new RotateTransform(); i.RenderTransform = r; i.RenderTransformOrigin = new Point(.5, .5);
        if (Moves) r.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever }); return i;
    }
    /// The setup's logo: the program's mark, dark on a light tile, as in setup.ico.
    protected static FrameworkElement Logo(double size) => new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size * .22), Background = B("light"), Child = Mark(size * .56), HorizontalAlignment = HorizontalAlignment.Left };
    static FrameworkElement Mark(double size)
    {
        var g = new GeometryGroup { FillRule = FillRule.Nonzero }; g.Children.Add(Geometry.Parse("M17 8h30a9 9 0 0 1 9 9v13H42a4 4 0 0 0-4 4v4h-4a4 4 0 0 0-4 4v14H17a9 9 0 0 1-9-9V17a9 9 0 0 1 9-9z"));
        foreach (var (x, y, w, h, r) in new[] { (42, 34, 14, 10, 2.5), (34, 42, 5, 14, 2d), (43, 48, 8, 8, 2d) }) g.Children.Add(new RectangleGeometry(new Rect(x, y, w, h), r, r));
        var c = new Canvas { Width = 64, Height = 64 }; c.Children.Add(new Path { Data = g, Fill = B("ink") }); return new Viewbox { Width = size, Height = size, Child = c };
    }
    protected static Grid Cols(params (UIElement e, GridLength w)[] c) { var g = new Grid(); for (int i = 0; i < c.Length; i++) { g.ColumnDefinitions.Add(new() { Width = c[i].w }); Grid.SetColumn(c[i].e, i); g.Children.Add(c[i].e); } return g; }
    protected static Grid Words(string name, string about, UIElement right)
    {
        var a = T(about, "dim", 13); var l = Stack(T(name, "text", 14, FontWeights.Medium), a); l.VerticalAlignment = VerticalAlignment.Center;
        if (right is FrameworkElement f) { f.VerticalAlignment = VerticalAlignment.Center; f.Margin = new Thickness(16, 0, 0, 0); } return Cols((l, new GridLength(1, GridUnitType.Star)), (right ?? new Border(), GridLength.Auto));
    }
    protected static CheckBox Choice(string name, string about, string right, bool on) { var c = new CheckBox { Style = (Style)Look["row"], IsChecked = on, Content = Words(name, about, T(right, "dim", 13)) }; AutomationProperties.SetName(c, name); AutomationProperties.SetHelpText(c, about); return c; }
    protected static Border Row(UIElement icon, UIElement words) => new() { BorderBrush = B("line"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 8, 4, 8), MinHeight = 58, Child = Cols((icon, new GridLength(34)), (words, new GridLength(1, GridUnitType.Star))) };
    protected static StackPanel Rows(params UIElement[] r) { var s = Stack(new Border { Height = 1, Background = B("line") }); foreach (var x in r) s.Children.Add(x); return s; }
    protected void Turn(UIElement page) { Body.Content = page; ((ScrollViewer)Main.Children[0]).ScrollToTop(); if (Moves) page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))); }
    protected static string Size(long n) => n >= 1_000_000_000 ? $"{n / 1e9:0.0} GB" : $"{Math.Max(1, n / 1_000_000)} MB";
}

/// The installer: folders, extras, installing, finish.
sealed class SetupWindow : Frame
{
    readonly StackPanel _steps = new(); readonly Extra[] _all = Extra.All(); readonly HashSet<string> _want = []; readonly long _appSize = Installer.AppSize(); readonly string _earlier = Installer.Earlier();
    string _dir = Installer.DefaultDir(), _dumps = Installer.DefaultDumps(); bool _ida, _first = true, _copying; CancellationTokenSource _stop; readonly Dictionary<string, string> _failed = [];

    public SetupWindow() : base("Game Dumper Setup", 880, 640)
    {
        TaskbarItemInfo = new TaskbarItemInfo();
        var name = Stack(T("Game Dumper", "strong", 15, FontWeights.SemiBold), T("Version " + Installer.Version, "dim", 12)); name.Margin = new Thickness(0, 14, 0, 0);
        var top = Stack(Logo(72), name); top.Margin = new Thickness(12, 14, 0, 24);
        var rail = Stack(top, _steps); rail.Margin = new Thickness(12); var pane = new Border { BorderBrush = B("line"), BorderThickness = new Thickness(1, 0, 0, 0), Child = Main };
        Content = Cols((rail, new GridLength(224)), (pane, new GridLength(1, GridUnitType.Star)));
        Closing += (_, e) => { if (_copying) e.Cancel = true; else if (_stop != null) { e.Cancel = true; AskStop(); } };
        Folders();
    }

    void Step(int now)
    {
        _steps.Children.Clear(); var names = new[] { "Folders", "Extras", "Install", "Finish" };
        for (int i = 0; i < 4; i++)
        {
            var icon = i < now || now == 3 ? Glyph(Tick, "good", 16) : i == now ? Glyph(Ring, "strong", 16) : Glyph(Ring, "line2", 16); var t = T(names[i], i == now ? "strong" : "dim", 14, i == now ? FontWeights.Medium : FontWeights.Normal); t.VerticalAlignment = VerticalAlignment.Center;
            var b = new Border { Height = 40, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 0, 2), Background = i == now ? B("sel") : Brushes.Transparent, Child = Cols((icon, new GridLength(28)), (t, new GridLength(1, GridUnitType.Star))) };
            AutomationProperties.SetName(b, names[i] + (i < now ? ", done" : i == now ? ", current step" : "")); _steps.Children.Add(b);
        }
    }

    // ---- 1 folders
    void Folders()
    {
        Step(0); Say("");
        var (a, dir, da) = Field("Program folder", _dir, "Choose where Game Dumper goes"); var (b, dumps, db) = Field("Dumps folder", _dumps, "Choose where dumps are saved");
        bool Look1() { try { var t = Installer.Target(dir.Text); long f = Installer.Free(t), n = _appSize; Hint(dir, da, (t.Equals(dir.Text.Trim().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? "" : $"Goes into {t}. ") + $"Needs {Size(n)}. {Size(f)} free on {t.Substring(0, 2)}", f >= 0 && f < n ? "bad" : "dim"); return f < 0 || f >= n; } catch (Problem e) { Hint(dir, da, e.Message, "bad"); return false; } }
        bool Look2() { try { var t = Installer.Clean(dumps.Text); Hint(dumps, db, $"Each game gets its own folder in here, and a big game can take many GB. {Size(Installer.Free(t))} free on {t.Substring(0, 2)}", "dim"); return true; } catch (Problem e) { Hint(dumps, db, e.Message, "bad"); return false; } }
        dir.TextChanged += (_, _) => Look1(); dumps.TextChanged += (_, _) => Look2(); Look1(); Look2(); b.Margin = new Thickness(0, 24, 0, 0); a.Margin = new Thickness(0, 28, 0, 0);
        var old = _earlier != null ? Installer.EarlierVersion(_earlier) : null;
        var head = old == null ? Head("Install Game Dumper", "Choose where the program goes and where it keeps what it takes out of your games.") : Head(old == Installer.Version ? "Install Game Dumper again" : "Update Game Dumper", $"Version {old} is on this PC. {(old == Installer.Version ? "Its files are put back as they were" : $"It becomes {Installer.Version}")}; your dumps and settings stay.");
        Turn(Stack(head, a, b)); Say("Installed for you only. Free software, GPL-3.0.");
        Button next = null; next = Btn("Next", async () =>
        {
            if (!Look1()) { dir.Focus(); return; } if (!Look2()) { dumps.Focus(); return; }
            next.IsEnabled = false; string bad = null; var box = dir; var at = da; string p = Installer.Target(dir.Text), q = Installer.Clean(dumps.Text);
            if (p.Equals(q, StringComparison.OrdinalIgnoreCase)) { bad = "Dumps need a folder of their own, apart from the program."; box = dumps; at = db; }
            else await Task.Run(() => { try { Installer.Check(p); if (Installer.Running(p)) throw new Problem("Game Dumper is open. Close it, then press Next again."); } catch (Problem e) { bad = e.Message; } if (bad == null) try { Installer.Check(q); } catch (Problem e) { bad = e.Message; box = dumps; at = db; } if (bad == null) foreach (var x in _all) x.Find(p); });
            next.IsEnabled = true; if (bad != null) { Hint(box, at, bad, "bad"); box.Focus(); return; }
            _dir = p; _dumps = q; if (_first) { _first = false; foreach (var x in _all) if (x.Found == null) _want.Add(x.Id); } Extras();
        }, true);
        Buttons(next); dir.CaretIndex = dir.Text.Length;
    }
    (StackPanel, TextBox, TextBlock) Field(string label, string value, string ask)
    {
        var l = T(label, "text", 14, FontWeights.Medium); l.Margin = new Thickness(0, 0, 0, 6); var t = new TextBox { Text = value, Style = (Style)Look["field"], FontFamily = (FontFamily)new FontFamily(new Uri("pack://application:,,,/"), "./fonts/#Geist Mono, Consolas") }; AutomationProperties.SetLabeledBy(t, l);
        var pick = Btn("Browse", () => { if (Shell.PickFolder(new WindowInteropHelper(this).Handle, ask, t.Text) is not { } p) return; if (label[0] == 'P') try { p = Installer.Target(p); } catch (Problem) { } t.Text = p; }); pick.Height = 40; pick.Margin = new Thickness(10, 0, 0, 0); AutomationProperties.SetName(pick, "Browse, " + label);
        var h = T("", "dim", 13); h.Margin = new Thickness(0, 6, 0, 0); AutomationProperties.SetLiveSetting(h, AutomationLiveSetting.Polite); return (Stack(l, Cols((t, new GridLength(1, GridUnitType.Star)), (pick, GridLength.Auto)), h), t, h);
    }
    static void Hint(TextBox box, TextBlock h, string s, string color) { h.Text = s; h.Foreground = B(color); if (color == "bad") box.BorderBrush = B("bad"); else box.ClearValue(BorderBrushProperty); }

    // ---- 2 extras
    void Extras()
    {
        Step(1); var boxes = new Dictionary<string, CheckBox>(); var rows = new List<UIElement>(); Button go = null; var at = Installer.ExtrasIn(_dir);
        void Sum()
        {
            var w = _all.Where(x => _want.Contains(x.Id)).ToList(); long load = w.Sum(x => x.Size), packs = w.Where(x => x.IsPack).Sum(x => x.Disk) + w.Where(x => x.IsPack).Select(x => x.Size).DefaultIfEmpty(0).Max(), free = Installer.Free(at), need = packs + (at[0] == _dir[0] ? _appSize : 0); bool tight = free >= 0 && free < need;
            Say(tight ? $"Needs {Size(need)} on {at.Substring(0, 2)}, but only {Size(free)} is free." : w.Count == 0 ? "Nothing to download." : $"Downloads {Size(load)}. Takes {Size(w.Sum(x => x.Disk))}.", tight ? "bad" : "dim"); if (go != null) go.IsEnabled = !tight;
        }
        foreach (var x in _all)
        {
            if (x.Found != null) { rows.Add(Row(Glyph(Tick, "good"), Words(x.Name, x.What, T("Already here", "dim", 13)))); continue; }
            var c = Choice(x.Name, x.What, x.Needed ? "Required, " + Size(x.Size) : Size(x.Size), _want.Contains(x.Id)); if (x.Needed) { c.IsChecked = true; _want.Add(x.Id); c.IsEnabled = false; }
            c.Checked += (_, _) => { _want.Add(x.Id); if (x.Id == "ghidra" && boxes.TryGetValue("java", out var j)) j.IsChecked = true; Sum(); }; // Ghidra runs on Java
            c.Unchecked += (_, _) => { _want.Remove(x.Id); if (x.Id == "java" && boxes.TryGetValue("ghidra", out var g)) g.IsChecked = false; Sum(); };
            boxes[x.Id] = c; rows.Add(c);
        }
        var ida = Choice("IDA Free", "Not used by Game Dumper. For looking at machine code yourself", "Opens its page", _ida); ida.Checked += (_, _) => _ida = true; ida.Unchecked += (_, _) => _ida = false; rows.Add(ida); AutomationProperties.SetHelpText(ida, "Opens the download page when setup is finished, because IDA needs an account of your own.");
        ida.ToolTip = "It needs an account of your own at Hex-Rays, so setup opens the download page at the end.";
        var list = Rows(rows.ToArray()); list.Margin = new Thickness(0, 20, 0, 0); Turn(Stack(Head("Extras", "Game Dumper hands some work to these. They come from their makers' own sites, under their makers' licences."), list));
        go = Btn("Install", () => Work(true, _all.Where(x => _want.Contains(x.Id)).ToList()), true); Buttons(Btn("Back", Folders), go); Sum();
    }

    // ---- 3 installing
    sealed class Line { public Border Box; public Grid Icon = new() { VerticalAlignment = VerticalAlignment.Center }; public TextBlock Right; public TextBlock About; public double Weight, Done; }
    async void Work(bool app, List<Extra> extras)
    {
        Step(2); Say(""); foreach (var x in extras) _failed.Remove(x.Id); var bar = new ProgressBar { Style = (Style)Look["bar"], Margin = new Thickness(0, 24, 0, 16) }; AutomationProperties.SetName(bar, "Progress"); var lines = new Dictionary<string, Line>();
        Line Add(string id, string name, string about, double weight) { var l = new Line { Weight = weight, Right = T("Waiting", "dim", 13) }; l.Icon.Children.Add(Glyph(Ring, "line2")); var w = Words(name, about, l.Right); l.About = (TextBlock)((StackPanel)w.Children[0]).Children[1]; l.Box = Row(l.Icon, w); lines[id] = l; return l; }
        if (app) Add("app", "Game Dumper", _dir, 30e6); foreach (var x in extras) Add(x.Id, x.Name, x.What, x.Size + (x.IsPack ? x.Disk / 5 : 20e6));
        void Now(string id, FrameworkElement icon, string right, string color = "dim") { var l = lines[id]; l.Icon.Children.Clear(); l.Icon.Children.Add(icon); l.Right.Text = right; l.Right.Foreground = B(color); }
        void At(string id, double d, string s) => Dispatcher.BeginInvoke(() => { var l = lines[id]; if (l.Done >= 1) return; l.Done = Math.Min(d, .999); if (s != null) l.Right.Text = s; Total(); });
        void Total() { bar.Value = lines.Values.Sum(l => l.Weight * l.Done) / lines.Values.Sum(l => l.Weight); TaskbarItemInfo.ProgressValue = bar.Value; }
        void Ended(string id, string bad = null, bool skipped = false) { lines[id].Done = 1; Total(); if (bad == null) Now(id, Glyph(Tick, "good"), "Done"); else { Now(id, Glyph(skipped ? Minus : Alert, skipped ? "dim" : "warn"), skipped ? "Skipped" : "Failed", skipped ? "dim" : "warn"); lines[id].About.Text = bad; _failed[id] = bad; } }
        TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Normal;
        Turn(Stack(Head("Installing", extras.Count == 0 ? "This takes a few seconds." : "The downloads are the slow part. You can keep using the PC."), bar, Rows(lines.Values.Select(l => (UIElement)l.Box).ToArray()))); Buttons();
        if (app)
        {
            _copying = true; Now("app", Spinner(), "Copying"); string bad = null; try { await Task.Run(() => Installer.PutApp(_dir, _dumps, d => At("app", d, $"Copying, {d:p0}"))); } catch (Exception e) { bad = Installer.Words(e); } finally { _copying = false; }
            if (bad != null) { Ended("app", bad); TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Error; Say("Nothing else was installed."); Buttons(Btn("Back", Folders), Btn("Try again", () => Work(true, extras), true)); return; }
            Ended("app");
        }
        _stop = new CancellationTokenSource(); Skip();
        foreach (var x in extras)
        {
            if (_stop.IsCancellationRequested) { Ended(x.Id, "Skipped. Run this setup again to add it.", true); continue; }
            Now(x.Id, Spinner(), "Starting"); try { await Installer.PutExtra(x, _dir, (d, s) => At(x.Id, d, s), _stop.Token); Ended(x.Id); }
            catch (OperationCanceledException) { Ended(x.Id, "Skipped. Run this setup again to add it.", true); } catch (Exception e) { Ended(x.Id, Installer.Words(e)); }
        }
        _stop = null; try { Installer.Point(_dir, _all); } catch { } TaskbarItemInfo.ProgressState = TaskbarItemProgressState.None;
        if (_closing) { Close(); return; } Done(); if (!IsActive) Flash();
    }
    bool _closing;
    void Skip() { Say(""); Buttons(Btn("Skip the rest", () => { _stop?.Cancel(); Say("Stopping"); Buttons(); })); }
    void AskStop() { if (_closing) return; Say("Stop here? Game Dumper is installed, the extras aren't finished.", "warn"); Buttons(Btn("Stop and close", () => { _closing = true; _stop?.Cancel(); Say("Stopping"); Buttons(); if (_stop == null) Close(); }), Btn("Keep going", Skip, true)); }
    void Flash() { try { var f = new FLASH { size = 20 + (IntPtr.Size == 8 ? 12 : 0), hwnd = new WindowInteropHelper(this).Handle, flags = 14, count = 3 }; FlashWindowEx(ref f); } catch { } }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct FLASH { public int size; public IntPtr hwnd; public int flags, count, timeout; }
    [System.Runtime.InteropServices.DllImport("user32")] static extern bool FlashWindowEx(ref FLASH f);

    // ---- 4 finish
    void Done()
    {
        Step(3); Say(""); var needs = _all.Where(x => x.Needed && x.Found == null).Select(x => x.Name).ToList(); var rows = new List<UIElement>();
        foreach (var x in _all.Where(x => _failed.ContainsKey(x.Id))) rows.Add(Row(Glyph(Alert, "warn"), Words(x.Name + " isn't installed", _failed[x.Id], Btn("Try again", () => Work(false, [x])))));
        var desk = Choice("Create a desktop shortcut", "It's in the Start menu either way", "", true); var start = Choice("Start Game Dumper", needs.Count > 0 ? $"Not yet. It needs {string.Join(" and ", needs)} first" : "Opens when you press Finish", "", false); start.IsEnabled = needs.Count == 0; rows.Add(desk); rows.Add(start);
        var list = Rows(rows.ToArray()); list.Margin = new Thickness(0, 24, 0, 0); var path = T(_dir, "dim", 12, null, true); path.Margin = new Thickness(0, 12, 0, 0);
        Turn(Stack(Head("Game Dumper is installed", needs.Count > 0 ? "One thing is still missing before it can start." : "Pick a game in it, choose what you want, and press Dump."), path, list)); AutomationProperties.SetName(path, "Installed in " + _dir);
        Buttons(Btn("Finish", () =>
        {
            var exe = IoPath.Combine(_dir, Installer.Exe); if (desk.IsChecked == true) try { Shell.MakeLink(Installer.DesktopLink, exe, "Takes games apart into files you can read"); } catch (Exception e) { Say("The shortcut couldn't be made: " + e.Message, "bad"); desk.IsChecked = false; return; }
            if (_ida) try { Process.Start(new ProcessStartInfo(Extra.IdaPage) { UseShellExecute = true }); } catch { }
            if (start.IsChecked == true) try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = _dir }); } catch (Exception e) { Say("Game Dumper didn't start: " + e.Message, "bad"); start.IsChecked = false; return; }
            Close();
        }, true));
    }
}

/// The uninstaller.
sealed class RemoveWindow : Frame
{
    readonly string _dir; bool _busy;
    public RemoveWindow(string dir) : base("Remove Game Dumper", 600, 560) { _dir = dir; Content = Main; Closing += (_, e) => e.Cancel = _busy; Ask(); }
    void Ask()
    {
        var r = Record.Read(_dir); var own = Extra.All().Where(x => r?.extras.Contains(x.Id) == true).Select(x => x.Name).ToList();
        var stay = Stack(Row(Glyph(Minus, "dim"), Words("Will be removed", "The program and its shortcuts" + (own.Count > 0 ? ", and what setup fetched for it: " + string.Join(", ", own) : ""), null)), Row(Glyph(Tick, "good"), Words("Will stay", $"Your dumps{(r?.dumps != null ? " in " + r.dumps : "")}, and .NET and WebView2, which other programs use too", null)));
        var set = Choice("Remove my settings too", "The list of games you added and the window's size", "", false); var list = Rows(stay, set); list.Margin = new Thickness(0, 20, 0, 0);
        var logo = Logo(48); logo.Margin = new Thickness(0, 0, 0, 16); Turn(Stack(logo, Head("Remove Game Dumper?", _dir), list)); Buttons(Btn("Cancel", Close), Btn("Remove", () => Go(set.IsChecked == true), true));
    }
    async void Go(bool settings)
    {
        _busy = true; Say(""); Buttons(); var bar = new ProgressBar { Style = (Style)Look["bar"], Margin = new Thickness(0, 24, 0, 0) }; AutomationProperties.SetName(bar, "Progress"); Turn(Stack(Head("Removing", _dir), bar)); string bad = null; var left = new List<string>();
        try { left = await Task.Run(() => Installer.Remove(_dir, settings, d => Dispatcher.BeginInvoke(() => bar.Value = d))); } catch (Exception e) { bad = e.Message; } _busy = false;
        if (bad != null) { Turn(Head("Game Dumper wasn't removed", bad)); Buttons(Btn("Close", Close), Btn("Try again", () => Go(settings), true)); return; }
        Turn(Head(left.Count == 0 ? "Game Dumper is gone" : "Almost everything is gone", left.Count == 0 ? "Your dumps are where they were." : "These were in use and are still there: " + string.Join(", ", left.Take(5)) + (left.Count > 5 ? $" and {left.Count - 5} more" : ""))); Buttons(Btn("Close", Close, true));
    }
}
