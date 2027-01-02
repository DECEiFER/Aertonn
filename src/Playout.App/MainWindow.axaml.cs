using Playout.Library;
using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Playout.App.Controls;
using Playout.Engine;
using Track = Playout.Engine.Track;

namespace Playout.App;

public partial class MainWindow : Window, IShowsProblems
{
    void IShowsProblems.ShowProblem(string text) => LastLog.Text = text;

    readonly PlayoutEngine? _engine;
    readonly AppSettings _settings = AppSettings.Load();
    readonly ObservableCollection<PlaylistRow> _rows = new();
    readonly Dictionary<Guid, PlaylistRow> _rowsById = new();
    readonly DispatcherTimer _fastTimer;
    PlaylistSnapshot? _snapshot;
    Guid? _lastOnAirId;
    PlayerState _lastFollowState;
    Guid? _waveTrackId;
    long _wavePlaybackId;
    IDisposable? _nextFlash;

    static readonly DataFormat<Guid[]> RowDragFormat = DataFormat.CreateInProcessFormat<Guid[]>("RadioPlayout.Rows");
    int _slowTick;
    StreamState? _lastStreamState;
    DateTime _streamSince;
    DateTime _playedDay = StationTime.Today;
    int _playedToday;
    bool _settingsOpen;
    Window? _settingsDialog;
    DateTime? _playlistEnds;
    bool _micKeyHeld;
    List<(string Id, KeyGesture? Gesture)> _shortcuts = new();
    readonly HashSet<Key> _keysDown = new(); // shortcut keys held down: auto-repeat must not toggle Pause or a cart over and over
    bool _micOn;

    public MainWindow() : this(ForcedDeviceFromArgs()) { }

    internal MainWindow(int? forcedDevice)
    {
        CurrentStation.Id = _settings.Station;
        _asRun = new(AsRunLog.DefaultFolder);
        _productionMode = _settings.ProductionMode;
        InitializeComponent();
        WindowPlacement.Remember(this, Path.Combine(AppSettings.DataFolder, "broadcast-window.json"));
        Problems.Watch(this);
        Localization.Apply(this);
        Playlist.ItemsSource = _rows;

        try
        {
            _settings.RefreshAudioDeviceIdentities();
            var cues = new CueStore(Path.Combine(AppSettings.DataFolder, "cues.json"));
            _engine = new PlayoutEngine(_settings.Routing, cues, forcedDevice,
                new LoudnessStore(Path.Combine(AppSettings.DataFolder, "loudness.txt")), _settings.AudioBufferMs,
                production: _productionMode);
            _engine.GuardStudioAudio(() => !_routingStudioMode && (_productionMode || LiveStudio));
            _engine.Log += msg =>
            {
                AppLog.Write(msg);
                Dispatcher.UIThread.Post(() => LastLog.Text = msg);
            };
            Watchdog.Watch(_engine);
            var engine = _engine;
            _library.SetTrackTypes = engine.SetFileTypes;
            _engine.OnAir += LogPlaylistStart;
            _engine.OffAir += (track, _, ended) => LogPlaylistEnd(track.Id, ended);
            _library.AttachCues(cues, paths => engine.ReloadCues(paths));
            _engine.PlaylistChanged += snap => Dispatcher.UIThread.Post(() =>
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                ApplySnapshot(snap);
                Slow("playlist", start);
            });
        }
        catch (Exception ex)
        {
            AudioUnavailableBanner.IsVisible = true;
            AudioUnavailableText.Text = L.F("Audio engine failed to start: {0}", ex.Message);
            AppLog.Write(AudioUnavailableText.Text);
        }

        _library.Message += message =>
        {
            AppLog.Write(message);
            LastLog.Text = message;
        };
        _library.Changed += () => ScanButton.Content = _library.IsScanning ? L.T("Stop") : L.T("Scan");
        Tracks.EnableFilters();
        Tracks.Attach(_library);
        Tracks.CategoryFolders = () => CategoryFolders();
        Tracks.CanEditCategories = false; // Aertonn Production edits them
        Tracks.MayEditTracks = () => _singleOperator || _user?.Can(Permission.Library) == true;
        Tracks.AuthorizeDropImport = AuthorizeDropImport;
        _library.Changed += MoveFolderCategories;
        _asRun.Database = () => _library.Db;
        _library.Changed += () => _asRun.Sync(now: true); // the history in the files, once the database is open
        _library.Changed += ListenForStationChanges;
        _library.SetEndingOverrides = endings =>
        {
            _endingOverrides = endings;
            foreach (var row in _rows) ApplyEndingOverride(row);
        };
        _ = _library.OpenAsync(_settings.Library);
        ApplyAutoScan();

        BuildCartwall();
        LoadSettingsIntoUi();
        ApplyShortcuts();
        WireEvents();
        WirePlaylistView();
        WireLogin();

        if (_engine != null)
        {
            _engine.CrossfadeSeconds = _settings.Crossfade;
            _engine.OtherCrossfadeSeconds = _settings.OtherCrossfade;
            _engine.Mode = _settings.Mode;
            _engine.ConfigureMic(_settings.ActiveMic);
            _engine.ConfigureTimeSignal(_settings.TimeSignal);
            // Takes: the time and temperature, put together when they go on air
            _takes.Settings = _settings.Takes ?? new();
            _takes.Message += message => AppLog.Write(message);
            _engine.TakeSource = _takes.Source;
            ApplySafety();
            ApplyRds();
            ApplyGpio();
            ApplyLoudness();
            _engine.OpenProgramPlugins(AppSettings.ProgramPluginFolder, _settings.EnabledProgramPlugins ?? []);
            // Saved while this computer was on air for another station (it was changed in Settings): not this one's.
            if (_settings.PlaylistStation > 0 && _settings.PlaylistStation != CurrentStation.Id)
            {
                AppLog.Write($"The playlist saved was station {_settings.PlaylistStation}'s; this computer is now on air for station {CurrentStation.Id}: not put back");
                _settings.PlaylistItems = new();
                _settings.OnAirIndex = -1;
            }
            FillPlayedTimes(_settings.PlaylistItems, _settings.OnAirIndex);
            LeaveOutOldItems();
            AddEntries(_settings.PlaylistItems);
            StartStudioRole();
            CarryOn().Report();
            _scheduler = new Scheduler(_engine, ScheduleSource.LoadLocal(), new ScheduleSource(() => _library.Db)) { Standby = !LiveStudio };
            _scheduler.Message += message =>
            {
                AppLog.Write(message);
                Dispatcher.UIThread.Post(() => LastLog.Text = message);
            };
            // Saved in the schedule program: show what is coming up now.
            _scheduler.Reloaded += () => Dispatcher.UIThread.Post(() => ReadUpcoming(StationTime.Now, force: true));
            var scheduler = _scheduler;
            // The daily playlists: made ahead, put in the playlist as their hours come.
            _plan = new PlanPlayer(_engine, _library, () => scheduler.Current, PlanOptions, () => Math.Clamp(_settings.PlanDaysAhead, 0, 14));
            _plan.Standby = !LiveStudio;
            _scheduler.Reloaded += () => _plan.ScheduleChanged();
            _plan.Message += message =>
            {
                AppLog.Write(message);
                Dispatcher.UIThread.Post(() => LastLog.Text = message);
            };
            ApplySafety();
        }
        ApplyWebNowPlaying();
        ApplyListeners();
        ApplyRemote();
        ApplyStreamDeck();
        ApplyScreen(); // with or without sound: the lamps, the counters and the sign as this computer has them
        StartBackups();
        AppLog.Write($"Started {AppInfo.Name} {Updates.CurrentText}");

