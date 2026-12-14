using Avalonia.Controls;
using Playout.Library;

namespace Playout.App;

/// <summary>
/// Who is working on air. Playback carries on while the screen is locked, until a user with the On air permission
/// signs in. Without the library there are no users to ask for, so the station can still be run.
/// </summary>
public partial class MainWindow
{
    SintonizaUser? _user;
    bool _locked;
    bool _singleOperator;
    internal bool SingleOperator => _singleOperator;
    bool _exitPromptOpen;
    bool _tryStartupSignIn = true;
    LibraryDb? _startupSignInDb;
    SignInPreferences? _broadcastSignIn;

    void WireLogin()
    {
        LoginPanel.LastUser = _settings.LastUser;
        LockLogin.Permission = Permission.OnAir;
        LockLogin.Setup(null, AppInfo.Name, L.T("Log in to work on air."), _settings.StationName, null);
        LockLogin.LoggedIn += user =>
        {
            _settings.LastUser = user.Name;
            AppLog.Write($"On air: {user.Name} logged in");
            LogIn(user);
        };
        SignInPreferencesButton.Click += async (_, _) =>
        {
            if (_user is not { } current || _library.Db is not { } db) return;
            var signIn = new SignInPreferences(_settings.Library, new UserStore(db));
            SignInPreferencesButton.IsEnabled = false;
            try
            {
                if (await SignInPreferencesWindow.ShowFor(this, signIn, current, CurrentStation.Id))
                {
                    _broadcastSignIn = signIn;
                    LastLog.Text = L.T("Sign-in preferences saved.");
                }
            }
            catch (Exception ex) { LastLog.Text = L.F("The users can't be read: {0}", ex.Message); }
            finally { SignInPreferencesButton.IsEnabled = true; }
        };
        LogoutButton.Click += async (_, _) =>
        {
            var signIn = _user != null ? _broadcastSignIn : null;
            if (_user != null) AppLog.Write($"On air: {_user.Name} logged out");
            _tryStartupSignIn = false;
            Lock();
            if (signIn == null) return;
            try { await Task.Run(signIn.OnLogOut); }
            catch (Exception ex)
            {
                AppLog.Write($"Broadcast sign-out: {ex.Message}");
                if (_locked) LockLogin.Show(L.F("Sign-in preferences couldn't be saved: {0}", ex.Message));
            }
        };
        _library.Changed += LibraryForLogin;
        // Closing the program would take the station off air: only someone logged in may (the computer shutting
        // down, an update or the program itself still close it).
        Closing += async (_, e) =>
        {
            if (e.Cancel || e.IsProgrammatic || e.CloseReason != WindowCloseReason.WindowClosing) return;
            e.Cancel = true;
            if (_locked)
            {
                LockNote.Text = L.T("Log in to close the program.");
                return;
            }
            if (_exitPromptOpen) return;
            _exitPromptOpen = true;
            try
            {
                if (await Dialogs.Confirm(this, L.T("Close Broadcast?"),
                    L.T("Closing Broadcast stops playback and streaming on this computer."), L.T("Close Broadcast"), enterConfirms: false))
                    Close();
            }
            finally { _exitPromptOpen = false; }
        };
        Opened += (_, _) => { if (_locked && LockForm.IsVisible) LockLogin.FocusFirst(); };
        Closed += (_, _) =>
        {
            _tryStartupSignIn = false;
            _library.Changed -= LibraryForLogin;
        };
        Lock();
    }

    /// <summary>Nobody logged in: the screen and the keys do nothing until someone does.</summary>
    void Lock()
    {
        _user = null;
        _locked = true;
        LibraryListenBar.Stop();
        StopCartCue();
        _settingsUnlockedUntil = default;
        _keysDown.Clear(); // a held microphone key closes
        _micKeyHeld = false;
        UpdateMic();
        Studio.IsEnabled = false;
        LockOverlay.IsVisible = true;
        LogoutButton.IsVisible = false;
        SignInPreferencesButton.IsVisible = false;
        LockNote.Text = L.T("The station stays on air while nobody is logged in.");
        LockLogin.Station = _settings.StationName;
        LockLogin.Clear();
        LibraryForLogin();
        if (LockForm.IsVisible) LockLogin.FocusFirst();
    }

