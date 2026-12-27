using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameDumper;

/// HashLink: Haxe compiled to hlboot.dat, with the content of Heaps games in .pak files (Northgard, Dead Cells and others).
public static class HashLink
{
    public static bool IsCode(string f) => Bin.Head(f, 4) is [(byte)'H', (byte)'L', (byte)'B', _];
    public static bool IsPak(string f) => Bin.Head(f, 4) is [(byte)'P', (byte)'A', (byte)'K', < 8];

    public static void Code(Job job, string file)
    {
        var exe = Tools.Own("hldump", OperatingSystem.IsWindows() ? "hldump.exe" : "hldump"); if (!File.Exists(exe)) { job.Skip("The HashLink reader is missing from the program's tools folder."); return; }
        job.Step("Haxe classes"); var to = Path.GetDirectoryName(job.PathFor("Code/x"))!; string last = "";
        int code = Tools.Run(exe, [file, to], l => { if (l.StartsWith("progress ")) { var p = l.Split(' '); job.Progress(long.Parse(p[1]), long.Parse(p[2])); } else if (l == "made") job.Count("classes"); else if (l.StartsWith("failed ")) job.Failed("class", l[7..]); else if (l.StartsWith("error ")) last = l[6..]; else if (l.StartsWith("version ")) job.Fact("HashLink bytecode", l); });
        if (last.Length > 0) throw new DumpException("The code couldn't be read: " + last); if (code != 0) throw new DumpException($"The HashLink reader stopped (code {code}).");
    }

    public static void Paks(Job job, List<string> paks)
    {
        var temp = job.Temp("pak"); bool files = job.Wants(Want.Files);
        try
        {
            foreach (var p in paks)
            {
                job.Step($"Content of {Path.GetFileName(p)}");
                try
                {
                    using var s = Bin.Open(p); s.Position = 4; int head = s.I32(); s.I32(); var h = new MemoryStream(s.Bytes(head - 16)); var list = new List<(string n, long at, int z)>();
                    void Entry(string dir) { var name = Encoding.UTF8.GetString(h.Bytes(h.ReadByte())); int f = h.ReadByte(); var path = dir.Length > 0 ? dir + "/" + name : name; if ((f & 1) != 0) { int n = h.I32(); for (int i = 0; i < n; i++) Entry(path); } else { long at = (f & 2) != 0 ? (long)BitConverter.ToDouble(h.Bytes(8)) : h.I32(); int z = h.I32(); h.I32(); list.Add((path, at, z)); } } Entry("");
                    long k = 0; foreach (var (n, at, z) in list) { job.Progress(++k, list.Count); try { s.Position = head + at; var b = s.Bytes(z); if (files) job.Write("Files/" + n, b, "files"); if (Loose.KindOf(n) == Want.None && !Regex.IsMatch(n, @"\.(cdb|hmd|prefab|l3d|fx|world|hx|props|bin|dat)$")) continue; var t = Path.Combine(temp, string.Join('/', n.Split('/').Select(Job.CleanName))); Directory.CreateDirectory(Path.GetDirectoryName(t)!); File.WriteAllBytes(t, b); } catch (Exception e) { job.Failed("file", n, e); } }
                }
                catch (Exception e) { job.Failed("archive", Path.GetFileName(p), e); }
            }
            Sort(job, temp);
        }
        finally { Job.Drop(temp); }
    }
    /// Shiro's tools name a picture after its source, so an .png can really be a DDS; and the game's tables are in .cdb files, which are JSON.
    static void Sort(Job job, string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToList()) { var h = Bin.Head(f, 4); if (h.Starts("DDS ") && !f.EndsWith(".dds")) File.Move(f, Path.ChangeExtension(f, ".dds"), true); }
        Loose.Run(job, dir, step: "Sorting the content"); if (job.Wants(Want.Data)) foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Where(f => Regex.IsMatch(f, @"\.(cdb|prefab|l3d|props|world|fx)$"))) { File.Copy(f, job.PathFor("Data/" + Path.GetRelativePath(dir, f)), true); job.Count("data files"); }
    }
}

