using Avalonia;
using Avalonia.Threading;
using Playout.Library;

namespace Playout.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try { return Run(args); }
        catch (Exception ex)
        {
            string program = args.Contains(AppInfo.ImportArg) ? AppInfo.ImportName : "Aertonn";
            AppLog.Write($"Crash: {program} startup or main loop failed: {ex}");
            Console.Error.WriteLine($"{program}: {ex.Message}");
            return 1;
        }
    }

    static int Run(string[] args)
    {
        GraphicsDriver.Prepare(); // before any graphics library is loaded
        if (Watchdog.ShouldSupervise(args))
        {
            var settings = AppSettings.Load();
            CurrentStation.Id = settings.Station;
            App.UseStationTime(settings);
            return Watchdog.Supervise(args);
        }

        AppLog.CleanUp();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Write($"Crash: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Write($"Background error: {e.Exception.InnerException ?? e.Exception}");
            e.SetObserved();
        };
        if (args.Contains(Watchdog.ChildArg)) Watchdog.StartHeartbeat();

        var builder = BuildAvaloniaApp();
        // The schedule program groups apart from the playout in the Linux taskbar, under its own icon.
        if (args.Contains(AppInfo.ScheduleArg) || args.Contains(AppInfo.PlaylistsArg)) builder.With(new X11PlatformOptions { WmClass = AppInfo.ScheduleWmClass });
        else if (args.Contains(AppInfo.ImportArg)) builder.With(new X11PlatformOptions { WmClass = AppInfo.ImportWmClass });
        else if (args.Contains(AppInfo.RecArg)) builder.With(new X11PlatformOptions { WmClass = AppInfo.RecWmClass });
        else if (args.Contains(AppInfo.TempoArg)) builder.With(new X11PlatformOptions { WmClass = AppInfo.TempoWmClass });
        else if (args.Contains(AppInfo.OnlineArg)) builder.With(new X11PlatformOptions { WmClass = AppInfo.OnlineWmClass });
        else builder.With(new X11PlatformOptions { WmClass = AppInfo.WmClass });
        // A mistake in a window must not take the station off air: the engine runs on, so log it and carry on.
        // A mistake in a click is also said on screen (the window in front), never just nothing.
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Problems.Unhandled(e.Exception);
            e.Handled = true;
        };
        return builder.StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
