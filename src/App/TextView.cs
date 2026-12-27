using System.Text;

namespace GameDumper.App;

/// Opens text of any size: only the start of each line is remembered, and lines are read when they're shown.
sealed class TextView : IDisposable
{
    readonly FileStream _f; readonly List<long> _at = [0]; public readonly string Path; readonly object _gate = new();
    public int Lines => _at.Count;
    public TextView(string path)
    {
        Path = path; _f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        var b = new byte[1 << 18]; long p = 0; int n; while ((n = _f.Read(b)) > 0) { for (int i = 0; i < n;) { int k = b.AsSpan(i, n - i).IndexOf((byte)'\n'); if (k < 0) break; i += k + 1; _at.Add(p + i); } p += n; }
        if (_at.Count > 1 && _at[^1] >= _f.Length) _at.RemoveAt(_at.Count - 1);
    }
    public List<string> Read(int from, int count)
    {
        lock (_gate)
        {
            var l = new List<string>(); for (int i = Math.Max(0, from); i < Math.Min(Lines, from + count); i++)
            {
                long end = i + 1 < Lines ? _at[i + 1] : _f.Length; int len = (int)Math.Min(end - _at[i], 4000); var b = new byte[len]; _f.Position = _at[i]; _f.ReadExactly(b);
                l.Add(Encoding.UTF8.GetString(b).TrimEnd('\r', '\n').TrimStart('\uFEFF') + (end - _at[i] > 4000 ? " …" : ""));
            }
            return l;
        }
    }
    /// Next line that holds the text, going round at the end.
    public int Find(string what, int from, bool back)
    {
        for (int k = 0; k < Lines; k += 500)
        {
            int a = back ? from - k - 499 : from + k; for (int part = 0; part < 1; part++)
            {
                int s = ((a % Lines) + Lines) % Lines; var idx = Enumerable.Range(0, Math.Min(500, Lines)).Select(i => (s + i) % Lines).ToList(); var rows = new Dictionary<int, string>();
                int first = s, n = Math.Min(500, Lines); foreach (var (i, t) in Read(first, n).Select((t, i) => (first + i, t))) rows[i] = t; if (first + n > Lines) foreach (var (i, t) in Read(0, first + n - Lines).Select((t, i) => (i, t))) rows[i] = t;
                foreach (var i in back ? Enumerable.Reverse(idx) : idx) if (rows.TryGetValue(i, out var t) && t.Contains(what, StringComparison.OrdinalIgnoreCase)) return i;
            }
        }
        return -1;
    }
    public void Dispose() => _f.Dispose();

    static readonly HashSet<string> TextTypes = new(StringComparer.OrdinalIgnoreCase) { ".cs", ".txt", ".json", ".gd", ".gml", ".js", ".mjs", ".ts", ".jsx", ".html", ".htm", ".css", ".lua", ".rb", ".java", ".cpp", ".h", ".xml", ".ini", ".cfg", ".csv", ".tsv", ".rpy", ".py", ".md", ".yml", ".yaml", ".toml", ".tscn", ".tres", ".godot", ".import", ".remap", ".shader", ".gdshader", ".glsl", ".hlsl", ".vert", ".frag", ".vdf", ".vmt", ".res", ".nut", ".hx", ".ks", ".tjs", ".pyasm", ".atlas", ".fnt", ".plist", ".tmx", ".cdb", ".log", ".csproj", ".obj", ".svg", ".properties", ".mf", ".uproject", ".uplugin" };
    public static bool IsText(string path)
    {
        if (TextTypes.Contains(System.IO.Path.GetExtension(path))) return true;
        try { using var f = File.OpenRead(path); var b = new byte[Math.Min(2048, f.Length)]; f.ReadExactly(b); return b.Length > 0 && !b.Any(x => x is < 9 or > 13 and < 32); } catch { return false; }
    }

    public sealed record Hit(string file, int line, string text);
    public static (List<string> names, List<Hit> hits, bool more) Search(string root, string q, CancellationToken ct)
    {
        const int max = 400; var names = new List<string>(); var hits = new List<Hit>(); int n = 0; bool more = false;
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToList();
        foreach (var f in files) if (System.IO.Path.GetFileName(f).Contains(q, StringComparison.OrdinalIgnoreCase)) { if (names.Count >= 100) { more = true; break; } names.Add(System.IO.Path.GetRelativePath(root, f)); }
        // dump.cs repeats what is in Classes, so it's left out
        var text = files.Where(f => TextTypes.Contains(System.IO.Path.GetExtension(f)) && !(System.IO.Path.GetFileName(f) is "dump.cs" or "methods.tsv" or "files.txt" or "problems.txt") && !f.EndsWith(".obj")).ToList();
        try
        {
            Parallel.ForEach(text, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2) }, (f, st) =>
            {
                try
                {
                    int i = 0; foreach (var line in File.ReadLines(f))
                    {
                        i++; int at = line.IndexOf(q, StringComparison.OrdinalIgnoreCase); if (at < 0) continue; if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
                        if (Interlocked.Increment(ref n) > max) { more = true; st.Stop(); return; }
                        int s = Math.Max(0, at - 40); lock (hits) hits.Add(new Hit(System.IO.Path.GetRelativePath(root, f), i - 1, line.Substring(s, Math.Min(line.Length - s, 220)).Trim()));
                    }
                }
                catch (IOException) { }
            });
        }
        catch (OperationCanceledException) { }
        return (names, hits.OrderBy(h => h.file, StringComparer.OrdinalIgnoreCase).ThenBy(h => h.line).ToList(), more);
    }
}