/// Solar2D, once called Corona: compiled Lua in one .car file, everything else beside it.
public static class Solar2D
{
    public static bool Is(string f) => Bin.Head(f, 4) is [(byte)'r', (byte)'a', (byte)'c', 1];
    public static void Run(Job job, Game g)
    {
        if (job.Wants(Want.Code))
        {
            job.Step("Scripts"); using var s = Bin.Open(g.Data!); s.Position = 4; s.I32(); s.I32(); int n = s.I32(); var list = new List<(string, long)>();
            for (int i = 0; i < n; i++) { if (s.I32() != 1) throw new InvalidDataException("The script archive's index is damaged."); long at = s.U32(); int len = s.I32(); var name = Encoding.UTF8.GetString(s.Bytes(len)); s.Position += 4 - len % 4; list.Add((name, at)); }
            foreach (var (name, at) in list) try { s.Position = at; if (s.I32() != 2) throw new InvalidDataException("It isn't where the index says."); s.I32(); var b = s.Bytes(s.I32()); var goal = "Code/" + (name.EndsWith(".lu") ? name[..^3].Replace('.', '/') + ".lu" : name); job.Write(goal, b, "scripts"); } catch (Exception e) { job.Failed("script", name, e); }
            var code = Path.Combine(job.Out, "Code"); if (Directory.Exists(code)) Lua.Folder(job, Directory.EnumerateFiles(code, "*", SearchOption.AllDirectories).Where(f => Lua.Compiled(Bin.Head(f, 5)) != null).ToList());
        }
        var root = Path.GetDirectoryName(g.Data)!; if (job.Wants(Want.Images | Want.Audio | Want.Data | Want.Models)) Loose.Run(job, root, Loose.Files(root).Where(f => Loose.KindOf(f) != Want.Code).ToList());
    }
}

/// RPG Maker 2000 and 2003. The database and the maps become XML through liblcf's own tool.
public static class RpgMaker2000
{
    public static void Data(Job job, Game g)
    {
        var exe = Tools.Own("lcf2xml", OperatingSystem.IsWindows() ? "lcf2xml.exe" : "lcf2xml"); if (!File.Exists(exe)) { job.Skip("The reader for maps (lcf2xml) is missing from the program's tools folder."); return; }
        var root = Path.GetDirectoryName(g.Data)!; var files = Directory.EnumerateFiles(root).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".ldb" or ".lmt" or ".lmu").ToList(); job.Step("Database and maps"); var temp = job.Temp("lcf"); long n = 0; var enc = Charset(root, g.Data!); job.Fact("Text", enc.WebName);
        try
        {
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Job.Threads }, f =>
            {
                var dir = Path.Combine(temp, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); string last = "";
                try
                {
                    Tools.Run(exe, [g.Version.Contains("2000") ? "--2k" : "--2k3", "--encoding", "1252", f], l => last = l, dir); var made = Directory.GetFiles(dir).FirstOrDefault(x => new FileInfo(x).Length > 0); if (made == null) { job.Failed("map", $"{Path.GetFileName(f)}: {(last.Length > 0 ? last : "it couldn't be read")}"); return; }
                    // The tool passes every byte on untouched; the real alphabet is applied here.
                    var t = File.ReadAllText(made); job.Write($"Data/{Path.GetFileNameWithoutExtension(f)}.xml", Encoding.UTF8.GetBytes(t.All(c => c < 256) ? enc.GetString(Encoding.Latin1.GetBytes(t)) : t), f.EndsWith(".lmu", StringComparison.OrdinalIgnoreCase) ? "maps" : "data files");
                }
                catch (Exception e) { job.Failed("map", Path.GetFileName(f), e); }
                finally { job.Progress(Interlocked.Increment(ref n), files.Count); }
            });
        }
        finally { Job.Drop(temp); }
    }
    static Encoding Charset(string root, string db)
    {
        var ini = Path.Combine(root, "RPG_RT.ini"); if (File.Exists(ini) && Regex.Match(File.ReadAllText(ini, Encoding.Latin1), @"Encoding\s*=\s*(\d+)") is { Success: true } m) try { _ = Tools.Western; return Encoding.GetEncoding(int.Parse(m.Groups[1].Value)); } catch { }
        var b = File.ReadAllBytes(db); int kana = 0, pairs = 0, western = 0; for (int i = 0; i + 1 < b.Length; i++) { if (b[i] is 0x82 or 0x83 && b[i + 1] >= 0x40) { kana++; i++; } else if (b[i] is >= 0x81 and <= 0x9F && b[i + 1] >= 0x40) { pairs++; i++; } else if (b[i] >= 0xC0 && b[i + 1] is >= 0x61 and <= 0x7A) western++; } return kana > 200 && kana > western ? Tools.Japanese : Tools.Western;
    }
}

