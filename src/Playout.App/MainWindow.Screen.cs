using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Playout.App.Controls;
using Playout.Engine;
using Playout.Library;

namespace Playout.App;

/// <summary>What the on-air screen shows besides the deck (this computer's: Settings → Screen).</summary>
public sealed class ScreenSettings
{
    internal const int DefaultSoloWaveformWindowSeconds = 10;
    internal const int DefaultDeckWaveformWindowSeconds = 12;
    internal const int MinWaveformWindowSeconds = 6;
    internal const int MaxWaveformWindowSeconds = 60;

    internal static int ClampWaveformWindow(double seconds) =>
        (int)Math.Clamp(Math.Round(seconds), MinWaveformWindowSeconds, MaxWaveformWindowSeconds);

    /// <summary>The status lamps as a panel under the deck, each with its state; off (as it was): small lights in the status bar.</summary>
    public bool LampsAsPanel { get; set; }
    /// <summary>Lamps not shown (their ids: <see cref="MainWindow.LampIds"/>).</summary>
    public List<string> HiddenLamps { get; set; } = new();
    /// <summary>Remaining, the cue points, the next event and the top of the hour in big digits, to be read across the studio.</summary>
    public bool BigCounters { get; set; }
    public bool ShowHoverTips { get; set; } = true;
    public bool ShowPlayerRequests { get; set; } = true;
    public bool ScrollCartwall { get; set; }
    public bool ShowHistoryTab { get; set; }
    public const int DefaultHistoryCount = 200, MaxHistoryCount = 5000;
    public int HistoryCount { get; set; } = DefaultHistoryCount;
    public bool SeparateMixCountdown { get; set; }
    public bool BlendWaveforms { get; set; }
    public bool ReduceWaveformMotion { get; set; }
    // Older settings saved a checked solid-fill box for the two-layer style.
    public bool SolidWaveform { get; set; }
    public WaveformFill? WaveformStyle { get; set; }
    internal WaveformFill Fill => WaveformStyle is { } fill && Enum.IsDefined(fill)
        ? fill : SolidWaveform ? WaveformFill.Layered : WaveformFill.Bars;
    public string WaveformPlayedColor { get; set; } = "";
    public string WaveformUnplayedColor { get; set; } = "";
    public string? WaveformOverviewPlayedColor { get; set; }
    public string? WaveformOverviewUnplayedColor { get; set; }
    public string WaveformSegueOutgoingColor { get; set; } = "";
    public string WaveformSegueIncomingColor { get; set; } = "";

    internal (string Played, string Unplayed) WaveformColors(bool overview) => overview
        ? (WaveformOverviewPlayedColor ?? WaveformPlayedColor, WaveformOverviewUnplayedColor ?? WaveformUnplayedColor)
        : (WaveformPlayedColor, WaveformUnplayedColor);
    public ClockFormats ClockFormats { get; set; } = new();
    public int SoloWaveformWindowSeconds { get; set; } = DefaultSoloWaveformWindowSeconds;
    public int DeckWaveformWindowSeconds { get; set; } = DefaultDeckWaveformWindowSeconds;
    public bool PlaylistArtistFirst { get; set; }
    public int PlaylistArtistFontSize { get; set; } = 12;
    public bool PlaylistBoldArtist { get; set; }
    public int PlaylistTitleFontSize { get; set; } = 14;
    public bool PlaylistBoldTitle { get; set; }
    public bool PlaylistRampProgress { get; set; }
    public bool HidePlaylistStart { get; set; }
    public bool HidePlaylistEta { get; set; }
    public bool HidePlaylistLength { get; set; }
    public bool HidePlaylistIntro { get; set; }
    public bool HidePlaylistIntro2 { get; set; } = true;
    public bool HidePlaylistIntro3 { get; set; } = true;
    public bool HidePlaylistEnding { get; set; } = true;
    public bool HidePlaylistBitrate { get; set; }
    public int DeckEndWarningSeconds { get; set; }
    public int DeckUrgentEndWarningSeconds { get; set; }
    public int DeckEndWarningMinLengthSeconds { get; set; }
    public int DeckIntroWarningSeconds { get; set; }
    public int CartEndWarningSeconds { get; set; }
    public int TrackEndPreviewSeconds { get; set; } = 20;
    public int DeckCounterFontSize { get; set; }
    public bool PlayerArtistFirst { get; set; }
    public int PlayerTitleFontSize { get; set; }
    public int PlayerArtistFontSize { get; set; }
    public bool PlayerBoldTitle { get; set; } = true;
    public bool PlayerBoldArtist { get; set; }
    /// <summary>A red ON AIR / MIC LIVE sign while the mic is open or a live show or input is on air.</summary>
    public bool OnAirSign { get; set; } = true;
}

