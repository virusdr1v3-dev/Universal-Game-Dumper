namespace GameDumper.App;

static class Program
{
    /// The same exe does the work in a second process, so the window stays quick, can be closed meanwhile, and Stop really stops.
    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--work", var file]) return Run.Work(file);
        ApplicationConfiguration.Initialize();
        Application.Run(new MainWindow(args.FirstOrDefault(a => !a.StartsWith("--")), args.Contains("--test")));
        return 0;
    }
}
