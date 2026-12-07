namespace Playout.App;

/// <summary>
/// The names shown to users. The on-air program is Aertonn Broadcast (its executable AertonnBroadcast).
/// </summary>
public static class AppInfo
{
    /// <summary>The on-air program.</summary>
    public const string Name = "Aertonn Broadcast";
    /// <summary>Its window class on Linux (StartupWMClass in its .desktop file).</summary>
    public const string WmClass = "AertonnBroadcast";
    /// <summary>The station's production program: its settings, library, categories, cartwalls, schedule and traffic.</summary>
    public const string ScheduleName = "Aertonn Production";
    /// <summary>Starts the app as the schedule program.</summary>
    public const string ScheduleArg = "--schedule";
    /// <summary>The program started again by itself (to work on another station): it waits for the closing copy's lock.</summary>
    public const string RestartedArg = "--restarted";
    /// <summary>Its window class on Linux (StartupWMClass in its .desktop file).</summary>
    public const string ScheduleWmClass = "AertonnProduction";
    /// <summary>The import program: folders of audio into the library, in categories.</summary>
    public const string ImportName = "Aertonn Import";
    /// <summary>Starts the app as the import program.</summary>
    public const string ImportArg = "--import";
    /// <summary>Its window class on Linux (StartupWMClass in its .desktop file).</summary>
    public const string ImportWmClass = "AertonnImport";
    /// <summary>The recorder: the station's sound kept as the law asks (its own program, AertonnRec).</summary>
    public const string RecName = "Aertonn Rec";
    /// <summary>Starts the app as the recorder.</summary>
    public const string RecArg = "--rec";
    /// <summary>Its window class on Linux (StartupWMClass in its .desktop file).</summary>
    public const string RecWmClass = "AertonnRec";
    /// <summary>The studio clock: hours, minutes, seconds and the date, for a screen in the studio (its own program, AertonnTempo).</summary>
    public const string TempoName = "Aertonn Tempo";
    /// <summary>Starts the app as the studio clock.</summary>
    public const string TempoArg = "--tempo";
    /// <summary>Its window class on Linux (StartupWMClass in its .desktop file).</summary>
    public const string TempoWmClass = "AertonnTempo";
    /// <summary>The stream sender: the station's sound to an Icecast or Shoutcast server, kept there (its own program, AertonnOnline).</summary>
    public const string OnlineName = "Aertonn Online";
    /// <summary>Starts the app as the stream sender.</summary>
    public const string OnlineArg = "--online";
    /// <summary>Its window class on Linux (StartupWMClass in its .desktop file).</summary>
    public const string OnlineWmClass = "AertonnOnline";
    /// <summary>Where users can support the project (Settings → About, Pro's Help menu, Rec).</summary>
    public const string SupportUrl = "https://buymeacoffee.com/sintoniza";
    /// <summary>Opens the schedule program on its daily playlists (what was Sintoniza Playlists).</summary>
    public const string PlaylistsArg = "--playlists";

    /// <summary>This computer's name as shown (SINTONIZA_COMPUTER: another, e.g. for the manual's screenshots).</summary>
    public static string ComputerName => Environment.GetEnvironmentVariable("SINTONIZA_COMPUTER") is { Length: > 0 } c ? c : Environment.MachineName;
    /// <summary>The user as shown (SINTONIZA_USER: another).</summary>
    public static string UserName => Environment.GetEnvironmentVariable("SINTONIZA_USER") is { Length: > 0 } u ? u : Environment.UserName;
}
