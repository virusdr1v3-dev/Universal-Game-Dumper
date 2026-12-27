using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace GameDumper;

/// What the person can switch on or off. "files" is the untouched content of the game's archives.
[Flags]
public enum Want { None = 0, Code = 1, Images = 2, Audio = 4, Models = 8, Data = 16, Files = 32, All = 63, Libraries = 64, C = 128, Sprites = 256 }

/// One run: where things go, what was asked for, and the messages for whoever is watching.
public sealed class Job(string outDir, Want want, string? key, string? mappings, Action<object> emit)
{
    public string Out { get; } = Path.GetFullPath(outDir);
    public Want Want { get; } = want;
    public string? Key { get; } = string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    public string? Mappings { get; } = string.IsNullOrWhiteSpace(mappings) ? null : mappings.Trim();
    public bool Wants(Want w) => (Want & w) != 0;

    /// A folder for things needed only while working. It is beside the dump, so it's on the drive the person chose, and it goes away at the end.
    public string Temp(string kind) { var d = Path.Combine(Out + ".temp", kind + Interlocked.Increment(ref _temps)); Directory.CreateDirectory(d); return d; }
    int _temps;
    public static void Drop(string dir)
    {
        for (int i = 0; i < 12 && Directory.Exists(dir); i++) try { Directory.Delete(dir, true); } catch { GC.Collect(); GC.WaitForPendingFinalizers(); Thread.Sleep(250); }
    }

    public readonly ConcurrentDictionary<string, long> Counts = new();
    public readonly ConcurrentQueue<string> Notes = new();
    readonly ConcurrentDictionary<string, byte> _taken = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, byte> _dirs = new(StringComparer.OrdinalIgnoreCase);
    readonly Stopwatch _tick = Stopwatch.StartNew();
    long _last = -1000;

    public void Step(string name) { _last = -1000; emit(new { t = "step", name }); }

    public void Progress(long done, long total)
    {
        var now = _tick.ElapsedMilliseconds;
        if (now - Interlocked.Read(ref _last) < 120 && done != total) return;
        Interlocked.Exchange(ref _last, now);
        emit(new { t = "progress", done = Math.Min(done, total), total });
    }

    // ---- the report ------------------------------------------------------------------------

    /// One part of the work and how it ended: done, partly, failed, skipped or off (not chosen).
    public sealed record StageResult(string Name, string State, string Detail, double Seconds);
    public readonly List<StageResult> Stages = [];
    /// What could have been chosen for this game; the report only mentions those.
    public Want Offered = Want.None;
    public readonly List<Fact> Facts = [];
    public void Fact(string name, string value) { lock (Facts) if (!Facts.Any(f => f.Name == name)) Facts.Add(new(name, value)); }

    /// Runs one part. A part that fails is written down and the others still run.
    public bool Stage(string name, Want need, Action work, string empty = "Nothing of this kind was found")
    {
        if (need != Want.None && !Wants(need)) { if ((Offered & need) != 0) Stages.Add(new(name, "off", "Not chosen", 0)); return false; }
        var before = new Dictionary<string, long>(Counts); long bad = FailedCounts.Values.Sum(); var t = Stopwatch.StartNew();
        string Made() => string.Join(", ", Counts.OrderByDescending(c => c.Value).Select(c => (c.Key, n: c.Value - before.GetValueOrDefault(c.Key))).Where(c => c.n > 0).Take(6).Select(c => $"{c.n:n0} {One(c.Key, c.n)}"));
        try
        {
            work(); long lost = FailedCounts.Values.Sum() - bad; var made = Made(); var why = _skip; _skip = null;
            if (made.Length == 0 && why != null) Stages.Add(new(name, "skipped", why, t.Elapsed.TotalSeconds));
            else if (made.Length == 0 && lost > 0) Stages.Add(new(name, "failed", $"{lost:n0} couldn't be read, nothing could", t.Elapsed.TotalSeconds));
            else Stages.Add(new(name, lost > 0 || why != null ? "partly" : "done", (made.Length > 0 ? made : empty) + (lost > 0 ? $". {lost:n0} couldn't be read" : "") + (why != null ? ". " + why : ""), t.Elapsed.TotalSeconds));
            return lost == 0;
        }
        catch (Exception e) when (e is not OutOfMemoryException && !(e is IOException && (e.HResult & 0xFFFF) is 0x70 or 0x27))
        {
            _skip = null; var why = e; while (why.InnerException != null) why = why.InnerException;
            var say = why is DumpException ? why.Message : $"Stopped by an error: {why.Message}"; var made = Made();
            if (why is DumpException) Note(why.Message); else { Failed(name, "", why); Note($"{name} stopped by an error. The rest was still done."); }
            Stages.Add(new(name, made.Length > 0 ? "partly" : "failed", (made.Length > 0 ? made + ". " : "") + say, t.Elapsed.TotalSeconds)); return false;
        }
    }
    /// "1 image", "2 images"
    public static string One(string what, long n) => what.EndsWith(" it uses") || what.EndsWith(" it offers") ? n == 1 ? what.Replace("functions", "function") : what : n != 1 || !what.EndsWith('s') ? what : what.EndsWith("sses") ? what[..^2] : what.EndsWith("ries") ? what[..^3] + "y" : what[..^1];
    string? _skip;
    /// Called inside a part that can't (or can't fully) be done, with the reason.
    public void Skip(string why) { _skip = _skip == null ? why : _skip + " " + why; Note(why); }