/// Scratch 3 projects: pictures and sounds with their names, and the blocks written out as text.
public static class Scratch
{
    public static void Run(Job job, Game g)
    {
        using var z = ZipFile.OpenRead(g.Data!); var pj = z.GetEntry("project.json") ?? throw new DumpException("project.json is missing, so this isn't a Scratch 3 project."); string text; using (var r = new StreamReader(pj.Open())) text = r.ReadToEnd(); using var d = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 512 }); job.Step("Scripts, images and sound");
        if (job.Wants(Want.Data)) job.Write("Data/project.json", Encoding.UTF8.GetBytes(text), "data files"); var targets = d.RootElement.GetProperty("targets").EnumerateArray().ToList(); int i = 0;
        foreach (var t in targets)
        {
            job.Progress(++i, targets.Count); var name = t.GetProperty("name").GetString() ?? "sprite";
            void Files(string list, Want w, string to, string count) { if (!job.Wants(w) || !t.TryGetProperty(list, out var l)) return; foreach (var c in l.EnumerateArray()) { var n = c.GetProperty("name").GetString() ?? "unnamed"; var ext = c.GetProperty("dataFormat").GetString(); var id = c.TryGetProperty("md5ext", out var m) ? m.GetString()! : c.GetProperty("assetId").GetString() + "." + ext; var e = z.GetEntry(id); if (e == null) { job.Failed(count.TrimEnd('s'), $"{name}: {n} isn't in the file"); continue; } using var s = e.Open(); using var o = new MemoryStream(); s.CopyTo(o); job.Write($"{to}/{name.Replace('/', '-')}/{n.Replace('/', '-')}.{ext}", o.ToArray(), count); } }
            Files("costumes", Want.Images, "Images", "images"); Files("sounds", Want.Audio, "Audio", "sounds");
            if (job.Wants(Want.Code) && t.TryGetProperty("blocks", out var b) && b.EnumerateObject().Any()) try { job.Write($"Code/{name.Replace('/', '-')}.txt", Encoding.UTF8.GetBytes(Text(t, b)), "scripts"); } catch (Exception e) { job.Failed("script", name, e); }
        }
    }

    static string Text(JsonElement t, JsonElement blocks)
    {
        var o = new StringBuilder(); var all = blocks.EnumerateObject().ToDictionary(x => x.Name, x => x.Value);
        if (t.TryGetProperty("variables", out var vars)) foreach (var v in vars.EnumerateObject()) o.Append("variable ").Append(v.Value[0]).Append(" = ").Append(v.Value[1]).Append('\n'); if (t.TryGetProperty("lists", out var ls)) foreach (var v in ls.EnumerateObject()) o.Append("list ").Append(v.Value[0]).Append(", ").Append(v.Value[1].GetArrayLength()).Append(" items\n"); if (o.Length > 0) o.Append('\n');
        string? S(JsonElement e) => e.ValueKind == JsonValueKind.String ? e.GetString() : e.ValueKind == JsonValueKind.Null ? null : e.ToString();
        string Value(JsonElement e) // [1, x], [2, x] or [3, x, y]
        {
            var v = e[1]; if (v.ValueKind == JsonValueKind.Null) return ""; if (v.ValueKind == JsonValueKind.String) return all.TryGetValue(v.GetString()!, out var b) ? Line(b) : "?"; int k = v[0].GetInt32(); var x = S(v[1]) ?? ""; return k switch { 10 => double.TryParse(x, out _) ? x : $"\"{x}\"", 11 => $"[{x}]", 12 or 13 => $"({x})", _ => x };
        }
        string Line(JsonElement b)
        {
            if (b.ValueKind == JsonValueKind.Array) return $"({S(b[1])})"; var op = b.GetProperty("opcode").GetString()!; var inputs = b.GetProperty("inputs").EnumerateObject().Where(x => !x.Name.StartsWith("SUBSTACK")).ToDictionary(x => x.Name, x => Value(x.Value)); var fields = b.GetProperty("fields").EnumerateObject().ToDictionary(x => x.Name, x => S(x.Value[0]) ?? "");
            if (op is "procedures_call" or "procedures_prototype") { var m = b.GetProperty("mutation"); var code = m.GetProperty("proccode").GetString()!; var ids = JsonSerializer.Deserialize<string[]>(m.GetProperty("argumentids").GetString()!)!; int i = 0; return Regex.Replace(code, "%[sbn]", _ => i < ids.Length ? $"<{inputs.GetValueOrDefault(ids[i++], "")}>" : "<>"); }
            if (op.StartsWith("argument_reporter")) return $"({fields.GetValueOrDefault("VALUE")})"; if (Words.TryGetValue(op, out var w)) return Regex.Replace(w, @"\{(\w+)\}", m => inputs.TryGetValue(m.Groups[1].Value, out var v) ? v : fields.TryGetValue(m.Groups[1].Value, out var f) ? $"[{f}]" : "");
            if (inputs.Count == 0 && fields.Count == 1 && b.TryGetProperty("shadow", out var sh) && sh.ValueKind == JsonValueKind.True) return $"[{fields.First().Value}]"; return op + (inputs.Count + fields.Count > 0 ? " " + string.Join(", ", inputs.Concat(fields).Select(k => $"{k.Key.ToLowerInvariant()}: {k.Value}")) : "");
        }
        void Stack(string? id, int deep)
        {
            var seen = 0; while (id != null && all.TryGetValue(id, out var b) && seen++ < 100_000)
            {
                o.Append(' ', deep * 4).Append(Line(b)).Append('\n'); if (b.ValueKind == JsonValueKind.Array) return; var inp = b.GetProperty("inputs"); if (inp.TryGetProperty("SUBSTACK", out var s1)) Stack(S(s1[1]), deep + 1); if (inp.TryGetProperty("SUBSTACK2", out var s2)) { o.Append(' ', deep * 4).Append("else\n"); Stack(S(s2[1]), deep + 1); } if (b.GetProperty("opcode").GetString() is "control_repeat" or "control_forever" or "control_if" or "control_if_else" or "control_repeat_until" or "control_while" or "control_for_each") o.Append(' ', deep * 4).Append("end\n"); id = S(b.GetProperty("next"));
            }
        }
        foreach (var (id, b) in all) if (b.ValueKind == JsonValueKind.Object && b.TryGetProperty("topLevel", out var top) && top.GetBoolean()) { Stack(id, 0); o.Append('\n'); } return o.ToString();
    }
    static readonly Dictionary<string, string> Words = """
        event_whenflagclicked|when green flag clicked
        event_whenkeypressed|when {KEY_OPTION} key pressed
        event_whenthisspriteclicked|when this sprite clicked
        event_whenstageclicked|when stage clicked
        event_whenbackdropswitchesto|when backdrop switches to {BACKDROP}
        event_whengreaterthan|when {WHENGREATERTHANMENU} > {VALUE}
        event_whenbroadcastreceived|when I receive {BROADCAST_OPTION}
        event_broadcast|broadcast {BROADCAST_INPUT}
        event_broadcastandwait|broadcast {BROADCAST_INPUT} and wait
        control_wait|wait {DURATION} seconds
        control_repeat|repeat {TIMES}
        control_forever|forever
        control_if|if {CONDITION} then
        control_if_else|if {CONDITION} then
        control_wait_until|wait until {CONDITION}
        control_repeat_until|repeat until {CONDITION}
        control_while|while {CONDITION}
        control_for_each|for each {VARIABLE} in {VALUE}
        control_stop|stop {STOP_OPTION}
        control_start_as_clone|when I start as a clone
        control_create_clone_of|create clone of {CLONE_OPTION}
        control_delete_this_clone|delete this clone
        motion_movesteps|move {STEPS} steps
        motion_turnright|turn right {DEGREES} degrees
        motion_turnleft|turn left {DEGREES} degrees
        motion_goto|go to {TO}
        motion_gotoxy|go to x: {X} y: {Y}
        motion_glideto|glide {SECS} secs to {TO}
        motion_glidesecstoxy|glide {SECS} secs to x: {X} y: {Y}
        motion_pointindirection|point in direction {DIRECTION}
        motion_pointtowards|point towards {TOWARDS}
        motion_changexby|change x by {DX}
        motion_setx|set x to {X}
        motion_changeyby|change y by {DY}
        motion_sety|set y to {Y}
        motion_ifonedgebounce|if on edge, bounce
        motion_setrotationstyle|set rotation style {STYLE}
        motion_xposition|(x position)
        motion_yposition|(y position)
        motion_direction|(direction)
        looks_sayforsecs|say {MESSAGE} for {SECS} seconds
        looks_say|say {MESSAGE}
        looks_thinkforsecs|think {MESSAGE} for {SECS} seconds
        looks_think|think {MESSAGE}
        looks_switchcostumeto|switch costume to {COSTUME}
        looks_nextcostume|next costume
        looks_switchbackdropto|switch backdrop to {BACKDROP}
        looks_nextbackdrop|next backdrop
        looks_changesizeby|change size by {CHANGE}
        looks_setsizeto|set size to {SIZE} %
        looks_changeeffectby|change {EFFECT} effect by {CHANGE}
        looks_seteffectto|set {EFFECT} effect to {VALUE}
        looks_cleargraphiceffects|clear graphic effects
        looks_show|show
        looks_hide|hide
        looks_gotofrontback|go to {FRONT_BACK} layer
        looks_goforwardbackwardlayers|go {FORWARD_BACKWARD} {NUM} layers
        looks_costumenumbername|(costume {NUMBER_NAME})
        looks_backdropnumbername|(backdrop {NUMBER_NAME})
        looks_size|(size)
        sound_playuntildone|play sound {SOUND_MENU} until done
        sound_play|start sound {SOUND_MENU}
        sound_stopallsounds|stop all sounds
        sound_changeeffectby|change {EFFECT} effect by {VALUE}
        sound_seteffectto|set {EFFECT} effect to {VALUE}
        sound_cleareffects|clear sound effects
        sound_changevolumeby|change volume by {VOLUME}
        sound_setvolumeto|set volume to {VOLUME} %
        sound_volume|(volume)
        sensing_touchingobject|<touching {TOUCHINGOBJECTMENU}?>
        sensing_touchingcolor|<touching colour {COLOR}?>
        sensing_coloristouchingcolor|<colour {COLOR} is touching {COLOR2}?>
        sensing_distanceto|(distance to {DISTANCETOMENU})
        sensing_askandwait|ask {QUESTION} and wait
        sensing_answer|(answer)
        sensing_keypressed|<key {KEY_OPTION} pressed?>
        sensing_mousedown|<mouse down?>
        sensing_mousex|(mouse x)
        sensing_mousey|(mouse y)
        sensing_setdragmode|set drag mode {DRAG_MODE}
        sensing_loudness|(loudness)
        sensing_timer|(timer)
        sensing_resettimer|reset timer
        sensing_of|({PROPERTY} of {OBJECT})
        sensing_current|(current {CURRENTMENU})
        sensing_dayssince2000|(days since 2000)
        sensing_username|(username)
        operator_add|({NUM1} + {NUM2})
        operator_subtract|({NUM1} - {NUM2})
        operator_multiply|({NUM1} * {NUM2})
        operator_divide|({NUM1} / {NUM2})
        operator_random|(pick random {FROM} to {TO})
        operator_gt|<{OPERAND1} > {OPERAND2}>
        operator_lt|<{OPERAND1} < {OPERAND2}>
        operator_equals|<{OPERAND1} = {OPERAND2}>
        operator_and|<{OPERAND1} and {OPERAND2}>
        operator_or|<{OPERAND1} or {OPERAND2}>
        operator_not|<not {OPERAND}>
        operator_join|(join {STRING1} {STRING2})
        operator_letter_of|(letter {LETTER} of {STRING})
        operator_length|(length of {STRING})
        operator_contains|<{STRING1} contains {STRING2}?>
        operator_mod|({NUM1} mod {NUM2})
        operator_round|(round {NUM})
        operator_mathop|({OPERATOR} of {NUM})
        data_setvariableto|set {VARIABLE} to {VALUE}
        data_changevariableby|change {VARIABLE} by {VALUE}
        data_showvariable|show variable {VARIABLE}
        data_hidevariable|hide variable {VARIABLE}
        data_addtolist|add {ITEM} to {LIST}
        data_deleteoflist|delete {INDEX} of {LIST}
        data_deletealloflist|delete all of {LIST}
        data_insertatlist|insert {ITEM} at {INDEX} of {LIST}
        data_replaceitemoflist|replace item {INDEX} of {LIST} with {ITEM}
        data_itemoflist|(item {INDEX} of {LIST})
        data_itemnumoflist|(item # of {ITEM} in {LIST})
        data_lengthoflist|(length of {LIST})
        data_listcontainsitem|<{LIST} contains {ITEM}?>
        procedures_definition|define {custom_block}
        """.Split('\n').Select(l => l.Split('|', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0].Trim(), p => p[1].TrimEnd());
}

