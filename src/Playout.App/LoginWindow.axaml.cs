using Avalonia.Controls;
using Playout.Library;

namespace Playout.App;

/// <summary>
/// Asks for a Aertonn user (Aertonn Production and Aertonn Import when they open, the playout's Settings, …). With a
/// permission, only a user who has it gets in. The user it closes with (or null) is the answer.
/// </summary>
public partial class LoginWindow : Window
{
    /// <summary>Any station's user may log in (Aertonn Import works on the shared library).</summary>
    public bool AnyStation { get => Panel.AnyStation; set => Panel.AnyStation = value; }

    /// <summary>Aertonn Production: the station is chosen in the log-in too, when the library has several.</summary>
    public bool ChooseStation { get => Panel.ChooseStation; set => Panel.ChooseStation = value; }

    /// <summary>The station chosen (this program's own when there was nothing to choose).</summary>
    public long ChosenStation => Panel.ChosenStation;

    /// <summary>The last user who logged in here (filled in next time).</summary>
    public static string LastUser
    {
        get => LoginPanel.LastUser;
        set => LoginPanel.LastUser = value;
    }

    // Parameterless constructor for the XAML previewer.
    public LoginWindow() : this(null, "", null, null) { }

    /// <param name="permission">Only users with it (null: any user).</param>
    /// <param name="reason">Why it asks (e.g. "Settings of this computer").</param>
    public LoginWindow(LibraryDb? db, string program, string? permission, string? reason, string station = "")
    {
        InitializeComponent();
        Localization.Apply(this);
        Title = L.F("{0} — log in", program);
        Panel.Permission = permission;
        Panel.Setup(db, program, reason, station, L.T("Cancel"));
        Panel.LoggedIn += user =>
        {
            if (LoggedIn != null) LoggedIn(user);
            else Close(user);
        };
        Panel.Cancelled += () => Close(null);
        Opened += (_, _) => Panel.FocusFirst();
    }

    /// <summary>When it isn't a dialog (a program's first window): who logged in.</summary>
    public event Action<SintonizaUser>? LoggedIn;

    internal LoginWindow WithDatabaseSetup()
    {
        DatabaseSetupButton.IsVisible = true;
        DatabaseSetupButton.Click += async (_, _) =>
        {
            if (!await new SettingsWindow(AppSettings.Load(), null, scope: SettingsScope.Connection).ShowDialog<bool>(this)) return;
            if (ScheduleWindow.RestartPro() is { } problem) Panel.Show(problem);
            else Close();
        };
        return this;
    }
}
