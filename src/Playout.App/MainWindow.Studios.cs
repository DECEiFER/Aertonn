using Avalonia.Controls;
using Avalonia.Threading;
using Playout.Engine;
using Playout.Library;

namespace Playout.App;

/// <summary>On air or standby: several computers running Aertonn Broadcast for one station (see <see cref="StudioRole"/>).</summary>
public partial class MainWindow
{
    StudioRole? _role;
    /// <summary>What is on air, for the studios' check (written by the screen, read on the check's thread).</summary>
    volatile string _playingText = "";
    /// <summary>Streaming (or trying to), for the studios' check (written by the screen): -1 not known yet (starting), 0 no, 1 yes.</summary>
    volatile int _streamingNow = -1;
    bool _tookOnAir; // Take on air was pressed here: the playlist made here is kept
    volatile bool _productionMode, _changingStudioMode;
    volatile bool _routingStudioMode, _requestLiveFromProduction;
    bool _returningFromProduction;
    readonly object _playlistLogLock = new();
    (Track Track, DateTime Since)? _loggedPlaylistTrack;

    void LogPlaylistStart(Track track)
    {
        lock (_playlistLogLock)
        {
            if (!LiveStudio || _loggedPlaylistTrack?.Track.Id == track.Id) return;
            var now = DateTime.UtcNow;
            _loggedPlaylistTrack = (track, now);
            _library.RecordPlay(track, "playlist");
            _asRun.Started(track, now);
        }
    }

    void LogPlaylistEnd(Guid? id, DateTime ended)
    {
        lock (_playlistLogLock)
        {
            if (_loggedPlaylistTrack is not { } entry || id != null && id != entry.Track.Id) return;
            _loggedPlaylistTrack = null;
            _asRun.Ended(entry.Track, entry.Since, ended);
        }
    }

    /// <summary>Another computer is on air: nothing goes on air from this one.</summary>
    bool IsStandby => !_productionMode && _settings.Library.IsMySql &&
        (_role?.Standby != false || _role.LivePermitted != true);
    bool LiveStudio => !_productionMode && !_changingStudioMode &&
        (!_settings.Library.IsMySql || _role?.LivePermitted == true && !IsStandby);