/// <summary>The on-air screen's status lamps, big counters and ON AIR sign.</summary>
public partial class MainWindow
{
    enum LampState { Off, Ok, Warn, Bad, Live }

    /// <summary>A lamp: its state, a few words for the panel, the whole story for its tooltip, and the Settings tab it opens.</summary>
    sealed record Lamp(string Id, string Name, LampState State, string Short, string Detail, string? Tab = null);

    /// <summary>Every lamp, in the order shown, with its name (for Settings → Screen).</summary>
    public static IReadOnlyList<(string Id, string Name)> LampIds =>
    [
        ("studio", L.T("STUDIO")), ("stream", L.T("STREAM")), ("listeners", L.T("LISTENERS")), ("rds", "RDS"), ("website", L.T("WEBSITE")), ("rec", "REC"),
        ("library", L.T("LIBRARY")), ("plan", L.T("TODAY'S PLAYLIST")), ("deadair", L.T("DEAD AIR")), ("mic", "MIC"),
        ("gpio", "GPIO"), ("alerts", L.T("ALERTS")),
    ];

    static readonly IBrush LampLive = new SolidColorBrush(Color.Parse("#FF3B3B"));

    /// <summary>The desk's mic fader is up (a GPIO input): MIC LIVE.</summary>
    bool _deskMic;
    double _lastSilence;
    readonly Dictionary<string, (Ellipse Dot, TextBlock Short, Control Box)> _lamps = new();
    bool _lampsAsPanel;
    /// <summary>Today's hours that should have a daily playlist and don't (checked every minute in the background).</summary>
    (DateTime At, List<DateTime> Missing, int Planned)? _planCheck;
    Task? _planChecking;