/// The Java part of Android apps: dex2jar makes it ordinary Java again, and Vineflower turns that into source.
public static class Dex
{
    static readonly Regex Library = new(@"^(androidx?|kotlinx?|com/(google|facebook|android|unity3d|applovin|ironsource|vungle|adcolony|chartboost|bytedance|tapjoy|appsflyer|adjust|onesignal|squareup|crashlytics|flurry|mopub|inmobi|mbridge|fyber|amazon|microsoft|huawei|samsung|epicgames/unreal|yoyogames)|org/(apache|json|jetbrains|intellij|chromium|godotengine|libsdl|cocos2dx|haxe|love2d|fmod|checkerframework|reactivestreams|koin)|io/(reactivex|sentry|grpc)|okhttp3|okio|retrofit2|dagger|javax|bolts|junit|butterknife)/");
    public static void Run(Job job, string root)
    {
        var dex = Directory.EnumerateFiles(root, "classes*.dex", SearchOption.AllDirectories).ToList(); if (dex.Count == 0) return; var lib = Path.GetDirectoryName(Tools.Own("dex2jar", "x"))!; if (Tools.Java == null || !Directory.Exists(lib)) { job.Skip(Tools.Java == null ? "Java isn't installed, so the app's Java code couldn't be turned back into source." : "dex2jar is missing from the program's tools folder."); return; }
        var temp = job.Temp("dex");
        try
        {
            var one = Path.Combine(temp, "app.jar"); long left = 0; var have = new HashSet<string>(); job.Step("Android code to Java");
            using (var o = ZipFile.Open(one, ZipArchiveMode.Create)) for (int i = 0; i < dex.Count; i++)
            {
                var part = Path.Combine(temp, i + ".jar"); string last = ""; Tools.Run(Tools.Java, ["-Xmx2G", "-cp", Path.Combine(lib, "*"), "com.googlecode.dex2jar.tools.Dex2jarCmd", "-f", "-n", "-o", part, dex[i]], l => last = l, temp); job.Progress(i + 1, dex.Count); if (!File.Exists(part)) { job.Failed("Android code", $"{Path.GetFileName(dex[i])}: {last}"); continue; }
                using var z = ZipFile.OpenRead(part); foreach (var e in z.Entries) { if (!e.FullName.EndsWith(".class") || !have.Add(e.FullName)) continue; if (!job.Wants(Want.Libraries) && Library.IsMatch(e.FullName)) { left++; continue; } using var i1 = e.Open(); using var o1 = o.CreateEntry(e.FullName, CompressionLevel.Fastest).Open(); i1.CopyTo(o1); }
            }
            if (left > 0) job.Note($"{left:n0} classes of Android's own and other public libraries were left out."); if (have.Count == left) { job.Skip("The app has no Java code of its own."); return; } Packs.JavaSource(job, one);
        }
        finally { Job.Drop(temp); }
    }
}
