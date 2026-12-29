using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameDumper.App;

/// One dump, written down in a small file beside it. The work is done by a process of its own that needs nothing from the window,
/// so the window can be closed and opened again, and a dump that was cut off (the PC went off, Stop was pressed) can go on later.
sealed class Run
{
    public string Path { get; set; } = ""; public string Name { get; set; } = ""; public string Final { get; set; } = ""; public string[] Want { get; set; } = []; public string? Key { get; set; } public string? Map { get; set; } public bool Replace { get; set; }
    /// This run doesn't make a dump, it repairs the one at Final. Its folders beside it are only for working.
    public bool Patch { get; set; }
    public string Now { get; set; } = "running"; public string Step { get; set; } = "Starting"; public long Done { get; set; } public long Total { get; set; } public List<string> Notes { get; set; } = []; public List<string[]> Parts { get; set; } = []; public string? Error { get; set; } public string? Detail { get; set; }
    public DateTime Began { get; set; } public DateTime Seen { get; set; } public double Spent { get; set; } public int Pid { get; set; } public DateTime Process { get; set; }

    public const string End = ".part.json"; public string File => Final + End; public string Part => Final + ".part";
    static readonly JsonSerializerOptions Js = new() { WriteIndented = true, IgnoreReadOnlyProperties = true };

