using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace GameDumper;

/// Reads again what went wrong in a finished dump, with more patience, and puts the results into it. Nothing that was fine is lost:
/// the work happens in a folder beside the dump, and only the outcome is copied over at the end.
public static partial class Patch
{
    const string Ghidra = "Machine code as C (Ghidra)", Names = "Classes, methods and DLLs", Exe = "C++ classes, functions and text of the exe", Unity = "Images, sound, models and data";

    /// Whether a patch could change something: there are problems, and this version hasn't tried yet.
    public static bool Possible(JsonNode dump)
    {
        if ((long?)dump["problems"] is not > 0 && (long?)dump["patch"]?["bytes"] is not > 0 && dump["steps"]?.AsArray().Any(s => (string?)s!["state"] == "failed") != true) return false;
        return (string?)dump["patch"]?["version"] != Dumper.Version;
    }

    public static void Run(string dir, string work, string? key, string? map, Action<object> emit)
    {
        var file = Path.Combine(dir, "dump.json"); var dump = JsonNode.Parse(File.ReadAllText(file))!; var source = (string)dump["source"]!;
        if (!Possible(dump)) throw new DumpException("There is nothing to patch in this dump.");
        if (!File.Exists(source) && !Directory.Exists(source)) throw new DumpException($"The game isn't in its folder any more, and a patch has to read it again: {source}");
        emit(new { t = "step", name = "Looking at the problems" }); var g = Detect.Find(source);
        if (DateTime.TryParseExact((string?)dump["date"], "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var made) && new[] { g.Exe, g.Data }.Concat(g.Archives).OfType<string>().Any(f => File.Exists(f) && File.GetLastWriteTime(f) > made)) throw new DumpException("The game was updated after this dump was made, so a patch would mix two versions. Dump it again instead.");
        var steps = dump["steps"]!.AsArray().Select(s => s!.AsObject()).ToList(); string State(string n) => (string?)steps.FirstOrDefault(s => (string?)s["name"] == n)?["state"] ?? ""; bool Bad(string n) => steps.FirstOrDefault(s => (string?)s["name"] == n) is { } s && Lost(s) + Kept(s) > 0;
        var log = Path.Combine(dir, "problems.txt"); var lines = File.Exists(log) ? File.ReadAllLines(log).ToList() : []; Job.Drop(work); Directory.CreateDirectory(work);

        // ---- functions that Ghidra gave up on
        var fixedNow = new Dictionary<string, long>(); var kept = new List<string>(); long before = (long?)dump["problems"] ?? 0; var functions = new List<Gap>(); var other = steps.Where(s => (string?)s["name"] != Ghidra && Bad((string)s["name"]!)).Select(s => (string)s["name"]!).ToList();
        if (Bad(Ghidra)) functions = Gaps(Path.Combine(dir, "Code", "C"), emit);
        long stillC = 0; var whole = State(Ghidra) == "failed" && functions.Count == 0; string? noC = null;
        if (functions.Count > 0 || whole) if (Tools.Ghidra == null) { noC = "Ghidra isn't installed, so the functions couldn't be tried again."; stillC = functions.Count; }

        // ---- everything else, read again by the same parts of the program
        Job? again = null; var again2 = new List<string>();
        if (other.Count > 0 || whole && noC == null)
        {
            var want = Wanted(dump, dir, g, lines, other); if (whole && noC == null) want |= Want.C; else want &= ~Want.C; var dlls = Path.Combine(dir, "Code", "DLLs"); bool il = g.Kind == Kind.UnityIl2Cpp, names = other.Contains(Names) || whole;
            again = new Job(Path.Combine(work, "again"), want, key, map, emit) { KeepRaw = true, OldDlls = il && !names && Directory.Exists(dlls) && Directory.EnumerateFiles(dlls, "*.dll").Any() ? dlls : null };
            if (g.Kind is Kind.UnityIl2Cpp or Kind.UnityMono) foreach (var n in new[] { "C# source", Unity, "Sound banks" }) if (!other.Contains(n)) again.Leave.Add(n);
            if (!whole || noC != null) again.Leave.Add(Ghidra); if (!other.Contains(Exe)) again.Leave.Add(Exe);
            Directory.CreateDirectory(again.Out); try { Dumper.Read(again, g, source); } finally { again.CloseLog(); }
        }

        var solved = new Dictionary<long, string>(); var reasons = new Dictionary<long, string>();
        if (functions.Count > 0 && noC == null)
        {
            var c = new Job(Path.Combine(work, "c"), Want.C, null, null, emit); Directory.CreateDirectory(c.Out); var tables = Path.Combine(work, "names"); Directory.CreateDirectory(tables);
            if (g.Kind == Kind.UnityIl2Cpp) { Il2Cpp.Run(c, g.Archives[0], g.Archives[1], g.Version, tables); if (!File.Exists(Path.Combine(tables, "functions.tsv"))) throw new DumpException("The names of the methods couldn't be read again, so there was nothing to turn into C."); }
            try { (solved, reasons) = GhidraRun.Again(c, g.Kind == Kind.UnityIl2Cpp ? g.Archives[0] : g.Exe!, tables, g.Kind != Kind.UnityIl2Cpp, functions.Select(f => f.At).Distinct()); } finally { c.CloseLog(); }
            stillC = functions.Count(f => !solved.ContainsKey(f.At));
        }

        // ---- into the dump
        emit(new { t = "step", name = "Putting the results into the dump" });
        foreach (var f in functions.GroupBy(f => f.File)) Fill(f.Key, f.ToList(), solved, reasons);
        if (functions.Count - stillC > 0) fixedNow["functions as C"] = functions.Count - stillC;
        var notes = new List<string>(); if (noC != null) notes.Add(noC);
        foreach (var s in steps)
        {
            var name = (string)s["name"]!; if (name == Ghidra && functions.Count > 0) { long all = Number((string)s["detail"]!, "functions? as C") ?? 0; Say(s, $"{all + functions.Count - stillC:n0} functions as C", stillC, 0); Count(dump, "functions as C", all + functions.Count - stillC); }
        }
        if (again != null)
        {
            var lost = again.FailedCounts.Values.Sum(); var raw = again.Raw.Values.Sum(); long was = steps.Where(s => other.Contains((string)s["name"]!) || whole && (string)s["name"]! == Ghidra).Sum(Lost), wasRaw = steps.Where(s => other.Contains((string)s["name"]!)).Sum(Kept);
            bool worse = lost > was; // e.g. an encrypted game without its key this time
            if (worse) notes.Add("Reading the game again gave no better result, so that part was left as it was.");
            else
            {
                Merge(again.Out, dir, emit); foreach (var (k, v) in again.Counts) Count(dump, k, v);
                foreach (var r in again.Stages.Where(r => r.State != "off")) { var s = steps.FirstOrDefault(s => (string?)s["name"] == r.Name); if (s != null && other.Contains(r.Name) || r.Name == Ghidra && whole) { var l = Lost2(r.Detail); var said = Join((string)s!["detail"]!, r.Detail); Say(s, said, l, r.Name == Unity || other.Count == 1 ? raw : 0, r.State, Stopped().Match(r.Detail).Value); s["seconds"] = Math.Round(((double?)s["seconds"] ?? 0) + r.Seconds, 1); } }
                if (was + wasRaw - lost - raw > 0) fixedNow["other items"] = was + wasRaw - lost - raw; kept = [.. again.RawItems];
                var fresh = Path.Combine(again.Out, "problems.txt"); lines = [.. lines.Where(l => l.StartsWith("[function as C]")), .. File.Exists(fresh) ? File.ReadAllLines(fresh) : []];
                if (raw > 0) notes.Add($"{raw:n0} {(raw == 1 ? "object" : "objects")} can't be understood, because {(raw == 1 ? "its class is" : "their classes are")} missing from the game or saved with other fields. {(raw == 1 ? "It is" : "They are")} {Bytes}.");
            }
            foreach (var n in again.Notes) if (!dump["notes"]!.AsArray().Any(x => (string?)x == n)) notes.Add(n);
        }
        lines.RemoveAll(l => l.StartsWith("[function as C]")); if (stillC > 0) lines.Insert(0, $"[function as C] {stillC} of them. Each is marked in its .c file, with the reason"); lines.AddRange(kept);
        if (lines.Count > 0) Put(log, string.Join(Environment.NewLine, lines) + Environment.NewLine); else File.Delete(log);

        long left = steps.Sum(Lost), done = fixedNow.Values.Sum(), bytes = steps.Sum(Kept);
        var old = dump["notes"]!.AsArray().Select(n => (string)n!).Where(n => !ListedIn().IsMatch(n) && !(n.Contains(Bytes) && (bytes == 0 || notes.Any(x => x.Contains(Bytes)))) && !n.StartsWith("Ghidra isn't installed, so the functions")).ToList(); old.AddRange(notes.Where(n => !old.Contains(n)));
        if (left > 0) old.Add($"{left:n0} {(left == 1 ? "item" : "items")} couldn't be read. {(left == 1 ? "It is" : "They are")} listed in problems.txt.");
        dump["notes"] = new JsonArray(old.Select(n => (JsonNode)n!).ToArray()); dump["problems"] = left;
        // Without Ghidra nothing was tried, so the button stays for later.
        dump["patch"] = new JsonObject { ["version"] = noC == null ? Dumper.Version : "", ["date"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), ["before"] = before, ["fixed"] = done, ["bytes"] = bytes, ["left"] = left };
        Put(Path.Combine(dir, "report.md"), Report.Patched(File.Exists(Path.Combine(dir, "report.md")) ? File.ReadAllText(Path.Combine(dir, "report.md")) : "", dump)); Put(file, dump.ToJsonString(Job.Json));
        Job.Drop(work); emit(new { t = "done" });
    }

    // ---- what to read again -----------------------------------------------------------------

    /// Which kinds of content the failed parts had been asked for. Dumps before 3.3 don't say it; there it shows in the folders.
    static Want Wanted(JsonNode dump, string dir, Game g, List<string> lines, List<string> bad)
    {
        Want had; if ((string?)dump["want"] is { } w && Enum.TryParse<Want>(w, out var known)) had = known;
        else { had = Want.None; foreach (var (f, k) in new[] { ("Code", Want.Code), ("Images", Want.Images), ("Audio", Want.Audio), ("Models", Want.Models), ("Data", Want.Data), ("Files", Want.Files) }) if (Directory.Exists(Path.Combine(dir, f))) had |= k; if (Directory.Exists(Path.Combine(dir, "Images", "Sprites")) && g.Kind is Kind.UnityIl2Cpp or Kind.UnityMono) had |= Want.Sprites; if (had == Want.None) had = Want.All; }
        if (g.Kind is not (Kind.UnityIl2Cpp or Kind.UnityMono)) return had;
        // Unity's content is read object by object, so only the kinds with problems are needed.
        Want need = Want.None; if (bad.Contains(Names) || bad.Contains("C# source")) need |= Want.Code | had & Want.Libraries; if (bad.Contains("Sound banks")) need |= Want.Audio;
        if (bad.Contains(Unity))
        {
            const Want content = Want.Images | Want.Audio | Want.Models | Want.Data | Want.Sprites; if (lines.Contains("The rest is left out.") || lines.Count == 0) return need | had & content;
            foreach (var l in lines) need |= Tag().Match(l).Groups[1].Value.Replace(", kept as bytes", "") switch { "settings object" or "TextAsset" or "Font" => Want.Data, "image" or "Texture2D" or "VideoClip" => Want.Images, "Sprite" or "sprite" or "sprite sheet" => Want.Sprites, "sound" or "AudioClip" => Want.Audio, "model" or "Mesh" => Want.Models, "file" or "Unity version" => had & content, _ => Want.None };
        }
        return need == Want.None ? had : need;
    }
    [GeneratedRegex(@"^\[([^\]]+)\]")] private static partial Regex Tag();
    [GeneratedRegex(@"couldn't be read\. (It is|They are) listed in problems\.txt\.$")] private static partial Regex ListedIn();

    // ---- C files -----------------------------------------------------------------------------

    sealed record Gap(string File, long At);
    /// Where a function is missing: its address stands in the line above.
    [GeneratedRegex(@"^// 0x([0-9A-Fa-f]+)[^\n]*\n(?://(?! 0x| Couldn't)[^\n]*\n)*(// Couldn't be turned into C[^\n]*(?:\n(?!// 0x)[^\n]*)*)", RegexOptions.Multiline)] private static partial Regex Missing();
    static List<Gap> Gaps(string dir, Action<object> emit)
    {
        if (!Directory.Exists(dir)) return []; var l = new ConcurrentBag<Gap>(); var files = Directory.GetFiles(dir, "*.c", SearchOption.AllDirectories);
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Job.Threads }, f => { var t = File.ReadAllText(f); if (t.Contains(GhidraRun.NoC)) foreach (Match m in Missing().Matches(t.Replace("\r\n", "\n"))) l.Add(new(f, Convert.ToInt64(m.Groups[1].Value, 16))); });
        return [.. l.OrderBy(x => x.File, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.At)];
    }
    static string Plain(string c) => c.StartsWith(GhidraRun.NoC) && c.Contains("process died") ? GhidraRun.NoC + ": it needs more memory than this PC has free" : c;
    static void Fill(string file, List<Gap> gaps, Dictionary<long, string> good, Dictionary<long, string> bad)
    {
        var t = File.ReadAllText(file).Replace("\r\n", "\n");
        Put(file, Missing().Replace(t, m => { var at = Convert.ToInt64(m.Groups[1].Value, 16); if (!good.TryGetValue(at, out var c) && !bad.TryGetValue(at, out c)) return m.Value; return m.Value[..(m.Groups[2].Index - m.Index)] + Plain(c.Trim()) + "\n" + (m.Index + m.Length < t.Length ? "\n" : ""); }));
    }