        // Saved every few seconds (only when something changed), so a crash or power cut loses next to nothing.
        _saveTimer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => SaveSettings());
        _saveTimer.Start();

        _fastTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => Tick());
        _fastTimer.Start();
        StartCartDisplay();
        // The screen keeps itself up to date: if it stops (the window's event loop no longer wakes), it is woken.
        _screenWatch = new Timer(_ => WatchScreen(), null, 10_000, 1000);

        // Look for a new version shortly after start (not while everything is still loading), then every few hours.
        _updateTimer = new DispatcherTimer(TimeSpan.FromSeconds(15), DispatcherPriority.Background, async (_, _) =>
        {
            _updateTimer!.Interval = UpdateCheckInterval;
            if (_settings.CheckForUpdates && !Updates.IsDevBuild) await CheckForUpdate(quiet: true);
        });
        _updateTimer.Start();
        Tick();
    }

    /// <summary><c>--device=N</c> sends every output to BASS device N, ignoring the routing in Settings (0 = "no sound", for testing).</summary>
    internal static int? ForcedDeviceFromArgs()
    {
        var arg = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--device="));
        return arg != null && int.TryParse(arg["--device=".Length..], out int d) ? d : null;
    }

    // ───────────────────────── Wiring ─────────────────────────

    void WireEvents()
    {
        AudioRecoverySettingsButton.Click += async (_, _) => await OpenSettings("Audio");
        PlayButton.Click += (_, _) => PlayPressed();
        PauseButton.Click += async (_, _) => await PausePressed();
        NextButton.Click += async (_, _) => await NextPressed();
        StopButton.Click += async (_, _) => await StopPressed();
        MicButton.PropertyChanged += (_, e) =>
        {
            if (e.Property == Button.IsPressedProperty) UpdateMic();
        };
        MicButton.Click += (_, _) => ToggleMic();
        WaveMain.SeekRequested += position => SeekOnAir(position).Report();
        WaveOverview.SeekRequested += position => SeekOnAir(position).Report();
        WaveMain.ZoomRequested += SetSoloWaveformWindow;
        WireDeckPlayers();

        AutoSwitch.Click += (_, _) => SetAutomationMode(NextMode(_settings.Mode));
        RepeatButton.Click += (_, _) =>
        {
            if (_engine is { } engine && engine.GetStatus().Current is { } track) engine.ToggleRepeat(track.Id);
        };

        ShowHereButton.Click += (_, _) => PresenterHere();
        ShowKeepAutoButton.Click += (_, _) => PresenterKeepsAuto();

        AddStreamButton.Click += async (_, _) => await AddStream();
        AddPauseButton.Click += async (_, _) => await AddPause();
        RequestsButton.Click += (_, _) => OpenRequests();
        PresenterButton.Click += (_, _) => OpenPresenterView();
        OpenListButton.Click += async (_, _) => await OpenPlaylist();
        SaveListButton.Click += async (_, _) => await SavePlaylist();
        RemoveButton.Click += (_, _) => RemoveSelected();
        ClearButton.Click += async (_, _) => await ClearPlaylist();
        UpButton.Click += (_, _) => MoveSelected(-1);
        DownButton.Click += (_, _) => MoveSelected(+1);

        Playlist.DoubleTapped += (_, e) =>
        {
            if (_locked || (e.Source as Control)?.DataContext is not PlaylistRow { IsPlayed: false, IsPreview: false } row) return;
            // The row's own buttons already handled the gesture.
            if (e.Source is Visual v && (v is Button || v.FindAncestorOfType<Button>() != null)) return;
            EditSelectedSegue(row).Report();
        };
        var editCues = new MenuItem { Header = L.T("Edit cue points…"), InputGesture = new KeyGesture(Key.E, CommandModifiers) };
        editCues.Click += async (_, _) => await EditSelectedCues();
        var editSegue = new MenuItem { Header = L.T("Segue with the next…"), InputGesture = new KeyGesture(Key.G, CommandModifiers) };
        editSegue.Click += async (_, _) => await EditSelectedSegue();
        var insertVoiceTrack = new MenuItem { Header = L.T("Insert voice track…") };
        insertVoiceTrack.Click += async (_, _) => await InsertPlaylistVoiceTrack();
        var recordVoiceTrack = new MenuItem { Header = L.T("Record voice track…") };
        recordVoiceTrack.Click += async (_, _) => await RecordPlaylistVoiceTrack();
        var editTags = new MenuItem { Header = L.T("Edit tags…"), InputGesture = new KeyGesture(Key.T, CommandModifiers) };
        editTags.Click += async (_, _) => await EditSelectedTags();
        var editPause = new MenuItem { Header = L.T("Edit pause…") };
        editPause.Click += async (_, _) => await EditSelectedPause();
        var marker = new MenuItem { Header = L.T("Playlist marker…") };
        marker.Click += async (_, _) =>
        {
            if (_locked || _engine is not { } engine || Playlist.SelectedItem is not PlaylistRow { IsPreview: false, IsPlayed: false } row) return;
            var label = await Dialogs.AskText(this, L.T("Playlist marker…"),
                L.T("Add a visual reminder before this item. Leave it empty to remove the marker."),
                row.PlaylistMarker ?? "", _ => null);
            if (label != null && !row.IsPlayed) engine.SetPlaylistMarker(row.Id, label);
        };
        Guid? markerToMove = null;
        var moveMarker = new MenuItem { Header = L.T("Move marker…") };
        moveMarker.Click += (_, _) =>
        {
            if (_locked || Playlist.SelectedItem is not PlaylistRow { IsPreview: false, IsPlayed: false, HasPlaylistMarker: true } row) return;
            markerToMove = row.Id;
            LastLog.Text = L.T("Right-click the destination track and choose Place marker here.");
        };
        var placeMarker = new MenuItem { Header = L.T("Place marker here") };
        placeMarker.Click += (_, _) =>
        {
            if (_locked || _engine is not { } engine || markerToMove is not { } source ||
                Playlist.SelectedItem is not PlaylistRow { IsPreview: false, IsPlayed: false, HasPlaylistMarker: false } row ||
                !_rowsById.TryGetValue(source, out var from) || from.IsPlayed) return;
            engine.MovePlaylistMarker(source, row.Id);
            markerToMove = null;
        };
        var remove = new MenuItem { Header = L.T("Remove"), InputGesture = new KeyGesture(Key.Delete) };
        remove.Click += (_, _) => RemoveSelected();
        var copyPath = new MenuItem { Header = L.T("Copy Path") };
        IEnumerable<string> SelectedPaths() => Playlist.SelectedItems?.OfType<PlaylistRow>()
            .Select(row => row.BitratePath).OfType<string>().Select(SharedPaths.ToLocal).Distinct() ?? [];
        copyPath.Click += async (_, _) =>
        {
            if (Clipboard is { } clipboard) await clipboard.SetTextAsync(string.Join(Environment.NewLine, SelectedPaths()));
        };
        Playlist.ContextMenu = new ContextMenu { Items = { editCues, editSegue, insertVoiceTrack, recordVoiceTrack, editTags, editPause, marker, moveMarker, placeMarker, copyPath, remove } };
        Playlist.ContextMenu.Opening += (_, _) =>
        {
            // Only what can be done to the row: a scheduled one still to come is changed in Aertonn Production; a stream has no file.
            var row = Playlist.SelectedItem as PlaylistRow;
            bool file = row is { IsPreview: false, Track.IsStream: false };
            bool history = row?.IsPlayed == true;
            copyPath.IsEnabled = SelectedPaths().Any();
            editCues.IsEnabled = editTags.IsEnabled = file;
            editSegue.IsVisible = marker.IsVisible = !history;
            editSegue.IsEnabled = file && !history;
            var voice = VoiceTrackJoin(row);
            insertVoiceTrack.IsVisible = recordVoiceTrack.IsVisible = voice != null;
            insertVoiceTrack.Header = voice?.Existing == null ? L.T("Insert voice track…") : L.T("Replace voice track from file…");
            recordVoiceTrack.Header = voice?.Existing == null ? L.T("Record voice track…") : L.T("Record replacement voice track…");
            remove.IsEnabled = Playlist.SelectedItems?.OfType<PlaylistRow>().Any(r => !r.IsPreview) == true;
            editPause.IsVisible = row is { IsPause: true, IsPlayed: false };
            editPause.IsEnabled = row is { IsPause: true, IsPlaying: false, IsPlayed: false, IsPreview: false };
            marker.IsEnabled = !_locked && row is { IsPreview: false, IsPlayed: false };
            moveMarker.IsVisible = marker.IsEnabled && row is { HasPlaylistMarker: true };
            placeMarker.IsVisible = marker.IsEnabled && row is { HasPlaylistMarker: false } &&
                markerToMove is { } source && _rowsById.TryGetValue(source, out var from) && from.HasPlaylistMarker && !from.IsPlayed;
        };

        Playlist.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete) { RemoveSelected(); e.Handled = true; }
            else if (e.Key == Key.Enter && Playlist.SelectedItem is PlaylistRow row) { PlayNow(row).Report(); e.Handled = true; }
        };

        WirePlaylistRowDrag();

        // File drops also come from the library, music browser, and OS file manager.
        Playlist.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.Handled = true;
            bool moving = e.DataTransfer.Contains(RowDragFormat);
            e.DragEffects = moving ? DragDropEffects.Move
                : e.DataTransfer.Contains(AudioFiles.DragFormat) || e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy
                : DragDropEffects.None;
            if (_locked || e.DragEffects == DragDropEffects.None || _playlistScroll is not { } scroll)
            {
                e.DragEffects = DragDropEffects.None;
                EndPlaylistDrop();
                return;
            }
            if (!UpdatePlaylistDrop(e.GetPosition(scroll))) e.DragEffects = DragDropEffects.None;
            if (!moving) StopFollowing(surely: true);
        });
        Playlist.AddHandler(DragDrop.DragLeaveEvent, (_, _) => EndPlaylistDrop());
        Playlist.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            EndPlaylistDrop();
            if (_locked) return;
            int insertAt = EngineIndex(_playlistScroll is { } scroll ? DropIndex(e.GetPosition(scroll)) : _rows.Count);
            if (insertAt < FirstUpcomingIndex()) { e.DragEffects = DragDropEffects.None; e.Handled = true; return; }

            if (e.DataTransfer.TryGetValue(RowDragFormat) is { } ids)
            {
                _engine?.Move(ids, insertAt);
                e.Handled = true;
                return;
            }
            var paths = DroppedFiles.Paths(e.DataTransfer);
            if (paths.Length == 0) return;
            e.Handled = true;
            if (_rows.Count == 0) insertAt = -1;
            var items = _snapshot?.Items;
            var before = items?.ElementAtOrDefault(insertAt)?.Id;
            var after = insertAt > 0 ? items?.ElementAtOrDefault(insertAt - 1)?.Id : null;
            DropIntoPlaylist(paths, insertAt, before, after).Report();
        });

        Library.AddRequested += (paths, asNext) => AddPaths(paths, asNext ? NextInsertIndex() : -1, reveal: true, analyze: true);
        Tracks.AddRequested += (paths, asNext) => AddPaths(paths, asNext ? NextInsertIndex() : -1, reveal: true);
        LibraryListenBar.Selected = () => Tracks.SelectedSong;
        LibraryListenBar.UseOffAir(path => _engine?.OpenOffAirPreview(path));
        LibraryListenBar.Problem += message => LastLog.Text = message;
        Tracks.SongSelectionChanged += LibraryListenBar.UpdateSelection;
        Tracks.ListenRequested += path => LibraryListenBar.Listen(path,
            Tracks.SelectedSong is { } selected && selected.Path == path ? selected.Title : Path.GetFileNameWithoutExtension(path));
        Tracks.EditCuesRequested += async path => await EditCues(path, Path.GetFileNameWithoutExtension(path));
        Tracks.EditTagsRequested += async paths => await EditTags(paths);
        Tracks.AutoCueRequested += async paths => await AutoCue(paths);
        WireSideTabs();
        Closed += (_, _) => _historyRefresh?.Stop();
        ShowSideTab(_settings.SideTab);
        double share = Math.Clamp(_settings.SideShare, 0.2, 0.7);
        Body.ColumnDefinitions[0].Width = new GridLength(1 - share, GridUnitType.Star);
        Body.ColumnDefinitions[2].Width = new GridLength(share, GridUnitType.Star);
        ScanButton.Click += async (_, _) =>
        {
            if (_library.IsScanning) _library.CancelScan();
            else await _library.ScanAsync(_settings.Library.Folders);
        };
        Library.RootChanged += root => _settings.MusicFolder = root;
        Library.Categories = () =>
        {
            try { return _library.Db?.Categories() is { } all ? Playout.Library.CategoryTree.Flatten(all).Select(x => (x.Category.Id, Playout.Library.CategoryTree.PathOf(all, x.Category.Id))).ToList() : []; }
            catch { return []; }
        };
        Library.CategoryOf = folder =>
        {
            try { return _library.Db?.FolderCategories().TryGetValue(SharedPaths.ToLibrary(folder), out long id) == true ? id : null; }
            catch { return null; }
        };
        Library.FolderCategoryRequested += async (folder, id) => await SetFolderCategory(folder, id);
        Library.EditCuesRequested += async path => await EditCues(path, Path.GetFileNameWithoutExtension(path));
        Library.EditTagsRequested += async path => await EditTags([path]);

        StreamToggle.Click += (_, _) => { if (MayToggleStream()) ToggleStreaming(); };
        // Right-click: explicit start and stop; Stop also clears an error (a click on an error retries).
        var startStream = new MenuItem { Header = L.T("Start streaming") };
        startStream.Click += (_, _) => { if (_engine?.GetStatus().Stream is StreamState.Off or StreamState.Failed && MayToggleStream()) ToggleStreaming(); };
        var stopStream = new MenuItem { Header = L.T("Stop streaming") };
        stopStream.Click += (_, _) => { if (MayToggleStream()) _engine?.StopStreaming(); };
        var streamMenu = new ContextMenu { Items = { startStream, stopStream } };
        streamMenu.Opening += (_, _) =>
        {
            var state = _engine?.GetStatus().Stream ?? StreamState.Off;
            startStream.IsEnabled = state is StreamState.Off or StreamState.Failed;
            stopStream.IsEnabled = state != StreamState.Off;
            stopStream.Header = state switch
            {
                StreamState.Connecting => L.T("Cancel connecting"),
                StreamState.Failed => L.T("Turn streaming off"),
                _ => L.T("Stop streaming"),
            };
        };
        StreamToggle.ContextMenu = streamMenu;
        SettingsButton.Click += async (_, _) => await OpenSettings();
        ProductionButton.Click += (_, _) => OpenProduction();
        ReportsButton.Click += (_, _) => OpenReports();
        ProductionModeButton.Click += (_, _) => SwitchStudioMode().Report();
        ShowStudioMode();

        // Tunnel: the operator's shortcuts come before whatever control has focus (Space on a button, keys in the playlist).
        AddHandler(KeyDownEvent, OnShortcutKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnShortcutKeyUp, RoutingStrategies.Tunnel);
        KeyDown += OnWindowKeyDown;
        // Releasing the mic key in another window never reaches us: close a held mic when focus leaves (a mic
        // switched on with a press stays on).
        Deactivated += (_, _) =>
        {
            _keysDown.Clear();
            _micKeyHeld = false;
            UpdateMic();
        };
        bool drainingStudio = false, studioDrained = false;
        Closing += async (_, e) =>
        {
            if (e.Cancel) return;
            // Ask while playback is still running. The accepted programmatic close then drains a live studio.
            if (!e.IsProgrammatic && e.CloseReason == WindowCloseReason.WindowClosing && !drainingStudio)
            {
                e.Cancel = true;
                await ConfirmBroadcastClose();
                return;
            }
            if (!studioDrained && (drainingStudio || _settings.Library.IsMySql && LiveStudio && _role != null))
            {
                e.Cancel = true;
                if (drainingStudio) return;
                drainingStudio = true;
                _changingStudioMode = true;
                try { await _role!.StopAsync().WaitAsync(TimeSpan.FromSeconds(9)); }
                catch (TimeoutException) { /* Another studio will use the unconfirmed failover path. */ }
                studioDrained = true;
                Close();
                return;
            }
            double playlist = Body.ColumnDefinitions[0].ActualWidth, side = Body.ColumnDefinitions[2].ActualWidth;
            if (playlist + side > 0) _settings.SideShare = Math.Round(side / (playlist + side), 3);
            SaveSettings();
        };
        Closed += (_, _) => LibraryListenBar.Close();
        Closed += (_, _) => _rds?.Dispose();
        Closed += (_, _) => StudioSign.Clear(); // the studio clock's sign goes out with the on-air program
        // This computer's log, for Aertonn Production → Station → Studios.
        var lib = _settings.Library;
        _logShipper = new LogShipper(() => _library.Db, $"{CurrentStation.Id}|{(lib.IsMySql ? $"{lib.Server}/{lib.Database}" : lib.SqliteFile)}");
        Closed += (_, _) => _logShipper.Dispose();
        Closed += (_, _) => StopGpio();
        Closed += (_, _) => StopStreamDeck();
        Closed += (_, _) => _web?.Dispose();
        Closed += (_, _) => _listeners?.Dispose();
        Closed += (_, _) =>
        {
            // Nothing keeps running for a closed window.
            _fastTimer.Stop();
            StopCartDisplay();
            StopStationSettingsSync();
            _presenter?.Close(); // its own window (another screen), not one this one owns
            StopScreenWatch();
            _saveTimer.Stop();
            _updateTimer?.Stop();
            _health?.Dispose();
            _takes.Dispose();
            _role?.Dispose();
            _backups?.Dispose();
            _scheduler?.Dispose();
            LogCartsOnAir();
            _asRun.Close();
        };
        Closed += (_, _) =>
        {
            Watchdog.Watch(null);
            _engine?.Dispose();
            // After the settings are saved and the sound card is free, so the new version starts cleanly.
            if (_restartAfterClose)
            {
                SingleInstance.Release(); // the new version takes it
                Updates.Restart();
            }
        };
        UpdateButton.Click += async (_, _) => { if (_update != null) await ShowUpdate(_update); };
    }

    /// <summary>Play resumes or starts from the queue's playback position.</summary>
    void PlayPressed()
    {
        if (_engine == null) return;
        if (IsStandby && _role?.Studios?.OnAir is { } studio && studio.Computer != StudioRole.Me)
        {
            AskTakeOnAir().Report();
            return;
        }
        if (!_restored)
        {
            // Still putting the playlist back: Play then, not now (it would start an item that already played).
            _playWhenRestored = true;
            LastLog.Text = L.T("Starting: it plays as soon as the playlist is back");
            return;
        }
        if (IsStandby)
        {
            LastLog.Text = StandbyText.Text;
            return;
        }
        _engine?.Play();
    }

    static KeyModifiers CommandModifiers =>
        Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;

    /// <summary>The operator's shortcuts (Settings → Shortcuts): transport, mic and the carts on screen.</summary>
    void OnShortcutKeyDown(object? sender, KeyEventArgs e)
    {
        if (_locked) return; // nobody logged in
        if (Shortcuts.FromEvent(e) is not { } pressed) return;
        // Plain keys type text in a text box (e.g. searching the music folder).
        if (FocusManager?.GetFocusedElement() is TextBox && Shortcuts.TypesText(pressed)) return;
        if (_shortcuts.FirstOrDefault(s => pressed.Equals(s.Gesture)).Id is not { } id) return;
        e.Handled = true;
        if (!_keysDown.Add(e.Key)) return; // auto-repeat
        switch (id)
        {
            case Shortcuts.Play: PlayPressed(); break;
            case Shortcuts.Pause: PausePressed().Report(); break;
            case Shortcuts.Next: NextPressed().Report(); break;
            case Shortcuts.Stop: StopPressed().Report(); break;
            case Shortcuts.Mic:
                if (_settings.MicToggle) ToggleMic();
                else { _micKeyHeld = true; UpdateMic(); }
                break;
            case Shortcuts.Stream: if (StreamToggle.IsVisible && MayToggleStream()) ToggleStreaming(); break;
            default:
                ToggleCart(Array.FindIndex(Shortcuts.Actions, a => a.Id == id) - Array.FindIndex(Shortcuts.Actions, a => a.Id == Shortcuts.Cart(0)));
                break;
        }
    }

    void OnShortcutKeyUp(object? sender, KeyEventArgs e)
    {
        _keysDown.Remove(e.Key);
        // Key only: the modifiers may already be up.
        if (!_micKeyHeld || _shortcuts.FirstOrDefault(s => s.Id == Shortcuts.Mic).Gesture?.Key != e.Key) return;
        _micKeyHeld = false;
        UpdateMic();
        e.Handled = true;
    }

    /// <summary>Reads the shortcuts from the settings and shows them on the buttons.</summary>
    void ApplyShortcuts()
    {
        _shortcuts = _settings.Shortcuts
            .Select(kv => (Id: kv.Key, Gesture: Shortcuts.Parse(kv.Value)))
            .Where(s => s.Gesture != null && Shortcuts.Actions.Any(a => a.Id == s.Id))
            .ToList();
        string Key(string id) => _shortcuts.FirstOrDefault(s => s.Id == id).Gesture is { } g ? $" ({Shortcuts.Display(g)})" : "";
        ToolTip.SetTip(PlayButton, L.T("Play") + Key(Shortcuts.Play));
        ToolTip.SetTip(PauseButton, L.T("Pause / resume") + Key(Shortcuts.Pause));
        ToolTip.SetTip(NextButton, L.T("Next, crossfade now") + Key(Shortcuts.Next));
        ToolTip.SetTip(StopButton, L.T("Stop") + Key(Shortcuts.Stop));
        ToolTip.SetTip(MicButton, _settings.MicToggle
            ? L.F("Press to open the mic, press again to close it{0}. Music and cartwall fade down while the mic is open.", Key(Shortcuts.Mic))
            : L.F("Hold to talk{0}. Music and cartwall fade down while the mic is open.", Key(Shortcuts.Mic)));
        // The mode may have changed: start closed.
        _micLatched = false;
        UpdateMic();
        ShowCartShortcuts();
        _lastStreamState = null; // refresh the STREAM tooltip
    }

    string StreamKey() =>
        _shortcuts.FirstOrDefault(s => s.Id == Shortcuts.Stream).Gesture is { } g ? $" ({Shortcuts.Display(g)})" : "";

    /// <summary>The shortcut for a cart, as shown on it ("" if none).</summary>
    string CartShortcut(int index) =>
        _shortcuts.FirstOrDefault(s => s.Id == Shortcuts.Cart(index)).Gesture is { } g ? Shortcuts.Display(g) : "";

    // ───────────────────────── Adverts on air ─────────────────────────
    // An advert is paid air time: Next, Pause, Stop and putting another item on air ask first while one plays
    // (with no Enter shortcut in the question), so it isn't cut by accident but still can be in an emergency.

    static bool AdvertOnAir(PlayerStatus st) => st.State == PlayerState.Playing && st.Current?.Kind == TrackKind.Commercial;

    bool _askingAboutAdvert;

    /// <summary>True if nothing is lost by <paramref name="action"/>, or the operator says to do it anyway.</summary>
    async Task<bool> MayCutAdvert(string action, string question)
    {
        if (_engine?.GetStatus() is not { } st || !AdvertOnAir(st)) return true;
        if (_askingAboutAdvert)
        {
            // The question is already open (maybe behind another window): in front again.
            if (OwnedWindows.Concat(_presenter?.OwnedWindows ?? []).LastOrDefault(w => w is not (RequestsWindow or ReportsWindow or PresenterWindow)) is { } open) Front(open);
            return false;
        }
        _askingAboutAdvert = true;
        try
        {
            string what = st.Current!.Advertiser is { Length: > 0 } client ? $"{st.Current.Display} ({client})" : st.Current.Display;
            return await Dialogs.Confirm(AskOver(), L.T("Commercial on air"), L.F("A commercial is on air: {0}.", what) + "\n\n" + question, action,
                enterConfirms: false);
        }
        finally
        {
            _askingAboutAdvert = false;
        }
    }

    /// <summary>Where a question goes: over the presenter view when that is where it was pressed (it may be on another screen).</summary>
    Window AskOver() => _presenter is { IsActive: true } presenter ? presenter : this;

    async Task NextPressed()
    {
        if (await MayCutAdvert(L.T("Next"), L.T("Cut it and go to the next item now?"))) _engine?.Next();
    }

    async Task PausePressed()
    {
        // Resuming is always fine.
        if (_engine?.GetStatus().State == PlayerState.Paused || await MayCutAdvert(L.T("Pause"), L.T("Pause it anyway?"))) _engine?.TogglePause();
    }

    async Task StopPressed()
    {
        if (await MayCutAdvert(L.T("Stop"), L.T("Stop it anyway?"))) _engine?.Stop();
    }

    /// <summary>
    /// The last press of a row's button: a second one within a moment is the rest of a double-click (▶ turns into
    /// fade-out where it was, so it would fade the song it just started).
    /// </summary>
    long _lastRowButton;

    bool RowButtonPressedAgain()
    {
        long now = Environment.TickCount64;
        bool again = now - _lastRowButton < 600;
        _lastRowButton = now;
        return again;
    }

    /// <summary>MANUAL: a song's ▶ in the playlist puts it on air now.</summary>
    async void RowPlay_Click(object? sender, RoutedEventArgs e)
    {
        if (RowButtonPressedAgain()) return;
        if ((sender as Control)?.DataContext is PlaylistRow row) await PlayNow(row);
    }

    /// <summary>MANUAL: the song on air fades out (a few seconds); the next waits for Play.</summary>
    async void RowFade_Click(object? sender, RoutedEventArgs e)
    {
        if (RowButtonPressedAgain()) return;
        if (sender is Button { DataContext: PlaylistRow { IsPlaying: true } row } &&
            await MayCutAdvert(L.T("Fade out"), L.T("Fade it out anyway?")))
            _engine?.FadeOut(expectedTrack: row.Id);
    }

    /// <summary>MANUAL here: the rows' ▶ and fade-out (not on a standby computer: it plays nothing).</summary>
    bool RowButtonsOn => _engine?.AutoAdvance == false && !IsStandby;

    /// <summary>The playlist rows' ▶ and fade-out buttons follow the automation mode, and on air / standby.</summary>
    void ShowRowButtons()
    {
        bool on = RowButtonsOn;
        foreach (var row in _rowsById.Values) row.Assisted = on;
        ApplyPlaylistActionColumn(PlaylistHeader);
        foreach (var grid in Playlist.GetVisualDescendants().OfType<Grid>().Where(g => g.Classes.Contains("playlist-row")))
            ApplyPlaylistActionColumn(grid);
    }

    async Task PlayNow(PlaylistRow row, bool restartCurrent = true)
    {
        if (row.IsPlayed || row.IsPreview) return;
        if (await MayCutAdvert(L.T("Play now"), L.F("Cut it and put \"{0}\" on air now?", row.Track.Display)) && !row.IsPlayed)
            _engine?.Play(row.Id, restartCurrent);
    }

    void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (_locked) return;
        var cmd = CommandModifiers;
        switch (e.Key)
        {
            case Key.O when e.KeyModifiers == cmd: AddFilesFromPicker().Report(); break;
            case Key.F when e.KeyModifiers == cmd: ShowSideTab("library"); Tracks.FocusSearch(); break;
            case Key.S when e.KeyModifiers == cmd: SavePlaylist().Report(); break;
            case Key.E when e.KeyModifiers == cmd: EditSelectedCues().Report(); break;
            case Key.G when e.KeyModifiers == cmd: EditSelectedSegue().Report(); break;
            case Key.T when e.KeyModifiers == cmd: EditSelectedTags().Report(); break;
            case Key.Up when e.KeyModifiers == cmd: MoveSelected(-1); break;
            case Key.Down when e.KeyModifiers == cmd: MoveSelected(+1); break;
            case Key.OemComma when e.KeyModifiers == cmd: OpenSettings().Report(); break;
            default: return;
        }
        e.Handled = true;
    }

    bool _micLatched; // switched on with a press (MicToggle)

    /// <summary>A press of the MIC button or key when it switches the mic on and off.</summary>
    void ToggleMic()
    {
        if (!_settings.MicToggle) return;
        _micLatched = !_micLatched;
        UpdateMic();
    }

    /// <summary>
    /// The mic is open while the MIC button or its key is held, or (MicToggle) from one press to the next. Web radio only.
    /// </summary>
    void UpdateMic()
    {
        bool on = LiveStudio && MicButton.IsVisible && (_settings.MicToggle ? _micLatched : MicButton.IsPressed || _micKeyHeld);
        if (on == _micOn) return;
        _micOn = on;
        _engine?.SetMic(on);
    }

    // ───────────────────────── Polling: clock, meters, deck ─────────────────────────

    long _displayedClockSecond = -1;

    void UpdateClock(DateTime now, bool force = false)
    {
        long second = now.Ticks / TimeSpan.TicksPerSecond;
        if (!force && second == _displayedClockSecond) return;
        _displayedClockSecond = second;
        Clock.Text = _settings.Screen.ClockFormats.Time(now);
        DateText.Text = _settings.Screen.ClockFormats.DateForClock(now) + ZoneSuffix;
        TopOfHourText.Text = Format.CountdownToHour(now);
        Part("next event", () => UpdateNextEvent(now));
    }

    void Tick()
    {
        Volatile.Write(ref _lastTick, Environment.TickCount64);
        var now = StationTime.Now;
        UpdateClock(now);

        if (_engine == null) return;
        PlayerStatus st;
        try { st = _engine.GetStatus(); }
        catch (Exception ex)
        {
            TickFailed("status", ex);
            return;
        }
        // Each part on its own: one that fails (a file, a platform quirk) doesn't stop the rest of the deck.
        Part("rds", () => { if (LiveStudio) _rds?.Update(st.State == PlayerState.Stopped ? null : st.Current, ShowNow); });
        Part("now playing", () =>
        {
            NowTitle.Text = st.Current?.Title ?? L.T("Nothing on air");
            NowArtist.Text = string.IsNullOrWhiteSpace(st.Current?.Artist) ? " " : st.Current!.Artist;
            PlayerRequestBadge.IsVisible = !_settings.DeckMode && _settings.Screen.ShowPlayerRequests &&
                st.State != PlayerState.Stopped && RequestNote.IsRequest(st.Current);
        });
        Part("waveform", () => UpdateWaveforms(st));
        Part("cover", () => ShowCover(_settings.DeckMode ? null : st.Current));
        Part("times", () =>
        {
            double start = st.Current?.Start ?? 0;
            double end = st.EffectiveEnd;
            double elapsed = Math.Max(0, st.Position - start);
            if (st.Current is { } cur && _rowsById.TryGetValue(cur.Id, out var onAirRow))
                onAirRow.UpdateProgress(st, _settings.Screen.PlaylistRampProgress);
            Elapsed.Text = Format.Duration(elapsed);
            UpdateCueBadge(st, end);
            ShowSilence(st);
            UpdateCueTimes(st);
        });
        Part("buttons", () =>
        {
            PlayButton.Classes.Set("active", st.State == PlayerState.Playing);
            PauseButton.Classes.Set("active", st.State == PlayerState.Paused);
            StopButton.Classes.Set("active", st.State == PlayerState.Stopped);
            RepeatButton.IsEnabled = st.Current is { } track && PlayoutEngine.CanRepeat(track);
            RepeatButton.Classes.Set("active", st.RepeatCurrent);
            bool advert = AdvertOnAir(st);
            foreach (var b in new[] { NextButton, PauseButton, StopButton }) b.Classes.Set("guarded", advert);
            MicButton.Classes.Set("live", _engine.MicLive);
            bool newItem = st.Current?.Id != _lastOnAirId;
            bool newState = st.State != _lastFollowState;
            _lastFollowState = st.State;
            if (newItem)
            {
                // A new item went on air (Next button, double-click or auto-advance): flash Next.
                if (st.Current != null && _lastOnAirId != null) FlashNext();
                // The sound changed: follow the new item unless the operator is still dragging.
                if (!_reorderingPlaylist)
                {
                    _follow = true;
                    ScrollToPlaying();
                }
                if (st.Current != null) CountPlayed();
                _lastOnAirId = st.Current?.Id;
            }
            if (newState) ShowRows(_order);

            (OnAirText.Text, OnAirBadge.Background) = st.State switch
            {
                PlayerState.Playing when _productionMode => (L.T("PREVIEW"), DeckLook.Queued),
                PlayerState.Playing => (L.T("ON AIR"), DeckLook.OnAir),
                PlayerState.Paused => (L.T("PAUSED"), DeckLook.Paused),
                _ => (L.T("STOPPED"), DeckLook.Stopped),
            };
        });
        Part("watch", () => WatchDisplay(st));
        Part("break countdown", () => UpdateBreakCountdown(now));
        Part("stream", () => UpdateStreamStatus(st));
        Part("on-air sign", () => UpdateOnAirSign(st));
        _playingText = LiveStudio && st.State == PlayerState.Playing && st.Current is { } playing ? playing.Display : "";
        // Not known until it has started (the playlist back, the stream started if it was on): a standby keeps its own.
        _streamingNow = !_restored || _streamHeld ? -1 : st.Stream != StreamState.Off ? 1 : 0;
        Part("gpio", () => ShowGpio(st));

        // Once a second is plenty for the date, ETA column and station info.
        if (_slowTick-- > 0) return;
        _slowTick = 30;
        UpdatePlaylistInfo(st);
        Part("upcoming", () => ReadUpcoming(now));
        Part("as-run", () => _asRun.Sync()); // every ten minutes: what the database missed
        Part("start times", () => UpdateStartTimes(st));
        // In AUTO, playing or not: an empty playlist gets what is planned, ready to start (it never starts by itself).
        Part("daily playlist", () => _plan?.Check(_playlistEnds, _engine.LoadsRotation, _order));
        Part("station", () => UpdateStationInfo(now));
        Part("show", () => FollowShow(now));
        Part("station settings", () => SyncStationSettings(DateTime.UtcNow));
        Part("website", () => { if (LiveStudio) _web?.Update(st.State == PlayerState.Stopped ? null : st.Current, NextItem(), ShowNow); });
    }

    double _lastPosition = -1;
    long _positionSince = Environment.TickCount64, _soundSince, _lastDiagnosis;
    Guid? _watchedId;
    PlayerState _watchedState;

    /// <summary>
    /// The display should follow the sound: when it doesn't (sound coming out but the player not playing, or playing
    /// with the position stuck for 3 s), what the engine is doing goes in the log, at most once a minute.
    /// </summary>
    void WatchDisplay(PlayerStatus st)
    {
        long now = Environment.TickCount64;
        // A new item or a change of state starts the count again.
        if (Math.Abs(st.Position - _lastPosition) > 0.001 || st.Current?.Id != _watchedId || st.State != _watchedState)
        {
            _lastPosition = st.Position;
            _positionSince = now;
            _watchedId = st.Current?.Id;
            _watchedState = st.State;
        }
        bool sound = Math.Max(st.LevelLeft, st.LevelRight) > 0.05f;
        // The meters also show carts and the microphone, which run independently of playlist playback.
        bool independentAudio = _cartsOnAir.Values.Any(cart => cart.PausedAt == null) ||
            _cartFadeUntil.Count != 0 || _engine?.MicLive == true;
        _soundSince = sound && st.State != PlayerState.Playing && !independentAudio ? (_soundSince == 0 ? now : _soundSince) : 0;
        string? problem = st.State == PlayerState.Playing && st.Current is { IsOpenEnded: false } && now - _positionSince > 3000 ? "the position isn't moving"
            : _soundSince != 0 && now - _soundSince > 3000 ? "sound is coming out but the player isn't playing"
            : null;
        if (problem == null || now - _lastDiagnosis < 60_000 || _engine == null) return;
        _lastDiagnosis = now;
        AppLog.Write($"Display: {problem}: {_engine.Diagnose()}");
    }

    readonly Dictionary<string, long> _tickErrors = new();

    void Part(string name, Action action)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        try { action(); }
        catch (Exception ex) { TickFailed(name, ex); }
        Slow(name, start);
    }

    /// <summary>
    /// A part of the screen's work that took long (the window stops responding meanwhile): in the log, with how long,
    /// at most every 30 s for each part — to find what makes it slow on one computer.
    /// </summary>
    void Slow(string part, long start)
    {
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (ms < 250) return;
        long now = Environment.TickCount64;
        if (_slowParts.TryGetValue(part, out long last) && now - last < 30_000) return;
        _slowParts[part] = now;
        AppLog.Write($"Screen update slow ({part}): {ms:0} ms");
    }

    readonly Dictionary<string, long> _slowParts = new();

    /// <summary>A part of the screen's update failed: in the log with what went wrong (at most every 10 s for each part).</summary>
    void TickFailed(string part, Exception ex)
    {
        long now = Environment.TickCount64;
        if (_tickErrors.TryGetValue(part, out long last) && now - last < 10_000) return;
        _tickErrors[part] = now;
        AppLog.Write($"Screen update failed ({part}): {ex}");
    }

    async Task SeekOnAir(double seconds, Guid? expectedTrack = null)
    {
        if (_engine is not { } engine || (expectedTrack ?? _waveTrackId) is not { } id || engine.GetStatus().Current?.Id != id) return;
        if (await MayCutAdvert(L.T("Seek"), L.T("Jump to this point in the commercial anyway?")))
        {
            WaveMain.ClearPrevious();
            engine.Seek(id, seconds);
        }
    }

    Guid? _upcomingWaveTrackId;
    readonly (Guid Track, string Path, Task<Waveform?> Load)?[] _upcomingWaveLoads = new (Guid, string, Task<Waveform?>)?[5];

    void UpdateWaveforms(PlayerStatus st)
    {
        bool solo = !_settings.DeckMode;
        bool playing = st.State == PlayerState.Playing;
        bool blend = solo && _settings.Screen.BlendWaveforms && !_settings.Screen.ReduceWaveformMotion && st.State != PlayerState.Stopped;
        var next = st.RepeatCurrent ? st.Current : NextItem();
        bool changed = st.PlaybackId != _wavePlaybackId;
        double? continuousPosition = null;
        if (changed)
        {
            _waveTrackId = st.Current?.Id;
            _wavePlaybackId = st.PlaybackId;
            _remoteWave = null;
            // A scheduled handoff keeps the incoming waveform in the same position as its preview.
            WaveformView.UpcomingWave? handoff = null;
            if (blend && playing && _upcomingWaveTrackId == st.Current?.Id && WaveMain.Upcoming is { } preview)
            {
                if (WaveMain.HandoffPosition(preview) is { } aligned)
                {
                    handoff = preview;
                    double actual = Math.Max(st.Position, preview.CueIn);
                    // Finish the handoff near the new decoder position so a large offset doesn't make it crawl.
                    continuousPosition = Math.Clamp(aligned, actual - 0.1, actual + 0.1);
                }
            }
            if (solo)
            {
                WaveMain.KeepPrevious(handoff);
                WaveMain.SetTrack(null, 0);
                WaveOverview.SetTrack(null, 0);
            }
            if (st.Current is { } track && _engine != null)
            {
                var id = track.Id;
                long playbackId = st.PlaybackId;
                double length = st.Length;
                var loading = _engine.LoadWaveformAsync(track.Path);
                void ShowWave(Waveform? wave)
                {
                    if (_wavePlaybackId != playbackId) return;
                    if (wave != null) _remoteWave = (id, wave);
                    if (solo && !_settings.DeckMode)
                    {
                        WaveMain.SetTrack(wave ?? handoff?.Wave, length);
                        WaveOverview.SetTrack(wave ?? handoff?.Wave, length);
                    }
                }
                if (handoff is { } ready) ShowWave(ready.Wave);
                if (loading.IsCompletedSuccessfully) ShowWave(loading.Result);
                else loading.ContinueWith(t =>
                {
                    if (t.IsCompletedSuccessfully) Dispatcher.UIThread.Post(() => ShowWave(t.Result));
                });
            }
        }

        var warning = DeckWarningBrush(st);
        SoloWarningFrame.IsVisible = solo && warning != null;
        SoloWarningFrame.BorderBrush = warning;
        if (!solo)
        {
            UpdateDeckPlayers(st.RepeatCurrent, warning);
            return;
        }

        if (!blend) WaveMain.ClearPrevious();

        bool showUpcoming = blend && (st.RepeatCurrent || _engine?.AutoAdvance == true);
        ClearUpcomingWaves(clearLoads: !showUpcoming);
        if (blend && _engine is { } engine && (st.RepeatCurrent || engine.AutoAdvance)
            && st.Current is { IsStream: false } onAir && next is { IsStream: false, IsTake: false }
            && (st.RepeatCurrent || next.Id != onAir.Id))
        {
            double mixAt = st.MixAt ?? st.EffectiveEnd;
            if (mixAt >= st.Position - 0.6) ShowUpcomingWaves(engine, st, next, mixAt);
        }

        var markers = st.Current is { } t ? CueMarkers.For(t, 0) with
        {
            CueOut = st.EffectiveEnd, Mix = st.MixAt ?? st.EffectiveEnd, MixIsMarker = st.MixAt != null && t.Cues?.Mix != null,
        } : (CueMarkers?)null;
        WaveMain.SetMarkers(markers);
        WaveOverview.SetMarkers(markers);
        double position = blend && st.Current is { } current ? Math.Max(st.Position, current.Start) : st.Position;
        WaveMain.UpdatePosition(position, playing, changed, continuousPosition);
        WaveOverview.UpdatePosition(st.Position, playing, changed);
    }

    void ClearUpcomingWaves(bool clearLoads = true)
    {
        WaveMain.Upcoming = null;
        WaveMain.LaterUpcoming = [];
        _upcomingWaveTrackId = null;
        if (clearLoads) Array.Clear(_upcomingWaveLoads);
    }

    void ShowUpcomingWaves(PlayoutEngine engine, PlayerStatus status, Track first, double startsAt)
    {
        var items = _snapshot?.Items;
        int index = _rowsById.TryGetValue(first.Id, out var row) ? row.Number - 1 : -1;
        bool haveQueue = !status.RepeatCurrent && items != null && (uint)index < (uint)items.Count && items[index].Id == first.Id;
        var track = first;
        List<WaveformView.UpcomingWave>? later = null;
        double horizon = status.Position + WaveMain.WindowSeconds * 0.75 + 3;
        for (int count = 0; count < _upcomingWaveLoads.Length; count++)
        {
            var following = haveQueue && items is not null && ++index < items.Count ? items[index] : null;
            if (_upcomingWaveLoads[count] is not { } entry || entry.Track != track.Id || entry.Path != track.Path)
                _upcomingWaveLoads[count] = entry = (track.Id, track.Path, engine.LoadWaveformAsync(track.Path));
            var loading = entry.Load;
            var wave = loading.IsCompletedSuccessfully ? loading.Result : null;
            double end = status.RepeatCurrent ? status.EffectiveEnd : PlayoutEngine.PlannedEnd(track, following);
            if (wave != null) end = Math.Min(end, wave.Duration);
            double mix = engine.PlannedMixPoint(track, following, end);
            if (wave is { Peak.Length: > 0 } && end > track.Start)
            {
                var cues = CueMarkers.For(track, 0) with { CueOut = end, Mix = mix, MixIsMarker = mix < end && track.Cues?.Mix != null };
                var upcoming = new WaveformView.UpcomingWave(wave, cues, startsAt);
                if (count == 0)
                {
                    WaveMain.Upcoming = upcoming;
                    _upcomingWaveTrackId = track.Id;
                }
                else (later ??= []).Add(upcoming);
            }
            startsAt += Math.Max(0, mix - track.Start);
            if (startsAt > horizon || following is not { IsStream: false, IsTake: false }) break;
            track = following;
        }
        if (later != null) WaveMain.LaterUpcoming = later;
    }

    /// <summary>Talk-over countdown: time left in the intro, then from the Outro marker to the segue or stop.</summary>
    void UpdateCueBadge(PlayerStatus st, double end)
    {
        string? label = null;
        int introNumber = 0;
        double left = 0;
        if (st.State != PlayerState.Stopped && st.Current?.Cues is { } cues)
        {
            if (cues.NextIntro(st.Position, end) is { } intro)
            {
                introNumber = intro.Number;
                (label, left) = (WaveformView.IntroLabel(introNumber), intro.At - st.Position);
            }
            else if (cues.Outro is { } outro)
            {
                double stopAt = st.MixAt ?? end;
                if (outro <= stopAt && st.Position >= outro)
                    (label, left) = (L.T("OUTRO"), Math.Max(0, stopAt - st.Position));
            }
        }
        CueBadge.IsVisible = label != null;
        if (label == null) return;
        CueLabel.Text = label;
        // The next status update may already show a different track. Display zero within one display refresh.
        CueTime.Text = $"-{(introNumber == 0 && left <= 0.05 ? 0 : Math.Ceiling(left)):0}";
        CueBadge.Classes.Set("intro", introNumber == 1);
        CueBadge.Classes.Set("intro2", introNumber == 2);
        CueBadge.Classes.Set("intro3", introNumber == 3);
        CueBadge.Classes.Set("outro", introNumber == 0);
    }

    /// <summary>Time left to the ramp and Outro cues, and to the active Mix cue or playback end.</summary>
    void UpdateCueTimes(PlayerStatus st)
    {
        var cues = st.State != PlayerState.Stopped ? st.Current?.Cues : null;
        double? mix = st.ArmedMixCue is { } at && st.Position < at ? at : null;
        Show(IntroInfo, IntroTime, Ramp(1));
        Show(Intro2Info, Intro2Time, Ramp(2));
        Show(Intro3Info, Intro3Time, Ramp(3));
        Show(OutroInfo, OutroTime, cues?.Outro);
        double remaining = Math.Max(0, st.EffectiveEnd - st.Position);
        bool showMix = _settings.Screen.SeparateMixCountdown && mix != null;
        double untilHandoff = mix is { } activeMix ? activeMix - st.Position : remaining;
        Show(MixInfo, MixTime, showMix ? mix : null);
        bool openEnded = st.Current?.IsOpenEnded == true;
        Remaining.Text = openEnded ? "∞" : Format.Countdown(Math.Ceiling(showMix ? remaining : untilHandoff));

        bool big = _settings.Screen.BigCounters;
        double large = big ? 64 : 30;
        double small = big ? 36 : 20;
        MixTime.FontSize = showMix ? large : small;
        Remaining.FontSize = showMix ? small : large;
        var normal = (IBrush)this.FindResource("TextMain")!;
        var primary = st.Current != null && !openEnded && untilHandoff <= 10 ? (IBrush)this.FindResource("OnAir")! : normal;
        MixTime.Foreground = showMix ? primary : normal;
        Remaining.Foreground = showMix ? normal : primary;

        double? Ramp(int number)
        {
            if (cues?.RampEnd(number) is not { } time || time < (st.Current?.Start ?? 0) || time >= st.EffectiveEnd) return null;
            return cues.RampStartOffset(number) == null || st.Position >= cues.RampStart(number) ? time : null;
        }

        void Show(StackPanel info, TextBlock time, double? at)
        {
            info.IsVisible = at != null;
            if (at == null) return;
            double left = Math.Max(0, at.Value - st.Position);
            time.Text = Format.Countdown(Math.Ceiling(left));
            info.Classes.Set("passed", left <= 0);
        }
    }

    void UpdatePlaylistInfo(PlayerStatus status)
    {
        if (_snapshot is not { Items.Count: > 0 } snapshot)
        {
            PlaylistInfo.Text = "";
            return;
        }
        int count = 0;
        double seconds = 0;
        foreach (var track in snapshot.Items)
        {
            bool current = track.Id == snapshot.CurrentId;
            if (!current && snapshot.Played.Contains(track.Id)) continue;
            count++;
            seconds += current && status.Current?.Id == track.Id && !track.IsOpenEnded
                ? Math.Max(0, status.EffectiveEnd - status.Position)
                : track.PlayLength;
        }
        PlaylistInfo.Text = L.F(count == 1 ? "{0} item · Total {1}" : "{0} items · Total {1}", count, Format.Duration(Math.Ceiling(seconds)));
    }

    void FlashNext()
    {
        NextButton.Classes.Set("flash", true);
        _nextFlash?.Dispose();
        _nextFlash = DispatcherTimer.RunOnce(() => NextButton.Classes.Set("flash", false), TimeSpan.FromMilliseconds(900));
    }

    /// <summary>
    /// Start times, hour dividers and the playlist end; and the rows in the order they will play, with the events and
    /// breaks the schedule will put in among them (previews: they become real items when they are due).
    /// </summary>
    void UpdateStartTimes(PlayerStatus st)
    {
        _playlistEnds = null;
        if (_snapshot == null) return;
        var items = _snapshot.Items;
        int current = _snapshot.CurrentId is { } cid ? items.ToList().FindIndex(t => t.Id == cid) : -1;
        int startFrom = _snapshot.NextId is { } nid ? items.ToList().FindIndex(t => t.Id == nid) : -1;

        // The next item starts at the mix point or waits for the file to finish before a pause or the end of the queue.
        double EndOf(Track t, Track? next) => t.Id == st.Current?.Id ? st.EffectiveEnd : PlayoutEngine.PlannedEnd(t, next);
        double MixOf(Track t, Track? next) => t.Id == st.Current?.Id
            ? st.MixAt ?? st.EffectiveEnd : _engine?.PlannedMixPoint(t, next, EndOf(t, next)) ?? EndOf(t, next);
        var nextUp = startFrom >= 0 ? items[startFrom] : null;
        double lastTail = st.Current is { } cur ? st.EffectiveEnd - MixOf(cur, nextUp) : 0;
        var clock = StationTime.Now;
        bool hasEstimate = !st.RepeatCurrent && st.Current?.IsOpenEnded != true;
        double? untilNext = hasEstimate && st.State != PlayerState.Playing && startFrom >= 0
            ? st.Current is { } reference ? Math.Max(0, MixOf(reference, nextUp) - st.Position) : 0
            : null;
        static string Relative(double seconds) => "+" + Format.Duration(Math.Ceiling(Math.Max(0, seconds)));

        // A stream that plays until Stop has no end, so nothing after it has a start time.
        DateTime? at = st.State == PlayerState.Playing && current >= 0 && st.Current is { IsOpenEnded: false }
            ? clock.AddSeconds(Math.Max(0, MixOf(st.Current, nextUp) - st.Position))
            : null;

        var order = new List<PlaylistRow>(items.Count + _upcoming.Count);
        var pending = new Queue<UpcomingEvent>(_upcoming.OrderBy(u => u.Start));
        _nextBreak = null;
        _nextFixed = null;
        // Played items (and the one on air) show when they went on air.
        bool PlayedRow(int i) => items[i].PlayedAt != null && (i <= current || _snapshot.Played.Contains(items[i].Id));
        for (int i = 0; i < items.Count; i++)
        {
            if (!PlayedRow(i) || !_rowsById.TryGetValue(items[i].Id, out var row)) continue;
            row.CutBy = null;
            row.IsOverHour = false;
            row.Eta = "";
            var played = items[i].PlayedAt!.Value;
            var local = StationTime.FromUtc(played);
            row.StartTime = local.Date == StationTime.Today
                ? _settings.Screen.ClockFormats.Time(local)
                : local.ToString("ddd") + " " + _settings.Screen.ClockFormats.Time(local, seconds: false);
            row.StartAt = local;
        }
        void Show(PlaylistRow row, DateTime t)
        {
            row.StartTime = _settings.Screen.ClockFormats.Time(t);
            row.Eta = hasEstimate ? Relative((t - clock).TotalSeconds) : "";
            row.StartAt = t;
            row.IsOverHour = PlanPlayer.OverHour(row, t);
            // The first ad break still to come (shown ahead, or already in the playlist), for the countdown.
            // The first thing with a fixed time still to come (an event shown ahead, an ad break, a timed item), for NEXT EVENT.
            if (_nextFixed == null && !row.IsPlaying && !row.IsPlayed && t > StationTime.Now
                && (row.IsPreview || row.IsTimed || (row.IsAdBreak && !row.IsEmptyBreak)))
                _nextFixed = (t, row.Track.Event ?? (row.IsAdBreak ? L.T("Commercial break") : row.Title));
            if (_nextBreak == null && row.IsAdBreak && !row.IsEmptyBreak && !row.IsPlaying && !row.IsPlayed && t > StationTime.Now)
                _nextBreak = (t, row.Track.Event ?? (row.IsPreview ? row.Title : L.T("Commercial break")),
                    row.IsPreview ? _upcoming.FirstOrDefault(u => u.Label == (row.Track.Event ?? row.Title))?.How ?? "" : BreakHow(row.Track));
        }
        // Scheduled events due by the time the playlist reaches t go in there: a soft one when the item before it
        // ends (t), a hard one at its time (cutting it), one that ends at its time at its start.
        DateTime Scheduled(DateTime t)
        {
            while (pending.Count > 0 && pending.Peek().Start <= t)
            {
                var u = pending.Dequeue();
                var start = u.Timing == EventStart.Soft ? t : u.Start;
                var itemAt = start;
                foreach (var row in PreviewRows(u))
                {
                    Show(row, itemAt);
                    order.Add(row);
                    itemAt = itemAt.AddSeconds(row.Track.Duration);
                }
                t = start.AddSeconds(u.Seconds);
                lastTail = 0;
            }
            return t;
        }

        // The next item with a latest start after i, and when (a break, an event).
        (string Name, DateTime At)? NextTimed(int i)
        {
            for (int k = i + 1; k < items.Count; k++)
                if (items[k].StartBy is { } by && !PlayedRow(k)) return (items[k].Event ?? items[k].Display, StationTime.FromUtc(by));
            return null;
        }

        for (int i = 0; i < items.Count; i++)
        {
            if (!_rowsById.TryGetValue(items[i].Id, out var row)) continue;
            if (PlayedRow(i))
            {
                order.Add(row); // shown above, with when it played
                continue;
            }
            row.CutBy = null;
            if (at != null && startFrom >= 0 && i >= startFrom)
            {
                at = Scheduled(at.Value);
                // An item with a latest start starts then at the latest (what is on air is faded).
                if (items[i].StartBy is { } by && StationTime.FromUtc(by) < at) at = StationTime.FromUtc(by);
                var t = at.Value;
                Show(row, t);
                // One that would only start once a timed item ahead has to have started won't play here (jumped over).
                if (items[i].StartBy == null && items[i].Event == null && NextTimed(i) is { } ahead && t >= ahead.At.AddSeconds(-0.5))
                {
                    row.CutBy = ahead;
                    row.IsOverHour = true;
                    row.StartTime = "—";
                    row.Eta = "";
                }
                var next = i + 1 < items.Count ? items[i + 1] : null;
                double mix = MixOf(items[i], next);
                lastTail = EndOf(items[i], next) - mix;
                at = items[i].IsOpenEnded ? null : t.AddSeconds(mix - items[i].Start);
            }
            else
            {
                row.StartTime = "";
                row.IsOverHour = false;
                row.StartAt = i == current && items[i].PlayedAt is { } on ? StationTime.FromUtc(on) : null;
                row.Eta = i >= startFrom && untilNext is { } offset ? Relative(offset) : "";
                if (i >= startFrom && untilNext is { } remaining)
                    untilNext = items[i].IsOpenEnded ? null
                        : remaining + MixOf(items[i], i + 1 < items.Count ? items[i + 1] : null) - items[i].Start;
            }
            order.Add(row);
        }

        // When the last item finishes: the chain above stops at its mix point; with nothing queued it is the current item.
        if (at is { } end) _playlistEnds = end.AddSeconds(lastTail);
        // What comes after the playlist's end (or with the player stopped): at its own time.
        while (pending.Count > 0)
        {
            var u = pending.Dequeue();
            var itemAt = u.Start;
            foreach (var row in PreviewRows(u))
            {
                Show(row, itemAt);
                order.Add(row);
                itemAt = itemAt.AddSeconds(row.Track.Duration);
            }
        }
        ShowRows(order);
    }

    (DateTime At, string Name, string How)? _nextBreak;
    (DateTime At, string Name)? _nextFixed;

    /// <summary>How a break already in the playlist starts (from its first item).</summary>
    string BreakHow(Track first) => first.StartBy is { } by
        ? first.Backtime ? L.T("ends on time") : L.F("can wait until {0}", _settings.Screen.ClockFormats.Time(StationTime.FromUtc(by)))
        : L.T("after the previous item");

    /// <summary>
    /// "€ BREAK IN -04:32 · hard start at 12:20:00" on the deck when the next ad break is less than 10 minutes away;
    /// red in its last minute.
    /// </summary>
    void UpdateBreakCountdown(DateTime now)
    {
        // An ad break due while the player is stopped or paused: it goes on air in a few seconds all the same.
        if (_engine?.StoppedBreak is { } due)
        {
            var wait = StationTime.FromUtc(due.At) - now;
            BreakBadge.IsVisible = true;
            BreakSign.Text = PlaylistRow.Currency;
            BreakTime.Text = Format.Countdown(wait.TotalSeconds);
            BreakHowText.Text = "· " + (_engine?.State == PlayerState.Paused ? L.T("PLAYER PAUSED: IT PLAYS ANYWAY") : L.T("PLAYER STOPPED: IT PLAYS ANYWAY"));
            BreakBadge.Classes.Set("soon", true);
            ToolTip.SetTip(BreakBadge, L.F("{0}: due while the player is stopped; it goes on air at {1} and the player stops again after it. Play starts it now, and the playlist goes on after it.",
                due.What, _settings.Screen.ClockFormats.Time(StationTime.FromUtc(due.At))));
            return;
        }
        var left = _nextBreak is { } b ? b.At - now : TimeSpan.MaxValue;
        bool show = left > TimeSpan.Zero && left <= TimeSpan.FromMinutes(10);
        BreakBadge.IsVisible = show;
        if (!show) return;
        BreakSign.Text = PlaylistRow.Currency;
        BreakTime.Text = Format.Countdown(left.TotalSeconds);
        BreakHowText.Text = _nextBreak!.Value.How.Length > 0 ? "· " + _nextBreak.Value.How.ToUpperInvariant() : "";
        BreakBadge.Classes.Set("soon", left <= TimeSpan.FromMinutes(1));
        ToolTip.SetTip(BreakBadge, L.F("{0}: starts about {1}", _nextBreak.Value.Name, _settings.Screen.ClockFormats.Time(_nextBreak.Value.At)));
    }

    // ───────────────────────── Following the item on air ─────────────────────────

    /// <summary>The list follows the item on air until scrolled away, then resumes when brought back to the same position.</summary>
    bool _follow = true;
    int _playlistLayoutChanges;
    bool _aligningPlayingRow;
    bool _checkingPlaylistSnap;
    bool _reorderingPlaylist;
    ScrollViewer? _playlistScroll;
    DateTime? _lastPlaylistCompletion;

    void WirePlaylistView()
    {
        HourViewButton.IsChecked = _settings.PlaylistHourView;
        HourViewButton.IsCheckedChanged += (_, _) =>
        {
            _settings.PlaylistHourView = HourViewButton.IsChecked == true; // saved with the rest every few seconds
            // Either way, straight to the item on air, and follow it again.
            _follow = true;
            ShowRows(_order);
            ScrollToPlaying();
        };
        OnAirButton.Click += (_, _) =>
        {
            _follow = true;
            ScrollToPlaying();
        };
        // A wheel, the scroll bar or the keys move the list: the operator is looking at something, stop following.
        Playlist.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!_reorderingPlaylist) StopFollowing(surely: true);
            else if (!_locked && _playlistScroll is { } scroll && e.Delta.Y != 0 &&
                     new Rect(scroll.Viewport).Contains(e.GetPosition(scroll)))
            {
                var point = e.GetPosition(scroll);
                UpdatePlaylistDrop(point);
                ScrollPlaylistDropBy(scroll, point, -e.Delta.Y * 96);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        Playlist.TemplateApplied += (_, _) => HookScroll();
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.Source is not Visual source) return;
            if (source == Playlist && e.Handled) return; // the captured pointer ended a row drag
            bool inside = source == Playlist || source.FindAncestorOfType<ListBox>() == Playlist;
            if (inside && (source is ListBoxItem or ScrollBar || source.FindAncestorOfType<ListBoxItem>() != null ||
                source.FindAncestorOfType<ScrollBar>() != null)) return;
            Dispatcher.UIThread.Post(() => Playlist.SelectedItems?.Clear(), DispatcherPriority.Background);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        Closed += (_, _) => EndPlaylistDrop();
        HookScroll();
    }

    void HookScroll()
    {
        if (_playlistScroll != null || Playlist.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } scroll) return;
        _playlistScroll = scroll;
        scroll.ScrollChanged += (_, e) =>
        {
            // Only a move the operator made: not the rows being updated, nor our own scrolling (the list only lays out
            // the rows in view, so its height changes while scrolling: that alone says nothing).
            if (_playlistDropPoint is { } point)
                DrawPlaylistDrop(point);
            else if (_playlistLayoutChanges == 0 && !_reorderingPlaylist && e.OffsetDelta.Y != 0 &&
                     e.ViewportDelta.Y == 0 && e.ExtentDelta.Y == 0)
                StopFollowing();
            if (e.OffsetDelta.Y != 0) RestorePlaylistSnapAfterLayout();
        };
    }

    /// <param name="surely">The wheel or a drag: the operator's, even while the list is being put in place.</param>
    void StopFollowing(bool surely = false)
    {
        if (_playlistLayoutChanges > 0 && !surely) return;
        _follow = false;
        OnAirButton.Classes.Set("attention", OnAirTarget() != null);
        RestorePlaylistSnapAfterLayout();
    }

    PlaylistRow? OnAirTarget()
    {
        if (_snapshot is not { } snap) return null;
        var id = _engine?.State == PlayerState.Playing ? snap.CurrentId ?? snap.NextId : snap.NextId;
        return id is { } target && _rowsById.TryGetValue(target, out var row) ? row : null;
    }

    void RestorePlaylistSnapAfterLayout()
    {
        if (_follow || _checkingPlaylistSnap) return;
        _checkingPlaylistSnap = true;
        Dispatcher.UIThread.Post(() =>
        {
            _checkingPlaylistSnap = false;
            if (_follow || _playlistScroll is not { } scroll || OnAirTarget() is not { } playing ||
                PlayingRowOffset(scroll, playing) is not { } target || Math.Abs(target - scroll.Offset.Y) >= 0.5) return;
            _follow = true;
            OnAirButton.Classes.Set("attention", false);
        }, DispatcherPriority.Loaded);
    }

    double? PlayingRowOffset(ScrollViewer scroll, PlaylistRow row)
    {
        int index = _rows.IndexOf(row);
        if (index < 0 || Playlist.ContainerFromIndex(index) is not { } item ||
            !ReferenceEquals(item.DataContext, row) || item.TranslatePoint(default, scroll) is not { } at) return null;
        return Math.Clamp(scroll.Offset.Y + at.Y, 0, PlaylistScrollEnd(scroll));
    }

    /// <summary>Realizes the on-air row by identity, then aligns its actual bounds to the viewport.</summary>
    void ScrollToPlaying()
    {
        OnAirButton.Classes.Set("attention", false);
        if (_reorderingPlaylist || _aligningPlayingRow) return;
        HookScroll();
        if (_playlistScroll is not { } scroll || OnAirTarget() is not { } playing || !_rows.Contains(playing)) return;
        if (PlayingRowOffset(scroll, playing) is { } target && Math.Abs(target - scroll.Offset.Y) < 0.5) return;
        _aligningPlayingRow = true;
        _playlistLayoutChanges++;
        int remaining = 4;
        Align();

        void Align()
        {
            if (_follow && !_reorderingPlaylist && _playlistDropPoint == null && remaining-- > 0 &&
                OnAirTarget() is { } row && _rows.Contains(row))
            {
                if (PlayingRowOffset(scroll, row) is not { } desired)
                {
                    Playlist.ScrollIntoView(row);
                    Dispatcher.UIThread.Post(Align, DispatcherPriority.Loaded);
                    return;
                }
                if (Math.Abs(desired - scroll.Offset.Y) >= 0.5)
                {
                    scroll.Offset = scroll.Offset.WithY(desired);
                    Dispatcher.UIThread.Post(Align, DispatcherPriority.Loaded);
                    return;
                }
            }

            Dispatcher.UIThread.Post(() =>
            {
                _aligningPlayingRow = false;
                _playlistLayoutChanges--;
            }, DispatcherPriority.Background);
        }
    }

    /// <summary>Every row, in order (the playlist and the schedule's previews); <see cref="_rows"/> is what is shown of it.</summary>
    List<PlaylistRow> _order = new();
    IReadOnlyDictionary<string, bool> _endingOverrides = new Dictionary<string, bool>();
    readonly Dictionary<DateTime, Guid> _playedHourAnchors = new();

    static DateTime HourOf(DateTime at) => at.Date.AddHours(at.Hour);

    void ApplyEndingOverride(PlaylistRow row) =>
        row.EndingOverride = row.BitratePath is { } path && _endingOverrides.TryGetValue(SharedPaths.ToLibrary(path), out var fades)
            ? fades : null;

    /// <summary>
    /// Shows the configured played history, the current item, and the upcoming items inside the chosen hour view.
    /// Items without estimated start times are shown.
    /// </summary>
    List<PlaylistRow> Visible(List<PlaylistRow> order)
    {
        var now = StationTime.Now;
        var hour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0);
        var from = hour.AddHours(-1);
        DateTime? to = _settings.PlaylistHourView && order.Any(r => r.IsPlaying)
            ? hour.AddHours(1).AddMinutes(Math.Clamp(_settings.PlaylistNextMinutes, 0, 60))
            : null;
        int? retain = _settings.RetainedPlayedTracks;
        Guid? idleNext = _engine?.State != PlayerState.Playing ? _snapshot?.NextId : null;
        var retainedRows = retain is >= 0
            ? order.Where(r => r.IsPlayed).TakeLast(retain.Value).Select(r => r.Id).ToHashSet()
            : null;
        return order.Where(r =>
        {
            if (r.IsPlaying || r.Id == idleNext) return true;
            if (r.IsPlayed)
                return retain is < 0 || (retainedRows?.Contains(r.Id) ?? (r.StartAt is { } played && played >= from));
            return r.StartAt is not { } t || t >= from && (to == null || t < to);
        }).ToList();
    }

    /// <summary>Shows the rows again after the order or the view changed, and keeps the item on air at the top while following.</summary>
    void ShowRows(List<PlaylistRow> order)
    {
        _order = order;
        var visible = Visible(order);
        var hourMarker = PlaylistHourMarker();
        var playedHours = new HashSet<DateTime>();
        foreach (var row in order)
        {
            if (row.IsPlayed && row.StartAt is { } started) playedHours.Add(HourOf(started));
            row.HourMark = hourMarker(row);
        }
        foreach (var hour in _playedHourAnchors.Keys.Where(hour => !playedHours.Contains(hour)).ToArray())
            _playedHourAnchors.Remove(hour);
        foreach (var row in visible)
        {
            ApplyEndingOverride(row);
            row.ApplyTextLayout(_settings.Screen);
            row.PlaylistBackground = PlaylistLook.RowBrush(row.Track.Kind, row.IsAdBreak);
            if (row.IsPlaying) row.OnAirBackground = PlaylistLook.OnAirBrush(row.Track.Kind);
        }
        if (!visible.SequenceEqual(_rows))
        {
            // Rows coming and going move the list: not the operator.
            _playlistLayoutChanges++;
            SyncRows(visible);
            Dispatcher.UIThread.Post(() => _playlistLayoutChanges--, DispatcherPriority.Background);
        }
        if (_follow) ScrollToPlaying();
        else
        {
            OnAirButton.Classes.Set("attention", OnAirTarget() != null);
            RestorePlaylistSnapAfterLayout();
        }
    }

    /// <summary>Formats the hour dividers for one desktop or web playlist view.</summary>
    Func<PlaylistRow, string> PlaylistHourMarker()
    {
        var now = StationTime.Now;
        var currentHour = HourOf(now);
        var displayedHours = new HashSet<DateTime>();
        bool playedThisHour = _lastPlaylistCompletion >= currentHour ||
            _order.Any(r => r.IsPlayed && r.StartAt is { } started && started >= currentHour && started <= now);

        return row =>
        {
            // History uses when the item played. A queued daily playlist keeps its planned hour without an ETA.
            var start = row.IsPlayed || row.IsPlaying ? row.StartAt
                : PlanPlayer.ReadTag(row.Track.Tag)?.Hour ?? (row.CutBy == null ? row.StartAt : null);
            if (start is not { } at) return "";
            var hour = HourOf(at);
            if (row.IsPlayed)
            {
                if (at > now) return "";
                // Let an expired history divider leave with its first row even if later rows of the hour are retained.
                if (!_playedHourAnchors.TryAdd(hour, row.Id) && _playedHourAnchors[hour] != row.Id) return "";
            }
            else if (hour < currentHour || hour == currentHour && playedThisHour) return "";
            if (!displayedHours.Add(hour)) return "";
            string label = _settings.Screen.ClockFormats.Time(hour, seconds: false);
            return hour.Date == now.Date ? label : label + "  " + hour.ToString("ddd");
        };
    }

    /// <summary>Puts the playlist's rows in this order, moving as few as it can (keeps the scroll position and selection).</summary>
    void SyncRows(List<PlaylistRow> order)
    {
        if (order.Count == _rows.Count && order.SequenceEqual(_rows)) return;
        var keep = order.ToHashSet();
        // Drop removed rows first: otherwise every row after them gets moved up one by one, dragging the (selected)
        // removed row to the bottom, and the list scrolls after it.
        for (int i = _rows.Count - 1; i >= 0; i--)
            if (!keep.Contains(_rows[i])) _rows.RemoveAt(i);
        for (int i = 0; i < order.Count; i++)
        {
            if (i < _rows.Count && ReferenceEquals(_rows[i], order[i])) continue;
            int existing = _rows.IndexOf(order[i]);
            if (existing >= 0) _rows.Move(existing, i);
            else _rows.Insert(i, order[i]);
        }
        while (_rows.Count > order.Count) _rows.RemoveAt(_rows.Count - 1);
    }

    // ───────────────────────── Scheduled events ahead ─────────────────────────

    List<UpcomingEvent> _upcoming = new();
    DateTime _upcomingRead = DateTime.MinValue;
    bool _upcomingReading;
    readonly Dictionary<(Guid, DateTime, int), PlaylistRow> _previewRows = new();

    /// <summary>
    /// Every 15 seconds: what the schedule will put in the playlist up to an hour after its end (at most six hours
    /// ahead), read in the background (folders and files are looked at).
    /// </summary>
    void ReadUpcoming(DateTime now, bool force = false)
    {
        if (_scheduler is not { } scheduler || _upcomingReading || (!force && now - _upcomingRead < TimeSpan.FromSeconds(15))) return;
        _upcomingReading = true;
        _upcomingRead = now;
        var until = (_playlistEnds is { } end && end > now ? end : now).AddHours(1);
        if (until > now.AddHours(6)) until = now.AddHours(6);
        Task.Run(() => scheduler.Upcoming(now, until)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            _upcomingReading = false;
            if (!t.IsCompletedSuccessfully) return;
            _upcoming = t.Result;
            var live = _upcoming.Select(u => (u.EntryId, u.Due)).ToHashSet();
            foreach (var key in _previewRows.Keys.Where(k => !live.Contains((k.Item1, k.Item2))).ToList()) _previewRows.Remove(key);
            if (_engine != null) UpdateStartTimes(_engine.GetStatus());
        }));
    }

    /// <summary>
    /// The rows that show a scheduled event or break ahead, one for each item it will play (the same rows while it is
    /// upcoming); a break with no adverts, one greyed row saying so.
    /// </summary>
    List<PlaylistRow> PreviewRows(UpcomingEvent u)
    {
        var rows = new List<PlaylistRow>();
        if (u.Empty || u.Items is not { Count: > 0 } items)
        {
            rows.Add(Preview(0, new Track(Guid.Empty, "", $"{u.What} · {u.How}", u.Label, u.Seconds, u.IsBreak ? TrackKind.Commercial : TrackKind.Programme)));
            rows[0].IsEmptyBreak = u.Empty;
            return rows;
        }
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            // The second line: the advertiser of an advert; on the first item, how it starts.
            string line = string.Join(" · ", new[] { item.Advertiser, i == 0 ? u.How : null }.Where(x => !string.IsNullOrEmpty(x)));
            rows.Add(Preview(i, new Track(Guid.Empty, item.Path, line, item.Title, item.Seconds, item.Kind)
                { Event = u.Label, Advertiser = item.Advertiser, InBreak = item.InBreak }));
        }
        return rows;

        PlaylistRow Preview(int index, Track track)
        {
            if (!_previewRows.TryGetValue((u.EntryId, u.Due, index), out var row))
                _previewRows[(u.EntryId, u.Due, index)] = row = new PlaylistRow(track with { Id = Guid.NewGuid() }) { IsPreview = true };
            else row.Track = track with { Id = row.Id };
            row.IsEmptyBreak = false;
            return row;
        }
    }

    /// <summary>The engine's playlist position for a row position (the schedule's previews aren't in the engine).</summary>
    int EngineIndex(int rowIndex)
    {
        // Through the whole order: rows hidden by the hour view (before or after) count too.
        int at = rowIndex < _rows.Count ? _order.IndexOf(_rows[rowIndex])
            : _rows.Count > 0 ? _order.IndexOf(_rows[^1]) + 1
            : _order.Count;
        if (at < 0) at = _order.Count;
        return _order.Take(at).Count(r => !r.IsPreview);
    }

    void UpdateStreamStatus(PlayerStatus st)
    {
        if (st.Stream == _lastStreamState) return;
        if (st.Stream == StreamState.OnAir) _streamSince = StationTime.Now;
        _lastStreamState = st.Stream;
        ShowStreaming();

        (StreamText.Text, StreamDot.Fill) = st.Stream switch
        {
            StreamState.OnAir => (L.T("STREAMING"), (IBrush)Brushes.White),
            StreamState.Connecting => (L.T("CONNECTING…"), (IBrush)this.FindResource("NextUp")!),
            StreamState.Failed => (L.T("STREAM ERROR"), (IBrush)this.FindResource("OnAir")!),
            _ => (L.T("STREAM OFF"), new SolidColorBrush(Color.Parse("#8B93A3"))),
        };
        StreamToggle.Classes.Set("onair", st.Stream == StreamState.OnAir);
        StreamToggle.Classes.Set("connecting", st.Stream == StreamState.Connecting);
        StreamToggle.Classes.Set("failed", st.Stream == StreamState.Failed);
        ToolTip.SetTip(StreamToggle, st.Stream switch
        {
            StreamState.OnAir => L.F("Streaming — click to stop{0}", StreamKey()),
            StreamState.Connecting => L.F("Connecting — click to cancel{0}", StreamKey()),
            StreamState.Failed => L.F("{0}\nClick to retry, or right-click to turn streaming off", st.StreamError),
            _ => L.F("Stream off — click to start (server is set in Settings){0}", StreamKey()),
        } + (_user != null && !_user.Can(Permission.Stream) ? "\n" + L.T("You may not start or stop it (the Stream permission)") : ""));
        _slowTick = 0;
    }

    /// <summary>The playlist, play count, stream time and status under the clock.</summary>
    void UpdateStationInfo(DateTime now)
    {
        PlaylistEndsText.Text = _playlistEnds is { } ends ? _settings.Screen.ClockFormats.Time(ends) : "—";

        if (_playedDay != now.Date) { _playedDay = now.Date; _playedToday = 0; }
        PlayedTodayText.Text = _playedToday.ToString();

        StreamTimeText.Text = _lastStreamState == StreamState.OnAir
            ? Format.Duration((now - _streamSince).TotalSeconds)
            : L.T("Off");
        UpdateLights();
    }

    void UpdateNextEvent(DateTime now)
    {
        // The nearest of the schedule's next event and the playlist's next item with a fixed time.
        (DateTime At, string Name)? next = _scheduler?.Next(now) is { } e ? (e.At, string.IsNullOrWhiteSpace(e.Name) ? L.T("Event") : e.Name) : null;
        if (_nextFixed is { } f && f.At > now && (next == null || f.At < next.Value.At)) next = f;
        NextEventPanel.IsVisible = next != null;
        if (next is { } n)
        {
            NextEventText.Text = L.F("{0}  {1}", _settings.Screen.ClockFormats.Time(n.At), n.Name) + (n.At.Date != now.Date ? L.T(" (tomorrow)") : "");
            var left = n.At - now;
            NextEventCountdown.Text = Format.Countdown(Math.Ceiling(left.TotalSeconds));
            // Amber in the last minute, red in the last ten seconds.
            NextEventCountdown.Foreground = left <= TimeSpan.FromSeconds(10) ? (IBrush)this.FindResource("OnAir")!
                : left <= TimeSpan.FromMinutes(1) ? Amber : Brushes.White;
        }
    }

    static readonly IBrush Amber = new SolidColorBrush(Color.Parse("#F5A524")), LightOk = new SolidColorBrush(Color.Parse("#3ECF8E")),
        LightOff = new SolidColorBrush(Color.Parse("#4A5060")), LightBad = new SolidColorBrush(Color.Parse("#E5484D"));
    void CountPlayed()
    {
        if (_playedDay != StationTime.Today) { _playedDay = StationTime.Today; _playedToday = 0; }
        _playedToday++;
    }

    // ───────────────────────── Playlist ─────────────────────────

    void ApplySnapshot(PlaylistSnapshot snap)
    {
        if (_snapshot?.CurrentId is { } previouslyPlaying && previouslyPlaying != snap.CurrentId)
            _lastPlaylistCompletion = StationTime.Now;
        _snapshot = snap;
        var selected = Playlist.SelectedItems?.OfType<PlaylistRow>().Select(r => r.Id).ToHashSet() ?? new();

        var desired = new List<PlaylistRow>(snap.Items.Count);
        var alive = new HashSet<Guid>();
        for (int i = 0; i < snap.Items.Count; i++)
        {
            var t = snap.Items[i];
            alive.Add(t.Id);
            if (!_rowsById.TryGetValue(t.Id, out var row)) _rowsById[t.Id] = row = new PlaylistRow(t) { Assisted = RowButtonsOn };
            row.Track = t;
            row.Number = i + 1;
            row.IsPlaying = t.Id == snap.CurrentId;
            row.IsNext = t.Id == snap.NextId;
            row.IsPlayed = !row.IsPlaying && snap.Played.Contains(t.Id);
            int shownDeck = Array.IndexOf(_displayedDeckRows, (Guid?)t.Id);
            row.Deck = !_settings.DeckMode ? null : shownDeck >= 0 ? shownDeck : row.IsPlayed ? null : t.AssignedDeck;
            desired.Add(row);
        }
        foreach (var dead in _rowsById.Keys.Where(k => !alive.Contains(k)).ToList()) _rowsById.Remove(dead);

        // The rows in their order, with what the schedule will add among them.
        var status = _engine?.GetStatus() ?? default;
        bool autoScroll = Playlist.AutoScrollToSelectedItem;
        Playlist.AutoScrollToSelectedItem = false;
        try
        {
            UpdateStartTimes(status);
            foreach (var row in _rows.Where(r => selected.Contains(r.Id)))
                if (Playlist.SelectedItems?.Contains(row) == false) Playlist.SelectedItems.Add(row);
        }
        finally { Playlist.AutoScrollToSelectedItem = autoScroll; }
        RevealAdded();

        EmptyHint.IsVisible = _rows.Count == 0;
        UpdatePlaylistInfo(status);
        NextTitle.Text = snap.NextId is { } n && _rowsById.TryGetValue(n, out var next) ? next.Track.Display : "—";
        ShowNotes(snap);

        // Not while the saved playlist is still being added: a save then would lose the rest of it.
        if (_restored)
        {
            _settings.PlaylistItems = snap.Items.Select(PlaylistEntry.From).ToList();
            _settings.PlaylistStation = CurrentStation.Id;
        }
    }

    /// <summary>The presenter's notes: the one of the item on air, and the next item's (to prepare).</summary>
    void ShowNotes(PlaylistSnapshot snap)
    {
        // A pause's title is what to talk about: a note too.
        string? Note(Guid? id) => id is { } i && snap.Items.FirstOrDefault(t => t.Id == i) is { } t ? t.Note ?? (t.IsPause ? t.Title : null) : null;
        string? now = Note(snap.CurrentId), next = Note(snap.NextId);
        NoteNowText.Text = string.IsNullOrWhiteSpace(now) ? "" : "📝 " + now;
        NoteNowText.IsVisible = NoteNowText.Text.Length > 0;
        NoteNextText.Text = string.IsNullOrWhiteSpace(next) ? "" : L.F("📝 NEXT · {0}", next);
        NoteNextText.IsVisible = NoteNextText.Text.Length > 0;
        NoteBox.IsVisible = NoteNowText.IsVisible || NoteNextText.IsVisible;
    }

    async Task ClearPlaylist()
    {
        if (_locked || _engine is not { } engine) return;
        bool keepPlayed = _settings.KeepPlayedOnClear;
        string question = keepPlayed
            ? L.T("Clear queued items and keep played items in the playlist?")
            : L.T("Clear queued and played items from the playlist?");
        string message = question + "\n\n" + L.T("The item on air and protected scheduled items will stay.");
        if (await Dialogs.Confirm(this, L.T("Clear playlist"), message, L.T("Clear"), enterConfirms: false) && !_locked)
            engine.Clear(keepPlayed);
    }

    void RemoveSelected()
    {
        var rows = Playlist.SelectedItems?.OfType<PlaylistRow>().ToList() ?? new();
        if (rows.Count > 0 && rows.All(r => r.IsPreview)) { LastLog.Text = ScheduledNote(rows[0]); return; }
        foreach (var row in rows.Where(r => !r.IsPreview))
            _engine?.Remove(row.Id);
    }

    /// <summary>Why a scheduled item still to come can't be changed here.</summary>
    static string ScheduledNote(PlaylistRow row) =>
        L.F("{0} is scheduled: it is changed in Aertonn Production (Events, Commercial breaks), and comes into the playlist when it is due", row.Track.Event ?? row.Track.Display);

    /// <summary>The selected row for an editor, or null and why not (said in the status line).</summary>
    PlaylistRow? FileRow(PlaylistRow? clicked = null)
    {
        if ((clicked ?? Playlist.SelectedItem as PlaylistRow) is not { } row) { LastLog.Text = L.T("Select an item in the playlist first."); return null; }
        if (row.IsPreview) { LastLog.Text = ScheduledNote(row); return null; }
        if (row.Track.IsStream) { LastLog.Text = L.T("A stream or a pause has no file to edit."); return null; }
        return row;
    }

    void MoveSelected(int delta)
    {
        // In the engine's playlist (the schedule's previews aren't in it), all of it (the hour view may hide some).
        var real = _order.Where(r => !r.IsPreview).ToList();
        var selected = Playlist.SelectedItems?.OfType<PlaylistRow>().Where(CanMovePlaylistRow)
            .Select(r => real.IndexOf(r)).Where(i => i >= 0).Order().ToList();
        if (selected is not { Count: > 0 }) return;
        int insertAt = delta < 0 ? selected[0] - 1 : selected[^1] + 2;
        if (insertAt < FirstUpcomingIndex() || insertAt > real.Count) return;
        _engine?.Move(selected.Select(i => real[i].Id).ToList(), insertAt);
    }

    int FirstUpcomingIndex() => _snapshot is not { } snap ? 0
        : snap.NextId is { } next && _rowsById.TryGetValue(next, out var row) ? row.Number - 1
        : snap.Items.Count;

    bool CanMovePlaylistRow(PlaylistRow row) =>
        !_locked && !row.IsPreview && !row.IsPlaying && !row.IsPlayed && row.Number > FirstUpcomingIndex();

    /// <summary>Finds the insertion point using the current layout, including after scroll recycled a row.</summary>
    int DropIndex(Point point)
    {
        if (_playlistScroll is not { } scroll) return _rows.Count;
        int firstBelow = _rows.Count, lastVisible = -1;
        foreach (var item in Playlist.GetRealizedContainers())
        {
            if (Playlist.IndexFromContainer(item) is not (>= 0 and var index) ||
                item.TranslatePoint(default, scroll) is not { } top ||
                top.Y + item.Bounds.Height <= 0 || top.Y >= scroll.Viewport.Height) continue;
            lastVisible = Math.Max(lastVisible, index);
            if (point.Y <= top.Y + item.Bounds.Height / 2) firstBelow = Math.Min(firstBelow, index);
        }
        return firstBelow < _rows.Count ? firstBelow : lastVisible < 0 ? _rows.Count : lastVisible + 1;
    }

    void ShowDropIndicator(int index)
    {
        // Draw the line at the top of the row it goes before, or under the last row.
        var anchor = index < _rows.Count ? Playlist.ContainerFromIndex(index) : null;
        bool after = anchor == null;
        if (after && index > 0) anchor = Playlist.ContainerFromIndex(index - 1);
        if (anchor?.TranslatePoint(new Point(0, after ? anchor.Bounds.Height : 0), DropLayer) is not { } pt)
        {
            DropIndicator.IsVisible = false;
            return;
        }
        Canvas.SetLeft(DropIndicator, 4);
        Canvas.SetTop(DropIndicator, Math.Max(0, pt.Y - 1.5));
        DropIndicator.Width = Math.Max(0, DropLayer.Bounds.Width - 8);
        DropIndicator.IsVisible = true;
    }

    Point? _playlistDropPoint;
    DispatcherTimer? _playlistDropScroll;
    const double PlaylistDropEdge = 64;

    static double PlaylistScrollEnd(ScrollViewer scroll) => Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);

    bool UpdatePlaylistDrop(Point point)
    {
        _playlistDropPoint = point;
        bool valid = DrawPlaylistDrop(point);
        if (_playlistScroll is { } scroll && PlaylistDropStep(point, scroll.Viewport) != 0)
        {
            _playlistDropScroll ??= new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Input,
                (_, _) => ScrollPlaylistDrop());
            _playlistDropScroll.Start();
        }
        else _playlistDropScroll?.Stop();
        return valid;
    }

    bool DrawPlaylistDrop(Point point)
    {
        int index = DropIndex(point);
        bool valid = EngineIndex(index) >= FirstUpcomingIndex();
        if (valid) ShowDropIndicator(index);
        else DropIndicator.IsVisible = false;
        return valid;
    }

    void EndPlaylistDrop()
    {
        _playlistDropPoint = null;
        _playlistDropScroll?.Stop();
        DropIndicator.IsVisible = false;
    }

    internal static double PlaylistDropStep(Point point, Size viewport)
    {
        double height = viewport.Height;
        if (point.X < 0 || point.X >= viewport.Width || point.Y < 0 || point.Y >= height) return 0;
        double edge = Math.Min(PlaylistDropEdge, height / 3);
        bool upper = point.Y < height / 2;
        double distance = upper ? point.Y : height - point.Y;
        if (distance >= edge) return 0;
        // A shallow drag can target individual rows. At the edge, move about one row per tick.
        double depth = 1 - distance / edge;
        double step = 4 + 44 * depth * depth;
        return upper ? -step : step;
    }

    void ScrollPlaylistDrop()
    {
        if (_locked || _playlistDropPoint is not { } point || _playlistScroll is not { } scroll)
        {
            EndPlaylistDrop();
            return;
        }
        if (!ScrollPlaylistDropBy(scroll, point, PlaylistDropStep(point, scroll.Viewport))) _playlistDropScroll?.Stop();
    }

    bool ScrollPlaylistDropBy(ScrollViewer scroll, Point point, double step)
    {
        double before = scroll.Offset.Y;
        double target = Math.Clamp(before + step, 0, PlaylistScrollEnd(scroll));
        if (step < 0)
        {
            var boundary = _snapshot?.CurrentId ?? _snapshot?.NextId;
            int index = boundary is { } id && _rowsById.TryGetValue(id, out var row) ? _rows.IndexOf(row) : -1;
            if (index >= 0 && Playlist.ContainerFromIndex(index)?.TranslatePoint(default, scroll) is { } top)
                target = Math.Max(target, before + Math.Min(0, top.Y));
            else if (EngineIndex(DropIndex(point)) < FirstUpcomingIndex()) target = before;
        }
        if (Math.Abs(target - before) < 0.5) return false;
        scroll.Offset = scroll.Offset.WithY(target);
        if (Math.Abs(scroll.Offset.Y - before) < 0.5) return false;
        StopFollowing(surely: true);
        return true;
    }

    async Task AddFilesFromPicker()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("Add audio files"),
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType(L.T("Audio")) { Patterns = AudioFiles.Patterns }, FilePickerFileTypes.All],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0 && _engine is { } engine)
        {
            engine.AddFiles(paths);
            engine.AnalyzeImportedFiles(paths);
        }
    }

    async Task OpenPlaylist()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("Open playlist"),
            FileTypeFilter = [new FilePickerFileType("M3U playlist") { Patterns = ["*.m3u", "*.m3u8"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;

        var baseDir = Path.GetDirectoryName(path)!;
        var entries = new List<PlaylistEntry>();
        (double Seconds, string Name)? info = null;
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                // #EXTINF:<seconds>,<name>; for a stream, -1 (or 0) means until Stop or Next.
                var parts = line["#EXTINF:".Length..].Split(',', 2);
                double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double secs);
                info = (secs, parts.Length > 1 ? parts[1].Trim() : "");
                continue;
            }
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (PlayoutEngine.IsUrl(line) || Pause.Is(line)) // a pause: its time and what to talk about in #EXTINF
                entries.Add(new PlaylistEntry
                {
                    Path = line,
                    StreamName = info is { Name.Length: > 0 } i ? i.Name : line,
                    StreamSeconds = Math.Max(0, info?.Seconds ?? 0),
                });
            else
                entries.Add(new PlaylistEntry { Path = Path.IsPathRooted(line) ? line : Path.GetFullPath(Path.Combine(baseDir, line)) });
            info = null;
        }
        AddEntries(entries, analyze: true);
    }

    /// <summary>
    /// Played items saved without when they went on air (by a version before that was kept) get it from the as-run
    /// log: going back from the item that was on air, each takes the latest play of its file before the item after it
    /// (one played out of order: its latest play not taken by another row).
    /// </summary>
    /// <summary>
    /// At start, what the saved playlist still had to play and is no longer due goes, so the daily playlist carries on
    /// from now: the planned items of hours that have ended and, when the playlist was saved over an hour ago (the
    /// program closed, the computer off), all of it.
    /// </summary>
    void LeaveOutOldItems()
    {
        var items = _settings.PlaylistItems;
        int onAir = Math.Min(_settings.OnAirIndex, items.Count - 1);
        bool old = _settings.SavedAtUtc is { } saved && DateTime.UtcNow - saved > TimeSpan.FromHours(1);
        var now = StationTime.Now;
        int left = 0;
        for (int i = items.Count - 1; i > onAir; i--)
        {
            var e = items[i];
            if (e.PlayedAt != null) continue;
            if (!old && !(PlanPlayer.ReadTag(e.Tag) is { } t && now >= t.Hour.AddHours(1))) continue;
            items.RemoveAt(i);
            left++;
        }
        if (left > 0)
            AppLog.Write(old
                ? L.F("The playlist is from {0:dd/MM HH:mm}, when the program last ran: its {1} items still to play were left out; the daily playlist carries on from now", StationTime.FromUtc(_settings.SavedAtUtc!.Value), left)
                : L.F("{0} items of daily playlist hours that have ended were left out", left));
        DateTime from = now.Date.AddHours(now.Hour - 1);
        int history = _settings.RetainedPlayedTracks switch
        {
            < 0 => 0,
            int limit => onAir + 1 - limit,
            null => items.Take(Math.Max(0, onAir + 1))
                .TakeWhile(item => item.PlayedAt is { } at && StationTime.FromUtc(at) < from).Count(),
        };
        if (history > 0)
        {
            items.RemoveRange(0, history);
            _settings.OnAirIndex = onAir - history;
        }
    }

    static void FillPlayedTimes(List<PlaylistEntry> items, int onAirIndex)
    {
        int last = Math.Min(onAirIndex, items.Count - 1);
        if (last < 0 || items.Take(last + 1).All(e => e.PlayedAt != null)) return;
        List<AsRunEntry> log;
        try { log = AsRunLog.Read(AsRunLog.DefaultFolder, StationTime.Today.AddDays(-7), StationTime.Today).Where(e => e.Source != "cart").ToList(); }
        catch { return; }
        var before = DateTime.MaxValue;
        var used = new HashSet<AsRunEntry>();
        for (int i = last; i >= 0; i--)
        {
            var e = items[i];
            if (e.PlayedAt is { } known)
            {
                before = StationTime.FromUtc(known);
                continue;
            }
            if (log.LastOrDefault(x => x.Start < before && x.File == e.Path && !used.Contains(x)) is { } play)
            {
                before = play.Start;
            }
            // Played out of order (the host went ahead and came back): its latest play not taken by another row.
            else if (log.LastOrDefault(x => x.File == e.Path && !used.Contains(x)) is not { } other) continue;
            else play = other;
            used.Add(play);
            e.PlayedAt = StationTime.ToUtc(play.Start);
        }
    }

    /// <summary>A saved item that can still play: a file that is there, a stream, a take (put together when it plays).</summary>
    static bool Playable(PlaylistEntry e) => e.IsStream || Takes.IsTake(e.Path) || SharedPaths.FileExists(e.Path);

    /// <summary>Adds saved or loaded playlist items in order: files that still exist, and streams.</summary>
    void AddEntries(IEnumerable<PlaylistEntry> entries, bool analyze = false)
    {
        if (_engine is not { } engine) return;
        var files = new List<string>();
        var analyzePaths = new List<string>();
        foreach (var e in entries)
        {
            if (e.Event != null)
            {
                if (!Playable(e)) continue;
                Flush();
                engine.AddScheduled(e.Event, [e.ToScheduled()]);
                continue;
            }
            if (e.HasDetails)
            {
                if (!Playable(e)) continue;
                Flush();
                engine.AddItems([e.ToScheduled()]);
                if (analyze && !e.IsStream && !Takes.IsTake(e.Path)) analyzePaths.Add(e.Path);
                continue;
            }
            if (!e.IsStream && !Takes.IsTake(e.Path))
            {
                if (SharedPaths.FileExists(e.Path)) files.Add(e.Path);
                continue;
            }
            Flush();
            if (Takes.IsTake(e.Path)) engine.AddItems([e.ToScheduled()]);
            else engine.AddStream(e.Path, e.StreamName!, e.StreamSeconds);
        }
        Flush();
        if (analyzePaths.Count > 0) engine.AnalyzeImportedFiles(analyzePaths);

        // The engine runs commands in order, so batching the files between streams keeps the order.
        void Flush()
        {
            if (files.Count == 0) return;
            engine.AddFiles(files.ToList());
            if (analyze) analyzePaths.AddRange(files);
            files.Clear();
        }
    }

    async Task AddStream()
    {
        if (_engine == null) return;
        if (await new StreamDialog().ShowDialog<StreamRequest?>(this) is not { } s) return;
        _engine.AddStream(s.Url, s.Name, s.Seconds, s.PlayNext ? NextInsertIndex() : -1);
    }

    async Task AddPause()
    {
        if (_engine == null) return;
        if (await new PauseDialog().ShowDialog<PauseRequest?>(this) is not { } p) return;
        _engine.AddPause(p.Comment, p.Seconds, p.PlayNext ? NextInsertIndex() : -1);
    }

    /// <summary>A pause not on air yet: what to talk about, and how long.</summary>
    async Task EditSelectedPause()
    {
        if (_engine == null || Playlist.SelectedItem is not PlaylistRow { IsPause: true } row) return;
        if (row.IsPlaying || row.IsPlayed) { LastLog.Text = L.T("A pause on air or already played can't be changed."); return; }
        var editing = new PauseRequest(row.Track.Title, row.Track.Duration, false);
        if (await new PauseDialog(editing).ShowDialog<PauseRequest?>(this) is not { } p) return;
        _engine.EditPause(row.Id, p.Comment, p.Seconds);
    }

    async Task SavePlaylist()
    {
        if (_engine == null) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("Save playlist"),
            DefaultExtension = "m3u8",
            SuggestedFileName = $"playlist-{StationTime.Now:yyyyMMdd-HHmm}.m3u8",
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        await SavePlaylistToFile(path);
    }

    internal async Task SavePlaylistToFile(string path)
    {
        if (_engine is not { } engine || await engine.GetPlaylistItemsAsync(includePlayed: false) is not { } items) return;
        var lines = new List<string> { "#EXTM3U" };
        foreach (var t in items)
        {
            lines.Add($"#EXTINF:{(t.IsOpenEnded ? -1 : (int)t.Duration)},{t.Display}");
            lines.Add(t.Path);
        }
        await File.WriteAllLinesAsync(path, lines);
    }

    /// <summary>Adds files and folders (expanded recursively, off the UI thread) at a playlist position; -1 appends.</summary>
    /// <param name="reveal">
    /// From the library (double-click, Enter, menu): select the new items and scroll to them, as at the end of a long
    /// playlist they would otherwise go unseen; and say so when a file isn't there.
    /// </param>
    void AddPaths(IReadOnlyList<string> paths, int insertAt, bool reveal = false, bool analyze = false,
        Guid? before = null, Guid? after = null, bool upcomingOnly = false)
    {
        if (_engine is not { } engine) return;
        Task.Run(() =>
        {
            var files = AudioFiles.Expand(paths).ToList();
            if (files.Count == 0)
            {
                if (reveal) Dispatcher.UIThread.Post(() => LastLog.Text = L.F("Not added, the file isn't there: {0}", paths.FirstOrDefault()));
                return;
            }
            // Posted before the engine's own change, which comes after this on the UI thread.
            if (reveal) Dispatcher.UIThread.Post(() => _reveal = (files.ToHashSet(), _rowsById.Keys.ToHashSet(), DateTime.UtcNow));
            engine.AddFiles(files, insertAt, before, after, upcomingOnly);
            if (analyze) engine.AnalyzeImportedFiles(files);
        });
    }

    /// <summary>Items being added from the library, to show once they are in the playlist (<see cref="RevealAdded"/>).</summary>
    (HashSet<string> Paths, HashSet<Guid> Before, DateTime At)? _reveal;

    void RevealAdded()
    {
        if (_reveal is not { } r) return;
        if (DateTime.UtcNow - r.At > TimeSpan.FromSeconds(10)) { _reveal = null; return; } // the files couldn't be read
        var added = _order.Where(x => !r.Before.Contains(x.Id) && r.Paths.Contains(x.Track.Path)).ToList();
        if (added.Count == 0) return;
        _reveal = null;
        LastLog.Text = added.Count == 1
            ? L.F("Added to the playlist: {0}", added[0].Track.Display)
            : L.F("{0} added to the playlist", added.Count);
        var shown = added.Where(_rows.Contains).ToList(); // the hour view may not show them yet
        if (shown.Count == 0) return;
        StopFollowing(surely: true);
        Playlist.SelectedItems?.Clear();
        foreach (var row in shown) Playlist.SelectedItems?.Add(row);
        Playlist.ScrollIntoView(shown[^1]);
    }

    /// <summary>Position right after the on-air item, so "Play next" items go ahead of the rest.</summary>
    int NextInsertIndex()
    {
        if (_snapshot?.CurrentId is not { } id) return _snapshot?.NextId is { } n ? EngineIndex(_rows.IndexOf(_rowsById[n])) : -1;
        return _rowsById.TryGetValue(id, out var row) ? EngineIndex(_rows.IndexOf(row)) + 1 : -1;
    }

    // ───────────────────────── Cue points ─────────────────────────

    void PlaylistCueClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PlaylistRow { IsPreview: false, Track.IsStream: false } row })
            EditCues(row.Track.Path, row.Track.Display, fromPlaylist: true, kind: row.Track.Kind).Report();
    }

    void PlaylistEndClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PlaylistRow { IsPreview: false, Track.IsStream: false } row })
            EditCues(row.Track.Path, row.Track.Display, endingSeconds: Math.Clamp(_settings.Screen.TrackEndPreviewSeconds, 1, 120),
                kind: row.Track.Kind).Report();
    }

    async Task EditSelectedCues()
    {
        if (FileRow() is { } row) await EditCues(row.Track.Path, row.Track.Display, fromPlaylist: true, kind: row.Track.Kind);
    }

    bool _editorOpen;

    async Task EditCues(string path, string title, bool fromPlaylist = false, double? endingSeconds = null, TrackKind? kind = null)
    {
        if (_engine is not { } engine) return;
        if (endingSeconds != null && engine.PreviewIsOnAir)
        {
            LastLog.Text = L.T("Choose a separate Preview output in Settings → Audio to listen off air.");
            return;
        }
        if (_editorOpen) { LastLog.Text = L.T("Another editor is open: close it first."); return; }
        _editorOpen = true;
        try
        {
            var editor = new CueEditorWindow(SegueHost.For(engine, offAir: endingSeconds != null), path, title, _settings.CueThresholds,
                playOnOpen: fromPlaylist && _settings.PlayPlaylistCueEditorOnOpen,
                savePlayOnOpen: fromPlaylist ? enabled => { _settings.PlayPlaylistCueEditorOnOpen = enabled; _settings.Save(); } : null,
                endingSeconds: endingSeconds, display: _settings.Screen, kind: kind ?? engine.FileType(path), library: _library.Db);
            await editor.ShowFor(this);
            if (editor.EndingChanged) _library.NotifyChanged();
        }
        finally
        {
            _editorOpen = false;
        }
    }

    /// <summary>Library → Auto cue points…: the songs' cue points made from their sound, saved as if set by hand here.</summary>
    async Task AutoCue(IReadOnlyList<string> paths)
    {
        if (_engine is not { } engine) return;
        if (_editorOpen) { LastLog.Text = L.T("Another editor is open: close it first."); return; }
        _editorOpen = true;
        try
        {
            // The library's first: another studio's cue points set by hand may not have reached this computer yet.
            CuePoints Current(string path) => _library.Db?.GetCues(path, includeAuto: true) is { IsEmpty: false } shared ? shared : engine.GetCues(path);
            await new AutoCueWindow(paths, Current, (path, cues) => { engine.SetCues(path, cues); return Task.CompletedTask; },
                thresholds: _settings.CueThresholds, getKind: engine.FileType).ShowDialog(this);
        }
        finally
        {
            _editorOpen = false;
        }
    }

    /// <summary>The segue editor for the selected item and the one after it in the playlist.</summary>
    async Task EditSelectedSegue(PlaylistRow? clicked = null)
    {
        if (_engine is not { } engine || (clicked ?? Playlist.SelectedItem as PlaylistRow)?.IsPlayed == true) return;
        if (_editorOpen) { LastLog.Text = L.T("Another editor is open: close it first."); return; }
        if (FileRow(clicked) is not { } row) return;
        var after = _rows.Skip(_rows.IndexOf(row) + 1).FirstOrDefault(r => !r.IsPreview);
        if (row.Track.IsStream || after == null || after.Track.IsStream)
        {
            LastLog.Text = L.T("A segue needs two files one after the other: select the first of them.");
            return;
        }
        _editorOpen = true;
        try
        {
            double? voiceOverlap = after.Track is { Kind: TrackKind.Voice, FollowsPrevious: true } ? after.Track.Overlap : null;
            await new SegueEditorWindow(SegueHost.For(engine), new SegueItem(row.Track.Path, row.Track.Display, row.Track.Kind),
                new SegueItem(after.Track.Path, after.Track.Display, after.Track.Kind, voiceOverlap), _settings.PlayPlaylistSegueEditorOnOpen,
                enabled => { _settings.PlayPlaylistSegueEditorOnOpen = enabled; _settings.Save(); },
                display: _settings.Screen, saveVoiceOverlap: voiceOverlap != null && !row.IsPlaying
                    ? overlap => engine.SetVoiceTrackOverlapAsync(row.Id, after.Id, overlap) : null).ShowDialog<bool>(this);
        }
        finally
        {
            _editorOpen = false;
        }
    }

    // ───────────────────────── Tags ─────────────────────────

    string? _coverPath; // file whose cover is shown (or being loaded)

    /// <summary>Shows the album cover of the item on air, if its file has one.</summary>
    void ShowCover(Track? track)
    {
        string? path = track is { IsStream: false } ? track.Path : null;
        if (path == _coverPath) return;
        _coverPath = path;
        if (path == null)
        {
            SetCover(null);
            return;
        }
        Task.Run(() =>
        {
            if (Tags.ReadCover(path) is not { } data) return null;
            try { return Bitmap.DecodeToWidth(new MemoryStream(data), 328); }
            catch { return null; } // not a picture we can show
        }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (path == _coverPath) SetCover(t.Result);
            else t.Result?.Dispose(); // another item is on air by now
        }));
    }

    void SetCover(Bitmap? cover)
    {
        (NowCover.Source as IDisposable)?.Dispose();
        NowCover.Source = cover;
        NowCoverFrame.IsVisible = cover != null;
    }

    async Task EditSelectedTags()
    {
        if (FileRow() is { } row) await EditTags([row.Track.Path]);
    }

    async Task EditTags(IReadOnlyList<string> paths)
    {
        if (_engine == null) return;
        if (_editorOpen) { LastLog.Text = L.T("Another editor is open: close it first."); return; }
        _editorOpen = true;
        try
        {
            var editor = new TagEditorWindow(_engine, paths);
            await editor.ShowDialog<bool>(this);
            foreach (var path in editor.SavedPaths) _library.Refresh(path);
        }
        finally
        {
            _editorOpen = false;
        }
    }

    // ───────────────────────── Streaming ─────────────────────────

    /// <summary>Who is logged in may start and stop the stream by hand (the Stream permission); if not, it says so.</summary>
    bool MayToggleStream()
    {
        if (_user == null || _user.Can(Permission.Stream)) return true; // no log-in (no library): the station can still be run
        LastLog.Text = L.F("{0} may not start or stop the stream (the Stream permission, Aertonn Production → Users)", _user.Name);
        return false;
    }

    void ToggleStreaming()
    {
        if (_engine == null || !LiveStudio) return;
        if (_engine.GetStatus().Stream is StreamState.OnAir or StreamState.Connecting)
        {
            _engine.StopStreaming();
            return;
        }

        if (string.IsNullOrWhiteSpace(_settings.StreamHost) || _settings.StreamPort <= 0)
        {
            LastLog.Text = L.T("Set up the streaming server in Settings first");
            OpenSettings().Report();
            return;
        }

        int[] bitrates = [64, 96, 128, 192, 256, 320];
        _engine.StartStreaming(new StreamSettings(
            _settings.StreamHost, _settings.StreamPort, _settings.StreamMount, _settings.StreamPassword,
            _settings.StreamFormat == 1 ? StreamFormat.Ogg : StreamFormat.Mp3,
            bitrates[Math.Clamp(_settings.StreamBitrateIndex, 0, bitrates.Length - 1)],
            StationName: string.IsNullOrWhiteSpace(_settings.StationName) ? AppInfo.Name : _settings.StationName,
            Genre: _settings.StationGenre,
            Shoutcast: _settings.Shoutcast,
            Url: string.IsNullOrWhiteSpace(_settings.StationUrl) ? null : _settings.StationUrl,
            Fallback: string.IsNullOrWhiteSpace(_settings.StreamFallback) ? null : _settings.StreamFallback,
            FallbackSeconds: Math.Clamp(_settings.StreamFallbackSeconds, 2, 600)));
    }

    // ───────────────────────── Settings ─────────────────────────

    // ───────────────────────── Updates ─────────────────────────

    static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(6);
    DispatcherTimer? _updateTimer;
    UpdateInfo? _update;
    bool _restartAfterClose;

    /// <summary>Asks GitHub for a newer version; shows the update button if there is one. Quiet: no message unless one is found.</summary>
    public async Task<UpdateInfo?> CheckForUpdate(bool quiet)
    {
        try
        {
            _update = await Updates.CheckAsync();
            if (_update != null)
            {
                UpdateButton.Content = L.F("Update {0} available", _update.Version);
                ToolTip.SetTip(UpdateButton, L.F("{0} {1} is out (you have {2}). Click for details.", AppInfo.Name, _update.Version, Updates.CurrentText));
                if (!quiet || !UpdateButton.IsVisible) LastLog.Text = L.F("{0} {1} is available", AppInfo.Name, _update.Version);
            }
            UpdateButton.IsVisible = _update != null;
            return _update;
        }
        catch (Exception ex)
        {
            if (!quiet) throw;
            System.Diagnostics.Trace.WriteLine($"Update check failed: {ex.Message}"); // offline etc.: try again next time
            return null;
        }
    }

    public async Task ShowUpdate(UpdateInfo update, Window? owner = null)
    {
        bool close = await new UpdateWindow(update, _engine).ShowDialog<bool>(owner ?? this);
        if (!close) return;
        _restartAfterClose = !Updates.InstallClosesApp; // Windows: the installer starts the new version
        (owner as Window)?.Close();
        Close();
    }

    DateTime _settingsUnlockedUntil;

    /// <summary>
    /// A user who may change this computer's settings (asked again after five minutes). Without the database there are
    /// no users to ask for: Settings opens, so the connection can be fixed.
    /// </summary>
    async Task<bool> MayOpenSettings()
    {
        if (_singleOperator || _library.Db is not { } db || DateTime.UtcNow < _settingsUnlockedUntil || _user?.Can(Permission.Computer) == true) return true;
        var login = new LoginWindow(db, AppInfo.Name, Permission.Computer, L.T("Settings of this computer"), _settings.StationName)
            { WindowStartupLocation = WindowStartupLocation.CenterOwner };
        _settingsDialog = login;
        if (await login.ShowDialog<SintonizaUser?>(this) is not { } user) return false;
        AppLog.Write($"Settings opened by {user.Name}");
        _settingsUnlockedUntil = DateTime.UtcNow.AddMinutes(5);
        return true;
    }

    /// <param name="tab">The tab it opens at (its English name, e.g. "RDS"); null: the first.</param>
    async Task OpenSettings(string? tab = null)
    {
        if (_settingsOpen)
        {
            if (_settingsDialog is { IsVisible: true } open) Front(open);
            return;
        }
        _settingsOpen = true;
        try
        {
            if (!await MayOpenSettings()) return;
            var routingBefore = _settings.Routing;
            string libraryBefore = _settings.Library.ConnectionKey();
            var micBefore = _settings.ActiveMic;
            long opening = System.Diagnostics.Stopwatch.GetTimestamp();
            var settingsWindow = new SettingsWindow(_settings, _engine, this);
            Slow("opening settings", opening);
            _settingsDialog = settingsWindow;
            if (tab != null) settingsWindow.ShowTab(tab);
            // Its GPIO test opens the port: let go of it meanwhile.
            settingsWindow.GpioTestRequested += testing => { if (testing) StopGpio(); else ApplyGpio(); };
            bool saved = await settingsWindow.ShowDialog<bool>(this);
            ApplyGpio();
            if (!saved) return;
            if (_engine != null)
            {
                if (_settings.Routing != routingBefore)
                {
                    LibraryListenBar.Stop();
                    _engine.ApplyRouting(_settings.Routing);
                }
                if (_settings.ActiveMic != micBefore) _engine.ConfigureMic(_settings.ActiveMic);
            }
            _settings.Library.ApplyPathMap(); // where this computer sees the shared music
            if (_settings.Library.ConnectionKey() != libraryBefore)
            {
                _ = _library.OpenAsync(_settings.Library);
            }
            ApplyStationSettings();
            ApplyShortcuts();
            ApplyRemote();
            ApplyStreamDeck();
            ApplyScreen();
            LastLog.Text = L.T("Settings saved");
        }
        finally
        {
            _settingsDialog = null;
            _settingsOpen = false;
        }
    }

    void ApplyStationBranding()
    {
        PlaylistRow.Currency = string.IsNullOrWhiteSpace(_settings.CurrencySign) ? PlaylistRow.SystemCurrency : _settings.CurrencySign.Trim();
        foreach (var row in _rows) row.RefreshCurrency();
        bool hasName = !string.IsNullOrWhiteSpace(_settings.StationName);
        StationNameText.Text = hasName ? _settings.StationName.ToUpperInvariant() : "";
        StationNameText.IsVisible = hasName;
        Title = hasName ? $"{_settings.StationName} — {AppInfo.Name}" : AppInfo.Name;

        (LogoImage.Source as IDisposable)?.Dispose();
        LogoImage.Source = null;
        if (_settings.LogoPath is { } path && File.Exists(path))
        {
            try { LogoImage.Source = new Bitmap(path); }
            catch { /* unreadable image: just show no logo */ }
        }
        LogoFrame.IsVisible = LogoImage.Source != null;
    }

    static AutomationMode NextMode(AutomationMode mode) => mode switch
    {
        AutomationMode.Auto => AutomationMode.Assisted,
        AutomationMode.Assisted => AutomationMode.Manual,
        _ => AutomationMode.Auto,
    };

    void SetAutomationMode(AutomationMode mode)
    {
        _settings.Mode = mode;
        if (_engine != null) _engine.Mode = mode;
        ShowRowButtons();
        ShowAutomationMode();
    }

    void ShowAutomationMode()
    {
        var mode = _settings.Mode;
        AutoSwitch.Classes.Set("auto", mode == AutomationMode.Auto);
        AutoSwitch.Classes.Set("manual", mode == AutomationMode.Manual);
        AutoContent.IsVisible = mode == AutomationMode.Auto;
        AssistedContent.IsVisible = mode == AutomationMode.Assisted;
        ManualContent.IsVisible = mode == AutomationMode.Manual;
        ToolTip.SetTip(AutoSwitch, mode switch
        {
            AutomationMode.Auto => L.T("AUTO plays through the playlist and counts plays toward rotation. Click for ASSISTED."),
            AutomationMode.Assisted => L.T("ASSISTED plays through the queue without loading rotations. Click for MANUAL."),
            _ => L.T("MANUAL waits for you to start each item. Click for AUTO."),
        });
    }

    /// <summary>Web radio gets a MIC button; on FM the mic goes through the desk.</summary>
    void ShowStationType()
    {
        MicButton.IsVisible = _settings.StationType == StationType.Web;
        UpdateMic();
        ShowStreaming();
    }

    /// <summary>
    /// The STREAM button and stream time show on web radio or once a streaming server is set up, and while a stream
    /// is running (so it can be stopped).
    /// </summary>
    void ShowStreaming()
    {
        bool stream = _settings.UsesStreaming || _lastStreamState is { } s && s != StreamState.Off;
        StreamToggle.IsVisible = stream;
        StreamTimePanel.IsVisible = stream;
    }

    void LoadSettingsIntoUi()
    {
        ShowStationType();
        // ASSISTED left by a show when the app closed: AUTO from the start (a show on now asks again), not only once the
        // schedule can be read.
        if (_settings.AssistedForShow)
        {
            _settings.AssistedForShow = false;
            _settings.Mode = AutomationMode.Auto;
        }
        SetAutomationMode(_settings.Mode);
        Library.SetRoot(_settings.MusicFolder);
        ApplyStationBranding();
    }

    DateTime _markedRunning;

    void SaveSettings()
    {
        if (DateTime.UtcNow - _markedRunning >= TimeSpan.FromSeconds(30))
        {
            _markedRunning = DateTime.UtcNow;
            AppSettings.MarkRunning();
        }
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try { SaveSettingsNow(); }
        finally { Slow("saving settings", started); }
    }

    void SaveSettingsNow()
    {
        if (_engine != null && _restored && _snapshot is { } snap)
        {
            // What was on air (else the last item played), for carrying on after a restart.
            var items = snap.Items;
            int onAir = -1;
            for (int i = 0; i < items.Count; i++)
                if (items[i].Id == snap.CurrentId) { onAir = i; break; }
                else if (snap.Played.Contains(items[i].Id)) onAir = i;
            _settings.OnAirIndex = onAir;
            // Standby: as when it was last on air (for when it goes on air again).
            if (LiveStudio)
            {
                _settings.WasPlaying = _engine.State == PlayerState.Playing && _engine.AutoAdvance;
                _settings.StreamingOn = _engine.GetStatus().Stream != StreamState.Off;
            }
        }
        _settings.Save();
    }

    // ───────────────────────── Library ─────────────────────────

    readonly LibraryService _library = new();
    readonly TakeService _takes = new();

    /// <summary>The music library (for the settings window).</summary>
    internal LibraryService MusicLibrary => _library;

    // ───────────────────────── Backups ─────────────────────────

    Backups? _backups;

    HealthMonitor? _health;
    LogShipper _logShipper = null!;
    Downloader? _downloader;

    void StartBackups()
    {
        if (_engine != null)
        {
            _health = new HealthMonitor(_engine, _library, () => _settings)
            {
                Schedule = () => _scheduler?.Current, PlanOptions = PlanOptions, Standby = () => !LiveStudio,
            };
            _health.Message += message =>
            {
                AppLog.Write(message);
                Dispatcher.UIThread.Post(() => LastLog.Text = message);
            };
            // The station's downloads (the news), fetched by the computer on air; too old, passed over on air.
            _downloader = new Downloader(() => _settings, () => LiveStudio, _engine, (kind, text) => _health?.Report(kind, text));
            _engine.Veto = _downloader.Stale;
            Closed += (_, _) => _downloader?.Dispose();
        }
        _backups = new Backups(() => _settings.Backup, () => _library.Db);
        _backups.Failed += error => _health?.Report("backup", L.F("The backup failed: {0}", error));
        _backups.Message += message =>
        {
            AppLog.Write(message);
            Dispatcher.UIThread.Post(() => LastLog.Text = message);
        };
    }

    /// <summary>A backup now (Settings → Safety): its file, or null if it failed.</summary>
    internal Task<string?> BackupNow() => _backups?.RunAsync() ?? Task.FromResult<string?>(null);

    internal FileInfo? LastBackup => _backups?.Last;

    /// <summary>
    /// The categories' folders for the editor: a folder added is put in the library's scan list (if no folder there
    /// covers it already; <paramref name="alsoAdd"/> tells an open Settings window too), and after a change the
    /// settings are saved and the library scans.
    /// </summary>
    internal CategoryFolders CategoryFolders(Action<string>? alsoAdd = null) => new(
        () => _library.Db?.FolderCategories() ?? new(),
        (folder, id) => _library.Db?.SetFolderRule(folder, id),
        folder =>
        {
            bool covered = _settings.Library.Folders.Any(f => Under(folder, f));
            if (!covered) _settings.Library.Folders.Add(folder);
            if (!covered) alsoAdd?.Invoke(folder);
        },
        () =>
        {
            _settings.Save();
            ApplyAutoScan();
            _library.ScanAsync(_settings.Library.Folders, automatic: true).Report();
        });

    /// <summary>
    /// Folders given to categories in this computer's settings (before they were kept in the database): moved into the
    /// database once it is open.
    /// </summary>
    bool _movingFolders;

    void MoveFolderCategories()
    {
        if (_library.Db is not { } db || _settings.Library.FolderCategories.Count == 0) return;
        var rules = new Dictionary<string, long>(_settings.Library.FolderCategories);
        if (_movingFolders) return;
        _movingFolders = true;
        Task.Run(() =>
        {
            try
            {
                var known = db.FolderCategories();
                foreach (var (folder, id) in rules) if (!known.ContainsKey(folder)) db.SetFolderRule(folder, id);
                AppLog.Write($"Category folders moved into the library database: {rules.Count}");
                // Only once they are in the database are they taken out of the settings.
                Dispatcher.UIThread.Post(() =>
                {
                    foreach (var folder in rules.Keys) _settings.Library.FolderCategories.Remove(folder);
                    _settings.Save();
                });
            }
            catch (Exception ex) { AppLog.Write($"Category folders not moved into the database: {ex.Message}"); }
            finally { _movingFolders = false; }
        });
    }

    /// <summary>Whether <paramref name="folder"/> is <paramref name="root"/> or inside it.</summary>
    static bool Under(string folder, string root)
    {
        string f = folder.TrimEnd('/', '\\'), r = root.TrimEnd('/', '\\');
        return f.Equals(r, StringComparison.Ordinal) || f.StartsWith(r + "/", StringComparison.Ordinal) || f.StartsWith(r + "\\", StringComparison.Ordinal);
    }

    void ApplyAutoScan()
    {
        var library = _settings.Library;
        _library.ConfigureAutoScan(library.Folders, library.ScanEveryMinutes, library.WatchFolders, library.SkipRamp1OnAutomaticImport);
    }

    /// <summary>
    /// Puts a folder's songs in a library category (null = none), and remembers it: new songs found there by a scan
    /// get it too.
    /// </summary>
    async Task SetFolderCategory(string folder, long? id)
    {
        if (_library.Db is not { } db) return;
        folder = SharedPaths.ToLibrary(folder); // every studio: as the library keeps paths
        string name = Path.GetFileName(folder.TrimEnd('/', '\\'));
        try
        {
            int count = await Task.Run(() =>
            {
                // Out of the category it had (its songs too, also those only also in it), then into the new one.
                int n = db.FolderCategories().TryGetValue(folder, out long before) && before != id ? db.RemoveFolderCategory(folder, before)
                    : id == null ? db.SetFolderCategory(folder, null) : 0;
                if (id != null) n = db.SetFolderCategory(folder, id);
                db.SetFolderRule(folder, id);
                return n;
            });
            string category = id is { } c ? Playout.Library.CategoryTree.PathOf(db.Categories(), c) : "";
            LastLog.Text = count == 0
                ? L.F("No songs from {0} are in the library yet: add the folder in Settings → Library and scan. New songs found there will go in the category.", name)
                : id == null ? L.F("{0}: {1} taken out of their category", name, Plural(count, "{0} song", "{0} songs"))
                : L.F("{0}: {1} put in {2}", name, Plural(count, "{0} song", "{0} songs"), category);
            AppLog.Write(LastLog.Text);
            _library.NotifyChanged();
        }
        catch (Exception ex)
        {
            LastLog.Text = L.F("Category not set: {0}", ex.Message);
        }
    }

    static string Plural(int n, string one, string many) => L.F(n == 1 ? one : many, n);

    /// <summary>The panel beside the playlist.</summary>
    void ShowSideTab(string tab)
    {
        if (tab is not ("library" or "folders") && !(tab == "history" && _settings.Screen.ShowHistoryTab))
            tab = "cartwall";
        _settings.SideTab = tab; // saved with the rest every few seconds
        CartwallTab.IsChecked = tab == "cartwall";
        LibraryTab.IsChecked = tab == "library";
        FoldersTab.IsChecked = tab == "folders";
        HistoryTab.IsChecked = tab == "history";
        CartwallPanel.IsVisible = CartwallTools.IsVisible = tab == "cartwall";
        TrackLibraryPanel.IsVisible = ScanButton.IsVisible = tab == "library";
        if (!TrackLibraryPanel.IsVisible) LibraryListenBar.Stop();
        Library.IsVisible = tab == "folders";
        UpdateHistoryTab(tab == "history");
        if (CartwallPanel.IsVisible) Dispatcher.UIThread.Post(LoadVisibleCarts, DispatcherPriority.Loaded);
    }

    // ───────────────────────── Safety ─────────────────────────

    readonly DispatcherTimer _saveTimer;
    bool _restored; // the saved playlist is back in the engine: from now on the playlist is saved
    bool _playWhenRestored; // Play was pressed while it was being put back

    /// <summary>
    /// Puts back the saved playlist position and, if AUTO was playing when the app closed, crashed or the computer
    /// went down, carries on with the next item. Streaming is switched back on too.
    /// </summary>
    async Task CarryOn()
    {
        await WaitForRole(); // a standby computer doesn't start playing first and stop a moment later
        // Missing files are not added again: count what's left up to the item that was on air.
        int index = _settings.PlaylistItems.Take(_settings.OnAirIndex + 1).Count(Playable) - 1;
        // In AUTO it plays (as when it closed, or when it was stopped and closed: AUTO is what the station runs on).
        bool play = _settings.ResumeOnStart && (_settings.Mode == AutomationMode.Auto
            ? _settings.WasPlaying || _settings.PlaylistItems.Count > 0
            : _settings.Mode == AutomationMode.Assisted && _settings.WasPlaying);
        await _engine!.Resume(index, play || _playWhenRestored);
        _restored = true;
        if (LiveStudio && _settings.ResumeOnStart && _settings.StreamingOn && _settings.UsesStreaming && !string.IsNullOrWhiteSpace(_settings.StreamHost)
            && _engine.GetStatus().Stream is StreamState.Off or StreamState.Failed && MayStream()) ToggleStreaming(); // (not if going on air started it)
    }

    /// <summary>Dead air detection and fill music, from the settings.</summary>
    void ApplySafety()
    {
        if (_engine == null) return;
        _engine.ConfigurePlayedRetention(_settings.RetainedPlayedTracks);
        _engine.ConfigureSilence(_settings.Silence);
        Func<string?>? fill = null;
        if (_settings.FillEnabled)
        {
            var folder = SharedPaths.DirectoryExists(_settings.FillFolder) ? new FillMusic(_settings.FillFolder) : null;
            fill = _settings.FillSource == FillSource.Library
                ? new LibraryFill(_library, _settings.FillCategories, TimeSpan.FromHours(_settings.FillSongHours),
                    TimeSpan.FromMinutes(_settings.FillArtistMinutes), folder).Next
                : folder == null ? null : folder.Next;
        }
        _engine.ConfigureFill(fill);
        // Before a break that ends at its time, a gap is filled from the station's music even with fill music off;
        // a short one from the Fillers category (beds, sweepers) rather than a song cut after a few seconds.
        _engine.GapFill = new LibraryFill(_library, [], TimeSpan.FromHours(Math.Max(1, _settings.FillSongHours)),
            TimeSpan.FromMinutes(Math.Max(10, _settings.FillArtistMinutes)), null).Next;
        _engine.FillerFill = new LibraryFill(_library, [], TimeSpan.FromMinutes(20), TimeSpan.Zero, null, role: "fillers").Next;
        _engine.FillerGapSeconds = _settings.FillerGapSeconds;
        // After the time signal the new hour starts: songs left from the hour before don't.
        _engine.OldHour = t =>
        {
            var soon = StationTime.Now.AddSeconds(30);
            var hour = new DateTime(soon.Year, soon.Month, soon.Day, soon.Hour, 0, 0);
            return PlanPlayer.ReadTag(t.Tag) is { } tag && tag.Hour < hour
                   && t.Kind == TrackKind.Music && t.Lock == ItemLock.Free && !t.InBreak && t.Event == null;
        };
    }

    // ───────────────────────── RDS ─────────────────────────

    RdsOutput? _rds;

    /// <summary>Starts (or restarts, with new settings) sending now playing to the RDS encoder.</summary>
    void ApplyRds()
    {
        _rds?.Dispose();
        _rds = null;
        if (_settings.Rds is not { Enabled: true } settings || !LiveStudio) return;
        string station = string.IsNullOrWhiteSpace(_settings.StationName) ? AppInfo.Name : _settings.StationName;
        var rds = new RdsOutput(settings, station);
        rds.StatusChanged += error => Dispatcher.UIThread.Post(() =>
        {
            if (rds != _rds) return;
            string message = error == null ? L.T("RDS: sending to the encoder") : L.F("RDS: can't send to the encoder ({0}); trying again", error);
            AppLog.Write(message);
            LastLog.Text = message;
        });
        _rds = rds;
    }

    // ───────────────────────── GPIO ─────────────────────────

    readonly List<IGpioSource> _gpio = new();
    string _gpioKey = "";
    GpioState? _gpioShown;

    /// <summary>Opens (or opens again, with new settings) the GPIO sources that are on: serial port, network, MIDI.</summary>
    void ApplyGpio()
    {
        var g = _settings.Gpio ?? new();
        string key = System.Text.Json.JsonSerializer.Serialize(g);
        if (_gpio.Count > 0 && key == _gpioKey) return;
        StopGpio();
        _gpioKey = key;
        void Start(string what, Func<IGpioSource> open)
        {
            try
            {
                var source = open();
                source.Fired += trigger => Dispatcher.UIThread.Post(() =>
                {
                    if (!_gpio.Contains(source)) return;
                    var deckAction = trigger.Deck == 0 ? null : GpioTrigger.DeckAction(trigger.Action);
                    if ((source is AirliteGpio || deckAction != null) && (_locked || _editorOpen)) return;
                    if (deckAction is { } action)
                    {
                        if (trigger.Deck is < 1 or > DeckOutputs.Count) return;
                        _engine?.ControlDeck(trigger.Deck - 1, action);
                        string deckName = L.F("Deck {0}", (char)('A' + trigger.Deck - 1));
                        AppLog.Write($"{what}: {trigger.Action}, {deckName}");
                    }
                    else OnGpio(trigger.Action, trigger.Cart);
                });
                if (source is AirliteGpio airliteSource)
                    airliteSource.PreviewChanged += (deck, active) => Dispatcher.UIThread.Post(() =>
                    {
                        if (_gpio.Contains(airliteSource)) AirlitePfl(deck, active);
                    });
                _gpio.Add(source);
                AppLog.Write(L.F("GPIO: {0}", what));
            }
            catch (Exception ex)
            {
                string message = L.F("GPIO: {0} can't be opened ({1})", what, ex.Message);
                AppLog.Write(message);
                LastLog.Text = message;
            }
        }
        if (g.Enabled && g.Port.Length > 0) Start(g.Port, () => GpioService.Open(g));
        if (g.Network is { Enabled: true } net) Start(L.F("network, port {0}", net.Port), () => new NetGpio(net));
        if (g.Midi is { Enabled: true } midi && (midi.Input.Length > 0 || midi.Output.Length > 0))
            Start(L.F("MIDI {0}", midi.Input.Length > 0 ? midi.Input : midi.Output), () => new MidiGpio(midi));
        if (g.Airlite is { Enabled: true } airlite && OperatingSystem.IsWindows())
            Start("D&R Airlite", () => new AirliteGpio(airlite, message =>
            {
                AppLog.Write(message);
                Dispatcher.UIThread.Post(() => LastLog.Text = message);
            }));
    }

    void StopGpio()
    {
        _airlitePreview?.Dispose();
        _airlitePreview = null;
        _airlitePreviewDeck = 0;
        foreach (var source in _gpio) source.Dispose();
        _gpio.Clear();
        _gpioKey = "";
        _gpioShown = null;
        _deskMic = false; // nobody tells it the fader came down any more: not MIC LIVE for ever
    }

    /// <summary>A desk contact closed or opened. Next and Stop aren't done while an advert is on air (as on screen, without asking).</summary>
    void OnGpio(GpioAction action, int cart)
    {
        if (_engine is not { } engine) return;
        var st = engine.GetStatus();
        string what = action == GpioAction.Cart ? L.F("cart {0}", cart) : action.ToString();
        if (action is GpioAction.Next or GpioAction.Stop or GpioAction.PlayPause && AdvertOnAir(st) && st.State == PlayerState.Playing)
        {
            LastLog.Text = L.F("GPIO {0} not done: a commercial is on air", what);
            AppLog.Write(LastLog.Text);
            return;
        }
        switch (action)
        {
            case GpioAction.Play: if (st.State != PlayerState.Playing) engine.Play(); break;
            case GpioAction.Next: engine.Next(); break;
            case GpioAction.Stop: engine.Stop(); break;
            case GpioAction.PlayPause: engine.TogglePause(); break;
            case GpioAction.Cart when cart >= 1 && cart <= _page.Carts.Count: ToggleCart(cart - 1); break;
            case GpioAction.MicLive or GpioAction.MicOff:
                _deskMic = action == GpioAction.MicLive;
                UpdateOnAirSign(st);
                UpdateLights();
                break;
        }
        AppLog.Write(L.F("GPIO: {0}", what));
    }

    /// <summary>The GPIO outputs from what is on air (only when it changes).</summary>
    void ShowGpio(PlayerStatus st)
    {
        if (_gpio.Count == 0) return;
        bool playing = st.State == PlayerState.Playing;
        bool silence = playing && st.Silence >= Math.Max(5, _settings.Silence?.Seconds ?? 15); // as the alerts count it
        var now = new GpioState(playing, AdvertOnAir(st), playing && st.Current?.Kind == TrackKind.Stream, silence, _signLit);
        foreach (var airlite in _gpio.OfType<AirliteGpio>())
        {
            airlite.ShowCarts(index =>
            {
                if (index >= _page.Carts.Count || _page.Carts[index].Path is not { } path) return AirliteCartState.Empty;
                return _playingCarts.ContainsKey((_page.Name, index, path)) ? AirliteCartState.Playing : AirliteCartState.Loaded;
            });
            airlite.Show(now);
        }
        if (_gpioShown == now) return;
        _gpioShown = now;
        foreach (var source in _gpio)
            if (source is not AirliteGpio) source.Show(now);
    }

    // ───────────────────────── Schedule, reports, website ─────────────────────────

    readonly AsRunLog _asRun;
    Scheduler? _scheduler;
    PlanPlayer? _plan;

    /// <summary>How the daily playlists are made: the crossfades and the rest times of fill music.</summary>
    PlaylistGenerator.Options PlanOptions() => new(_settings.Crossfade, _settings.OtherCrossfade,
        TimeSpan.FromHours(_settings.FillSongHours), TimeSpan.FromMinutes(_settings.FillArtistMinutes));
    WebNowPlaying? _web;
    string? _webKey;
    ReportsWindow? _reports;

    /// <summary>A window already open, in front (also when it was minimised: Activate alone leaves it down there).</summary>
    static void Front(Window w)
    {
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    void OpenReports()
    {
        if (_reports != null) { Front(_reports); return; }
        var reports = new ReportsWindow(AsRunLog.DefaultFolder, _settings.StationName, _settings.Screen.ClockFormats)
            { Database = () => _library.Db };
        reports.Closed += (_, _) => _reports = null;
        reports.Show(this);
        _reports = reports;
        Front(reports);
    }

    void OpenProduction()
    {
        string executable = AppInfo.ScheduleWmClass + (OperatingSystem.IsWindows() ? ".exe" : "");
        string path = Path.Combine(AppContext.BaseDirectory, executable);
        if (!File.Exists(path) && !OperatingSystem.IsWindows())
            path = "/usr/bin/aertonn-production";
        if (!File.Exists(path))
        {
            LastLog.Text = L.T("Aertonn Production could not be found beside Broadcast.");
            return;
        }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = false })?.Dispose(); }
        catch (Exception ex) { LastLog.Text = L.F("Could not open Aertonn Production: {0}", ex.Message); }
    }

    /// <summary>The item after the one on air, for the website.</summary>
    Track? NextItem() =>
        _snapshot?.NextId is { } id && _rowsById.TryGetValue(id, out var row) ? row.Track : null;

    /// <summary>Starts (or restarts, with new settings) posting now playing to the website.</summary>
    void ApplyWebNowPlaying()
    {
        string station = string.IsNullOrWhiteSpace(_settings.StationName) ? AppInfo.Name : _settings.StationName;
        // Any station setting saved in Pro comes here: started again only for its own, so changes held back by the
        // delay aren't lost.
        string key = !LiveStudio ? "" : $"{CurrentStation.Id}|{_settings.Library.IsMySql}|{station}|" +
            System.Text.Json.JsonSerializer.Serialize(_settings.WebNowPlaying);
        if (key == _webKey) return;
        _webKey = key;
        _web?.Dispose();
        _web = null;
        if (_settings.WebNowPlaying is not { Enabled: true } settings || !LiveStudio) return;
        long stationId = CurrentStation.Id;
        var web = new WebNowPlaying(settings, station, path => _library.Db?.IsNotForWeb(path) ?? false,
            sendAsOnAir: _settings.Library.IsMySql ? (send, cancel) =>
                _library.Db is { IsMySql: true } db && CurrentStation.Id == stationId && LiveStudio
                    ? db.SendAsOnAirStudio(stationId, StudioRole.Me, send, cancel)
                    : Task.FromResult(false) : null,
            libraryAlbum: path => _library.Db?.GetByPath(path)?.Album);
        web.StatusChanged += error => Dispatcher.UIThread.Post(() =>
        {
            if (web != _web) return;
            string message = error == null ? L.T("Website: now playing sent") : L.F("Website: can't send now playing ({0}); trying again", error);
            AppLog.Write(message);
            LastLog.Text = message;
        });
        _web = web;
    }

    ListenerCounter? _listeners;
    string? _listenersKey;

    /// <summary>Starts (or restarts, with new settings) counting the listeners; only the computer on air counts them.</summary>
    void ApplyListeners()
    {
        var s = _settings;
        // Not with another station's settings still here (the station was just changed): its counts would be kept as this one's.
        string key = !LiveStudio || !s.Listeners.Enabled || !StationCopyIsOurs ? ""
            : $"{CurrentStation.Id}|{s.Listeners.Server}|{s.Listeners.Mounts}|{s.StreamHost}|{s.StreamPort}|{s.StreamMount}|{s.Shoutcast}";
        if (key == _listenersKey) return;
        _listenersKey = key;
        _listeners?.Dispose();
        _listeners = null;
        if (key.Length == 0) return;
        _listeners = new ListenerCounter(s.Listeners, s.StreamHost, s.StreamPort, s.StreamMount, s.Shoutcast, () => _library.Db);
    }

    /// <summary>Loudness levelling from the settings; the carts are measured ahead (the playlist is measured by the engine).</summary>
    void ApplyLoudness()
    {
        if (_engine == null) return;
        // Auto cue with it: also what the songs play for, from the cue points.
        LibraryDb.UseAutoCues = _settings.AutoCue;
        _engine.ConfigureAutoCue(_settings.AutoCue, _settings.CueThresholds);
        _engine.ConfigureLoudness(_settings.Loudness);
        _engine.ConfigureProgramProcessing(_settings.ProgramProcessing);
        _engine.MeasureLoudness(_settings.Cartwalls.SelectMany(c => c.Carts).Select(c => c.Path).OfType<string>().Where(SharedPaths.FileExists).Distinct().ToList());
    }

    void ShowSilence(PlayerStatus st)
    {
        _lastSilence = st.State == PlayerState.Playing ? st.Silence : 0;
        bool silent = st.Silence >= SilenceSettings.BadgeSeconds;
        SilenceBadge.IsVisible = silent;
        if (silent)
        {
            SilenceTime.Text = Format.Duration(st.Silence);
            CueBadge.IsVisible = false;
        }
    }
}
