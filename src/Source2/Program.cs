using System.Text;
using SkiaSharp;
using SteamDatabase.ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.IO;
using ValveResourceFormat.ResourceTypes;

// source2 <archive.vpk or folder> <output> <images,audio,models,data>
// Tells Game Dumper what happens in lines: progress a b | made kind | failed file: reason
var want = args[2].Split(',').ToHashSet(); var outDir = Path.GetFullPath(args[1]); var gate = new object(); var say = Console.Out; Console.SetOut(TextWriter.Null); Console.OutputEncoding = Encoding.UTF8;
void Say(string s) { lock (gate) { say.WriteLine(s); say.Flush(); } }
string Clean(string p) => string.Join(Path.DirectorySeparatorChar, p.Split('/', '\\').Where(x => x is not ("" or "." or "..")).Select(x => new string(x.Select(c => c < 32 || "<>:\"|?*".Contains(c) ? '_' : c).ToArray()).TrimEnd('.', ' ')));
string At(string kind, string rel) { var f = Path.Combine(outDir, kind, Clean(rel)); Directory.CreateDirectory(Path.GetDirectoryName(f)!); return f; }

var list = new List<(string name, Func<Stream> open)>(); GameFileLoader? loader = null; Package? pak = null;
if (File.Exists(args[0]))
{
    pak = new Package(); pak.OptimizeEntriesForBinarySearch(StringComparison.OrdinalIgnoreCase); pak.Read(args[0]);
    foreach (var e in pak.Entries!.Values.SelectMany(x => x)) if (Kind(e.GetFullPath()) is { } k && want.Contains(k)) list.Add((e.GetFullPath(), () => GameFileLoader.GetPackageEntryStream(pak, e)));
}
else foreach (var f in Directory.EnumerateFiles(args[0], "*_c", SearchOption.AllDirectories)) if (Kind(f) is { } k && want.Contains(k)) list.Add((Path.GetRelativePath(args[0], f).Replace('\\', '/'), () => File.OpenRead(f)));
loader = new GameFileLoader(pak, args[0]);

static string? Kind(string n) => Path.GetExtension(n).ToLowerInvariant() switch
{
    ".vtex_c" => "images", ".vsnd_c" => "audio", ".vmdl_c" => "models",
    ".vxml_c" or ".vcss_c" or ".vjs_c" or ".vts_c" or ".vdata_c" or ".vents_c" or ".vsndevts_c" or ".vpulse_c" or ".vmat_c" or ".vpcf_c" or ".vsurf_c" or ".vsndstck_c" or ".vcdlist_c" or ".vagrp_c" or ".vanmgrph_c" or ".vpost_c" or ".vmix_c" or ".vtxt_c" or ".vsvg_c" or ".vnmgraph_c" => "data", _ => null
};

int n = 0; Say($"progress 0 {list.Count}");
Parallel.ForEach(list, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, x =>
{
    var (name, open) = x; var kind = Kind(name)!; var stem = name[..^Path.GetExtension(name).Length];
    try
    {
        using var s = open(); using var r = new Resource { FileName = name }; r.Read(s);
        switch (kind)
        {
            case "images": { using var b = ((Texture)r.DataBlock!).GenerateBitmap(); using var d = b.Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidDataException("The image couldn't be saved."); using var o = File.Create(At("Images", stem + ".png")); d.SaveTo(o); break; }
            case "audio": { var snd = (Sound)r.DataBlock!; var ext = snd.SoundType.ToString().ToLowerInvariant(); File.WriteAllBytes(At("Audio", stem + "." + ext), snd.GetSound()); break; }
            case "models": { new GltfModelExporter(loader) { ExportMaterials = true, AdaptTextures = true, ProgressReporter = new Progress<string>(_ => { }) }.Export(r, At("Models", stem + ".glb"), default); break; }
            default:
            {
                using var c = FileExtract.Extract(r, loader); var ext = FileExtract.GetExtension(r) ?? Path.GetExtension(name)[1..^2]; if (c.Data != null) File.WriteAllBytes(At("Data", stem + "." + ext), c.Data);
                foreach (var f in c.SubFiles) if (f.Extract?.Invoke() is { } b) File.WriteAllBytes(At("Data", Path.GetDirectoryName(stem) + "/" + f.FileName), b); if (c.Data == null && c.SubFiles.Count == 0) throw new InvalidDataException("Nothing readable inside."); break;
            }
        }
        Say("made " + kind);
    }
    catch (Exception e) { while (e.InnerException != null) e = e.InnerException; Say($"failed {name}: {e.Message.ReplaceLineEndings(" ")}"); }
    int k = Interlocked.Increment(ref n); if ((k & 7) == 0 || k == list.Count) Say($"progress {k} {list.Count}");
});
Say("finished");