    /// <summary>Logged in (null: without the library, nobody can be asked for).</summary>
    internal void LogIn(SintonizaUser? user)
    {
        _tryStartupSignIn = false;
        _startupSignInDb = null;
        _user = user;
        _locked = false;
        LockOverlay.IsVisible = false;
        Studio.IsEnabled = true;
        LogoutButton.IsVisible = !_singleOperator;
        SignInPreferencesButton.IsVisible = user != null;
        LogoutText.Text = user != null ? L.F("Log out ({0})", user.Name) : L.T("Log in");
        ToolTip.SetTip(LogoutButton, user != null ? L.T("Lock the screen: on air carries on") : L.T("Nobody is logged in: the library couldn't be reached"));
        LastLog.Text = user != null ? L.F("{0} logged in", user.Name) : LastLog.Text;
        Playlist.Focus();
    }

    void ShowManualSignIn()
    {
        _tryStartupSignIn = false;
        _startupSignInDb = null;
        LockStartupStatus.IsVisible = false;
        if (LockForm.IsVisible) return;
        LockForm.IsVisible = true;
        LockLogin.FocusFirst();
    }

    /// <summary>The users are in the library: log-in waits for it; if it can't be reached, the program opens.</summary>
    void LibraryForLogin()
    {
        bool singleOperator = !_library.RequiresSignIn;
        if (_library.Db != null && _singleOperator != singleOperator)
        {
            _singleOperator = singleOperator;
            ApplyRemote();
            if (_singleOperator) LogIn(null);
            else Lock();
            return;
        }
        if (_singleOperator) return;
        if (!_locked)
        {
            if (_user == null)
                ToolTip.SetTip(LogoutButton, _library.Db != null ? L.T("Log in to work on air.")
                    : L.T("Nobody is logged in: the library couldn't be reached"));
            return;
        }
        if (_library.Db is { } db)
        {
            LockLogin.Db = db;
            LockLogin.Reason = L.T("Log in to work on air.");
            var signIn = new SignInPreferences(_settings.Library, new UserStore(db));
            _broadcastSignIn = signIn;
            var preference = signIn.Read();
            LockLogin.Prefill(preference?.Name);
            if (_tryStartupSignIn)
            {
                if (_startupSignInDb == db) return;
                if (preference?.Token != null)
                {
                    _startupSignInDb = db;
                    LockStartupStatus.Text = L.T("Signing in…");
                    TryStartupSignIn(db, signIn, preference, CurrentStation.Id).Report();
                    return;
                }
            }
            ShowManualSignIn();
        }
        else if (_library.Error != null)
        {
            AppLog.Write("On air: open without a log-in (the library can't be reached)");
            LogIn(null);
            LastLog.Text = L.T("The library can't be reached: open without a log-in.");
        }
        else
        {
            LockLogin.Db = null;
            LockLogin.Reason = L.T("Opening the library…");
            if (_tryStartupSignIn) LockStartupStatus.Text = L.T("Opening the library…");
            else ShowManualSignIn();
        }
    }

    async Task TryStartupSignIn(LibraryDb db, SignInPreferences signIn, SignInPreferences.Preference preference, long station)
    {
        SintonizaUser? user = null;
        string? error = null;
        try
        {
            user = await Task.Run(() => signIn.TrySignIn(preference, station));
            if (user == null)
                error = L.T("Automatic sign-in expired. Sign in and enable it again in Sign-in preferences.");
        }
        catch (Exception ex) { AppLog.Write($"Broadcast automatic sign-in unavailable: {ex.Message}"); }
        if (!_tryStartupSignIn || !_locked || _library.Db != db) return;
        if (user == null || CurrentStation.Id != station)
        {
            ShowManualSignIn();
            if (error != null) LockLogin.Show(error);
            return;
        }
        _settings.LastUser = user.Name;
        AppLog.Write($"On air: {user.Name} logged in automatically");
        LogIn(user);
    }
}