    public void Count(string what, long n = 1) => Counts.AddOrUpdate(what, n, (_, v) => v + n);

    /// Something the person should know about the result, in plain words. Each is shown once.
    public void Note(string text)
    {
        if (Notes.Contains(text)) return;
        Notes.Enqueue(text);
        emit(new { t = "note", text });
    }

    readonly ConcurrentDictionary<string, long> _failed = new();
    readonly object _logLock = new();

    public void FailedMany(string kind, long n) => _failed.AddOrUpdate(kind, n, (_, v) => v + n);

    /// A single item that could not be read. Goes to problems.txt; only the number is shown.
    public void Failed(string kind, string item, Exception? e = null)
    {
        _failed.AddOrUpdate(kind, 1, (_, v) => v + 1);
        lock (_logLock)
        {
            if (++_logged > MaxLogged) return;
            _log ??= new StreamWriter(Path.Combine(Directory.CreateDirectory(Out).FullName, "problems.txt")) { AutoFlush = true };
            _log.WriteLine($"[{kind}] {item}{(e == null ? "" : ": " + e.GetType().Name + ": " + e.Message.ReplaceLineEndings(" "))}");
            if (_logged == MaxLogged) _log.WriteLine("The rest is left out.");
        }
    }
    StreamWriter? _log; int _logged; const int MaxLogged = 5000;
    public void CloseLog() { lock (_logLock) { _log?.Dispose(); _log = null; _logged = MaxLogged; } }
    public IReadOnlyDictionary<string, long> FailedCounts => _failed;

    /// Turns a name from inside a game into a path that is always inside the output folder.
    public string PathFor(string relative, bool unique = true)
    {
        var sb = new StringBuilder();
        foreach (var part in relative.Split('/', '\\'))
        {
            var p = CleanName(part);
            if (p.Length == 0) continue;
            if (sb.Length > 0) sb.Append(Path.DirectorySeparatorChar);
            sb.Append(p);
        }
        var rel = sb.Length == 0 ? "unnamed" : sb.ToString();
        if (unique && !_taken.TryAdd(rel, 0))
        {
            var ext = Path.GetExtension(rel);
            var stem = rel[..^ext.Length];
            for (int i = 2; ; i++) { rel = $"{stem}_{i}{ext}"; if (_taken.TryAdd(rel, 0)) break; }
        }
        var full = Path.Combine(Out, rel);
        var dir = Path.GetDirectoryName(full)!;
        if (!_dirs.ContainsKey(dir)) { Directory.CreateDirectory(dir); _dirs.TryAdd(dir, 0); }
        return full;
    }

    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    { "CON","PRN","AUX","NUL","COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9","LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9" };

    public static string CleanName(string part)
    {
        if (part is "" or "." or "..") return "";
        var sb = new StringBuilder(part.Length);
        foreach (var c in part) sb.Append(c < 32 || "<>:\"|?*/\\".Contains(c) ? '_' : c);
        var s = sb.ToString().TrimEnd(' ', '.');
        if (s.Length == 0) return "_";
        var dot = s.IndexOf('.');
        if (Reserved.Contains(dot < 0 ? s : s[..dot])) s = "_" + s;
        if (s.Length > 110)
        {
            var ext = Path.GetExtension(s); if (ext.Length > 12) ext = "";
            var keep = 100 - ext.Length; if (char.IsHighSurrogate(s[keep - 1])) keep--;
            s = s[..keep] + "~" + (Hash(part) & 0xFFFFFF).ToString("x6") + ext;
        }
        return s;
    }
    static uint Hash(string s) { uint h = 2166136261; foreach (var c in s) h = (h ^ c) * 16777619; return h; }