    /// <summary>The screen as its settings say: where the lamps go, the counters' size, the sign.</summary>
    void ApplyScreen()
    {
        var s = _settings.Screen;
        if (Application.Current is { } app) app.Resources["HoverTipsEnabled"] = s.ShowHoverTips;
        UpdateClock(StationTime.Now, force: true);
        _reports?.ApplyDateFormats(s.ClockFormats);
        ApplyPlaylistColumns(PlaylistHeader);
        foreach (var grid in Playlist.GetVisualDescendants().OfType<Grid>().Where(g => g.Classes.Contains("playlist-row")))
            ApplyPlaylistColumns(grid);
        ShowRows(_order);
        ApplyDeckView();
        bool reduced = s.ReduceWaveformMotion;
        WaveMain.Mode = reduced ? Controls.WaveformMode.Overview : Controls.WaveformMode.Scrolling;
        ToolTip.SetTip(WaveMain, reduced ? L.T("Double-click to seek within the track on air") : L.T("Scroll to zoom. Double-click to seek within the track on air."));
        SetSoloWaveformWindow(s.SoloWaveformWindowSeconds);
        SetDeckWaveformWindow(s.DeckWaveformWindowSeconds);
        WaveMain.AnimatePlayhead = WaveOverview.AnimatePlayhead = !reduced;
        WaveMain.ApplyAppearance(s);
        WaveOverview.ApplyAppearance(s);
        foreach (var cart in _carts) cart.Waveform.ApplyAppearance(s);
        ShowCartSlots();
        HistoryTab.IsVisible = s.ShowHistoryTab;
        UpdateHistoryTab(_settings.SideTab == "history");
        if (!s.ShowHistoryTab && _settings.SideTab == "history") ShowSideTab("cartwall");
        WaveOverview.IsVisible = !reduced;
        Grid.SetRow(NowTitle, s.PlayerArtistFirst ? 1 : 0);
        Grid.SetRow(NowArtist, s.PlayerArtistFirst ? 0 : 1);
        NowTitle.Classes.Set("muted", s.PlayerArtistFirst);
        NowArtist.Classes.Set("muted", !s.PlayerArtistFirst);
        NowTitle.Margin = new Thickness(0, 0, 0, s.PlayerArtistFirst ? 10 : 0);
        NowArtist.Margin = new Thickness(0, 0, 0, s.PlayerArtistFirst ? 0 : 10);
        NowTitle.FontSize = s.PlayerTitleFontSize > 0 ? s.PlayerTitleFontSize : 26;
        NowArtist.FontSize = s.PlayerArtistFontSize > 0 ? s.PlayerArtistFontSize : 16;
        NowTitle.FontWeight = s.PlayerBoldTitle ? FontWeight.Bold : FontWeight.Normal;
        NowArtist.FontWeight = s.PlayerBoldArtist ? FontWeight.Bold : FontWeight.Normal;
        SoloWaveforms.RowDefinitions[0].Height = new GridLength(reduced ? 104 : 78);
        SoloWaveforms.RowDefinitions[1].Height = new GridLength(reduced ? 0 : 4);
        SoloWaveforms.RowDefinitions[2].Height = new GridLength(reduced ? 0 : 22);
        foreach (var deck in new[] { DeckA, DeckB, DeckC })
        {
            deck.SetReducedMotion(reduced);
            deck.SetTextLayout(s);
            deck.ApplyWaveformAppearance(s);
        }
        if (reduced)
        {
            WaveMain.ClearPrevious();
            ClearUpcomingWaves();
        }
        // Keep the waveform and its playhead in the same place when the artwork appears or disappears mid-mix.
        DeckWithCover.ColumnDefinitions[0].Width = s.BlendWaveforms && !reduced
            ? new GridLength(NowCoverFrame.Width + NowCoverFrame.Margin.Left + NowCoverFrame.Margin.Right)
            : GridLength.Auto;
        if (_lampsAsPanel != s.LampsAsPanel || _lamps.Count == 0)
        {
            _lampsAsPanel = s.LampsAsPanel;
            _lamps.Clear();
            Lights.Children.Clear();
            LampPanel.Children.Clear();
        }
        bool big = s.BigCounters;
        Elapsed.FontSize = big ? 46 : 30;
        Remaining.FontSize = big ? 64 : 30;
        foreach (var cue in new[] { IntroTime, Intro2Time, Intro3Time, OutroTime }) cue.FontSize = big ? 36 : 20;
        NextEventCountdown.FontSize = big ? 52 : 30;
        TopOfHourText.FontSize = big ? 34 : 17;
        UpdateLights();
        UpdateOnAirSign();
    }