    /// <summary>A shared-library studio starts in standby until the database confirms its on-air role.</summary>
    void StartStudioRole()
    {
        if (_engine is not { } engine) return;
        _role = new StudioRole(_library, _settings.Library.IsMySql,
            () => _playingText, // kept by the screen each second: the check never waits on the engine
            () => (_settings.TakeOver, _settings.TakeOverSeconds),
            () => _streamingNow < 0 ? null : _streamingNow == 1,
            () => string.Join("\n", _setup.Select(w => w.Text)),
            () => _productionMode && !_requestLiveFromProduction,
            engine.WaitForStudioAudioDrain);
        // How this computer is set up for being on air (Wi-Fi, battery…): every minute, off the screen.
        _setupTimer = new Timer(_ => CheckSetup(), null, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1));
        Closed += (_, _) => _setupTimer.Dispose();
        SetStandby(IsStandby);
        _role.Changed += (standby, why) => Dispatcher.UIThread.Post(() => ApplyRole(standby, why));
        _role.Seen += () => Dispatcher.UIThread.Post(ShowStudios);
        TakeOnAirButton.Click += async (_, _) => await AskTakeOnAir();
        _role.Start();
        ShowStudios();
    }

    /// <summary>Everything that would go on air from here: the engine, the daily playlists, breaks and events, RDS and the website.</summary>
    void SetStandby(bool standby)
    {
        if (_engine is { } engine) engine.Standby = standby;
        if (_plan != null) _plan.Standby = standby || _productionMode;
        if (_scheduler != null) _scheduler.Standby = standby || _productionMode;
        ApplyRds();
        ApplyWebNowPlaying();
        ApplyListeners();
        ShowRowButtons();
        ShowStudioMode();
    }

    /// <summary>
    /// With a shared library, before carrying on after a restart: whether this computer is on air (at most a few
    /// seconds; with the database away, as it was).
    /// </summary>
    async Task WaitForRole()
    {
        if (_role is { } role && _settings.Library.IsMySql && !_productionMode)
            await Task.WhenAny(role.Known, Task.Delay(TimeSpan.FromSeconds(18)));
    }

    /// <summary>This computer went on air or standby.</summary>
    void ApplyRole(bool standby, string why)
    {
        if (_engine is not { } engine) return;
        if (_productionMode || standby != IsStandby) { SetStandby(IsStandby); ShowStudios(); return; }
        if (why.Length > 0)
        {
            AppLog.Write(why);
            LastLog.Text = why;
        }
        _settings.WasStandby = standby;
        SetStandby(standby);
        if (standby)
        {
            // The stream is the one on air's (its setting stays as it was, for when this computer goes on air).
            if (engine.GetStatus().Stream is StreamState.OnAir or StreamState.Connecting) engine.StopStreaming();
        }
        else
        {
            // At start the saved playlist is being put back: that carries on (CarryOn), not this.
            bool resume = !_returningFromProduction;
            _returningFromProduction = false;
            if (_restored && resume && (_tookOnAir || _settings.TakeOver)) GoOnAir(_tookOnAir).Report();
            _tookOnAir = false;
            if (resume && _settings.StreamingOn && _settings.UsesStreaming && !string.IsNullOrWhiteSpace(_settings.StreamHost) && MayStream()
                && engine.GetStatus().Stream is StreamState.Off or StreamState.Failed) ToggleStreaming();
        }
        ShowStudios();
    }

    void ShowStudioMode()
    {
        ProductionModeButton.Content = _productionMode ? L.T("Production mode") : L.T("Live");
        ProductionModeButton.IsEnabled = _engine != null && !_changingStudioMode;
        ProductionModeButton.Classes.Set("studio-live", _engine != null && LiveStudio);
        ProductionModeButton.Classes.Set("studio-production", _productionMode);
        StreamToggle.IsEnabled = LiveStudio;
        ToolTip.SetTip(ProductionModeButton, _productionMode && _engine?.ProductionMonitorMuted == true
            ? L.T("Production is silent until Preview is routed to a separate output.")
            : L.T("Switch between Live and Production mode"));
    }

    async Task SwitchStudioMode()
    {
        if (_locked || _editorOpen || _changingStudioMode || _engine is not { } engine) return;
        bool production = !_productionMode;
        bool keep = _settings.KeepPlaybackOnStudioModeSwitch && engine.State != PlayerState.Stopped;
        var role = _role;
        long station = CurrentStation.Id;
        Studio? outgoing = null;
        if (!production && _settings.Library.IsMySql && role != null)
        {
            try
            {
                var selected = (await role.ReadStudioSelection(station)).OnAir;
                if (selected?.Computer != StudioRole.Me) outgoing = selected;
            }
            catch (Exception ex)
            {
                LastLog.Text = L.F("Can't go on air: {0}", ex.Message);
                return;
            }
        }

        bool StartablePlaylist() => keep && engine.GetStatus().Current is { IsPause: false } || NextItem() is { IsPause: false };
        bool takeover = outgoing != null && StartablePlaylist();
        string prompt = keep
            ? production
                ? L.T("Switch to Production and continue the playlist on the separate Preview output? The stream stops.")
                : L.T("Return to Live and continue the playlist on the station output when it is available?")
            : production
                ? L.T("Switch to Production? The current playback and stream stop. Playback in Production uses the separate Preview output.")
                : L.T("Return to Live? Production playback stops. Press Play when the live playlist is ready.");
        if (takeover)
            prompt = L.F("Take over from {0} and put this studio's playlist on air? {0} will go to standby.", outgoing!.Computer);
        else if (outgoing != null)
            prompt = L.F("Return to Live in standby? {0} will stay on air. Add a playable item to this studio's playlist before taking over.", outgoing.Computer);
        if (!await Dialogs.Confirm(this, L.T("Switch studio mode"), prompt,
            production ? L.T("Production mode") : takeover ? L.T("Take on air") : L.T("Live"))) return;
        if (_changingStudioMode || station != CurrentStation.Id || production == _productionMode) return;
        if (takeover && !StartablePlaylist()) return;

        _changingStudioMode = true;
        bool switched = false;
        if (production && keep) LogPlaylistEnd(null, DateTime.UtcNow);
        SetStandby(IsStandby);
        try
        {
            if (!production && (takeover || keep && outgoing == null) && _settings.Library.IsMySql)
            {
                if (takeover && (role == null || !await role.TakeOnAir(outgoing!.Computer, station)))
                {
                    LastLog.Text = L.T("The selected studio changed. Playback is still in Production.");
                    return;
                }
                _requestLiveFromProduction = true;
                role?.Recheck();
                if (!await WaitForLiveOutput())
                {
                    LastLog.Text = L.T("Live output is unavailable. Playback is still in Production.");
                    return;
                }
            }
            _routingStudioMode = true;
            StopCartCue();
            LibraryListenBar.Stop();
            _streamHeld = false;
            await engine.ConfigureProductionMode(production, _settings.Routing, keepPlayback: keep && (outgoing == null || takeover));
            _productionMode = production;
            _settings.ProductionMode = production;
            switched = true;
            _returningFromProduction = !production && _settings.Library.IsMySql && _role?.LivePermitted != true;
            _role?.Recheck();
            _settings.Save();
        }
        catch (Exception ex)
        {
            LastLog.Text = L.F("Can't switch studio mode: {0}", ex.Message);
            AppLog.Write(LastLog.Text);
        }
        finally
        {
            _requestLiveFromProduction = false;
            _routingStudioMode = false;
            _changingStudioMode = false;
            _role?.Recheck();
            SetStandby(IsStandby);
            if (keep && engine.GetStatus() is { State: PlayerState.Playing, Current: { IsPause: false } playing })
                LogPlaylistStart(playing);
            if (takeover && switched && LiveStudio)
            {
                if (outgoing?.Streaming is { } streaming) _settings.StreamingOn = streaming;
                if (_settings.StreamingOn && _settings.UsesStreaming && !string.IsNullOrWhiteSpace(_settings.StreamHost) && MayStream()
                    && engine.GetStatus().Stream is StreamState.Off or StreamState.Failed) ToggleStreaming();
                if (engine.State != PlayerState.Playing && StartablePlaylist()) engine.Play();
            }
            if (takeover && role != null) role.FinishProductionClaim(switched).Report();
            ShowStudios();
        }
    }

    async Task<bool> WaitForLiveOutput()
    {
        if (_role is not { } role) return false;
        for (int i = 0; i < 180 && IsVisible; i++)
        {
            if (role.LivePermitted) return true;
            if (role.Studios is { OnAir: { } other } studios && other.Computer != StudioRole.Me &&
                studios.Silent(other) < TimeSpan.FromSeconds(Math.Max(5, _settings.TakeOverSeconds))) return false;
            await Task.Delay(100);
        }
        return false;
    }

    /// <summary>
    /// Just gone on air: in AUTO it plays the hour now from the item planned for now. What was left in this computer's
    /// playlist goes, except, when Take on air was pressed here, what the presenter put in it.
    /// </summary>
    async Task GoOnAir(bool keepOwn)
    {
        if (_engine is not { Mode: AutomationMode.Auto } engine) return;
        bool own = keepOwn && _order.Any(r => !r.IsPlayed && !r.IsPlaying && !r.IsPreview && r.Track.Event == null && PlanPlayer.ReadTag(r.Track.Tag) == null);
        if (!own)
        {
            engine.Clear();
            if (_plan != null) await _plan.LoadNow();
        }
        if (LiveStudio && engine.Mode == AutomationMode.Auto) engine.Play();
    }

    /// <summary>Take on air (or Play while standby): asked first, as the computer on air stops.</summary>
    async Task AskTakeOnAir()
    {
        if (_role is not { } role) return;
        if (role.Studios is not { OnAir: { } current } studios || current.Computer == StudioRole.Me) return;
        string other = current.Computer;
        string prompt = studios.AudioDrained
            ? L.F("{0} is selected for Live and its audio is idle. Put this computer on air instead?", other)
            : L.F("{0} is on air. Put this computer on air instead? {0} goes standby and stops playing.", other);
        if (!await Dialogs.Confirm(AskOver(), L.T("Take on air"), prompt, L.T("Take on air")))
            return;
        try
        {
            _tookOnAir = true;
            await role.TakeOnAir();
        }
        catch (Exception ex)
        {
            _tookOnAir = false;
            LastLog.Text = L.F("Can't go on air: {0}", ex.Message);
        }
    }

    /// <summary>The standby banner: which computer is on air, what it is playing, whether it answers.</summary>
    void ShowStudios()
    {
        var list = _role?.Studios;
        StandbyBanner.IsVisible = IsStandby;
        if (!IsStandby) return;
        bool waiting = list?.OnAir?.Computer == StudioRole.Me;
        TakeOnAirButton.IsEnabled = list?.OnAir != null && !waiting && !_changingStudioMode;
        if (waiting)
        {
            StandbyText.Text = L.T("Waiting for this studio's live audio to be confirmed.");
            return;
        }
        // The stream as the computer on air has it: on when this one goes on air in its place if it was on there. Not
        // while it doesn't say (starting, an older version), nor in its first seconds on air (its stream is starting).
        if (list?.OnAir is { Streaming: { } streaming } master && master.Computer != StudioRole.Me
            && (master.Since is not { } since || list.Now - since > TimeSpan.FromSeconds(10)))
            _settings.StreamingOn = streaming;
        if (list?.OnAir is not { } onAir)
        {
            StandbyText.Text = L.T("Checking which studio is on air…");
            return;
        }
        if (list.AudioDrained)
        {
            StandbyText.Text = L.F("{0} is selected for Live and its audio is idle.", onAir.Computer);
            return;
        }
        double silent = list.Silent(onAir).TotalSeconds;
        string state = silent >= 6 ? L.F("{0} hasn't answered for {1:0} s.", onAir.Computer, silent)
            : onAir.Playing.Length > 0 ? L.F("On air: {0}, playing {1}.", onAir.Computer, onAir.Playing)
            : L.F("On air: {0}.", onAir.Computer);
        string then = _settings.TakeOver
            ? L.F("This computer goes on air automatically if the master stops answering for {0} s.", Math.Max(5, _settings.TakeOverSeconds))
            : L.T("This computer goes on air only when you press Take on air.");
        StandbyText.Text = $"{state}\n{then}"; // what is on air on the first line, what this computer does on the second
    }

    /// <summary>What is risky in this computer's setup now (the STUDIO lamp, the studios' heartbeat, Pro).</summary>
    volatile List<SetupWarning> _setup = new();
    Timer _setupTimer = null!;

    int _checkingSetup;

    void CheckSetup()
    {
        if (Interlocked.Exchange(ref _checkingSetup, 1) == 1) return; // the last one still going
        try { CheckSetupNow(); }
        finally { Volatile.Write(ref _checkingSetup, 0); }
    }

    void CheckSetupNow()
    {
        var now = SetupCheck.Now();
        string before = string.Join("\n", _setup.Select(w => w.Text)), after = string.Join("\n", now.Select(w => w.Text));
        _setup = now;
        if (before == after) return;
        // In the log when it changes (Pro sees it there too, and in the studios' list).
        AppLog.Write(now.Count > 0 ? L.F("This computer: {0}", string.Join(" ", now.Select(w => w.Text))) : L.T("This computer: nothing risky in its setup any more"));
    }
}
