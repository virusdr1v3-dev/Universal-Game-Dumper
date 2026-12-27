using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace GameDumper;

/// Unity games made for the browser: one .data package, the code as WebAssembly, and a script that starts it.
public static class UnityWeb
{
    static readonly Regex Data = new(@"\.data(\.unityweb|\.gz|\.br)?$", RegexOptions.IgnoreCase), Wasm = new(@"\.wasm(\.code\.unityweb|\.unityweb|\.gz|\.br)?$", RegexOptions.IgnoreCase), Script = new(@"\.framework\.(js(\.unityweb|\.gz|\.br)?|unityweb)$", RegexOptions.IgnoreCase);
    const string Mark = "UnityWebData1.0\0";

    /// The packages may be packed with gzip or Brotli, whatever their name says.
    static Stream Plain(string f)
    {
        var h = Bin.Head(f, 32); if (h.Starts(Mark) || h.Starts("\0asm")) return Bin.Open(f); if (h is [0x1F, 0x8B, ..]) return new GZipStream(Bin.Open(f), CompressionMode.Decompress);
        try { using var t = new BrotliStream(Bin.Open(f), CompressionMode.Decompress); t.ReadExactly(new byte[16]); return new BrotliStream(Bin.Open(f), CompressionMode.Decompress); } catch { return Bin.Open(f); }
    }
    static byte[] Start(string f, int n) { try { using var s = Plain(f); var b = new byte[n]; int k = s.ReadAtLeast(b, n, false); return b[..k]; } catch { return []; } }

    public static (string data, string? wasm, string? script)? Find(IEnumerable<string> files)
    {
        var l = files.Where(f => Data.IsMatch(f) || Wasm.IsMatch(f) || Script.IsMatch(f)).ToList(); var d = l.FirstOrDefault(f => Data.IsMatch(f) && Start(f, 16).Starts(Mark)); if (d == null) return null;
        var near = l.Where(f => Path.GetDirectoryName(f) == Path.GetDirectoryName(d)).ToList(); return (d, near.FirstOrDefault(f => Wasm.IsMatch(f) && Start(f, 4).Starts("\0asm")), near.FirstOrDefault(f => Script.IsMatch(f)));
    }

    /// Takes the package apart into "to" and returns the same game as if it were installed.
    public static Game Unpack(Job job, Game g, string to)
    {
        job.Step("Unpacking the web package"); var root = Path.GetFullPath(to) + Path.DirectorySeparatorChar; var all = new MemoryStream(); using (var s = Plain(g.Archives[0])) s.CopyTo(all); var b = all.GetBuffer(); int end = BitConverter.ToInt32(b, 16), p = 20;
        while (p + 12 <= end)
        {
            int off = BitConverter.ToInt32(b, p), size = BitConverter.ToInt32(b, p + 4), n = BitConverter.ToInt32(b, p + 8); p += 12; if (n is < 0 or > 4096 || p + n > end || off < 0 || size < 0 || (long)off + size > all.Length) throw new InvalidDataException("The web package is damaged."); var name = Encoding.UTF8.GetString(b, p, n); p += n;
            var full = Path.GetFullPath(Path.Combine(to, string.Join('/', name.Split('/').Select(Job.CleanName)))); if (!full.StartsWith(root)) continue; Directory.CreateDirectory(Path.GetDirectoryName(full)!); using var o = File.Create(full); o.Write(b, off, size);
        }
        var found = Directory.EnumerateFiles(to, "*", SearchOption.AllDirectories).ToList(); var first = found.FirstOrDefault(f => Path.GetFileName(f) is "globalgamemanagers" or "data.unity3d" or "mainData") ?? throw new DumpException("The web package holds no Unity data."); var meta = found.FirstOrDefault(f => Path.GetFileName(f) == "global-metadata.dat"); string code = "";
        if (g.Archives[1].Length > 0) { code = Path.Combine(to, "game.wasm"); using var i = Plain(g.Archives[1]); using var o = File.Create(code); i.CopyTo(o); }
        if (g.Archives[2].Length > 0) try { using var i = Plain(g.Archives[2]); using var r = new StreamReader(i); LibCpp2IL.LibCpp2IlBinaryRegistry.WasmRemappedDynCallFunctions = Cpp2IL.Core.Utils.WasmUtils.ExtractAndParseDynCallRemaps(r.ReadToEnd()); } catch (Exception e) { job.Failed("web script", Path.GetFileName(g.Archives[2]), e); }
        return new Game { Name = g.Name, Root = to, Engine = g.Engine, Version = Detect.UnityVersion(first), Kind = meta != null ? Kind.UnityIl2Cpp : Kind.UnityMono, Data = Path.GetDirectoryName(first), Archives = [code, meta ?? ""], Confidence = g.Confidence, Evidence = g.Evidence };
    }
}
