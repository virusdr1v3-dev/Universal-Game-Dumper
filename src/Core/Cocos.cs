using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace GameDumper;

/// Cocos2d-x keeps its content as loose files. Pictures are packed into sheets with a .plist that says where each one is.
public static class Cocos
{
    static readonly string[] Sounds = [".ogg", ".mp3", ".wav", ".m4a"], Texts = [".plist", ".json", ".fnt", ".xml", ".txt", ".csv", ".tmx", ".csb"];

    public static void Run(Job job, Game g)
    {
        var root = Path.GetDirectoryName(g.Exe) ?? g.Root; var res = new[] { "Resources", "res", "assets" }.Select(d => Path.Combine(root, d)).FirstOrDefault(Directory.Exists) ?? root;
        var code = new System.Collections.Concurrent.ConcurrentBag<string>(); var files = Directory.EnumerateFiles(res, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).ToList(); job.Step("Images, sound and data"); long n = 0;
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Job.Threads }, f =>
        {
            var rel = Path.GetRelativePath(res, f).Replace('\\', '/'); var ext = Path.GetExtension(f).ToLowerInvariant();
            try
            {
                if (ext is ".png" or ".jpg" or ".jpeg" or ".webp") { if (job.Wants(Want.Images)) { File.Copy(f, job.PathFor("Images/" + rel), true); job.Count("images"); } }
                else if (Sounds.Contains(ext)) { if (job.Wants(Want.Audio)) { File.Copy(f, job.PathFor("Audio/" + rel), true); job.Count("sounds"); } }
                else if (Textures.Odd.Contains(ext)) { if (job.Wants(Want.Images)) { Textures.Read(File.ReadAllBytes(f), ext).Save(job.PathFor("Images/" + (rel.EndsWith(".pvr.ccz", StringComparison.OrdinalIgnoreCase) ? rel[..^8] : rel[..^4]) + ".png")); job.Count("images"); } }
                else if (ext is ".lua" or ".luac" or ".js" or ".jsc") { if (job.Wants(Want.Code)) { var to = job.PathFor("Code/" + rel); File.Copy(f, to, true); job.Count("scripts"); if (Lua.Compiled(Bin.Head(f, 5)) != null) code.Add(to); else if (ext == ".luac" || ext == ".jsc") job.Failed("compiled script", rel + " is encrypted with the game's own key, or of a kind that can't be turned back"); } }
                else if (Texts.Contains(ext))
                {
                    if (job.Wants(Want.Data)) { File.Copy(f, job.PathFor("Data/" + rel), true); job.Count("data files"); }
                    if (ext == ".plist" && job.Wants(Want.Images) && Best(f)) Cut(job, f, rel);
                }
            }
            catch (Exception e) { job.Failed("file", rel, e); }
            job.Progress(Interlocked.Increment(ref n), files.Count);
        });
        if (!code.IsEmpty) Lua.Folder(job, code.ToList());
    }

    /// The same sheet is often there in three sizes: name, name-hd and name-uhd. Only the largest is cut.
    static bool Best(string f) { var stem = f[..^6]; if (stem.EndsWith("-uhd")) return true; if (stem.EndsWith("-hd")) return !File.Exists(stem[..^3] + "-uhd.plist"); return !File.Exists(stem + "-uhd.plist") && !File.Exists(stem + "-hd.plist"); }

    static object? Value(XmlElement e)
    {
        switch (e.Name)
        {
            case "dict": { var d = new Dictionary<string, object?>(); string? k = null; foreach (var c in e.ChildNodes.OfType<XmlElement>()) if (c.Name == "key") k = c.InnerText; else if (k != null) { d[k] = Value(c); k = null; } return d; }
            case "array": return e.ChildNodes.OfType<XmlElement>().Select(Value).ToList(); case "true": return true; case "false": return false; case "integer" or "real": return double.Parse(e.InnerText, CultureInfo.InvariantCulture); default: return e.InnerText;
        }
    }
    static double[] Numbers(object? s) => Regex.Matches(s as string ?? "", @"-?\d+(\.\d+)?").Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();

    static void Cut(Job job, string plist, string rel)
    {
        var doc = new XmlDocument { XmlResolver = null }; using (var r = XmlReader.Create(new StringReader(File.ReadAllText(plist).TrimStart('\uFEFF', ' ', '\r', '\n', '\t')), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore })) doc.Load(r);
        if (doc.DocumentElement?.ChildNodes.OfType<XmlElement>().FirstOrDefault() is not { Name: "dict" } top || Value(top) is not Dictionary<string, object?> d || d.GetValueOrDefault("frames") is not Dictionary<string, object?> frames) return;
        var meta = d.GetValueOrDefault("metadata") as Dictionary<string, object?>; int form = (int)(meta?.GetValueOrDefault("format") as double? ?? 0); var dir = Path.GetDirectoryName(plist)!;
        var sheet = new[] { meta?.GetValueOrDefault("realTextureFileName") as string, meta?.GetValueOrDefault("textureFileName") as string, Path.GetFileNameWithoutExtension(plist) + ".png" }.Where(x => x != null).SelectMany(x => new[] { x!, Path.ChangeExtension(x!, ".png"), Path.ChangeExtension(x!, ".pvr.ccz"), Path.ChangeExtension(x!, ".pvr") }).Select(x => Path.Combine(dir, Path.GetFileName(x))).FirstOrDefault(x => File.Exists(x) && Path.GetExtension(x).ToLowerInvariant() is ".png" or ".ccz" or ".pvr" or ".webp" or ".jpg");
        if (sheet == null) { if (frames.Count > 0) job.Failed("sprite sheet", $"{rel}: its picture is missing or of an unsupported kind"); return; }
        var pic = Textures.Read(File.ReadAllBytes(sheet), Path.GetExtension(sheet)); using var img = Image.LoadPixelData<Rgba32>(pic.Px, pic.W, pic.H); var to = $"Images/Sprites/{Path.ChangeExtension(rel, null)}/";
        foreach (var (name, v) in frames)
        {
            if (v is not Dictionary<string, object?> f) continue;
            try
            {
                double[] q, full, at; bool turn;
                if (form == 3) { q = Numbers(f.GetValueOrDefault("textureRect")); full = Numbers(f.GetValueOrDefault("spriteSourceSize")); at = Numbers(f.GetValueOrDefault("spriteOffset")); turn = f.GetValueOrDefault("textureRotated") is true; var size = Numbers(f.GetValueOrDefault("spriteSize")); if (size.Length == 2) q = [q[0], q[1], size[0], size[1]]; }
                else if (form is 1 or 2) { q = Numbers(f.GetValueOrDefault("frame")); full = Numbers(f.GetValueOrDefault("sourceSize")); at = Numbers(f.GetValueOrDefault("offset")); turn = f.GetValueOrDefault("rotated") is true; }
                else { double N(string k) => f.GetValueOrDefault(k) as double? ?? 0; q = [N("x"), N("y"), N("width"), N("height")]; full = [N("originalWidth"), N("originalHeight")]; at = [N("offsetX"), N("offsetY")]; turn = false; }
                int w = (int)q[2], h = (int)q[3]; if (w <= 0 || h <= 0) continue; var area = new Rectangle((int)q[0], (int)q[1], turn ? h : w, turn ? w : h); area.Intersect(new Rectangle(0, 0, img.Width, img.Height)); if (area.Width <= 0 || area.Height <= 0) throw new InvalidDataException("It lies outside the sheet.");
                using var one = img.Clone(c => { c.Crop(area); if (turn) c.Rotate(RotateMode.Rotate270); });
                // The empty edge was cut off when the sheet was made; it's put back so animations line up.
                if (full.Length == 2 && at.Length == 2 && full[0] >= w && full[1] >= h && (full[0] > w || full[1] > h) && full[0] <= 8192 && full[1] <= 8192)
                { using var big = new Image<Rgba32>((int)Math.Ceiling(full[0]), (int)Math.Ceiling(full[1])); int x = (int)Math.Round((full[0] - w) / 2 + at[0]), y = (int)Math.Round((full[1] - h) / 2 - at[1]); big.Mutate(c => c.DrawImage(one, new Point(Math.Clamp(x, 0, big.Width - w), Math.Clamp(y, 0, big.Height - h)), 1f)); Save(big); }
                else Save(one);
                void Save(Image<Rgba32> i) { var px = new byte[i.Width * i.Height * 4]; i.CopyPixelDataTo(px); Png.Save(job.PathFor(to + Path.ChangeExtension(name, null) + ".png"), px, i.Width, i.Height, false); job.Count("sprites"); }
            }
            catch (Exception e) { job.Failed("sprite", $"{rel}: {name}", e); }
        }
    }
}
