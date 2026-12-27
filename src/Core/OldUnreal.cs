using UELib;
using UELib.Core;
using UELib.Engine;

namespace GameDumper;

/// Unreal Engine 1 to 3: UnrealScript source from the packages, through UELib.
public static class OldUnreal
{
    public static void Run(Job job, Game g)
    {
        long n = 0; var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); job.Step("Packages"); var said = Console.Out; Console.SetOut(TextWriter.Null); var table = Natives(g.Root);
        foreach (var f in g.Archives)
        {
            job.Progress(n++, g.Archives.Count); var name = Path.GetFileNameWithoutExtension(f);
            try
            {
                using var p = UnrealLoader.LoadPackage(f, FileAccess.Read);
                if (p.Summary.CompressedChunks is { Count: > 0 } && p.Summary.CompressionFlags != 0) { job.Failed("package", $"{Path.GetFileName(f)}: compressed as a whole, not supported"); job.Note("Some packages are compressed as a whole. Unpack them with Gildor's Unreal Package Decompressor, then dump the result."); continue; }
                p.NTLPackage = table; p.InitializePackage(); var mine = p.Objects.Where(o => o.ExportTable != null).ToList();
                foreach (var o in mine)
                {
                    try
                    {
                        if (o is UClass c && job.Wants(Want.Code)) { var s = c.Decompile(); if (s.Length > 0) job.Write($"Code/{name}/{c.Name}.uc", s, "classes"); }
                        else if (o is UTextBuffer t && job.Wants(Want.Code) && t.ScriptText is { Length: > 0 } src) job.Write($"Code/{name}/original/{o.Outer?.Name ?? o.Name}.uc", src.Replace("\r\n", "\n"), "original sources");
                        else if (o is USound u && job.Wants(Want.Audio)) { u.Load(); if (u.CanExport()) { using var m = new MemoryStream(); u.SerializeExport("", m); var d = m.ToArray(); if (d.Length > 0) job.Write($"Audio/{name}/{Group(o)}{o.Name}{Sound.Ext(d)}", d, "sounds"); } }
                        else if (o is UTexture x && o.Class?.Name == "Texture" && job.Wants(Want.Images)) Picture(job, p, x, $"Images/{name}/{Group(o)}{o.Name}.png");
                    }
                    catch (Exception e) { job.Failed(o.GetType().Name.TrimStart('U').ToLowerInvariant(), $"{name}.{o.Name}", e); }
                }
                if (job.Wants(Want.Data)) { job.Write($"Data/{name}.txt", string.Join("\n", mine.Select(o => $"{o.Class?.Name ?? "Class"} {o.GetPath()}")) + "\n"); job.Count("objects", mine.Count); }
                if (seen.Add("v")) job.Fact("Package version", $"{p.Summary.Version}/{p.Summary.LicenseeVersion}, game build {p.Build}");
            }
            catch (Exception e) { job.Failed("package", Path.GetFileName(f), e); }
        }
        Console.SetOut(said); job.Progress(1, 1);
        if (table.NativeTokenMap.Count == 0 && job.Wants(Want.Code)) job.Note("Core.u wasn't found beside the packages, so operators and built-in functions appear as numbers, such as __NFUN_130__.");
    }

    /// Packages sort their content into groups; they become folders.
    static string Group(UObject o) { var s = ""; for (var g = o.Outer; g != null; g = g.Outer) s = g.Name + "/" + s; return s; }

    static void Picture(Job job, UnrealPackage p, UTexture t, string to)
    {
        t.Load(); if (t.Mips is not { Count: > 0 } mips) return; var mip = mips[0]; mip.Data.LoadData(p.Stream); var d = mip.Data.ElementData; int w = mip.USize, h = mip.VSize; if (d is not { Length: > 0 } || w <= 0 || h <= 0) return; string? Of(string n) => t.Properties?.FirstOrDefault(q => q.Name == n)?.Value;
        var fmt = Of("Format") ?? "0"; byte[]? px;
        if (d.Length == w * h && (Of("Palette") is { } pal))
        {
            var path = pal.Split('\'').ElementAtOrDefault(1) ?? pal; var c = t.Palette ?? p.Objects.OfType<UPalette>().FirstOrDefault(q => q.GetPath().EndsWith(path, StringComparison.OrdinalIgnoreCase)) ?? p.Objects.OfType<UPalette>().FirstOrDefault(q => path.EndsWith("." + q.Name, StringComparison.OrdinalIgnoreCase)); if (c == null) { job.Failed("image", $"{to}: its palette is in another package"); return; }
            c.Load(); bool holes = Of("bMasked") == "true"; px = new byte[d.Length * 4]; for (int i = 0; i < d.Length; i++) { var k = c.Colors[d[i]]; px[i * 4] = k.R; px[i * 4 + 1] = k.G; px[i * 4 + 2] = k.B; px[i * 4 + 3] = (byte)(holes && d[i] == 0 ? 0 : 255); }
        }
        else if (d.Length == w * h * 4) { px = d; for (int i = 0; i < d.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]); }
        else if (d.Length == Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 8) px = AssetsTools.NET.Texture.TextureFile.DecodeManagedData(d, AssetsTools.NET.Texture.TextureFormat.DXT1, w, h, false);
        else if (d.Length == Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 16) px = fmt is "7" or "TEXF_DXT3" ? Xnb.Dxt3(d, w, h) : AssetsTools.NET.Texture.TextureFile.DecodeManagedData(d, AssetsTools.NET.Texture.TextureFormat.DXT5, w, h, false);
        else { job.Failed("image", $"{to}: format {fmt} isn't supported"); return; }
        if (px == null) { job.Failed("image", to); return; } Png.Save(job.PathFor(to), px, w, h, false); job.Count("images");
    }

    /// Scripts name built-in functions and operators by number. The names are in the game's own Core.u and Engine.u.
    static NativesTablePackage Natives(string root)
    {
        var l = new Dictionary<ushort, NativeTableItem>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(root, "*.u*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6 }).Where(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant() is "core" or "engine").Where(Is))
            {
                try
                {
                    using var p = UnrealLoader.LoadPackage(f, FileAccess.Read); p.NTLPackage = new NativesTablePackage { NativeTableList = [], NativeTokenMap = [] }; p.InitializePackage();
                    foreach (var fn in p.Objects.OfType<UFunction>().Where(x => x.ExportTable != null && x.NativeToken > 0)) l.TryAdd(fn.NativeToken, new NativeTableItem(fn));
                }
                catch { }
            }
        }
        catch { }
        return new NativesTablePackage { NativeTableList = l.Values.ToList(), NativeTokenMap = l };
    }
    public static bool Is(string f) { var h = Bin.Head(f, 4); return h.Length == 4 && (BitConverter.ToUInt32(h) is 0x9E2A83C1 or 0xC1832A9E); }
}