    void PlaylistRowLayout_Loaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Grid grid) ApplyPlaylistColumns(grid);
    }

    void ApplyPlaylistActionColumn(Grid grid) => grid.ColumnDefinitions[2].Width = new GridLength(RowButtonsOn ? 64 : 28);

    void ApplyPlaylistColumns(Grid grid)
    {
        ApplyPlaylistActionColumn(grid);
        var s = _settings.Screen;
        (int Width, bool Hidden)[] columns =
        [
            (104, s.HidePlaylistStart), (72, s.HidePlaylistEta), (70, s.HidePlaylistLength),
            (65, s.HidePlaylistIntro), (65, s.HidePlaylistIntro2), (65, s.HidePlaylistIntro3),
            (46, s.HidePlaylistEnding), (105, s.HidePlaylistBitrate),
        ];
        for (int i = 0; i < columns.Length; i++)
            grid.ColumnDefinitions[i + 4].Width = new GridLength(columns[i].Hidden ? 0 : columns[i].Width);
        foreach (var child in grid.Children)
        {
            int column = Grid.GetColumn(child) - 4;
            if (column >= 0 && column < columns.Length) child.IsVisible = !columns[column].Hidden;
        }
    }

    void SetSoloWaveformWindow(double seconds)
    {
        int window = _settings.Screen.SoloWaveformWindowSeconds = ScreenSettings.ClampWaveformWindow(seconds);
        WaveMain.WindowSeconds = window;
    }

    static readonly IBrush DeckEndWarning = new SolidColorBrush(Color.Parse("#FF6B70"));

    IBrush? DeckWarningBrush(PlayerStatus status)
    {
        var screen = _settings.Screen;
        if (status.State != PlayerState.Playing || status.Current is not { IsOpenEnded: false } track) return null;
        double end = status.EffectiveEnd;
        double remaining = end - status.Position;
        if (remaining > 0 && end - track.Start >= screen.DeckEndWarningMinLengthSeconds)
        {
            if (remaining <= screen.DeckUrgentEndWarningSeconds) return Pulse(250, DeckEndWarning);
            if (remaining <= screen.DeckEndWarningSeconds) return Pulse(500, DeckEndWarning);
        }
        if (track.Cues?.NextIntro(status.Position, end) is { } intro &&
            intro.At - status.Position <= screen.DeckIntroWarningSeconds)
            return Pulse(500, Controls.WaveformView.IntroBrush(intro.Number));
        return null;

        IBrush? Pulse(int milliseconds, IBrush brush) =>
            screen.ReduceWaveformMotion || Environment.TickCount64 / milliseconds % 2 == 0 ? brush : null;
    }

    void SetDeckWaveformWindow(double seconds)
    {
        int window = _settings.Screen.DeckWaveformWindowSeconds = ScreenSettings.ClampWaveformWindow(seconds);
        foreach (var deck in _deckPlayers) deck.WaveformWindowSeconds = window;
    }

    /// <summary>Draws a lamp: a tile with its state in the panel, or a small light in the status bar.</summary>
    void Show(Lamp lamp)
    {
        bool hidden = _settings.Screen.HiddenLamps.Contains(lamp.Id);
        if (!_lamps.TryGetValue(lamp.Id, out var shown))
        {
            var dot = new Ellipse { Width = _lampsAsPanel ? 11 : 8, Height = _lampsAsPanel ? 11 : 8, VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = lamp.Name, FontSize = _lampsAsPanel ? 12 : 11, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var state = new TextBlock { FontSize = 11, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 150 };
            Border box;
            if (_lampsAsPanel)
            {
                var text = new StackPanel { Children = { name, state } };
                box = new Border
                {
                    Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(6), MinWidth = 120, Cursor = new Cursor(StandardCursorType.Hand),
                    Background = new SolidColorBrush(Color.Parse("#1B1F27")), BorderThickness = new Thickness(0, 0, 0, 0),
                    Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { dot, text } },
                };
                LampPanel.Children.Add(box);
            }
            else
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { dot, name } };
                // The listeners' lamp shows their number in the status bar too.
                if (lamp.Id == "listeners")
                {
                    state.Opacity = 1;
                    state.FontWeight = FontWeight.SemiBold;
                    state.VerticalAlignment = VerticalAlignment.Center;
                    line.Children.Add(state);
                }
                box = new Border
                {
                    Padding = new Thickness(7, 2), CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(Color.Parse("#1B1F27")),
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Child = line,
                };
                Lights.Children.Add(box);
            }
            string id = lamp.Id;
            box.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(box).Properties.IsLeftButtonPressed) LampClicked(id);
            };
            _lamps[lamp.Id] = shown = (dot, state, box);
        }
        shown.Box.IsVisible = !hidden;
        shown.Dot.Fill = lamp.State switch
        {
            LampState.Ok => LightOk,
            LampState.Warn => Amber,
            LampState.Bad => LightBad,
            LampState.Live => LampLive,
            _ => LightOff,
        };
        shown.Short.Text = lamp.Short;
        // A problem stands out in the panel: a red edge on the tile.
        if (_lampsAsPanel && shown.Box is Border border)
        {
            border.BorderThickness = new Thickness(lamp.State == LampState.Bad ? 2 : 0, 0, 0, 0);
            border.BorderBrush = LightBad;
        }
        ToolTip.SetTip(shown.Box, lamp.Detail + (lamp.Tab != null ? "\n" + L.T("Click: its settings") : ""));
        _lampInfo[lamp.Id] = lamp;
    }

    readonly Dictionary<string, Lamp> _lampInfo = new();

    /// <summary>A lamp clicked: its settings on this computer, else what it says (station settings are in Aertonn Production).</summary>
    async void LampClicked(string id)
    {
        if (!_lampInfo.TryGetValue(id, out var lamp)) return;
        if (lamp.Tab != null) await OpenSettings(lamp.Tab);
        else LastLog.Text = $"{lamp.Name}: {lamp.Detail}";
    }

    /// <summary>Every lamp from what is going on now (each second, with the clock).</summary>
    void UpdateLights()
    {
        var st = _lastStreamState;
        var kept = _engine?.GetStatus() is { Stream: StreamState.OnAir, StreamStalled: > 0 } now ? now : (PlayerStatus?)null;
        if (kept is { } k)
            Show(new Lamp("stream", L.T("STREAM"), LampState.Warn, k.StreamOnFallback ? L.T("Fallback") : L.T("No sound"),
                L.F("The sound card has sent no sound for {0}: the stream goes on with {1}", Format.Duration(k.StreamStalled),
                    k.StreamOnFallback ? L.T("the fallback file") : L.T("silence"))));
        else Show(!_settings.UsesStreaming
            ? new Lamp("stream", L.T("STREAM"), LampState.Off, L.T("Not set up"), L.T("No stream set up (Aertonn Production → Station settings → Streaming)"))
            : new Lamp("stream", L.T("STREAM"), st switch { StreamState.OnAir => LampState.Ok, StreamState.Connecting => LampState.Warn, StreamState.Failed => LampState.Bad, _ => LampState.Off },
                st switch
                {
                    StreamState.OnAir => Format.Duration((StationTime.Now - _streamSince).TotalSeconds),
                    StreamState.Connecting => L.T("Connecting…"),
                    StreamState.Failed => L.T("Can't connect"),
                    _ => L.T("Off"),
                },
                st switch
                {
                    StreamState.OnAir => L.T("Streaming"),
                    StreamState.Connecting => L.T("Connecting to the stream server"),
                    StreamState.Failed => L.T("The stream can't connect"),
                    _ => L.T("Stream off"),
                }));

        Show(ListenersLamp());

        Show(_rds == null
            ? new Lamp("rds", "RDS", LampState.Off, IsStandby ? L.T("Standby") : L.T("Off"),
                IsStandby ? L.T("The computer on air sends RDS") : L.T("RDS off (Settings)"), "RDS")
            : new Lamp("rds", "RDS", _rds.Error == null ? LampState.Ok : LampState.Bad, _rds.Error == null ? L.T("Sending") : L.T("Can't send"),
                _rds.Error == null ? L.T("RDS: sending to the encoder") : L.F("RDS: can't send ({0})", _rds.Error), "RDS"));

        Show(_web == null
            ? new Lamp("website", L.T("WEBSITE"), LampState.Off, IsStandby ? L.T("Standby") : L.T("Off"),
                IsStandby ? L.T("The computer on air sends now playing") : L.T("Now playing for the website is off (Aertonn Production → Station settings → Website)"))
            : new Lamp("website", L.T("WEBSITE"), _web.Error == null ? LampState.Ok : LampState.Bad, _web.Error == null ? L.T("Sending") : L.T("Can't send"),
                _web.Error == null ? L.T("Website: now playing sent") : L.F("Website: can't send now playing ({0})", _web.Error)));

        var rec = RecService.ReadStatus();
        Show(new Lamp("rec", "REC", rec == null ? LampState.Off : !rec.Recording ? LampState.Bad : rec.SilentSeconds >= 30 ? LampState.Warn : LampState.Ok,
            rec == null ? L.T("Not running") : !rec.Recording ? L.T("NOT recording") : rec.SilentSeconds >= 30 ? L.F("Silence {0:0} s", rec.SilentSeconds) : L.T("Recording"),
            rec == null ? L.T("Aertonn Rec isn't running on this computer")
            : !rec.Recording ? L.T("Aertonn Rec is open but NOT recording")
            : rec.SilentSeconds >= 30 ? L.F("Aertonn Rec is recording silence ({0:0} s)", rec.SilentSeconds)
            : L.F("Aertonn Rec is recording: {0}", System.IO.Path.GetFileName(rec.File ?? ""))));

        Show(new Lamp("library", L.T("LIBRARY"), _library.Db != null ? LampState.Ok : _library.Error != null ? LampState.Bad : LampState.Off,
            _library.Db != null ? L.T("Open") : _library.Error != null ? L.T("Can't reach") : L.T("None"),
            _library.Db != null ? L.T("The library is open") : _library.Error is { } error ? L.F("The library can't be reached: {0}", error) : L.T("No library"), "Library"));

        Show(PlanLamp());

        var silence = _settings.Silence ?? new();
        double after = Math.Max(5, silence.Seconds);
        Show(!silence.Enabled
            ? new Lamp("deadair", L.T("DEAD AIR"), LampState.Off, L.T("Off"), L.T("Dead air isn't watched (Settings → Safety)"), "Safety")
            : _lastSilence >= after
                ? new Lamp("deadair", L.T("DEAD AIR"), LampState.Bad, L.F("Silent {0:0} s", _lastSilence), L.F("Nothing heard for {0:0} seconds", _lastSilence), "Safety")
                : new Lamp("deadair", L.T("DEAD AIR"), LampState.Ok, L.T("Watching"), L.F("Silence for {0:0} s or more is dead air: the next item plays", after), "Safety"));

        bool micLive = _micOn || _deskMic;
        Show(new Lamp("mic", "MIC", micLive ? LampState.Live : LampState.Off, micLive ? L.T("LIVE") : L.T("Closed"),
            micLive ? (_micOn ? L.T("The microphone is open") : L.T("The desk's mic fader is up (GPIO)")) : L.T("The microphone is closed"), "Microphone"));

        var g = _settings.Gpio ?? new();
        int wanted = (g.Enabled && g.Port.Length > 0 ? 1 : 0) + (g.Network?.Enabled == true ? 1 : 0)
                     + (g.Midi is { Enabled: true } m && (m.Input.Length > 0 || m.Output.Length > 0) ? 1 : 0);
        Show(wanted == 0
            ? new Lamp("gpio", "GPIO", LampState.Off, L.T("Off"), L.T("No GPIO set up"), "GPIO")
            : new Lamp("gpio", "GPIO", _gpio.Count >= wanted ? LampState.Ok : LampState.Bad,
                _gpio.Count >= wanted ? L.T("Ready") : L.F("{0} of {1} open", _gpio.Count, wanted),
                _gpio.Count >= wanted ? L.T("GPIO: the desk's lines are open") : L.T("GPIO: some can't be opened (the log says why)"), "GPIO"));

        // Several computers for the station (a shared library): this one on air, and the standby ones; and what is
        // risky in how this one is set up (Wi-Fi, battery), amber with it, also for a computer on its own.
        var setup = _setup;
        string Risky(string text) => setup.Count == 0 ? text : text + "\n\n" + string.Join("\n", setup.Select(w => "⚠ " + w.Text));
        string riskyShort = string.Join(", ", setup.Select(w => w.Short).Distinct());
        if (_productionMode)
            Show(new Lamp("studio", L.T("STUDIO"), LampState.Off, L.T("Production mode"), L.T("Playback in Production uses the separate Preview output.")));
        else if (IsStandby)
            Show(new Lamp("studio", L.T("STUDIO"), LampState.Warn, L.T("Standby"), Risky(StandbyText.Text ?? L.T("Checking which studio is on air…"))));
        else if (_role?.Studios is { } studios)
        {
            var standby = studios.Studios.Where(x => !x.OnAir && studios.Silent(x) < TimeSpan.FromMinutes(1)).Select(x => x.Computer).ToList();
            Show(new Lamp("studio", L.T("STUDIO"), setup.Count > 0 ? LampState.Warn : LampState.Ok,
                setup.Count > 0 ? riskyShort : standby.Count > 0 ? L.F("Standby: {0}", standby.Count) : L.T("On air"),
                Risky(standby.Count > 0 ? L.F("This computer is on air. Standby: {0}", string.Join(", ", standby))
                    : L.T("This computer is on air. No other computer is standby."))));
        }
        else if (setup.Count > 0)
            Show(new Lamp("studio", L.T("STUDIO"), LampState.Warn, riskyShort, string.Join("\n", setup.Select(w => "⚠ " + w.Text))));
        else if (_lamps.TryGetValue("studio", out var studioLamp))
            studioLamp.Box.IsVisible = false; // a computer on its own, nothing risky (any more): no lamp, as before

        var problems = _health?.Active ?? [];
        var alerts = _settings.Alerts;
        Show(new Lamp("alerts", L.T("ALERTS"), problems.Count > 0 ? LampState.Bad : alerts.Enabled && alerts.HasChannel ? LampState.Ok : LampState.Off,
            problems.Count > 0 ? Plural(problems.Count, "{0} problem", "{0} problems") : alerts.Enabled && alerts.HasChannel ? L.T("Nothing wrong") : L.T("Off"),
            problems.Count > 0 ? string.Join("\n", problems) : alerts.Enabled && alerts.HasChannel ? L.T("Alerts on: nothing wrong") : L.T("Alerts off (Settings)")));

        ScreenStrip.IsVisible = _settings.Screen.LampsAsPanel && _lamps.Values.Any(l => l.Box.IsVisible);
    }

    /// <summary>How many listen to the stream now (the computer on air reads them every minute).</summary>
    Lamp ListenersLamp()
    {
        if (_listeners is not { } counter)
            return new Lamp("listeners", L.T("LISTENERS"), LampState.Off, IsStandby ? L.T("Standby") : L.T("Off"),
                IsStandby ? L.T("The computer on air counts the listeners")
                    : L.T("Listeners aren't counted (Aertonn Production → Station settings → Streaming)"));
        // A count that is minutes old: the counting stopped (the log says why).
        if (counter.Count != null && StationTime.Now - counter.CountedAt > TimeSpan.FromMinutes(3))
            return new Lamp("listeners", L.T("LISTENERS"), LampState.Warn, "?", L.F("Listeners: not counted since {0:HH:mm}", counter.CountedAt));
        if (counter.Count is { } count)
            return new Lamp("listeners", L.T("LISTENERS"), LampState.Ok, count.ToString(System.Globalization.CultureInfo.CurrentCulture),
                L.F("{0} listening to the stream at {1:HH:mm} ({2}); Aertonn Production shows them hour by hour", count, counter.CountedAt, counter.Where));
        return counter.Error is { } error
            ? new Lamp("listeners", L.T("LISTENERS"), LampState.Warn, "?", L.F("Listeners: can't read them from {0} ({1})", counter.Where, error))
            : new Lamp("listeners", L.T("LISTENERS"), LampState.Off, "…", L.F("Listeners: asking {0}…", counter.Where));
    }

    /// <summary>Today's daily playlists: the hours left today that have an hour template should have one made.</summary>
    Lamp PlanLamp()
    {
        var now = StationTime.Now;
        // Checked before midnight: yesterday's answer isn't today's.
        if (_planCheck is { } old && old.At.Date != now.Date) _planCheck = null;
        if (_planCheck is not { } check || now - check.At > TimeSpan.FromMinutes(1))
        {
            if (_planChecking is not { IsCompleted: false } && _library.Db is { } db && _scheduler?.Current is { } data)
                _planChecking = Task.Run(() =>
                {
                    try
                    {
                        var hour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0);
                        var wanted = Enumerable.Range(0, 24 - now.Hour).Select(h => hour.AddHours(h)).Where(h => data.TemplateAt(h) != null).ToList();
                        var made = wanted.Count == 0 ? new() : new PlanStore(db).Hours(wanted[0], wanted[^1].AddHours(1));
                        var missing = wanted.Where(h => !made.ContainsKey(h)).ToList();
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => _planCheck = (now, missing, wanted.Count));
                    }
                    catch (Exception ex)
                    {
                        AppLog.Write($"Today's playlist check: {ex.Message}");
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => _planCheck = (now, [], -1));
                    }
                });
        }
        // No library (still opening, or lost): nothing known, rather than an old answer; checked as soon as it is there.
        if (_library.Db == null || _scheduler == null)
            return new Lamp("plan", L.T("TODAY'S PLAYLIST"), LampState.Off, L.T("Can't check"), L.T("Today's daily playlists can't be read now"));
        if (_planCheck is not { } c) return new Lamp("plan", L.T("TODAY'S PLAYLIST"), LampState.Off, "…", L.T("Checking today's daily playlists"));
        if (c.Planned < 0) return new Lamp("plan", L.T("TODAY'S PLAYLIST"), LampState.Off, L.T("Can't check"), L.T("Today's daily playlists can't be read now"));
        if (c.Planned == 0) return new Lamp("plan", L.T("TODAY'S PLAYLIST"), LampState.Off, L.T("No templates"),
            L.T("No hour templates for the rest of today: fill music and the playlist on screen play"));
        if (c.Missing.Count == 0) return new Lamp("plan", L.T("TODAY'S PLAYLIST"), LampState.Ok, L.T("Ready"),
            L.T("Every hour left today with an hour template has its daily playlist"));
        return new Lamp("plan", L.T("TODAY'S PLAYLIST"), c.Missing[0] <= now.AddHours(1) ? LampState.Bad : LampState.Warn,
            Plural(c.Missing.Count, "{0} hour missing", "{0} hours missing"),
            L.F("No daily playlist yet for {0} (Aertonn Production → Daily playlists makes them)", string.Join(", ", c.Missing.Select(h => h.ToString("HH:mm")))));
    }

    /// <summary>
    /// The red sign: MIC LIVE while the mic is open (the MIC button, or the desk's mic fader by GPIO), ON AIR while a
    /// live show (its presenter said they are there) or a live input is on air. Nothing on a standby computer.
    /// </summary>
    void UpdateOnAirSign(PlayerStatus? st = null)
    {
        string? text = null;
        if (LiveStudio)
        {
            var current = st is { State: PlayerState.Playing } playing ? playing.Current : null;
            if (_micOn || _deskMic) text = L.T("MIC LIVE");
            else if (_show is { } show && _showMode == ShowMode.Assisted) text = L.F("ON AIR · {0}", show.Show.Name.Trim() is { Length: > 0 } n ? n : L.T("live show"));
            else if (current != null && LiveInput.Is(current.Path)) text = L.T("ON AIR · LIVE INPUT");
        }
        bool lit = text != null;
        StudioSign.Show(text); // for the studio clock (Aertonn Tempo) on this computer
        OnAirSign.IsVisible = lit && _settings.Screen.OnAirSign;
        if (lit) OnAirSignText.Text = text;
        _signLit = lit;
    }

    /// <summary>The sign's state (whether shown or not), for the GPIO output of a real studio lamp.</summary>
    bool _signLit;
}
