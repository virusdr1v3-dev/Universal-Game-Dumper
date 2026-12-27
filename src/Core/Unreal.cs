using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets.Exports.Sound;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Formats.Meshes;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Sounds;
using CUE4Parse_Conversion.Textures;
using Newtonsoft.Json;

namespace GameDumper;

/// Unreal Engine 4 and 5 archives, through CUE4Parse.
public static class Unreal
{
    /// The .pak footer and the .utoc header both say whether the archive is encrypted.
    public static bool LooksEncrypted(string path)
    {
        using var f = Bin.Open(path);
        if (path.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase))
        {
            if (f.Length < 144) return false; f.Position = 80; var flags = f.ReadByte(); return (flags & 2) != 0;
        }
        foreach (var size in new[] { 221, 222, 189, 61, 45, 253 }) // footer sizes of the known versions
        {
            if (f.Length < size) continue; f.Position = f.Length - size; var b = f.Bytes(21);
            if (BitConverter.ToUInt32(b, 17) == 0x5A6F12E1) return b[16] == 1;
        }
        return false;
    }

    static EGame Version(string v, Job job)
    {
        var p = v.Split('.');
        if (p.Length >= 2 && Enum.TryParse<EGame>($"GAME_UE{p[0]}_{p[1]}", out var g)) return g;
        job.Note("The Unreal version couldn't be read from the exe, so the newest one is assumed. If images or data are missing, that is why.");
        return EGame.GAME_UE5_LATEST;
    }

    public static void Run(Job job, Game g)
    {
        Serilog.Log.Logger = new Serilog.LoggerConfiguration().CreateLogger();
        job.Step("Opening archives");
        using var p = new DefaultFileProvider(g.Data!, SearchOption.AllDirectories, new VersionContainer(Version(g.Version, job)), StringComparer.OrdinalIgnoreCase);
        p.ReadScriptData = job.Wants(Want.Code);
        p.Initialize(); p.Mount();
        if (job.Key != null)
        {
            try { foreach (var guid in p.RequiredKeys.Append(new FGuid()).Distinct().ToList()) p.SubmitKey(guid, new FAesKey(job.Key.StartsWith("0x") ? job.Key : "0x" + job.Key)); }
            catch (Exception e) { throw new DumpException("That key isn't valid. It should be 64 letters and digits, with or without 0x in front. (" + e.Message + ")"); }
        }
        if (p.UnloadedVfs.Count > 0)
        {
            if (p.MountedVfs.Count == 0) throw new DumpException(job.Key == null ? "The archives are encrypted. Type the game's AES key and start again." : "The key doesn't open these archives. Check it and start again.");
            job.Note($"{p.UnloadedVfs.Count} of {p.UnloadedVfs.Count + p.MountedVfs.Count} archives couldn't be opened, because they are encrypted." + (job.Key == null ? "" : " The key you gave doesn't open them."));
        }
        try { p.PostMount(); } catch { }
        if (job.Mappings != null)
        {
            if (!File.Exists(job.Mappings)) throw new DumpException("The mappings file doesn't exist.");
            try { p.MappingsContainer = new FileUsmapTypeMappingsProvider(job.Mappings); } catch (Exception e) { throw new DumpException("The mappings file couldn't be read: " + e.Message); }
        }

        var files = p.Files.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Select(k => p.Files[k]).ToList(); // patches replace what they change
        File.WriteAllLines(job.PathFor("files.txt"), files.Select(f => f.Path).Order(StringComparer.OrdinalIgnoreCase));
        long done = 0;
        if (job.Wants(Want.Files))
        {
            job.Step("Original files");
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Job.Threads }, f =>
            {
                try { File.WriteAllBytes(job.PathFor("Files/" + f.Path), f.Read()); job.Count("files"); } catch (Exception e) { job.Failed("file", f.Path, e); }
                job.Progress(Interlocked.Increment(ref done), files.Count);
            });
        }

        job.Step("Text and settings");
        var plain = files.Where(f => f.Extension.ToLowerInvariant() is "ini" or "json" or "txt" or "csv" or "xml" or "locres" or "uproject" or "uplugin").ToList(); done = 0;
        if (job.Wants(Want.Data)) foreach (var f in plain)
        {
            try
            {
                if (f.Extension.Equals("locres", StringComparison.OrdinalIgnoreCase)) { using var a = f.CreateReader(); job.Write($"Data/{f.PathWithoutExtension}.json", JsonConvert.SerializeObject(new CUE4Parse.UE4.Localization.FTextLocalizationResource(a), Formatting.Indented), "text files"); }
                else job.Write("Data/" + f.Path, f.Read(), "text files");
            }
            catch (Exception e) { job.Failed("text", f.Path, e); }
            job.Progress(++done, plain.Count);
        }

        if (!job.Wants(Want.Images | Want.Audio | Want.Models | Want.Data | Want.Code)) return;
        job.Step("Images, sound and data");
        var packs = files.Where(f => f.IsUePackage).ToList(); done = 0; long noMap = 0;
        long good = 0; bool hopeless = false;
        Parallel.ForEach(packs, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Job.Threads / 2 + 1) }, (f, loop) =>
        {
            // Without mappings a modern game fails on nearly every asset; there is no point in trying a million of them.
            if (p.MappingsContainer == null && Interlocked.Read(ref noMap) > 300 && Interlocked.Read(ref noMap) > Interlocked.Read(ref good) * 20) { hopeless = true; loop.Stop(); return; }
            try { Package(job, p, f); Interlocked.Increment(ref good); } catch (Exception e) { if (IsMapping(e)) Interlocked.Increment(ref noMap); job.Failed("asset", f.Path, e); }
            job.Progress(Interlocked.Increment(ref done), packs.Count);
        });
        if (hopeless) job.Note("This game's images, sound and data can only be read with a mappings file (.usmap) made for its current version. Choose one and start again. Original files can be dumped without it.");
        else if (noMap > 0) job.Note($"{noMap} assets need a mappings file (.usmap) for this game. Add one and start again to read them.");
    }
    static bool IsMapping(Exception? e) { for (; e != null; e = e.InnerException) if (e.Message.Contains("mapping", StringComparison.OrdinalIgnoreCase)) return true; return false; }

    static readonly ExportOptions Mesh = new(EMeshFormat.Gltf2, ENaniteMeshFormat.NoNanite, EMeshQuality.Highest, exportMaterials: false);

    static void Package(Job job, DefaultFileProvider p, GameFile f)
    {
        var pkg = p.LoadPackage(f); var stem = f.PathWithoutExtension; var name0 = stem; bool written = false;
        var exports = pkg.GetExports().ToList();
        foreach (var e in exports)
        {
            var name = exports.Count > 1 && !stem.EndsWith("/" + e.Name, StringComparison.OrdinalIgnoreCase) ? $"{stem}.{e.Name}" : stem; name0 = name;
            switch (e)
            {
                case UTexture t when job.Wants(Want.Images):
                    var ct = t.Decode(new ExportOptions()); if (ct == null) { job.Failed("image", name); break; }
                    var data = ct.Encode(new ExportOptions(), out var ext); job.Write($"Images/{name}.{ext.TrimStart('.')}", data, "images"); written = true; break;
                case USoundWave w when job.Wants(Want.Audio):
                    w.Decode(true, out var fmt, out var snd); if (snd is { Length: > 0 }) { job.Write($"Audio/{name}.{fmt.ToLowerInvariant()}", snd, "sounds"); written = true; } else job.Failed("sound", name); break;
                case UStaticMesh m when job.Wants(Want.Models):
                    try { using var dto = new StaticMeshDto(m, Mesh); Model(new GltfMeshFormat().BuildStaticMesh(e.Name, name, Mesh, dto)); } catch (Exception x) { job.Failed("model", name, x); } break;
                case USkeletalMesh m when job.Wants(Want.Models):
                    try { using var dto = new SkeletalMeshDto(m, Mesh); Model(new GltfMeshFormat().BuildSkeletalMesh(e.Name, name, Mesh, dto)); } catch (Exception x) { job.Failed("model", name, x); } break;
                case UClass c when job.Wants(Want.Code):
                    try { job.Write($"Code/{name}.cpp", c.DecompileBlueprintToPseudo(), "blueprints"); } catch (Exception x) { job.Failed("blueprint", name, x); } break;
            }
        }
        void Model(IReadOnlyList<CUE4Parse_Conversion.ExportFile> l) { foreach (var x in l) job.Write($"Models/{name0}{x.NameSuffix}.{x.Extension.TrimStart('.')}", x.Data, "models"); }
        if (job.Wants(Want.Data) && !written && exports.Count > 0) job.Write($"Data/{stem}.json", JsonConvert.SerializeObject(exports, Formatting.Indented), "data files");
    }
}
