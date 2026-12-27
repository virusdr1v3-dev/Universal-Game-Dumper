using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;

namespace GameDumper;

/// Sprite sheets: one big picture, and a text file that says where each small one is. Cuts them out again.
/// Understood: Sparrow/Starling XML, TexturePacker and Phaser JSON, Aseprite JSON, Adobe Animate sheets, LibGDX and Spine .atlas, and "name = x y w h" lists.
public static class Atlas
{
    public sealed record Region(string Name, int X, int Y, int W, int H, int Turn = 0, int FullW = 0, int FullH = 0, int Left = 0, int Top = 0);
    static readonly EnumerationOptions Deep = new() { RecurseSubdirectories = true, IgnoreInaccessible = true };
    public static bool Maybe(string f) => Path.GetExtension(f).ToLowerInvariant() is ".xml" or ".json" or ".atlas" or ".txt" && new FileInfo(f) is { Length: > 40 and < 64 << 20 };

    /// Looks through a folder and cuts every sheet it finds. "to" is where the sprites go.
    public static void Folder(Job job, string root, string to, Func<string, bool>? keep = null)
    {
        var files = Directory.EnumerateFiles(root, "*", Deep).Where(f => (keep == null || keep(f)) && Maybe(f)).ToList(); if (files.Count == 0) return; var work = new ConcurrentBag<(string sheet, string rel, List<Region> l)>();
        foreach (var f in files) try { foreach (var (sheet, l) in Read(f)) work.Add((sheet, Path.ChangeExtension(Path.GetRelativePath(root, f), null).Replace('\\', '/'), l)); } catch (Exception e) when (e is JsonException or XmlException or FormatException or InvalidDataException or IndexOutOfRangeException or KeyNotFoundException or InvalidOperationException) { }
        if (work.IsEmpty) return; job.Step("Cutting sprite sheets"); long n = 0; var twice = new ConcurrentDictionary<string, byte>();
        Parallel.ForEach(work, new ParallelOptions { MaxDegreeOfParallelism = Job.Threads }, w =>
        {
            try { Cut(job, Load(w.sheet), w.l, $"{to}/{w.rel}{(twice.TryAdd(w.rel, 0) ? "" : "-" + Path.GetFileNameWithoutExtension(w.sheet))}/"); } catch (Exception e) { job.Failed("sprite sheet", w.rel, e); }
            job.Progress(Interlocked.Increment(ref n), work.Count);
        });
    }
    static Pic Load(string f) => Textures.Read(File.ReadAllBytes(f), Path.GetExtension(f));

    public static void Cut(Job job, Pic sheet, List<Region> list, string to)
    {
        foreach (var r in list)
        {
            if (r.W <= 0 || r.H <= 0) continue; if (r.W > 16384 || r.H > 16384) { job.Failed("sprite", $"{to}{r.Name}: its size can't be right"); continue; }
            try
            {
                var one = sheet.Part(r.X, r.Y, r.W, r.H, r.Turn);
                // The empty edge was cut off when the sheet was made; it's put back so animations line up.
                if (r.FullW > 0 && r.FullH > 0 && r.FullW <= 8192 && r.FullH <= 8192 && (r.FullW != r.W || r.FullH != r.H || r.Left != 0 || r.Top != 0)) one = one.Within(r.FullW, r.FullH, r.Left, r.Top);
                one.Save(job.PathFor(to + (Regex.IsMatch(r.Name, @"\.(png|jpg|jpeg|bmp|gif|webp|tga|ase|aseprite)$", RegexOptions.IgnoreCase) ? Path.ChangeExtension(r.Name, null) : r.Name) + ".png")); job.Count("sprites");
            }
            catch (Exception e) { job.Failed("sprite", to + r.Name, e); }
        }
    }

    // ---- reading ------------------------------------------------------------------------------