    // ---- into the dump -----------------------------------------------------------------------

    static void Merge(string from, string to, Action<object> emit)
    {
        var files = Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Where(f => Path.GetRelativePath(from, f) != "problems.txt").ToList(); long n = 0;
        // Settings are whole lists per class; one that isn't written any more would be out of date.
        foreach (var d in new[] { "Settings", "Unreadable" }) if (Directory.Exists(Path.Combine(from, "Data", "Settings")) && Directory.Exists(Path.Combine(to, "Data", d))) foreach (var f in Directory.GetFiles(Path.Combine(to, "Data", d), "*.json")) if (!File.Exists(Path.Combine(from, "Data", d, Path.GetFileName(f)))) Again(() => File.Delete(f));
        foreach (var f in files) { var o = Path.Combine(to, Path.GetRelativePath(from, f)); Directory.CreateDirectory(Path.GetDirectoryName(o)!); Again(() => File.Move(f, o, true)); if ((++n & 63) == 0) emit(new { t = "progress", done = n, total = (long)files.Count }); }
    }
    static void Put(string f, string text) { File.WriteAllText(f + ".new", text); Again(() => File.Move(f + ".new", f, true)); }
    /// A virus scanner or a viewer may have the file open for a moment.
    static void Again(Action a) { for (int i = 0; ; i++) try { a(); return; } catch (Exception e) when (i < 40 && e is IOException or UnauthorizedAccessException && i < 40) { Thread.Sleep(100); } }

