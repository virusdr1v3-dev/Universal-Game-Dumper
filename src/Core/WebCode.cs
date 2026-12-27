using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Acornima;
using Acornima.Ast;
using Acornima.Jsx;

namespace GameDumper;

/// JavaScript of web games. Squeezed scripts are laid out again, and original sources are taken out of source maps.
public static class WebCode
{
    static readonly Regex Script = new(@"\.(js|mjs|cjs|map)$", RegexOptions.IgnoreCase), Skip = new(@"(^|/)node_modules/");

    public static void Run(Job job, Game g)
    {
        job.Step("Code"); var list = new List<(string name, Func<byte[]> read)>(); var close = new List<IDisposable>();
        try
        {
            if (g.Kind == Kind.Electron && g.Archives.Count > 0) foreach (var a in g.Archives) { var top = g.Archives.Count > 1 ? Path.GetFileNameWithoutExtension(a) + "/" : ""; foreach (var (n, r) in Packs.AsarFiles(a, close)) list.Add((top + n, r)); }
            else if (Directory.Exists(g.Data)) foreach (var f in Directory.EnumerateFiles(g.Data, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })) list.Add((Path.GetRelativePath(g.Data, f).Replace('\\', '/'), () => File.ReadAllBytes(f)));
            else { var s = Bin.Open(g.Data!); close.Add(s); foreach (var (n, r) in Packs.ZipFiles(s, close)) list.Add((n, r)); }
            list = list.Where(x => Script.IsMatch(x.name) && !Skip.IsMatch(x.name)).ToList(); long n2 = 0;
            Parallel.ForEach(list, new ParallelOptions { MaxDegreeOfParallelism = Job.Threads }, x =>
            {
                try { byte[] b; lock (close) b = x.read(); if (x.name.EndsWith(".map", StringComparison.OrdinalIgnoreCase)) Map(job, x.name, b); else One(job, x.name, Encoding.UTF8.GetString(b)); } catch (Exception e) { job.Failed("script", x.name, e); }
                job.Progress(Interlocked.Increment(ref n2), list.Count);
            });
        }
        finally { close.Reverse(); foreach (var d in close) d.Dispose(); }
    }

    static void One(Job job, string name, string code)
    {
        if (code.Length == 0) return; int lines = 1; foreach (var c in code) if (c == '\n') lines++;
        // Written by people: about 40 characters a line. Squeezed: hundreds or more.
        if (code.Length > 2000 && code.Length / lines > 180) { var t = Pretty(code); if (t != null) { job.Write("Code/" + name, t, "scripts"); job.Count("scripts laid out again"); return; } job.Failed("layout", $"{name}: the script couldn't be laid out again, it was saved as it is"); }
        job.Write("Code/" + name, code, "scripts");
    }

    public static string? Pretty(string code)
    {
        string? done = null; var t = new Thread(() =>
        {
            foreach (var module in new[] { false, true })
                try
                {
                    var p = new Parser(new ParserOptions { AllowReturnOutsideFunction = true, AllowHashBang = true, EcmaVersion = EcmaVersion.Latest }); Program ast = module ? p.ParseModule(code) : p.ParseScript(code); var w = new StringWriter(); w.NewLine = "\n"; ast.WriteJavaScript(w, KnRJavaScriptTextFormatterOptions.Default); done = w.ToString(); return;
                }
                catch (Exception e) when (e is ParseErrorException or NotSupportedException or InvalidOperationException) { }
        }, 512 << 20); t.Start(); t.Join(); return done; // squeezed scripts can be nested very deeply, so it gets a big stack
    }

    static void Map(Job job, string name, byte[] b)
    {
        using var d = JsonDocument.Parse(b.AsMemory(b.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0)); if (!d.RootElement.TryGetProperty("sources", out var src) || !d.RootElement.TryGetProperty("sourcesContent", out var txt)) return; int i = 0;
        foreach (var s in src.EnumerateArray())
        {
            if (i >= txt.GetArrayLength()) break; var c = txt[i++]; if (c.ValueKind != JsonValueKind.String || s.GetString() is not { } p || p.Contains("node_modules/") || p.Contains("webpack/runtime") || p.Contains("webpack/bootstrap")) continue;
            p = Regex.Replace(p, @"^[a-z-]+://(/)?[^/]*/", ""); p = Regex.Replace(p, @"(^|/)\.\.?(?=/)", "").TrimStart('/').Split('?')[0]; if (p.Length > 0) job.Write("Code/original/" + p, c.GetString()!, "original sources");
        }
    }
}