    public void Write(string relative, byte[] data, string? count = null) { File.WriteAllBytes(PathFor(relative), data); if (count != null) Count(count); }
    public void Write(string relative, string text, string? count = null) { File.WriteAllText(PathFor(relative), text); if (count != null) Count(count); }

    public void CopyRange(Stream from, long offset, long size, string relative)
    {
        using var o = new FileStream(PathFor(relative), FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        from.Position = offset;
        Copy(from, o, size);
    }
    public static void Copy(Stream from, Stream to, long size)
    {
        var buf = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 17);
        try
        {
            while (size > 0)
            {
                int n = from.Read(buf, 0, (int)Math.Min(buf.Length, size));
                if (n <= 0) throw new EndOfStreamException("The archive ends too early.");
                to.Write(buf, 0, n); size -= n;
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buf); }
    }

    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static int Threads => Math.Max(1, Environment.ProcessorCount - 1);
}

/// A problem with a message that can be shown to the person as it is.
public sealed class DumpException(string message) : Exception(message);

public static class Bin
{
    public static uint U32(this Stream s) { Span<byte> b = stackalloc byte[4]; s.ReadExactly(b); return BitConverter.ToUInt32(b); }
    public static int I32(this Stream s) => (int)s.U32();
    public static ushort U16(this Stream s) { Span<byte> b = stackalloc byte[2]; s.ReadExactly(b); return BitConverter.ToUInt16(b); }
    public static long I64(this Stream s) { Span<byte> b = stackalloc byte[8]; s.ReadExactly(b); return BitConverter.ToInt64(b); }
    public static byte[] Bytes(this Stream s, long n)
    {
        if (n < 0 || n > s.Length - s.Position) throw new InvalidDataException("Bad length in the file.");
        var b = new byte[n]; s.ReadExactly(b); return b;
    }
    public static string CStr(this Stream s) { var l = new List<byte>(); int c; while ((c = s.ReadByte()) > 0) l.Add((byte)c); return Encoding.UTF8.GetString(l.ToArray()); }
    public static byte[] Head(string path, int n)
    {
        try { using var f = Open(path); var b = new byte[Math.Min(n, f.Length)]; f.ReadExactly(b); return b; } catch { return []; }
    }
    public static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
    public static bool Starts(this byte[] b, string ascii) { if (b.Length < ascii.Length) return false; for (int i = 0; i < ascii.Length; i++) if (b[i] != ascii[i]) return false; return true; }
}

/// Small, quick PNG writer. Input is 4 bytes per pixel.
public static class Png
{
    public static void Save(string path, byte[] px, int w, int h, bool bgra = true, bool flip = false)
    {
        using var f = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        f.Write([0x89, 0x50, 0x4E, 0x47, 13, 10, 26, 10]);
        var ihdr = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr, w);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
        ihdr[8] = 8; ihdr[9] = 6;
        Chunk(f, "IHDR", ihdr);
        using var ms = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionLevel.Fastest, true))
        {
            // Each line is stored as the difference to the left or to the line above, whichever is smaller.
            int st = w * 4; byte[] cur = new byte[st], up = new byte[st], left = new byte[st + 1], above = new byte[st + 1]; left[0] = 1; above[0] = 2;
            int r = bgra ? 2 : 0, b = bgra ? 0 : 2;
            for (int y = 0; y < h; y++)
            {
                int s = (flip ? h - 1 - y : y) * st, a = 0, c = 0;
                for (int x = 0; x < st; x += 4, s += 4) { cur[x] = px[s + r]; cur[x + 1] = px[s + 1]; cur[x + 2] = px[s + b]; cur[x + 3] = px[s + 3]; }
                for (int x = 0; x < st; x++) { left[x + 1] = (byte)(cur[x] - (x >= 4 ? cur[x - 4] : 0)); above[x + 1] = (byte)(cur[x] - up[x]); a += Math.Abs((int)(sbyte)left[x + 1]); c += Math.Abs((int)(sbyte)above[x + 1]); }
                z.Write(c < a ? above : left); (cur, up) = (up, cur);
            }
        }
        Chunk(f, "IDAT", ms.GetBuffer().AsSpan(0, (int)ms.Length));
        Chunk(f, "IEND", []);
    }
    static void Chunk(Stream f, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> four = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(four, data.Length); f.Write(four);
        var t = Encoding.ASCII.GetBytes(type); f.Write(t); f.Write(data);
        var crc = new System.IO.Hashing.Crc32(); crc.Append(t); crc.Append(data);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(four, crc.GetCurrentHashAsUInt32()); f.Write(four);
    }
}