    public static Run? Load(string f)
    {
        for (int i = 0; i < 20; i++) try { using var r = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); return JsonSerializer.Deserialize<Run>(r.ReadToEnd()); } catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { Thread.Sleep(20); }
        return null;
    }
    public void Save()
    {
        Seen = DateTime.UtcNow; var t = File + "." + Environment.ProcessId; System.IO.File.WriteAllText(t, JsonSerializer.Serialize(this, Js));
        for (int i = 0; ; i++) try { System.IO.File.Move(t, File, true); return; } catch (Exception e) when (i < 60 && e is IOException or UnauthorizedAccessException && i < 60) { Thread.Sleep(25); } // somebody is reading it
    }
    public void Forget() { for (int i = 0; i < 20; i++) try { System.IO.File.Delete(File); return; } catch { Thread.Sleep(25); } }
    /// The process that does the work, if it still does.
    public Process? Worker() { if (Pid == 0) return null; try { var p = System.Diagnostics.Process.GetProcessById(Pid); return !p.HasExited && Math.Abs((p.StartTime.ToUniversalTime() - Process).TotalSeconds) < 3 ? p : null; } catch { return null; } }
    /// Working, or just started and not registered yet.
    public bool Alive => Now == "running" && (Worker() != null || Pid == 0 && DateTime.UtcNow - Seen < TimeSpan.FromSeconds(20));
    public bool CanGoOn => Now != "done" && !Patch && System.IO.File.Exists(System.IO.Path.Combine(Part + ".temp", "ledger.json"));
    public double Elapsed => Spent + (Now == "running" ? Math.Max(0, (DateTime.UtcNow - Began).TotalSeconds) : 0);
    /// Every dump under these folders that is running, or was cut off.
    public static List<Run> In(IEnumerable<string> roots) => roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(r => { try { return Directory.GetFiles(r, "*" + End); } catch { return []; } }).Select(Load).OfType<Run>().ToList();

    // The key of an encrypted game is only readable for this person on this PC.
    public static string? Lock(string? s) => string.IsNullOrWhiteSpace(s) ? null : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.CurrentUser));
    static string? Unlock(string? s) { if (s == null) return null; try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), null, DataProtectionScope.CurrentUser)); } catch { return null; } }

    /// Starts the work, or goes on with it.
    public void Start()
    {
        Now = "running"; Error = Detail = null; Step = "Starting"; Done = Total = 0; Pid = 0; Began = DateTime.UtcNow; Notes = []; Parts = []; Save();
        var i = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory }; i.ArgumentList.Add("--work"); i.ArgumentList.Add(File); using var p = System.Diagnostics.Process.Start(i);
    }
    public void Stop()
    {
        for (int i = 0; i < 60; i++) { var r = Load(File) ?? this; if (r.Worker() is { } p) { try { p.Kill(true); p.WaitForExit(3000); } catch { } return; } if (r.Pid != 0 || r.Now != "running") return; Thread.Sleep(50); } // it may have only just been started
    }
    /// Puts down that the work ended without saying so.
    public void CutOff(string? why) { Spent += Math.Max(0, (Seen - Began).TotalSeconds); Now = "stopped"; Error = why; Pid = 0; Save(); }
    public void Discard() { Stop(); Job.Drop(Part); Job.Drop(Part + ".temp"); Forget(); }

    // ---- the process that does the work ----------------------------------------------------

    public static int Work(string file)
    {
        if (Load(file) is not { } r) return 1; using var me = System.Diagnostics.Process.GetCurrentProcess(); r.Pid = me.Id; r.Process = me.StartTime.ToUniversalTime(); r.Save();
        me.PriorityClass = ProcessPriorityClass.BelowNormal; TakeChildrenAlong(); Console.SetOut(TextWriter.Null);
        var gate = new Lock(); var last = Stopwatch.StartNew(); bool dirty = false, over = false;
        void Put() { lock (gate) { if (over) return; if (last.ElapsedMilliseconds < 350) { dirty = true; return; } dirty = false; r.Save(); last.Restart(); } }
        // Also without news: the time it was last seen working is needed when it's cut off.
        using var beat = new System.Threading.Timer(_ => { lock (gate) if (!over && (dirty || last.ElapsedMilliseconds > 5000)) { dirty = false; try { r.Save(); } catch { } last.Restart(); } }, null, 400, 400);
        void Emit(object m)
        {
            var j = JsonSerializer.SerializeToNode(m)!; lock (gate) switch ((string?)j["t"])
            {
                case "step": r.Step = (string)j["name"]!; r.Done = r.Total = 0; break; case "progress": r.Done = (long)j["done"]!; r.Total = (long)j["total"]!; break;
                case "note": r.Notes.Add((string)j["text"]!); break; case "stage": r.Parts.Add([(string)j["name"]!, (string)j["state"]!, (string)j["detail"]!]); break; default: return;
            }
            Put();
        }
        int End(string now, string? error, string? detail = null) { lock (gate) { over = true; r.Spent += (DateTime.UtcNow - r.Began).TotalSeconds; r.Now = now; r.Error = error; r.Detail = detail; r.Save(); } return now == "done" ? 0 : 1; }
        try
        {
            if (r.Patch) { GameDumper.Patch.Run(r.Final, r.Part, Unlock(r.Key), r.Map, Emit); return End("done", null); }
            Dumper.Run(r.Path, r.Part, r.Want.Aggregate(GameDumper.Want.None, (a, w) => a | Enum.Parse<Want>(w, true)), Unlock(r.Key), r.Map, Emit, true); Place(r); return End("done", null);
        }
        catch (DumpException e) { if (!r.CanGoOn) { Job.Drop(r.Part); Job.Drop(r.Part + ".temp"); } return End("failed", e.Message); }
        catch (IOException e) when ((e.HResult & 0xFFFF) is 0x70 or 0x27) { return End("failed", "The drive is full. Free some space, then continue."); }
        catch (UnauthorizedAccessException e) { return End("failed", "Windows didn't allow access: " + e.Message); }
        catch (OutOfMemoryException) { return End("failed", "The PC ran out of memory. Close other programs, then continue."); }
        catch (Exception e) { return End("failed", "Something went wrong that the program didn't expect: " + e.Message, e.ToString()); }
    }
    /// Gives the finished dump its name, and lets go of the one it replaces.
    static void Place(Run r)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); // files that were read and forgotten are closed now
        if (Directory.Exists(r.Final))
        {
            bool gone = false; if (r.Replace && System.IO.File.Exists(System.IO.Path.Combine(r.Final, "dump.json"))) for (int i = 0; i < 20 && !gone; i++) try { Directory.Delete(r.Final, true); gone = true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
            if (!gone) { var free = r.Final; for (int i = 2; Directory.Exists(free); i++) free = $"{r.Final} {i}"; Move(r.Part, free); var was = r.File; r.Final = free; r.Save(); try { System.IO.File.Delete(was); } catch { } return; }
        }
        Move(r.Part, r.Final);
    }
    static void Move(string from, string to)
    {
        for (int i = 0; i < 60; i++) try { Directory.Move(from, to); return; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
        // Some program has a file in it open, so Windows doesn't rename the folder. The files can still go one by one, and an open one is copied.
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).ToList())
        {
            var o = System.IO.Path.Combine(to, System.IO.Path.GetRelativePath(from, f)); Directory.CreateDirectory(System.IO.Path.GetDirectoryName(o)!);
            for (int i = 0; ; i++) try { try { System.IO.File.Move(f, o, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.IO.File.Copy(f, o, true); } break; } catch (Exception e) when (i < 20 && e is IOException or UnauthorizedAccessException && i < 20) { Thread.Sleep(250); }
        }
        Job.Drop(from);
    }

    /// When this process ends in any way, Windows ends the programs it started (Ghidra, Java) with it.
    static void TakeChildrenAlong()
    {
        try { var h = CreateJobObjectW(0, null); var b = new byte[144]; BitConverter.GetBytes(0x2000).CopyTo(b, 16); if (h != 0 && SetInformationJobObject(h, 9, b, b.Length)) AssignProcessToJobObject(h, GetCurrentProcess()); } catch { } // the handle stays open until the process ends
    }
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern nint CreateJobObjectW(nint a, string? name);
    [DllImport("kernel32")] static extern bool SetInformationJobObject(nint job, int kind, byte[] data, int size);
    [DllImport("kernel32")] static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32")] static extern nint GetCurrentProcess();
}