    public static List<(string sheet, List<Region>)> Read(string f)
    {
        var t = File.ReadAllText(f).TrimStart('\uFEFF', ' ', '\r', '\n', '\t'); var dir = Path.GetDirectoryName(f)!; var stem = Path.GetFileNameWithoutExtension(f); if (t.Length == 0) return [];
        return Path.GetExtension(f).ToLowerInvariant() switch { ".xml" when t[0] == '<' && t.Contains("SubTexture") => Sparrow(t, dir, stem), ".json" when t[0] is '{' or '[' => Json(t, dir, stem), ".atlas" => t[0] is '{' or '[' ? Json(t, dir, stem) : Gdx(t, dir), ".txt" when t[0] is not ('{' or '<') => Packer(t, dir, stem), _ => [] };
    }
    static string? Sheet(string dir, params string?[] names)
    {
        foreach (var n in names) { if (string.IsNullOrWhiteSpace(n)) continue; foreach (var x in new[] { n, Path.GetFileName(n) }) foreach (var e in new[] { "", ".png", ".webp", ".jpg", ".dds", ".pvr", ".pvr.ccz" }) { string p; try { p = Path.Combine(dir, e == "" ? x : Path.ChangeExtension(x, null) + e); } catch { continue; } if (File.Exists(p) && (Textures.Odd.Contains(Path.GetExtension(p)) || Path.GetExtension(p).ToLowerInvariant() is ".png" or ".webp" or ".jpg" or ".jpeg" or ".gif" or ".bmp")) return p; } }
        return null;
    }
    static int I(string? s) => string.IsNullOrEmpty(s) ? 0 : (int)Math.Round(double.Parse(s, CultureInfo.InvariantCulture));

