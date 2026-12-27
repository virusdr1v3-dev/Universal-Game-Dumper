using System.Text;
using System.Text.Json;

namespace GameDumper.App;

static class Program
{
    /// The same exe does the work in a second process, so the window stays quick and Stop really stops.
    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--work", var file]) return Work(file);
        ApplicationConfiguration.Initialize();
        Application.Run(new MainWindow(args.FirstOrDefault(a => !a.StartsWith("--")), args.Contains("--test")));
        return 0;
    }

    public sealed record Order(string Path, string Out, string[] Want, string? Key, string? Mappings);

    static int Work(string file)
    {
        var o = Console.OpenStandardOutput(); var gate = new object();
        void Emit(object m) { var b = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(m) + "\n"); lock (gate) { o.Write(b); o.Flush(); } }
        // Libraries that print to the console must not mix with the messages.
        Console.SetOut(TextWriter.Null);
        try
        {
            System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal;
            var x = JsonSerializer.Deserialize<Order>(File.ReadAllText(file))!; File.Delete(file);
            var want = x.Want.Aggregate(Want.None, (a, w) => a | Enum.Parse<Want>(w, true));
            Dumper.Run(x.Path, x.Out, want, x.Key, x.Mappings, Emit);
            return 0;
        }
        catch (DumpException e) { Emit(new { t = "fail", text = e.Message }); return 2; }
        catch (IOException e) when ((e.HResult & 0xFFFF) is 0x70 or 0x27) { Emit(new { t = "fail", text = "The drive is full. Free some space or choose another folder, then start again." }); return 3; }
        catch (UnauthorizedAccessException e) { Emit(new { t = "fail", text = "Windows didn't allow access: " + e.Message }); return 4; }
        catch (Exception e) { Emit(new { t = "fail", text = "Something went wrong that the program didn't expect.", detail = e.ToString() }); return 1; }
    }
}
