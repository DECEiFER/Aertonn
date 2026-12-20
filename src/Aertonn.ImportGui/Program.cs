namespace Aertonn.ImportGui;

static class Program
{
    [STAThread]
    public static int Main(string[] args) =>
        Playout.App.Program.Main(args.Contains(Playout.App.AppInfo.ImportArg)
            ? args : [Playout.App.AppInfo.ImportArg, .. args]);
}