    // ---- the numbers in the report -----------------------------------------------------------

    const string Bytes = "kept as bytes, with the texts found inside, in Data/Unreadable";
    static long Kept(JsonObject s) => Number((string?)s["detail"] ?? "", "kept as bytes") ?? 0;
    /// How much a part couldn't read. One that failed or broke off as a whole counts as one.
    static long Lost(JsonObject s) { var d = (string?)s["detail"] ?? ""; var n = Lost2(d); return n == 0 && ((string?)s["state"] == "failed" || Stopped().IsMatch(d)) ? 1 : n; }
    [GeneratedRegex("Stopped by an error.*$", RegexOptions.Singleline)] private static partial Regex Stopped();
    static long Lost2(string detail) => Number(detail, "couldn't be read") ?? 0;
    static long? Number(string t, string what) => Regex.Match(t, @"([\d,.]+) " + what) is { Success: true } m && long.TryParse(m.Groups[1].Value.Replace(",", "").Replace(".", ""), out var n) ? n : null;
    /// The new numbers in the old sentence. What wasn't read again keeps its number.
    static string Join(string old, string fresh)
    {
        static string Bare(string s) => Regex.Replace(Regex.Replace(s, @"\.? ?[\d,.]+ (couldn't be read(, nothing could)?|kept as bytes)", ""), @"\. ?Stopped by an error.*$|^Stopped by an error.*$|^Nothing of this kind was found$|^Read, for the parts below$", "").Trim(' ', '.');
        var l = Bare(old).Split(", ", StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var x in Bare(fresh).Split(", ", StringSplitOptions.RemoveEmptyEntries)) { var word = Unit(x); int i = l.FindIndex(y => Unit(y) == word); if (i >= 0) l[i] = x; else l.Add(x); }
        return string.Join(", ", l); static string Unit(string s) => Regex.Replace(s, @"^[\d,.]+ ", "") is var u && u.EndsWith('s') ? u[..^1] : u;
    }
    static void Say(JsonObject s, string made, long lost, long raw, string? state = null, string stop = "")
    {
        s["detail"] = made + (lost > 0 ? $". {lost:n0} couldn't be read" : "") + (raw > 0 ? $". {raw:n0} kept as bytes" : "") + (stop.Length > 0 ? ". " + stop : ""); s["state"] = state is "failed" or "skipped" ? state : lost > 0 || raw > 0 || stop.Length > 0 ? "partly" : "done";
    }
    static void Count(JsonNode dump, string what, long n) { if (dump["counts"] is JsonObject c && !(what == "DLLs" && n == 0)) c[what] = n; }
}
