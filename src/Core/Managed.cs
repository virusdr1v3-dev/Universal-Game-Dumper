using System.Text.RegularExpressions;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.Metadata;

namespace GameDumper;

/// C# source from .NET assemblies.
public static class Managed
{
    static readonly Regex Library = new(@"^(System|Microsoft|Mono|UnityEngine|UnityEditor|Unity|mscorlib|netstandard|WindowsBase|Newtonsoft|Accessibility|I18N|SMDiagnostics|Boo|UnityScript|nunit|MonoGame|FNA|SharpDX|SDL2|OpenTK|NAudio|NVorbis|ICSharpCode|BouncyCastle|0Harmony|MonoMod|Steamworks|Facepunch|com\.rlabrecque|DOTween|Sirenix|protobuf|Google|Grpc|Rewired_|Photon|Fusion|FMODUnity|AWSSDK|Sentry|UniTask|Lidgren)(\.|$|[A-Z_-])", RegexOptions.Compiled);
    static readonly Regex Game = new(@"^Assembly-(CSharp|UnityScript|Boo)", RegexOptions.Compiled);

    public static bool IsGameCode(string dll) => Game.IsMatch(dll) || !Library.IsMatch(dll);

    public static void Folder(Job job, string dir, string? except = null)
    {
        var all = Directory.GetFiles(dir, "*.dll").Where(f => f != except && Detect.IsManaged(f)).ToList();
        var mine = all.Where(f => job.Wants(Want.Libraries) || Game.IsMatch(Path.GetFileName(f)) || !Library.IsMatch(Path.GetFileName(f))).OrderBy(f => Game.IsMatch(Path.GetFileName(f)) ? 0 : 1).ToList();
        var skipped = all.Count - mine.Count;
        foreach (var f in mine) Assembly(job, f, dir);
        if (skipped > 0) job.Note($"{skipped} engine and library DLLs were left out, so the code is only the game's own. To get them too, tick Engine and library code.");
    }

    public static void Assembly(Job job, string path, string searchDir)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        job.Step($"Code: {name}");
        try
        {
            using var pe = new PEFile(path);
            var settings = new DecompilerSettings(LanguageVersion.Latest) { ThrowOnAssemblyResolveErrors = false, UseNestedDirectoriesForNamespaces = true, ShowXmlDocumentation = false };
            var resolver = new UniversalAssemblyResolver(path, false, pe.DetectTargetFrameworkId());
            resolver.AddSearchDirectory(searchDir);
            var dir = Path.GetDirectoryName(job.PathFor($"Code/{name}/x"))!;
            var dec = new WholeProjectDecompiler(settings, resolver, null, null, null) { MaxDegreeOfParallelism = Job.Threads, ProgressIndicator = new Watch(job) };
            dec.DecompileProject(pe, dir);
            foreach (var e in dec.Errors) job.Failed("class", name, e);
            job.Count("code files", Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories).LongCount());
        }
        catch (Exception e) { job.Failed("assembly", name, e); }
    }
    sealed class Watch(Job job) : IProgress<DecompilationProgress> { public void Report(DecompilationProgress p) => job.Progress(p.UnitsCompleted, p.TotalUnits); }
}