    static List<(string, List<Region>)> Sparrow(string t, string dir, string stem)
    {
        var doc = new XmlDocument { XmlResolver = null }; using (var r = XmlReader.Create(new StringReader(t), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, CheckCharacters = false })) doc.Load(r); var o = new List<(string, List<Region>)>();
        foreach (var a in doc.GetElementsByTagName("TextureAtlas").OfType<XmlElement>())
        {
            var sheet = Sheet(dir, stem + ".png", a.GetAttribute("imagePath")); if (sheet == null) continue; var l = new List<Region>();
            foreach (var s in a.GetElementsByTagName("SubTexture").OfType<XmlElement>())
            {
                // Width and height are those in the sheet, so for a turned sprite they change places.
                int w = I(s.GetAttribute("width")), h = I(s.GetAttribute("height")); bool turn = s.GetAttribute("rotated") == "true"; if (turn) (w, h) = (h, w); int fw = I(s.GetAttribute("frameWidth")), fh = I(s.GetAttribute("frameHeight"));
                l.Add(new(s.GetAttribute("name"), I(s.GetAttribute("x")), I(s.GetAttribute("y")), w, h, turn ? 1 : 0, fw, fh, -I(s.GetAttribute("frameX")), -I(s.GetAttribute("frameY"))));
            }
            o.Add((sheet, l));
        }
        return o;
    }

    static List<(string, List<Region>)> Packer(string t, string dir, string stem)
    {
        var sheet = Sheet(dir, stem + ".png"); if (sheet == null) return []; var l = new List<Region>();
        foreach (var x in t.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) { var m = Regex.Match(x, @"^(.+?)\s*=\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)"); if (!m.Success) return []; l.Add(new(m.Groups[1].Value, I(m.Groups[2].Value), I(m.Groups[3].Value), I(m.Groups[4].Value), I(m.Groups[5].Value))); }
        return [(sheet, l)];
    }

    static List<(string, List<Region>)> Json(string t, string dir, string stem)
    {
        using var d = JsonDocument.Parse(t, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 256 }); var o = new List<(string, List<Region>)>(); if (d.RootElement.ValueKind != JsonValueKind.Object) return o; var root = d.RootElement;
        static int N(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? (int)Math.Round(v.GetDouble()) : 0;
        static string? S(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static bool Yes(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
        void Add(JsonElement frames, string? image)
        {
            var sheet = Sheet(dir, image, stem + ".png"); if (sheet == null) return; var l = new List<Region>();
            void One(string name, JsonElement e)
            {
                if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("frame", out var q) || q.ValueKind != JsonValueKind.Object) return; int fw = 0, fh = 0, left = 0, top = 0;
                if (e.TryGetProperty("sourceSize", out var z)) { fw = N(z, "w"); fh = N(z, "h"); } if (e.TryGetProperty("spriteSourceSize", out var at)) { left = N(at, "x"); top = N(at, "y"); }
                l.Add(new(name, N(q, "x"), N(q, "y"), N(q, "w"), N(q, "h"), Yes(e, "rotated") ? 1 : 0, fw, fh, left, top));
            }
            if (frames.ValueKind == JsonValueKind.Object) foreach (var p in frames.EnumerateObject()) One(p.Name, p.Value); else if (frames.ValueKind == JsonValueKind.Array) { int i = 0; foreach (var e in frames.EnumerateArray()) One(S(e, "filename") ?? S(e, "name") ?? (++i).ToString("0000"), e); }
            if (l.Count > 0) o.Add((sheet, l));
        }
        if (root.TryGetProperty("ATLAS", out var an) && an.ValueKind == JsonValueKind.Object && an.TryGetProperty("SPRITES", out var sp)) // Adobe Animate
        {
            var sheet = Sheet(dir, root.TryGetProperty("meta", out var m) ? S(m, "image") : null, stem + ".png"); if (sheet == null) return o; var l = new List<Region>();
            foreach (var x in sp.EnumerateArray()) if (x.TryGetProperty("SPRITE", out var s)) { bool turn = Yes(s, "rotated"); int w = N(s, "w"), h = N(s, "h"); if (turn) (w, h) = (h, w); l.Add(new(S(s, "name") ?? l.Count.ToString(), N(s, "x"), N(s, "y"), w, h, turn ? 1 : 0)); } o.Add((sheet, l)); return o;
        }
        if (root.TryGetProperty("textures", out var many) && many.ValueKind == JsonValueKind.Array) { foreach (var x in many.EnumerateArray()) if (x.ValueKind == JsonValueKind.Object && x.TryGetProperty("frames", out var fr)) Add(fr, S(x, "image")); return o; } // Phaser 3
        if (root.TryGetProperty("frames", out var f)) Add(f, root.TryGetProperty("meta", out var me) ? S(me, "image") : null); return o;
    }

    static List<(string, List<Region>)> Gdx(string t, string dir)
    {
        var o = new List<(string, List<Region>)>(); List<Region>? l = null; string? sheet = null; string? name = null; var v = new Dictionary<string, int[]>(); string rot = "false"; bool page = true;
        void Done()
        {
            if (name != null && l != null && sheet != null)
            {
                int[] xy = v.GetValueOrDefault("xy") ?? [0, 0], size = v.GetValueOrDefault("size") ?? [0, 0]; if (v.TryGetValue("bounds", out var b) && b.Length > 3) { xy = b[..2]; size = b[2..]; } int[] off = v.GetValueOrDefault("offset") ?? [0, 0], orig = v.GetValueOrDefault("orig") ?? [0, 0]; if (v.TryGetValue("offsets", out var q) && q.Length > 3) { off = q[..2]; orig = q[2..]; } int index = v.TryGetValue("index", out var ix) ? ix[0] : -1;
                // The offset counts from the lower left corner.
                if (size[0] > 0) l.Add(new(name + (index >= 0 ? "_" + index : ""), xy[0], xy[1], size[0], size[1], rot is "true" or "90" ? 2 : rot == "270" ? 1 : rot == "180" ? 3 : 0, orig[0], orig[1], off[0], orig[1] > 0 ? orig[1] - off[1] - size[1] : 0));
            }
            name = null; v.Clear(); rot = "false";
        }
        foreach (var raw in t.Split('\n'))
        {
            var x = raw.Trim(); if (x.Length == 0) { Done(); page = true; continue; } int c = x.IndexOf(':');
            if (c < 0) { Done(); if (page) { sheet = Sheet(dir, x); l = []; if (sheet != null) o.Add((sheet, l)); page = false; } else name = x; continue; }
            if (name == null) continue; var k = x[..c].Trim(); var val = x[(c + 1)..].Trim(); if (k == "rotate") rot = val; else { var n = val.Split(',').Select(p => int.TryParse(p.Trim(), out var i) ? i : 0).ToArray(); v[k] = n; }
        }
        Done(); return o.Where(p => p.Item2.Count > 0).ToList();
    }
}
