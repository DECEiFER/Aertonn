using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Playout.App.Controls;
using Playout.Engine;
using Playout.Library;

namespace Playout.App;

/// <summary>Which settings the window shows: this computer's (the playout) or the station's (Aertonn Production).</summary>
public enum SettingsScope { Computer, Station, Connection }

/// <summary>
/// Settings. In the playout: this computer's (sound cards, microphone, database, keys…). In Aertonn Production: the
/// station's (saved to the database for every studio). The parts of the other kind are hidden (classes "computer" and
/// "station" in the layout). Edits a copy; <see cref="AppSettings"/> is only changed on Save.
/// </summary>
public partial class SettingsWindow : PageWindow
{
    readonly AppSettings _settings;
    readonly SettingsScope _scope;
    /// <summary>Station scope: saves the settings as the station's; returns why not, or null.</summary>
    readonly Func<AppSettings, string?>? _saveStation;
    readonly PlayoutEngine? _engine;
    readonly MainWindow? _main;
    readonly bool _editLibraryConnection;
    readonly Func<LibraryDb?>? _database;

    /// <summary>The library: the on-air program's, or the one Aertonn Production gave (null: not reachable).</summary>
    LibraryDb? Db => _main?.MusicLibrary.Db ?? _database?.Invoke();
    UpdateInfo? _update;
    string? _logoPath;
    int _logoLoad;
    string? _signalFile;
    string _hourFolder = "";
    string _takesFolder = "";

    TakesSettings TakesFromUi()
    {
        static double? Number(string? text) =>
            double.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        return new TakesSettings(_takesFolder, Number(LatitudeBox.Text), Number(LongitudeBox.Text));
    }

    /// <summary>The takes folder and what is in it: how many hours, minutes and temperatures.</summary>
    void ShowTakesFolder()
    {
        TakesFolderText.Text = _takesFolder.Length > 0 ? _takesFolder : L.T("(none)");
        ClearTakesFolderButton.IsEnabled = _takesFolder.Length > 0;
        if (_takesFolder.Length == 0 || !SharedPaths.DirectoryExists(_takesFolder)) { TakesFolderNote.Text = _takesFolder.Length > 0 ? L.T("Folder not found.") : ""; return; }
        var day = StationTime.Today;
        int hours = Enumerable.Range(0, 24).Count(h => Takes.Files(_takesFolder, TakeKind.Time, day.AddHours(h), null).Count > 0);
        int minutes = Enumerable.Range(1, 59).Count(m => Takes.Files(_takesFolder, TakeKind.Time, day.AddHours(10).AddMinutes(m), null).Count > 0);
        int temperatures = Enumerable.Range(-20, 66).Count(t => Takes.Files(_takesFolder, TakeKind.Temperature, day, t).Count > 0);
        TakesFolderNote.Text = L.F("Found: {0} of 24 hours, {1} of 59 minutes, {2} temperatures.", hours, minutes, temperatures);
    }
    string _fillFolder = "";
    string _libraryFile = "";
    string _voiceFolder = "";
    readonly System.Collections.ObjectModel.ObservableCollection<string> _libraryFolders = new();
    readonly Dictionary<string, ShortcutBox> _keyBoxes = new();

    // Parameterless constructor for the XAML previewer.
    public SettingsWindow() : this(new AppSettings(), null) { }

    public SettingsWindow(AppSettings settings, PlayoutEngine? engine, MainWindow? main = null,
        SettingsScope scope = SettingsScope.Computer, Func<AppSettings, string?>? saveStation = null, Func<LibraryDb?>? database = null)
    {
        _database = database;
        InitializeComponent();
        Localization.Apply(this);
        _scope = scope;
        _saveStation = saveStation;
        _settings = settings;
        _engine = engine;
        _main = main;
        _editLibraryConnection = scope == SettingsScope.Connection || scope == SettingsScope.Computer && main?.MusicLibrary.Db == null;

        VersionText.Text = Updates.IsDevBuild ? L.T("Development build (built from source)") : L.F("Version {0}", Updates.CurrentText);
        AutoUpdateBox.IsChecked = settings.CheckForUpdates;
        WebsiteButton.Click += (_, _) => Updates.OpenInBrowser("https://cesararaujo.net");
        SourceButton.Click += (_, _) => Updates.OpenInBrowser(Updates.ReleasesPage);
        SupportButton.Click += (_, _) => Updates.OpenInBrowser(AppInfo.SupportUrl);
        ManualButton.Click += (_, _) =>
        {
            if (Manual.Find() is { } pdf) Updates.OpenInBrowser(pdf);
            else ManualText.Text = L.T("The manual isn't installed with this copy: it is in docs/manual on GitHub.");
        };
        CheckNowButton.Click += async (_, _) => await CheckNow();
        CheckNowButton.IsEnabled = main != null;
        ShowUpdateButton.Click += async (_, _) => { if (_update != null && _main != null) await _main.ShowUpdate(_update, this); };

        StationNameBox.Text = settings.StationName;
        LoadTimeZones(settings.TimeZone);
        GenreBox.Text = settings.StationGenre;
        UrlBox.Text = settings.StationUrl;
        CurrencyBox.Text = settings.CurrencySign;
        // Looked for again: a translation file put in the folder since the app started is in the list.
        Localization.Rescan();
        _languages = Localization.Languages.ToList();
        // The one chosen stays chosen even if its file has gone since (it is in English until it is back).
        if (settings.Language is { Length: > 0 } chosen && !_languages.Any(l => l.Code.Equals(chosen, StringComparison.OrdinalIgnoreCase)))
            _languages.Add((chosen, chosen));
        LanguageBox.ItemsSource = _languages.Select(l => l.Code == "" ? L.T(l.Name) : l.Name).ToList();
        LanguageBox.SelectedIndex = Math.Max(0, _languages.FindIndex(l => l.Code.Equals(settings.Language, StringComparison.OrdinalIgnoreCase)));
        LoadStations(settings.Station).Report();
        TranslationsButton.Click += (_, _) => OpenTranslations();
        CurrencyBox.PlaceholderText = PlaylistRow.SystemCurrency;
        SetLogo(settings.LogoPath).Report();
        Closed += (_, _) =>
        {
            _logoLoad++;
            (LogoPreview.Source as IDisposable)?.Dispose();
            LogoPreview.Source = null;
        };

        StationTypeBox.SelectedIndex = settings.StationType == StationType.Web ? 1 : 0;
        StationTypeBox.SelectionChanged += (_, _) => ShowMicPanel();
        var mic = settings.Mic ?? new();
        MicGainBox.Value = (decimal)mic.GainDb;
        DuckBox.Value = (decimal)mic.DuckDb;
        MicToggleRadio.IsChecked = settings.MicToggle;
        MicHoldRadio.IsChecked = !settings.MicToggle;
        FadeDownBox.Value = (decimal)mic.FadeDown;
        FadeUpBox.Value = (decimal)mic.FadeUp;
        ShowMicPanel();

        var signal = settings.TimeSignal ?? new();
        TimeSignalModeBox.SelectedIndex = (int)signal.Mode;
        _signalFile = string.IsNullOrEmpty(signal.File) ? null : signal.File;
        SignalFileRadio.IsChecked = _signalFile != null;
        PipsRadio.IsChecked = _signalFile == null;
        ShowSignalFile();
        ChooseSignalButton.Click += async (_, _) => await ChooseSignalFile();
        FillerGapBox.Value = (decimal)settings.FillerGapSeconds;
        _takesFolder = settings.Takes?.Folder ?? "";
        LatitudeBox.Text = settings.Takes?.Latitude?.ToString(CultureInfo.InvariantCulture) ?? "";
        LongitudeBox.Text = settings.Takes?.Longitude?.ToString(CultureInfo.InvariantCulture) ?? "";
        if (_scope == SettingsScope.Station) ShowTakesFolder();
        ChooseTakesFolderButton.Click += async (_, _) =>
        {
            var folders = await Storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("Folder with the takes") });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            _takesFolder = SharedPaths.ToLibrary(path); // station-wide: as the library keeps paths
            ShowTakesFolder();
        };
        ClearTakesFolderButton.Click += (_, _) => { _takesFolder = ""; ShowTakesFolder(); };
        TemperatureButton.Click += async (_, _) =>
        {
            if (TakesFromUi() is not { HasPlace: true } t) { TemperatureText.Text = L.T("Write the latitude and longitude (e.g. 38.7223 and -9.1393)."); return; }
            TemperatureText.Text = L.T("Reading…");
            try { TemperatureText.Text = L.F("{0:0.0} °C there now.", await TakeService.Fetch(t.Latitude!.Value, t.Longitude!.Value)); }
            catch (Exception ex) { TemperatureText.Text = L.F("Not read: {0}", ex.Message); }
        };
        _hourFolder = signal.HourFolder ?? "";
        HourAtBox.SelectedIndex = (int)signal.HourAt;
        if (_scope == SettingsScope.Station) ShowHourFolder();
        ChooseHourFolderButton.Click += async (_, _) =>
        {
            var folders = await Storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("Folder with the hour announcements") });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            _hourFolder = SharedPaths.ToLibrary(path);
            ShowHourFolder();
        };
        ClearHourFolderButton.Click += (_, _) =>
        {
            _hourFolder = "";
            ShowHourFolder();
        };
        ListenSignalButton.Click += (_, _) => _engine?.PreviewTimeSignal(SignalFromUi());
        ListenSignalButton.IsEnabled = _engine != null;

        var silence = settings.Silence ?? new();
        SilenceBox.IsChecked = silence.Enabled;
        SilenceLevelBox.Value = (decimal)silence.ThresholdDb;
        SilenceSecondsBox.Value = (decimal)silence.Seconds;
        SilencePanel.IsEnabled = silence.Enabled;
        SilenceBox.IsCheckedChanged += (_, _) => SilencePanel.IsEnabled = SilenceBox.IsChecked == true;
        FillBox.IsChecked = settings.FillEnabled;
        _fillFolder = settings.FillFolder ?? "";
        FillLibraryRadio.IsChecked = settings.FillSource == FillSource.Library;
        FillFolderRadio.IsChecked = settings.FillSource == FillSource.Folder;
        FillSongHoursBox.Value = (decimal)settings.FillSongHours;
        FillArtistMinutesBox.Value = settings.FillArtistMinutes;
        ShowFillFolder();
        FillBox.IsCheckedChanged += (_, _) => ShowFillFolder();
        FillLibraryRadio.IsCheckedChanged += (_, _) => ShowFillFolder();
        ChooseFillButton.Click += async (_, _) => await ChooseFillFolder();
        ClearFillButton.Click += (_, _) => { _fillFolder = ""; ShowFillFolder(); };
        LoadFillCategories(settings.FillCategories ?? new()).Report();
        ResumeBox.IsChecked = settings.ResumeOnStart;
        TakeOverBox.IsChecked = settings.TakeOver;
        TakeOverSecondsBox.Value = Math.Clamp(settings.TakeOverSeconds, 5, 300);
        var backup = settings.Backup ?? new();
        BackupBox.IsChecked = backup.Enabled;
        BackupTimeBox.Text = backup.Time;
        BackupKeepBox.Value = Math.Clamp(backup.KeepDays, 1, 365);
        _backupFolder = backup.Folder ?? "";
        ShowBackupFolder();
        ChooseBackupFolderButton.Click += async (_, _) =>
        {
            var folders = await Storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("Folder for the backups") });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            _backupFolder = path;
            ShowBackupFolder();
        };
        DefaultBackupFolderButton.Click += (_, _) => { _backupFolder = ""; ShowBackupFolder(); };
        OpenBackupsButton.Click += (_, _) =>
        {
            string folder = BackupFromUi().FolderOrDefault;
            Directory.CreateDirectory(folder);
            Updates.OpenInBrowser(folder);
        };
        BackupNowButton.IsEnabled = _main != null;
        BackupNowButton.Click += async (_, _) =>
        {
            if (_main == null) return;
            BackupNowButton.IsEnabled = false;
            BackupStatusText.Text = L.T("Making a backup…");
            _settings.Backup = BackupFromUi(); // the folder chosen here
            string? zip = await _main.BackupNow();
            BackupStatusText.Text = zip != null ? L.F("Made: {0}", Path.GetFileName(zip)) : L.T("The backup failed: see the status line and the log.");
            BackupNowButton.IsEnabled = true;
        };
        WatchdogBox.IsChecked = settings.RestartAfterCrash;
        AutostartBox.IsChecked = Autostart.Playout.IsEnabled;
        AutostartBox.IsEnabled = Autostart.Playout.IsSupported;
        if (!Autostart.Playout.IsSupported) ToolTip.SetTip(AutostartBox, L.T("Only in an installed copy of the app"));
        OpenLogsButton.Click += (_, _) =>
        {
            Directory.CreateDirectory(AppLog.Folder);
            Updates.OpenInBrowser(AppLog.Folder);
        };

        var library = settings.Library ?? new();
        LibraryTypeBox.SelectedIndex = library.IsMySql ? 1 : 0;
        LibraryTypeBox.SelectionChanged += (_, _) => ShowLibraryType();
        _libraryFile = library.File;
        DbServerBox.Text = library.Server;
        DbPortBox.Text = library.Port.ToString();
        DbNameBox.Text = library.Database;
        DbUserBox.Text = library.User;
        DbPasswordBox.Text = library.Password;
        foreach (var f in library.Folders) _libraryFolders.Add(f);
        AutoScanBox.IsChecked = library.ScanEveryMinutes > 0;
        AutoScanMinutesBox.Value = library.ScanEveryMinutes > 0 ? library.ScanEveryMinutes : 60;
        AutoScanMinutesBox.IsEnabled = library.ScanEveryMinutes > 0;
        AutoScanBox.IsCheckedChanged += (_, _) => AutoScanMinutesBox.IsEnabled = AutoScanBox.IsChecked == true;
        WatchFoldersBox.IsChecked = library.WatchFolders;
        SkipAutoRamp1Box.IsChecked = library.SkipRamp1OnAutomaticImport;
        LibraryFoldersList.ItemsSource = _libraryFolders;
        LoadPathMap(library.PathMap);
        // The folders of categories (Aertonn Import, Categories…) are in the database and scanned too.
        if (_main?.MusicLibrary.CategoryFolders is { Count: > 0 } categoryFolders)
        {
            CategoryFoldersText.Text = L.F("Also scanned, as the folders of categories (Aertonn Import, Categories…): {0}", string.Join(" · ", categoryFolders));
            CategoryFoldersText.IsVisible = true;
        }
        ShowLibraryType();
        ChooseLibraryFileButton.Click += async (_, _) => await ChooseLibraryFile();
        TestLibraryButton.Click += async (_, _) => await TestLibrary();
        AddLibraryFolderButton.Click += async (_, _) => await AddLibraryFolder();
        CategoriesButton.IsEnabled = _main != null;
        CategoriesButton.Click += async (_, _) =>
        {
            if (_main == null) return;
            await new CategoriesWindow(_main.MusicLibrary, _main.CategoryFolders(folder => { if (!_libraryFolders.Contains(folder)) _libraryFolders.Add(folder); })).ShowDialog(DialogOwner);
        };
        RemoveLibraryFolderButton.Click += (_, _) =>
        {
            foreach (var f in LibraryFoldersList.SelectedItems?.OfType<string>().ToList() ?? []) _libraryFolders.Remove(f);
        };

        LoadLoudness(settings.Loudness ?? new());
        LoadProgramProcessing(settings.ProgramProcessing ?? new());
        LoadProgramPlugins(settings.EnabledProgramPlugins ?? []);
        LoadWeb(settings.WebNowPlaying ?? new());
        LoadRds(settings.Rds ?? new());

        BuildShortcuts(settings.Shortcuts ?? Shortcuts.Defaults());
        DefaultKeysButton.Click += (_, _) =>
        {
            var defaults = Shortcuts.Defaults();
            foreach (var (id, box) in _keyBoxes) box.Gesture = Shortcuts.Parse(defaults.GetValueOrDefault(id));
            ShortcutMessage.Text = "";
        };

        CrossfadeBox.Value = (decimal)settings.Crossfade;
        OtherCrossfadeBox.Value = (decimal)settings.OtherCrossfade;
        AutoCueBox.IsChecked = settings.AutoCue;
        KeepStudioPlaybackBox.IsChecked = settings.KeepPlaybackOnStudioModeSwitch;
        var thresholds = settings.CueThresholds?.Normalize() ?? new();
        DetectIntroBox.IsChecked = thresholds.DetectIntro;
        JinglesKeepFadeTailBox.IsChecked = thresholds.JinglesKeepFadeTail;
        MixThresholdBox.Value = (decimal)thresholds.MixPercent;
        CueOutThresholdBox.Value = (decimal)thresholds.CueOutDbfs;
        ExplicitCueInBox.Value = (decimal)thresholds.ExplicitCueInDbfs;
        ExplicitMixBox.Value = (decimal)thresholds.ExplicitMixDbfs;
        ExplicitCueOutBox.Value = (decimal)thresholds.ExplicitCueOutDbfs;
        void ShowCueThresholdMode()
        {
            ExplicitCueThresholdsPanel.IsVisible = ExplicitCueThresholdsBox.IsChecked == true;
            RelativeCueThresholdsPanel.IsVisible = !ExplicitCueThresholdsPanel.IsVisible;
        }
        ExplicitCueThresholdsBox.IsChecked = thresholds.UseExplicitDbfs;
        ExplicitCueThresholdsBox.IsCheckedChanged += (_, _) => ShowCueThresholdMode();
        ShowCueThresholdMode();
        _colors = new PlaylistColors
        {
            AdBreak = settings.PlaylistColors?.AdBreak, Jingle = settings.PlaylistColors?.Jingle, Programme = settings.PlaylistColors?.Programme,
            Stream = settings.PlaylistColors?.Stream, Music = settings.PlaylistColors?.Music, OnAir = settings.PlaylistColors?.OnAir,
            OnAirByType = settings.PlaylistColors?.OnAirByType is { } colors ? new(colors) : new(),
            ByType = settings.PlaylistColors?.ByType is { } rowColors ? new(rowColors) : new(),
        };
        ConfigureAppearance();
        NextMinutesBox.Value = Math.Clamp(settings.PlaylistNextMinutes, 0, 60);
        ImportPlaylistDropsBox.IsChecked = settings.ImportPlaylistDrops;
        KeepPlayedOnClearBox.IsChecked = settings.KeepPlayedOnClear;
        PlayedRetentionBox.SelectedIndex = settings.RetainedPlayedTracks switch { null => 0, < 0 => 2, _ => 1 };
        RetainedPlayedBox.Value = Math.Clamp(settings.RetainedPlayedTracks ?? 10, 0, 9999);
        RetainedPlayedBox.IsVisible = PlayedRetentionBox.SelectedIndex == 1;
        PlayedRetentionBox.SelectionChanged += (_, _) => RetainedPlayedBox.IsVisible = PlayedRetentionBox.SelectedIndex == 1;
        PlanDaysBox.Value = Math.Clamp(settings.PlanDaysAhead, 0, 14);
        ShowAlerts(settings.Alerts ?? new());
        BuildGpio(settings.Gpio ?? new());
        LoadScreen(settings.Screen ?? new());
        AudioBufferBox.Minimum = PlayoutEngine.MinAudioBufferMs;
        AudioBufferBox.Maximum = PlayoutEngine.MaxAudioBufferMs;
        AudioBufferBox.Value = settings.AudioBufferMs;
        SetupAudioDevices(settings, mic);
        DeckModeBox.IsChecked = settings.DeckMode;
        void ShowDeckOutputs()
        {
            DeckOutputPanel.IsVisible = DeckModeBox.IsChecked == true;
            SoloOutputPanel.IsVisible = !DeckOutputPanel.IsVisible;
            WaveformZoomPanel.IsEnabled = ReduceWaveformMotionBox.IsChecked != true;
            BlendWaveformsBox.IsEnabled = !DeckOutputPanel.IsVisible && WaveformZoomPanel.IsEnabled;
        }
        DeckModeBox.IsCheckedChanged += (_, _) => ShowDeckOutputs();
        ReduceWaveformMotionBox.IsCheckedChanged += (_, _) => ShowDeckOutputs();
        ShowDeckOutputs();

        ServerTypeBox.SelectedIndex = settings.Shoutcast ? 1 : 0;
        HostBox.Text = settings.StreamHost;
        PortBox.Text = settings.StreamPort.ToString();
        MountBox.Text = settings.StreamMount;
        PasswordBox.Text = settings.StreamPassword;
        FormatBox.SelectedIndex = settings.StreamFormat;
        BitrateBox.SelectedIndex = settings.StreamBitrateIndex;
        MountPanel.IsEnabled = !settings.Shoutcast;
        _streamFallback = settings.StreamFallback ?? "";
        StreamFallbackSecondsBox.Value = (decimal)Math.Clamp(settings.StreamFallbackSeconds, 2, 600);
        ShowStreamFallback();
        StreamFallbackButton.Click += async (_, _) => await ChooseStreamFallback();
        StreamFallbackClearButton.Click += (_, _) => { _streamFallback = ""; ShowStreamFallback(); };
        ServerTypeBox.SelectionChanged += (_, _) => MountPanel.IsEnabled = ServerTypeBox.SelectedIndex == 0;
        var listeners = settings.Listeners ?? new();
        ListenersBox.IsChecked = listeners.Enabled;
        ListenersServerBox.Text = listeners.Server;
        ListenersMountsBox.Text = listeners.Mounts;
        ListenersPanel.IsEnabled = listeners.Enabled;
        ListenersBox.IsCheckedChanged += (_, _) => ListenersPanel.IsEnabled = ListenersBox.IsChecked == true;

        RemoteBox.IsChecked = settings.Remote.Enabled;
        StreamDeckBox.IsVisible = OperatingSystem.IsWindows();
        StreamDeckBox.IsChecked = settings.StreamDeckEnabled;
        RemotePortBox.Value = settings.Remote.Port;
        RemotePasswordBox.Text = settings.Remote.Password;
        void ShowRemote()
        {
            RemotePanel.IsEnabled = RemoteBox.IsChecked == true;
            int port = (int)(RemotePortBox.Value ?? 8090);
            RemoteAddressText.Text = _main?.SingleOperator == true ? $"http://127.0.0.1:{port}" : string.Join("\n", RemoteServer.Addresses(port));
        }
        RemoteBox.IsCheckedChanged += (_, _) => ShowRemote();
        RemotePortBox.ValueChanged += (_, _) => ShowRemote();
        ShowRemote();
        _voiceFolder = settings.VoiceTrackFolder;
        VoiceFolderText.Text = _voiceFolder.Length > 0 ? _voiceFolder : L.T("Not chosen yet");
        ChooseVoiceFolderButton.Click += async (_, _) =>
        {
            var picked = await Storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("Voice tracks") });
            if (picked.FirstOrDefault()?.TryGetLocalPath() is not { } folder) return;
            _voiceFolder = folder;
            VoiceFolderText.Text = folder;
        };
        ChooseLogoButton.Click += async (_, _) => await ChooseLogo();
        RemoveLogoButton.Click += async (_, _) => await SetLogo(null);
        CancelButton.Click += (_, _) => Finish(false);
        SaveButton.Click += (_, _) => Save();
        ApplyScope();
    }

    // ───────────────────────── Updates ─────────────────────────

    async Task CheckNow()
    {
        CheckNowButton.IsEnabled = false;
        UpdateResultText.Text = L.T("Checking…");
        ShowUpdateButton.IsVisible = false;
        try
        {
            _update = await _main!.CheckForUpdate(quiet: false);
            UpdateResultText.Text = _update != null ? L.F("Version {0} is available.", _update.Version)
                : Updates.IsDevBuild ? L.T("Built from source: no version to compare. The latest release is on GitHub.")
                : L.T("You have the latest version.");
            ShowUpdateButton.IsVisible = _update != null;
        }
        catch (Exception ex)
        {
            UpdateResultText.Text = L.F("Could not check: {0}", ex.Message);
        }
        finally
        {
            CheckNowButton.IsEnabled = true;
        }
    }

    // ───────────────────────── Shortcuts ─────────────────────────

    /// <summary>One row per action, with cart shortcuts divided between two columns.</summary>
    void BuildShortcuts(Dictionary<string, string> keys)
    {
        int configured = _settings.Cartwalls.Select(wall => wall.Carts.Count).DefaultIfEmpty(AppSettings.CartCount).Max();
        var allCarts = Enumerable.Range(0, AppSettings.MaxCartCount).Select(Shortcuts.Cart).ToList();
        int saved = allCarts.FindLastIndex(id => !string.IsNullOrEmpty(keys.GetValueOrDefault(id))) + 1;
        int shown = Math.Max(configured, saved);
        foreach (var (id, name) in Shortcuts.Actions)
        {
            int cart = allCarts.IndexOf(id);
            if (cart >= shown) continue;
            var box = new ShortcutBox { Gesture = Shortcuts.Parse(keys.GetValueOrDefault(id)) };
            box.Assigning = g => Assign(id, g);
            _keyBoxes[id] = box;

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions(cart < 0 ? "110,*" : "56,*") };
            row.Children.Add(new TextBlock { Text = name, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            Grid.SetColumn(box, 1);
            row.Children.Add(box);
            (cart < 0 ? PlayerKeys : cart < (shown + 1) / 2 ? CartKeysA : CartKeysB).Children.Add(row);
        }
    }

    /// <summary>Refuses keys the app already uses; a key used by another action moves here.</summary>
    bool Assign(string id, KeyGesture? g)
    {
        ShortcutMessage.Text = "";
        if (g == null) return true;
        var command = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        if (Shortcuts.Reserved(g, command) is { } use)
        {
            ShortcutMessage.Text = L.F("{0} is already used for {1}.", Shortcuts.Display(g), use);
            return false;
        }
        foreach (var (other, box) in _keyBoxes)
        {
            if (other == id || !g.Equals(box.Gesture)) continue;
            box.Gesture = null;
            ShortcutMessage.Text = L.F("{0} was moved from {1} to {2}.", Shortcuts.Display(g), Shortcuts.Name(other), Shortcuts.Name(id));
        }
        return true;
    }

    void ShowMicPanel()
    {
        bool web = StationTypeBox.SelectedIndex == 1;
        MicPanel.IsEnabled = web;
        MicFmNote.IsVisible = !web;
    }

    // ───────────────────────── Library ─────────────────────────

    void ShowLibraryType()
    {
        bool mySql = LibraryTypeBox.SelectedIndex == 1;
        SqlitePanel.IsVisible = !mySql;
        MySqlPanel.IsVisible = mySql;
        LibraryFileText.Text = string.IsNullOrWhiteSpace(_libraryFile) ? L.F("{0} (default)", LibraryDb.DefaultFile) : _libraryFile;
        LibraryTestText.Text = "";
    }

    LibrarySettings LibraryFromUi() => new()
    {
        Provider = LibraryTypeBox.SelectedIndex == 1 ? "mysql" : "sqlite",
        File = _libraryFile,
        Server = DbServerBox.Text?.Trim() is { Length: > 0 } server ? server : "localhost",
        Port = int.TryParse(DbPortBox.Text, out int port) && port > 0 ? port : 3306,
        Database = DbNameBox.Text?.Trim() ?? "",
        User = DbUserBox.Text?.Trim() ?? "",
        Password = DbPasswordBox.Text ?? "",
        Folders = _libraryFolders.ToList(),
        ScanEveryMinutes = AutoScanBox.IsChecked == true ? (int)(AutoScanMinutesBox.Value ?? 60) : 0,
        WatchFolders = WatchFoldersBox.IsChecked == true,
        SkipRamp1OnAutomaticImport = SkipAutoRamp1Box.IsChecked == true,
        FolderCategories = new(_settings.Library?.FolderCategories ?? new()), // set from the Folders tab
        PathMap = PathMapFromUi(),
    };

    async Task TestLibrary()
    {
        var library = LibraryFromUi();
        TestLibraryButton.IsEnabled = false;
        LibraryTestText.Text = L.T("Connecting…");
        try
        {
            var stats = await Task.Run(() => LibraryDb.Open(library).Stats());
            LibraryTestText.Text = L.F("Works: {0:N0} songs in {1}", stats.Tracks, library.Describe());
        }
        catch (Exception ex)
        {
            LibraryTestText.Text = L.F("Failed: {0}", DbErrors.Explain(ex, library));
        }
        finally
        {
            TestLibraryButton.IsEnabled = true;
        }
    }

    async Task ChooseLibraryFile()
    {
        var file = await Storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("Library database file (an existing one, or a new one)"),
            SuggestedFileName = "library.db",
            DefaultExtension = "db",
            ShowOverwritePrompt = false,
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        _libraryFile = path;
        ShowLibraryType();
    }

    async Task AddLibraryFolder()
    {
        var folders = await Storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = L.T("Add a music folder to the library"),
            AllowMultiple = true,
        });
        foreach (var f in folders)
            if (f.TryGetLocalPath() is { } path && !_libraryFolders.Contains(path)) _libraryFolders.Add(path);
    }

    // ───────────────────────── RDS ─────────────────────────

    static readonly int[] BaudRates = [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200];
    string _rdsFile = "";

    void LoadRds(RdsSettings rds)
    {
        RdsBox.IsChecked = rds.Enabled;
        RdsPsBox.Text = rds.Ps;
        RdsTemplateBox.Text = rds.Template;
        RdsDefaultBox.Text = rds.DefaultText;
        RdsJinglesBox.IsChecked = rds.DefaultForJingles;
        RdsProtocolBox.SelectedIndex = (int)rds.Protocol;
        RdsConnectionBox.SelectedIndex = (int)rds.Connection;
        RdsHostBox.Text = rds.Host;
        RdsPortBox.Text = rds.Port > 0 ? rds.Port.ToString() : "";
        var ports = SerialPortNames();
        if (rds.SerialPort.Length > 0 && !ports.Contains(rds.SerialPort)) ports.Insert(0, rds.SerialPort); // unplugged now
        RdsSerialBox.ItemsSource = ports;
        RdsSerialBox.SelectedItem = rds.SerialPort.Length > 0 ? rds.SerialPort : ports.FirstOrDefault();
        RdsBaudBox.ItemsSource = BaudRates;
        RdsBaudBox.SelectedItem = BaudRates.Contains(rds.BaudRate) ? rds.BaudRate : 9600;
        _rdsFile = rds.FilePath;
        RdsPsCommandBox.Text = rds.PsCommand;
        RdsRtCommandBox.Text = rds.RtCommand;
        RdsCharsetBox.SelectedIndex = (int)rds.Charset;
        RdsRtPlusBox.IsChecked = rds.RtPlus;
        RdsRtPlusGroupBox.ItemsSource = RdsText.RtPlusGroups.Select(g => $"{g}A").ToList();
        RdsRtPlusGroupBox.SelectedIndex = Math.Max(0, Array.IndexOf(RdsText.RtPlusGroups, rds.RtPlusGroup) is var at and >= 0 ? at : Array.IndexOf(RdsText.RtPlusGroups, 11));
        RdsRtPlusCommandBox.Text = rds.RtPlusCommand;
        RdsRtPlusBox.IsCheckedChanged += (_, _) => ShowRds();
        RdsSiteBox.Value = rds.SiteAddress;
        RdsEncoderBox.Value = rds.EncoderAddress;
        RdsResendBox.Value = rds.ResendSeconds;
        ShowRds();
        RdsBox.IsCheckedChanged += (_, _) => ShowRds();
        RdsProtocolBox.SelectionChanged += (_, _) => ShowRds();
        RdsConnectionBox.SelectionChanged += (_, _) => ShowRds();
        ChooseRdsFileButton.Click += async (_, _) => await ChooseRdsFile();
        RdsTestButton.Click += async (_, _) => await TestRds();
    }

    static List<string> SerialPortNames()
    {
        try { return System.IO.Ports.SerialPort.GetPortNames().Order().ToList(); }
        catch { return new(); }
    }

    void ShowRds()
    {
        RdsPanel.IsEnabled = RdsBox.IsChecked == true;
        var protocol = (RdsProtocol)Math.Max(0, RdsProtocolBox.SelectedIndex);
        var connection = (RdsConnection)Math.Max(0, RdsConnectionBox.SelectedIndex);
        bool file = protocol == RdsProtocol.TextFile;
        RdsConnectionPanel.IsVisible = !file;
        RdsNetworkPanel.IsVisible = !file && connection != RdsConnection.Serial;
        RdsSerialPanel.IsVisible = !file && connection == RdsConnection.Serial;
        RdsFilePanel.IsVisible = file;
        RdsAsciiPanel.IsVisible = protocol == RdsProtocol.Ascii;
        RdsRtPlusPanel.IsVisible = protocol is RdsProtocol.Ascii or RdsProtocol.Uecp;
        RdsRtPlusCommandBox.IsVisible = RdsRtPlusAsciiNote.IsVisible = protocol == RdsProtocol.Ascii;
        RdsRtPlusGroupPanel.IsVisible = RdsRtPlusUecpNote.IsVisible = protocol == RdsProtocol.Uecp;
        RdsRtPlusCommandBox.IsEnabled = RdsRtPlusGroupPanel.IsEnabled = RdsRtPlusBox.IsChecked == true;
        RdsUecpPanel.IsVisible = protocol == RdsProtocol.Uecp;
        RdsFileText.Text = _rdsFile.Length > 0 ? _rdsFile : L.T("No file chosen");
        ToolTip.SetTip(RdsFileText, _rdsFile.Length > 0 ? _rdsFile : null);
    }

    RdsSettings RdsFromUi() => new()
    {
        Enabled = RdsBox.IsChecked == true,
        Ps = RdsPsBox.Text ?? "",
        Template = RdsTemplateBox.Text?.Trim() is { Length: > 0 } template ? template : "{artist} - {title}",
        DefaultText = RdsDefaultBox.Text?.Trim() ?? "",
        DefaultForJingles = RdsJinglesBox.IsChecked == true,
        Protocol = (RdsProtocol)Math.Max(0, RdsProtocolBox.SelectedIndex),
        Connection = (RdsConnection)Math.Max(0, RdsConnectionBox.SelectedIndex),
        Host = RdsHostBox.Text?.Trim() ?? "",
        Port = int.TryParse(RdsPortBox.Text, out int port) && port is > 0 and < 65536 ? port : 0,
        SerialPort = RdsSerialBox.SelectedItem as string ?? "",
        BaudRate = RdsBaudBox.SelectedItem is int baud ? baud : 9600,
        FilePath = _rdsFile,
        PsCommand = RdsPsCommandBox.Text ?? "",
        RtCommand = RdsRtCommandBox.Text ?? "",
        RtPlus = RdsRtPlusBox.IsChecked == true,
        RtPlusGroup = RdsText.RtPlusGroups[Math.Clamp(RdsRtPlusGroupBox.SelectedIndex, 0, RdsText.RtPlusGroups.Length - 1)],
        RtPlusCommand = RdsRtPlusCommandBox.Text?.Trim() is { Length: > 0 } rtPlus ? rtPlus : new RdsSettings().RtPlusCommand,
        Charset = (RdsCharset)Math.Max(0, RdsCharsetBox.SelectedIndex),
        SiteAddress = (int)(RdsSiteBox.Value ?? 0),
        EncoderAddress = (int)(RdsEncoderBox.Value ?? 0),
        ResendSeconds = (int)(RdsResendBox.Value ?? 60),
    };

    async Task ChooseRdsFile()
    {
        var file = await Storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("File to write the radio text to"),
            SuggestedFileName = "nowplaying.txt",
            DefaultExtension = "txt",
            ShowOverwritePrompt = false,
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        _rdsFile = path;
        ShowRds();
    }

    /// <summary>Sends the PS and radio text for what is on air now, with the settings on screen.</summary>
    async Task TestRds()
    {
        var rds = RdsFromUi();
        string station = StationNameBox.Text?.Trim() is { Length: > 0 } name ? name : AppInfo.Name;
        var status = _engine?.GetStatus();
        var onAir = status is { State: not PlayerState.Stopped } st ? st.Current : null;
        var (ps, rt) = RdsText.Compose(rds, onAir, station);
        RdsTestButton.IsEnabled = false;
        RdsTestText.Text = L.T("Sending…");
        using var output = new RdsOutput(rds, station);
        output.Update(onAir);
        string? error = await output.SendNowAsync();
        RdsTestText.Text = error == null ? L.F("Sent: PS \"{0}\", RT \"{1}\"", ps, rt) : L.F("Failed: {0}", error);
        RdsTestButton.IsEnabled = true;
    }

    // ───────────────────────── Loudness ─────────────────────────

    void LoadLoudness(LoudnessSettings loudness)
    {
        LoudnessBox.IsChecked = loudness.Enabled;
        LoudnessTargetBox.Value = (decimal)loudness.TargetLufs;
        LoudnessBoostBox.Value = (decimal)loudness.MaxBoostDb;
        LoudnessPanel.IsEnabled = loudness.Enabled;
        LoudnessBox.IsCheckedChanged += (_, _) => LoudnessPanel.IsEnabled = LoudnessBox.IsChecked == true;
    }

    LoudnessSettings LoudnessFromUi() => new(LoudnessBox.IsChecked == true,
        (double)(LoudnessTargetBox.Value ?? -16), (double)(LoudnessBoostBox.Value ?? 6));

    void LoadProgramProcessing(ProgramProcessingSettings settings)
    {
        settings = settings.Normalize();
        ProgramProcessingBox.IsChecked = settings.Enabled;
        ProgramAgcBox.IsChecked = settings.AutomaticGain;
        ProgramAgcPreset.SelectedIndex = (int)settings.GainPreset;
        ProgramCompressorBox.IsChecked = settings.Compressor;
        ProgramCompPreset.SelectedIndex = (int)settings.CompressorPreset;
        ProgramLimiterBox.IsChecked = settings.Limiter;
        ProgramEqBox.IsChecked = settings.Equalizer;
        ProgramBassBox.Value = (decimal)settings.BassDb;
        ProgramMidBox.Value = (decimal)settings.MidDb;
        ProgramTrebleBox.Value = (decimal)settings.TrebleDb;
        void UpdateEnabled()
        {
            ProgramProcessorOptions.IsEnabled = ProgramProcessingBox.IsChecked == true;
            ProgramAgcPreset.IsEnabled = ProgramAgcBox.IsChecked == true;
            ProgramCompPreset.IsEnabled = ProgramCompressorBox.IsChecked == true;
            ProgramEqBands.IsEnabled = ProgramEqBox.IsChecked == true;
        }
        foreach (var box in new[] { ProgramProcessingBox, ProgramAgcBox, ProgramCompressorBox, ProgramEqBox })
            box.IsCheckedChanged += (_, _) => UpdateEnabled();
        UpdateEnabled();
    }

    ProgramProcessingSettings ProgramProcessingFromUi() => new ProgramProcessingSettings
    {
        Enabled = ProgramProcessingBox.IsChecked == true,
        AutomaticGain = ProgramAgcBox.IsChecked == true,
        GainPreset = (DynamicsPreset)ProgramAgcPreset.SelectedIndex,
        Compressor = ProgramCompressorBox.IsChecked == true,
        CompressorPreset = (DynamicsPreset)ProgramCompPreset.SelectedIndex,
        Limiter = ProgramLimiterBox.IsChecked == true,
        Equalizer = ProgramEqBox.IsChecked == true,
        BassDb = (double)(ProgramBassBox.Value ?? 0),
        MidDb = (double)(ProgramMidBox.Value ?? 0),
        TrebleDb = (double)(ProgramTrebleBox.Value ?? 0),
    }.Normalize();

    void LoadProgramPlugins(IReadOnlyCollection<string> enabled)
    {
        ProgramPluginPanel.IsVisible = OperatingSystem.IsWindows() &&
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64;
        if (!ProgramPluginPanel.IsVisible || _scope != SettingsScope.Computer) return;
        string folder = AppSettings.ProgramPluginFolder;
        ProgramPluginPath.Text = folder;
        Opened += async (_, _) =>
        {
            try
            {
                var (available, installed) = await Task.Run(() =>
                    (ProgramPlugins.Available(folder), File.Exists(Path.Combine(folder, ProgramPlugins.HostFile))));
                ProgramPluginStatus.Text = installed ? "" : L.T("The x64 bass_vst.dll host is missing.");
                foreach (string file in available.Union(enabled, StringComparer.OrdinalIgnoreCase))
                    ProgramPluginChoices.Children.Add(new CheckBox
                    {
                        Content = file, IsChecked = enabled.Contains(file, StringComparer.OrdinalIgnoreCase),
                        Tag = file,
                    });
            }
            catch (Exception ex) { ProgramPluginStatus.Text = ex.Message; }
        };
    }

    void ShowFillFolder()
    {
        FillPanel.IsEnabled = FillBox.IsChecked == true;
        FillLibraryPanel.IsEnabled = FillLibraryRadio.IsChecked == true;
        FillFolderText.Text = _fillFolder.Length > 0 ? _fillFolder
            : FillLibraryRadio.IsChecked == true ? L.T("None (optional: used while the library can't be reached)") : L.T("No folder chosen");
        ToolTip.SetTip(FillFolderText, _fillFolder.Length > 0 ? _fillFolder : null);
        ClearFillButton.IsEnabled = _fillFolder.Length > 0;
    }

    readonly Dictionary<long, CheckBox> _fillCategoryBoxes = new();
    List<long> _fillCategoriesUnknown = new(); // chosen, but the library can't be read now: kept as they are

    /// <summary>A tick box per library category (read in the background).</summary>
    async Task LoadFillCategories(List<long> chosen)
    {
        _fillCategoriesUnknown = chosen.ToList();
        if (Db is not { } db)
        {
            FillCategoriesNote.Text = L.T("The library isn't open, so its categories can't be shown. ") +
                (chosen.Count > 0 ? L.T("The categories chosen before are kept.") : L.T("None chosen: every music category."));
            return;
        }
        try
        {
            var categories = await Task.Run(db.Categories);
            foreach (var (c, depth) in CategoryTree.Flatten(categories))
            {
                // A category takes in the ones under it: shown indented beneath it.
                var box = new CheckBox { Content = c.Name, IsChecked = chosen.Contains(c.Id), Margin = new Avalonia.Thickness(18 * depth, 0, 0, 0) };
                ToolTip.SetTip(box, c.Kind == "music" ? null : L.F("A {0} category", L.T(c.Kind)));
                _fillCategoryBoxes[c.Id] = box;
                FillCategoriesPanel.Children.Add(box);
            }
            _fillCategoriesUnknown.Clear();
        }
        catch (Exception ex)
        {
            FillCategoriesNote.Text = L.F("The library's categories can't be read: {0}", ex.Message);
        }
    }

    List<long> FillCategoriesFromUi() =>
        _fillCategoryBoxes.Count == 0 ? _fillCategoriesUnknown
        : _fillCategoryBoxes.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();

    async Task ChooseFillFolder()
    {
        var start = SharedPaths.DirectoryExists(_fillFolder) ? SharedPaths.ToLocal(_fillFolder) : _settings.MusicFolder;
        var folders = await Storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = L.T("Choose the music to play when the playlist runs out"),
            SuggestedStartLocation = Directory.Exists(start) ? await Storage.TryGetFolderFromPathAsync(start) : null,
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        _fillFolder = SharedPaths.ToLibrary(path);
        ShowFillFolder();
    }

    void ShowSignalFile()
    {
        SignalFileText.Text = _signalFile != null ? Path.GetFileName(_signalFile) : L.T("No file chosen");
        ToolTip.SetTip(SignalFileText, _signalFile);
    }

    // ───────────────────────── Alerts ─────────────────────────

    void ShowAlerts(AlertSettings a)
    {
        AlertsBox.IsChecked = a.Enabled;
        AlertsPanel.IsEnabled = a.Enabled;
        AlertsBox.IsCheckedChanged += (_, _) => AlertsPanel.IsEnabled = AlertsBox.IsChecked == true;
        AlertSilenceBox.IsChecked = a.Silence;
        AlertStreamBox.IsChecked = a.Stream;
        AlertEngineBox.IsChecked = a.Engine;
        AlertRestartBox.IsChecked = a.Restart;
        AlertDatabaseBox.IsChecked = a.Database;
        AlertDiskBox.IsChecked = a.Disk;
        AlertDiskGbBox.Value = (decimal)a.DiskGb;
        AlertClockBox.IsChecked = a.Clock;
        AlertClockSecondsBox.Value = (decimal)a.ClockSeconds;
        AlertTimeServerBox.Text = a.TimeServer;
        AlertBackupBox.IsChecked = a.Backup;
        AlertTomorrowBox.IsChecked = a.Tomorrow;
        AlertShowBox.IsChecked = a.Show;
        AlertDownloadBox.IsChecked = a.Download;
        AlertTomorrowHourBox.Value = Math.Clamp(a.TomorrowHour, 0, 23);
        TelegramTokenBox.Text = a.TelegramToken;
        TelegramChatBox.Text = a.TelegramChat;
        SmtpServerBox.Text = a.SmtpServer;
        SmtpPortBox.Text = a.SmtpPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        SmtpSslBox.IsChecked = a.SmtpSsl;
        SmtpUserBox.Text = a.SmtpUser;
        SmtpPasswordBox.Text = a.SmtpPassword;
        MailFromBox.Text = a.MailFrom;
        MailToBox.Text = a.MailTo;
        WebhookBox.Text = a.WebhookUrl;
        TestAlertButton.Click += async (_, _) =>
        {
            var test = AlertsFromUi();
            if (!test.HasChannel)
            {
                TestAlertText.Text = L.T("Fill in Telegram, email or a web address first.");
                return;
            }
            TestAlertButton.IsEnabled = false;
            TestAlertText.Text = L.T("Sending…");
            string station = string.IsNullOrWhiteSpace(StationNameBox.Text) ? AppInfo.Name : StationNameBox.Text.Trim();
            string problems = await AlertSender.SendAsync(test, station, "test", true, L.T("Test alert: alerts reach you"));
            TestAlertText.Text = problems.Length == 0 ? L.T("Sent: check that it arrived.") : L.F("Not sent: {0}", problems);
            TestAlertButton.IsEnabled = true;
        };
    }

    AlertSettings AlertsFromUi() => new()
    {
        Enabled = AlertsBox.IsChecked == true,
        Silence = AlertSilenceBox.IsChecked == true,
        Stream = AlertStreamBox.IsChecked == true,
        Engine = AlertEngineBox.IsChecked == true,
        Restart = AlertRestartBox.IsChecked == true,
        Database = AlertDatabaseBox.IsChecked == true,
        Disk = AlertDiskBox.IsChecked == true,
        DiskGb = (double)(AlertDiskGbBox.Value ?? 2),
        Clock = AlertClockBox.IsChecked == true,
        ClockSeconds = (double)(AlertClockSecondsBox.Value ?? 2),
        TimeServer = AlertTimeServerBox.Text?.Trim() is { Length: > 0 } server ? server : "pool.ntp.org",
        Backup = AlertBackupBox.IsChecked == true,
        Tomorrow = AlertTomorrowBox.IsChecked == true,
        Show = AlertShowBox.IsChecked == true,
        Download = AlertDownloadBox.IsChecked == true,
        TomorrowHour = (int)(AlertTomorrowHourBox.Value ?? 18),
        TelegramToken = TelegramTokenBox.Text?.Trim() ?? "",
        TelegramChat = TelegramChatBox.Text?.Trim() ?? "",
        SmtpServer = SmtpServerBox.Text?.Trim() ?? "",
        SmtpPort = int.TryParse(SmtpPortBox.Text, out int port) && port > 0 ? port : 587,
        SmtpSsl = SmtpSslBox.IsChecked == true,
        SmtpUser = SmtpUserBox.Text?.Trim() ?? "",
        SmtpPassword = SmtpPasswordBox.Text ?? "",
        MailFrom = MailFromBox.Text?.Trim() ?? "",
        MailTo = MailToBox.Text?.Trim() ?? "",
        WebhookUrl = WebhookBox.Text?.Trim() ?? "",
    };

    // ───────────────────────── Colours ─────────────────────────

    PlaylistColors _colors = new();

    /// <summary>Dark tints that keep the playlist's text readable.</summary>
    static readonly string[] Tints =
        ["#16271F", "#1E2A12", "#132A2D", "#18213A", "#1D1A3A", "#261C33", "#2A1B2A", "#2D1A1A", "#2E2414", "#211619", "#1A1D24", "#00000000"];

    /// <summary>A row for each type of playlist item: its colour, presets, a hex box and Default.</summary>
    void BuildColourRows()
    {
        ColourRows.Children.Clear();
        Action? refreshNormal = null, refreshOnAir = null;
        foreach (var kind in PlaylistLook.Kinds)
            AddRow(ColourRows, L.T(kind.Label), () => kind.Get(_colors), () => kind.Default, value =>
            {
                kind.Set(_colors, value);
                refreshNormal?.Invoke();
                refreshOnAir?.Invoke();
            });

        // Rebuilding after an import keeps the selected type.
        _showThemeType = ShowType;
        ShowType();

        void ShowType()
        {
            OnAirColourRows.Children.Clear();
            if ((uint)ColourTypeBox.SelectedIndex >= (uint)_themeTypes.Length) return;
            var type = _themeTypes[ColourTypeBox.SelectedIndex];
            refreshNormal = AddRow(OnAirColourRows, L.T("Playlist background"), () => _colors.ByType.GetValueOrDefault(type),
                () => PlaylistLook.DefaultRow(_colors, type), value => SetTypeColor(_colors.ByType, type, value),
                factory: PlaylistLook.DefaultRow(new PlaylistColors(), type));
            refreshOnAir = AddRow(OnAirColourRows, L.T("On-air background"), () => _colors.OnAirByType.GetValueOrDefault(type),
                () => _colors.OnAir ?? PlaylistLook.DefaultOnAir, value => SetTypeColor(_colors.OnAirByType, type, value),
                factory: PlaylistLook.DefaultOnAir);
        }

        static void SetTypeColor(Dictionary<TrackKind, string> colors, TrackKind type, string? value)
        {
            if (value == null) colors.Remove(type);
            else colors[type] = value;
        }

        Action AddRow(Panel host, string labelText, Func<string?> get, Func<string> fallback, Action<string?> set, string? factory = null)
        {
            var editor = new ColorEditor(labelText, fallback, factory);
            editor.Changed += set;
            var presets = new WrapPanel { ItemSpacing = 4, LineSpacing = 4 };
            foreach (var tint in Tints)
            {
                var b = new Button { Width = 22, Height = 22, Padding = new Thickness(0), Background = new SolidColorBrush(Color.Parse(tint)),
                    BorderBrush = Brushes.DimGray, BorderThickness = new Thickness(1) };
                ToolTip.SetTip(b, tint == "#00000000" ? L.T("None") : tint);
                b.Click += (_, _) => editor.Commit(tint);
                presets.Children.Add(b);
            }
            editor.Children.Add(presets);
            host.Children.Add(editor);
            editor.Show(get());
            return () => editor.Show(get());
        }
    }

    readonly List<(ColorEditor Editor, Action<ScreenSettings, string> Set)> _waveformEditors = [];

    void BuildWaveformColors(ScreenSettings screen)
    {
        _waveformEditors.Clear();
        WaveformColorRows.Children.Clear();
        var (played, unplayed) = screen.WaveformColors(overview: false);
        var (overviewPlayed, overviewUnplayed) = screen.WaveformColors(overview: true);
        AddPair(L.T("Player waveform colors"), played, unplayed, overview: false,
            (s, v) => s.WaveformPlayedColor = v, (s, v) => s.WaveformUnplayedColor = v);
        AddPair(L.T("Player overview colors"), overviewPlayed, overviewUnplayed, overview: true,
            (s, v) => s.WaveformOverviewPlayedColor = v, (s, v) => s.WaveformOverviewUnplayedColor = v);
        var segue = Group(L.T("Segue waveform colors"));
        Add(segue, L.T("Outgoing track color"), screen.WaveformSegueOutgoingColor, WaveformAppearance.Outgoing,
            (s, v) => s.WaveformSegueOutgoingColor = v);
        Add(segue, L.T("Incoming track color"), screen.WaveformSegueIncomingColor, WaveformAppearance.Incoming,
            (s, v) => s.WaveformSegueIncomingColor = v);

        void AddPair(string title, string playedColor, string unplayedColor, bool overview,
            Action<ScreenSettings, string> setPlayed, Action<ScreenSettings, string> setUnplayed)
        {
            var group = Group(title);
            Add(group, L.T("Played waveform color"), playedColor,
                overview ? WaveformAppearance.OverviewPlayed : WaveformAppearance.Played, setPlayed);
            Add(group, L.T("Unplayed waveform color"), unplayedColor,
                overview ? WaveformAppearance.OverviewUnplayed : WaveformAppearance.Unplayed, setUnplayed);
        }

        WrapPanel Group(string title)
        {
            var heading = new TextBlock { Text = title };
            heading.Classes.Add("label");
            var panel = new WrapPanel { ItemSpacing = 16, LineSpacing = 6 };
            WaveformColorRows.Children.Add(new StackPanel { Spacing = 4, Children = { heading, panel } });
            return panel;
        }

        void Add(Panel panel, string label, string value, string factory, Action<ScreenSettings, string> set)
        {
            var editor = new ColorEditor(label, () => factory);
            editor.Show(value);
            _waveformEditors.Add((editor, set));
            panel.Children.Add(editor);
        }
    }

    ScreenSettings WithWaveformColors(ScreenSettings screen)
    {
        foreach (var (editor, set) in _waveformEditors) set(screen, editor.Value ?? "");
        return screen;
    }

    string _backupFolder = "";

    BackupSettings BackupFromUi() => new()
    {
        Enabled = BackupBox.IsChecked == true,
        Time = ScheduleTimes.Parse(BackupTimeBox.Text) is { EveryHour: false } t ? t.Time.ToString(@"hh\:mm") : "04:00",
        KeepDays = (int)(BackupKeepBox.Value ?? 14),
        Folder = _backupFolder,
    };

    void ShowBackupFolder()
    {
        BackupFolderText.Text = _backupFolder.Length > 0 ? _backupFolder : L.F("{0} (default)", Backups.DefaultFolder);
        DefaultBackupFolderButton.IsEnabled = _backupFolder.Length > 0;
        if (_main?.LastBackup is { } last) BackupStatusText.Text = L.F("Last: {0:yyyy-MM-dd HH:mm}", last.LastWriteTime);
    }

    List<(string Code, string Name)> _languages = new();

    /// <summary>The settings folder's translations folder, with a README on how to make a translation file.</summary>
    static void OpenTranslations()
    {
        string folder = Localization.Folders[^1];
        try
        {
            Directory.CreateDirectory(folder);
            string readme = Path.Combine(folder, "README.txt");
            if (!File.Exists(readme)) File.WriteAllText(readme, Localization.TranslatorNotes);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch { /* no file manager */ }
    }

    TimeSignalSettings SignalFromUi() => new(
        (TimeSignalMode)Math.Max(0, TimeSignalModeBox.SelectedIndex),
        SignalFileRadio.IsChecked == true ? _signalFile ?? "" : "",
        _hourFolder,
        (HourAnnouncement)Math.Max(0, HourAtBox.SelectedIndex));

    /// <summary>The hour announcements folder, and which hours have a file.</summary>
    void ShowHourFolder()
    {
        bool set = _hourFolder.Length > 0;
        HourFolderText.Text = set ? _hourFolder : L.T("No folder chosen");
        ToolTip.SetTip(HourFolderText, set ? _hourFolder : null);
        ClearHourFolderButton.IsEnabled = HourAtBox.IsEnabled = set;
        if (!set) { HourFolderNote.Text = ""; return; }
        var missing = Enumerable.Range(0, 24).Where(h => TimeSignal.HourFile(_hourFolder, StationTime.Today.AddHours(h)) == null).ToList();
        HourFolderNote.Text = !SharedPaths.DirectoryExists(_hourFolder) ? L.T("The folder isn't there.")
            : missing.Count == 0 ? L.T("A file for every hour.")
            : missing.Count == 24 ? L.T("No hour files found (e.g. HRS05.mp3).")
            : L.F("No file for: {0}", string.Join(", ", missing.Select(h => h.ToString("00"))));
    }

    string _streamFallback = "";

    void ShowStreamFallback()
    {
        StreamFallbackText.Text = _streamFallback.Length > 0 ? Path.GetFileName(_streamFallback) : L.T("Silence (no file)");
        StreamFallbackClearButton.IsEnabled = _streamFallback.Length > 0;
    }

    async Task ChooseStreamFallback()
    {
        var files = await Storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("Choose the file for the stream"),
            FileTypeFilter = [new FilePickerFileType(L.T("Audio")) { Patterns = AudioFiles.Patterns }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        _streamFallback = SharedPaths.ToLibrary(path);
        ShowStreamFallback();
    }

    async Task ChooseSignalFile()
    {
        var files = await Storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("Choose time signal"),
            FileTypeFilter = [new FilePickerFileType(L.T("Audio")) { Patterns = AudioFiles.Patterns }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        _signalFile = SharedPaths.ToLibrary(path);
        SignalFileRadio.IsChecked = true;
        ShowSignalFile();
    }

    async Task SetLogo(string? path)
    {
        int load = ++_logoLoad;
        _logoPath = path;
        RemoveLogoButton.IsEnabled = path != null;
        Bitmap? bitmap = path == null ? null : await Task.Run(() =>
        {
            try { return new Bitmap(path); }
            catch { return null; }
        });
        if (load != _logoLoad)
        {
            bitmap?.Dispose();
            return;
        }
        (LogoPreview.Source as IDisposable)?.Dispose();
        LogoPreview.Source = bitmap;
        NoLogoText.IsVisible = bitmap == null;
    }

    async Task ChooseLogo()
    {
        var files = await Storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("Choose station logo"),
            FileTypeFilter = [new FilePickerFileType(L.T("Images")) { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) await SetLogo(path);
    }

    void Save()
    {
        if (_scope == SettingsScope.Connection)
        {
            if (SaveConnection(LibraryFromUi())) Finish(true);
            return;
        }
        if (_scope == SettingsScope.Station)
        {
            SaveStationOptions();
            return;
        }
        if (!UpdateClockFormatPreview())
        {
            ScreenTab.IsSelected = true;
            return;
        }
        var library = LibraryFromUi();
        if (_editLibraryConnection && library.ConnectionKey() != _settings.Library.ConnectionKey() && !SaveConnection(library)) return;
        library.Folders = _settings.Library.Folders;
        _settings.Library = library;

        _settings.CheckForUpdates = AutoUpdateBox.IsChecked == true;
        _settings.Language = _languages[Math.Max(0, LanguageBox.SelectedIndex)].Code;
        if (_stations.Count > 1 && StationBox.SelectedIndex >= 0)
            _settings.Station = _stations[StationBox.SelectedIndex].Id;

        _settings.MicToggle = MicToggleRadio.IsChecked == true;
        var micDevice = SelectedDevice(MicDeviceBox);
        _settings.Mic = new MicSettings(
            micDevice.Name,
            (double)(MicGainBox.Value ?? 0),
            (double)(DuckBox.Value ?? -15),
            (double)(FadeDownBox.Value ?? 0.3m),
            (double)(FadeUpBox.Value ?? 1)) { DeviceId = micDevice.Id };

        var rds = RdsFromUi();
        rds.Ps = _settings.Rds.Ps;
        rds.Template = _settings.Rds.Template;
        rds.DefaultText = _settings.Rds.DefaultText;
        rds.DefaultForJingles = _settings.Rds.DefaultForJingles;
        rds.RtPlus = _settings.Rds.RtPlus;
        _settings.Rds = rds;
        _settings.ResumeOnStart = ResumeBox.IsChecked == true;
        _settings.TakeOver = TakeOverBox.IsChecked == true;
        _settings.TakeOverSeconds = (int)(TakeOverSecondsBox.Value ?? 15);
        _settings.Backup = BackupFromUi();
        _settings.RestartAfterCrash = WatchdogBox.IsChecked == true;
        if (Autostart.Playout.IsSupported)
        {
            try { Autostart.Playout.Set(AutostartBox.IsChecked == true); }
            catch (Exception ex) { AppLog.Write($"Start at login: {ex.Message}"); }
        }

        _settings.Shortcuts = _keyBoxes.ToDictionary(kv => kv.Key, kv => kv.Value.Gesture?.ToString() ?? "");

        _settings.PlaylistNextMinutes = (int)(NextMinutesBox.Value ?? 30);
        _settings.ImportPlaylistDrops = ImportPlaylistDropsBox.IsChecked == true;
        _settings.KeepPlayedOnClear = KeepPlayedOnClearBox.IsChecked == true;
        _settings.RetainedPlayedTracks = PlayedRetentionBox.SelectedIndex switch
        {
            1 => (int)(RetainedPlayedBox.Value ?? 10),
            2 => -1,
            _ => null,
        };
        _settings.Gpio = GpioFromUi();
        if (ProgramPluginChoices.Children.Count > 0)
            _settings.EnabledProgramPlugins = ProgramPluginChoices.Children.OfType<CheckBox>()
                .Where(box => box.IsChecked == true).Select(box => (string)box.Tag!).ToList();
        _settings.Screen = ScreenFromUi();
        _settings.AudioBufferMs = (int)(AudioBufferBox.Value ?? PlayoutEngine.DefaultAudioBufferMs);
        _settings.MusicOutput = RouteFrom(MusicDeviceBox, MusicChannelBox);
        _settings.DeckMode = DeckModeBox.IsChecked == true;
        if (_settings.DeckMode || _settings.DeckOutputRoutes != null)
            _settings.DeckOutputRoutes = new(RouteFrom(DeckADeviceBox, DeckAChannelBox),
                RouteFrom(DeckBDeviceBox, DeckBChannelBox), RouteFrom(DeckCDeviceBox, DeckCChannelBox));
        _settings.CartOutput = RouteFrom(CartDeviceBox, CartChannelBox);
        _settings.PreviewOutput = RouteFrom(PreviewDeviceBox, PreviewChannelBox);

        _settings.Remote = new RemoteSettings
        {
            Enabled = RemoteBox.IsChecked == true, Port = (int)(RemotePortBox.Value ?? 8090), Password = RemotePasswordBox.Text ?? "",
        };
        _settings.StreamDeckEnabled = StreamDeckBox.IsChecked == true;
        _settings.Save();
        Finish(true);
    }

    void SaveStationOptions()
    {
        _settings.StationName = StationNameBox.Text?.Trim() ?? "";
        if (TimeZoneBox.SelectedIndex >= 0 && TimeZoneBox.SelectedIndex < _zones.Count) _settings.TimeZone = _zones[TimeZoneBox.SelectedIndex].Id;
        _settings.StationGenre = GenreBox.Text?.Trim() ?? "";
        _settings.StationUrl = UrlBox.Text?.Trim() ?? "";
        _settings.CurrencySign = CurrencyBox.Text?.Trim() ?? "";
        _settings.LogoPath = _logoPath;
        _settings.StationType = StationTypeBox.SelectedIndex == 1 ? StationType.Web : StationType.Fm;
        _settings.TimeSignal = SignalFromUi();
        _settings.Takes = TakesFromUi();
        _settings.FillerGapSeconds = (double)(FillerGapBox.Value ?? 120);
        _settings.Library.Folders = _libraryFolders.ToList();
        _settings.Rds = RdsFromUi();
        _settings.WebNowPlaying = WebFromUi();
        _settings.Loudness = LoudnessFromUi();
        _settings.ProgramProcessing = ProgramProcessingFromUi();
        _settings.Silence = new SilenceSettings(SilenceBox.IsChecked == true,
            (double)(SilenceLevelBox.Value ?? -45), (double)(SilenceSecondsBox.Value ?? 15));
        _settings.FillSource = FillLibraryRadio.IsChecked == true ? FillSource.Library : FillSource.Folder;
        _settings.FillEnabled = FillBox.IsChecked == true && (_settings.FillSource == FillSource.Library || _fillFolder.Length > 0);
        _settings.FillFolder = _fillFolder;
        _settings.FillCategories = FillCategoriesFromUi();
        _settings.FillSongHours = (double)(FillSongHoursBox.Value ?? 3);
        _settings.FillArtistMinutes = (int)(FillArtistMinutesBox.Value ?? 60);
        _settings.Crossfade = (double)(CrossfadeBox.Value ?? 0);
        _settings.OtherCrossfade = (double)(OtherCrossfadeBox.Value ?? 0);
        _settings.AutoCue = AutoCueBox.IsChecked == true;
        _settings.KeepPlaybackOnStudioModeSwitch = KeepStudioPlaybackBox.IsChecked == true;
        _settings.CueThresholds = new CueThresholds
        {
            DetectIntro = DetectIntroBox.IsChecked == true,
            JinglesKeepFadeTail = JinglesKeepFadeTailBox.IsChecked == true,
            MixPercent = (double)(MixThresholdBox.Value ?? (decimal)CueThresholds.DefaultMixPercent),
            CueOutDbfs = (double)(CueOutThresholdBox.Value ?? (decimal)CueThresholds.DefaultCueOutDbfs),
            UseExplicitDbfs = ExplicitCueThresholdsBox.IsChecked == true,
            ExplicitCueInDbfs = (double)(ExplicitCueInBox.Value ?? (decimal)CueThresholds.DefaultExplicitCueInDbfs),
            ExplicitMixDbfs = (double)(ExplicitMixBox.Value ?? (decimal)CueThresholds.DefaultExplicitMixDbfs),
            ExplicitCueOutDbfs = (double)(ExplicitCueOutBox.Value ?? (decimal)CueThresholds.DefaultExplicitCueOutDbfs),
        }.Normalize();
        _settings.PlaylistColors = _colors;
        _settings.PlanDaysAhead = (int)(PlanDaysBox.Value ?? 2);
        _settings.Alerts = AlertsFromUi();
        _settings.VoiceTrackFolder = _voiceFolder;
        _settings.Shoutcast = ServerTypeBox.SelectedIndex == 1;
        _settings.StreamHost = HostBox.Text?.Trim() ?? "";
        _settings.StreamPort = int.TryParse(PortBox.Text, out var port) ? port : _settings.StreamPort;
        _settings.StreamMount = MountBox.Text?.Trim() ?? "";
        _settings.StreamPassword = PasswordBox.Text ?? "";
        _settings.StreamFormat = Math.Max(0, FormatBox.SelectedIndex);
        _settings.StreamBitrateIndex = Math.Max(0, BitrateBox.SelectedIndex);
        _settings.StreamFallback = _streamFallback;
        _settings.StreamFallbackSeconds = (double)(StreamFallbackSecondsBox.Value ?? 10);
        _settings.Listeners = new ListenerSettings
        {
            Enabled = ListenersBox.IsChecked == true, Server = ListenersServerBox.Text?.Trim() ?? "", Mounts = ListenersMountsBox.Text?.Trim() ?? "",
        };

        if (_saveStation?.Invoke(_settings) is { } problem)
        {
            SaveErrorText.Text = problem;
            return;
        }
        Finish(true);
    }

    bool SaveConnection(LibrarySettings library)
    {
        try { library.SaveConnection(); return true; }
        catch (Exception ex) { SaveErrorText.Text = L.F("Not saved: {0}", ex.Message); return false; }
    }

    /// <summary>Hides the other scope's tabs and parts, and opens on the first tab left.</summary>
    // ───────────────────────── Screen ─────────────────────────

    readonly Dictionary<string, CheckBox> _lampBoxes = new();

    void LoadScreen(ScreenSettings screen)
    {
        var formats = screen.ClockFormats;
        ClockTimeFormatBox.SelectedIndex = Enum.IsDefined(formats.TimeFormat) ? (int)formats.TimeFormat : 0;
        SelectDateFormat(LongDateFormatBox, formats.LongDateFormat);
        SelectDateFormat(ShortDateFormatBox, formats.ShortDateFormat);
        ClockDateStyleBox.SelectedIndex = formats.UseShortDateOnClock ? 1 : 0;
        CustomClockTimeBox.Text = formats.CustomTime;
        CustomLongDateBox.Text = formats.CustomLongDate;
        CustomShortDateBox.Text = formats.CustomShortDate;
        foreach (var box in new[] { ClockTimeFormatBox, LongDateFormatBox, ShortDateFormatBox, ClockDateStyleBox })
            box.SelectionChanged += (_, _) => UpdateClockFormatPreview();
        foreach (var box in new[] { CustomClockTimeBox, CustomLongDateBox, CustomShortDateBox })
            box.TextChanged += (_, _) => UpdateClockFormatPreview();
        UpdateClockFormatPreview();
        StatusPanelBox.IsChecked = screen.LampsAsPanel;
        BigCountersBox.IsChecked = screen.BigCounters;
        HoverTipsBox.IsChecked = screen.ShowHoverTips;
        ScrollCartwallBox.IsChecked = screen.ScrollCartwall;
        HistoryTabBox.IsChecked = screen.ShowHistoryTab;
        HistoryCountBox.Maximum = ScreenSettings.MaxHistoryCount;
        HistoryCountBox.Value = Math.Clamp(screen.HistoryCount, 1, ScreenSettings.MaxHistoryCount);
        PlayerRequestsBox.IsChecked = screen.ShowPlayerRequests;
        SeparateMixCountdownBox.IsChecked = screen.SeparateMixCountdown;
        OnAirSignBox.IsChecked = screen.OnAirSign;
        BlendWaveformsBox.IsChecked = screen.BlendWaveforms;
        ReduceWaveformMotionBox.IsChecked = screen.ReduceWaveformMotion;
        foreach (var box in new[] { SoloWaveformWindowBox, DeckWaveformWindowBox })
        {
            box.Minimum = ScreenSettings.MinWaveformWindowSeconds;
            box.Maximum = ScreenSettings.MaxWaveformWindowSeconds;
        }
        SoloWaveformWindowBox.Value = ScreenSettings.ClampWaveformWindow(screen.SoloWaveformWindowSeconds);
        DeckWaveformWindowBox.Value = ScreenSettings.ClampWaveformWindow(screen.DeckWaveformWindowSeconds);
        WaveformStyleBox.SelectedIndex = (int)screen.Fill;
        BuildWaveformColors(screen);
        PlaylistArtistFirstBox.IsChecked = screen.PlaylistArtistFirst;
        PlaylistArtistBoldBox.IsChecked = screen.PlaylistBoldArtist;
        PlaylistArtistSizeBox.Value = Math.Clamp(screen.PlaylistArtistFontSize, 10, 22);
        PlaylistTitleBoldBox.IsChecked = screen.PlaylistBoldTitle;
        PlaylistTitleSizeBox.Value = Math.Clamp(screen.PlaylistTitleFontSize, 10, 22);
        PlaylistRampProgressBox.IsChecked = screen.PlaylistRampProgress;
        PlaylistStartBox.IsChecked = !screen.HidePlaylistStart;
        PlaylistEtaBox.IsChecked = !screen.HidePlaylistEta;
        PlaylistLengthBox.IsChecked = !screen.HidePlaylistLength;
        PlaylistIntroBox.IsChecked = !screen.HidePlaylistIntro;
        PlaylistIntro2Box.IsChecked = !screen.HidePlaylistIntro2;
        PlaylistIntro3Box.IsChecked = !screen.HidePlaylistIntro3;
        PlaylistEndingBox.IsChecked = !screen.HidePlaylistEnding;
        PlaylistBitrateBox.IsChecked = !screen.HidePlaylistBitrate;
        DeckEndWarningBox.Value = Math.Clamp(screen.DeckEndWarningSeconds, 0, 300);
        DeckUrgentEndWarningBox.Value = Math.Clamp(screen.DeckUrgentEndWarningSeconds, 0, 300);
        DeckWarningMinimumBox.Value = Math.Clamp(screen.DeckEndWarningMinLengthSeconds, 0, 3600);
        DeckIntroWarningBox.Value = Math.Clamp(screen.DeckIntroWarningSeconds, 0, 300);
        CartEndWarningBox.Value = Math.Clamp(screen.CartEndWarningSeconds, 0, 300);
        TrackEndPreviewBox.Value = Math.Clamp(screen.TrackEndPreviewSeconds, 1, 120);
        DeckCounterSizeBox.Value = Math.Clamp(screen.DeckCounterFontSize, 0, 36);
        PlayerArtistFirstBox.IsChecked = screen.PlayerArtistFirst;
        PlayerTitleBoldBox.IsChecked = screen.PlayerBoldTitle;
        PlayerTitleSizeBox.Value = Math.Clamp(screen.PlayerTitleFontSize, 0, 36);
        PlayerArtistBoldBox.IsChecked = screen.PlayerBoldArtist;
        PlayerArtistSizeBox.Value = Math.Clamp(screen.PlayerArtistFontSize, 0, 36);
        foreach (var (id, name) in MainWindow.LampIds)
        {
            var box = new CheckBox { Content = name, IsChecked = !screen.HiddenLamps.Contains(id) };
            _lampBoxes[id] = box;
            LampBoxes.Children.Add(box);
        }
    }

    ScreenSettings ScreenFromUi() => WithWaveformColors(new()
    {
        ClockFormats = ClockFormatsFromUi(),
        LampsAsPanel = StatusPanelBox.IsChecked == true,
        BigCounters = BigCountersBox.IsChecked == true,
        ShowHoverTips = HoverTipsBox.IsChecked == true,
        ScrollCartwall = ScrollCartwallBox.IsChecked == true,
        ShowHistoryTab = HistoryTabBox.IsChecked == true,
        HistoryCount = (int)(HistoryCountBox.Value ?? ScreenSettings.DefaultHistoryCount),
        ShowPlayerRequests = PlayerRequestsBox.IsChecked == true,
        SeparateMixCountdown = SeparateMixCountdownBox.IsChecked == true,
        OnAirSign = OnAirSignBox.IsChecked == true,
        BlendWaveforms = BlendWaveformsBox.IsChecked == true,
        ReduceWaveformMotion = ReduceWaveformMotionBox.IsChecked == true,
        WaveformStyle = (WaveformFill)WaveformStyleBox.SelectedIndex,
        SoloWaveformWindowSeconds = ScreenSettings.ClampWaveformWindow((double)(SoloWaveformWindowBox.Value ?? ScreenSettings.DefaultSoloWaveformWindowSeconds)),
        DeckWaveformWindowSeconds = ScreenSettings.ClampWaveformWindow((double)(DeckWaveformWindowBox.Value ?? ScreenSettings.DefaultDeckWaveformWindowSeconds)),
        PlaylistArtistFirst = PlaylistArtistFirstBox.IsChecked == true,
        PlaylistBoldArtist = PlaylistArtistBoldBox.IsChecked == true,
        PlaylistArtistFontSize = (int)(PlaylistArtistSizeBox.Value ?? 12),
        PlaylistBoldTitle = PlaylistTitleBoldBox.IsChecked == true,
        PlaylistTitleFontSize = (int)(PlaylistTitleSizeBox.Value ?? 14),
        PlaylistRampProgress = PlaylistRampProgressBox.IsChecked == true,
        HidePlaylistStart = PlaylistStartBox.IsChecked != true,
        HidePlaylistEta = PlaylistEtaBox.IsChecked != true,
        HidePlaylistLength = PlaylistLengthBox.IsChecked != true,
        HidePlaylistIntro = PlaylistIntroBox.IsChecked != true,
        HidePlaylistIntro2 = PlaylistIntro2Box.IsChecked != true,
        HidePlaylistIntro3 = PlaylistIntro3Box.IsChecked != true,
        HidePlaylistEnding = PlaylistEndingBox.IsChecked != true,
        HidePlaylistBitrate = PlaylistBitrateBox.IsChecked != true,
        DeckEndWarningSeconds = (int)(DeckEndWarningBox.Value ?? 0),
        DeckUrgentEndWarningSeconds = (int)(DeckUrgentEndWarningBox.Value ?? 0),
        DeckEndWarningMinLengthSeconds = (int)(DeckWarningMinimumBox.Value ?? 0),
        DeckIntroWarningSeconds = (int)(DeckIntroWarningBox.Value ?? 0),
        CartEndWarningSeconds = (int)(CartEndWarningBox.Value ?? 0),
        TrackEndPreviewSeconds = (int)(TrackEndPreviewBox.Value ?? 20),
        DeckCounterFontSize = (int)(DeckCounterSizeBox.Value ?? 0),
        PlayerArtistFirst = PlayerArtistFirstBox.IsChecked == true,
        PlayerBoldTitle = PlayerTitleBoldBox.IsChecked == true,
        PlayerTitleFontSize = (int)(PlayerTitleSizeBox.Value ?? 0),
        PlayerBoldArtist = PlayerArtistBoldBox.IsChecked == true,
        PlayerArtistFontSize = (int)(PlayerArtistSizeBox.Value ?? 0),
        HiddenLamps = _lampBoxes.Where(b => b.Value.IsChecked != true).Select(b => b.Key).ToList(),
    });

    static void SelectDateFormat(ComboBox box, ClockDateFormat format)
    {
        var dates = box.Items.OfType<ComboBoxItem>();
        box.SelectedItem = dates.FirstOrDefault(item => Equals(item.Tag, format)) ?? dates.First();
    }

    static ClockDateFormat DateFormatFrom(ComboBox box) =>
        (box.SelectedItem as ComboBoxItem)?.Tag is ClockDateFormat format ? format : ClockDateFormat.System;

    ClockFormats ClockFormatsFromUi() => new()
    {
        TimeFormat = (ClockTimeFormat)ClockTimeFormatBox.SelectedIndex,
        CustomTime = CustomClockTimeBox.Text ?? "",
        LongDateFormat = DateFormatFrom(LongDateFormatBox),
        ShortDateFormat = DateFormatFrom(ShortDateFormatBox),
        CustomLongDate = CustomLongDateBox.Text ?? "",
        CustomShortDate = CustomShortDateBox.Text ?? "",
        UseShortDateOnClock = ClockDateStyleBox.SelectedIndex == 1,
    };

    bool UpdateClockFormatPreview()
    {
        var formats = ClockFormatsFromUi();
        bool customTime = CustomClockTimeBox.IsVisible = formats.TimeFormat == ClockTimeFormat.Custom;
        bool customLong = CustomLongDateBox.IsVisible = formats.LongDateFormat == ClockDateFormat.Custom;
        bool customShort = CustomShortDateBox.IsVisible = formats.ShortDateFormat == ClockDateFormat.Custom;
        ClockFormatHelp.IsVisible = customTime || customLong || customShort;
        var sample = StationTime.Now;
        bool validTime = !customTime || ClockFormats.TryCustom(sample, formats.CustomTime, out _);
        bool validLong = !customLong || ClockFormats.TryCustom(sample, formats.CustomLongDate, out _);
        bool validShort = !customShort || ClockFormats.TryCustom(sample, formats.CustomShortDate, out _);
        ClockTimePreview.Text = validTime ? formats.Time(sample) : L.T("Enter a valid custom time format.");
        LongDatePreview.Text = validLong ? formats.LongDate(sample) : L.T("Enter a valid custom date format.");
        ShortDatePreview.Text = validShort ? formats.ShortDate(sample) : L.T("Enter a valid custom date format.");
        bool validClock = formats.UseShortDateOnClock ? validShort : validLong;
        ClockDatePreview.Text = validClock ? formats.DateForClock(sample) : "";
        return validTime && validLong && validShort;
    }

    /// <summary>The time zones to choose from: IANA name ("" = each computer's own) and what is shown.</summary>
    List<(string Id, string Name)> _zones = new();

    /// <summary>Every time zone this computer knows, by how far from UTC, under IANA names (the same on Windows, Mac and Linux).</summary>
    void LoadTimeZones(string current)
    {
        _zones = [("", L.F("Each computer's own (this one: {0})", TimeZoneInfo.Local.DisplayName))];
        foreach (var z in TimeZoneInfo.GetSystemTimeZones().OrderBy(z => z.BaseUtcOffset).ThenBy(z => z.Id))
        {
            string id = z.HasIanaId ? z.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(z.Id, out var iana) ? iana : z.Id;
            if (id is "UTC" or "Etc/UTC" or "Etc/Universal") id = "Etc/UTC"; // UTC itself (a server's): kept, the other Etc/ ones aren't places
            else if (id.StartsWith("Etc/", StringComparison.Ordinal)) continue;
            if (_zones.Any(x => x.Id == id)) continue;
            string offset = z.BaseUtcOffset < TimeSpan.Zero ? "-" + z.BaseUtcOffset.ToString(@"hh\:mm") : "+" + z.BaseUtcOffset.ToString(@"hh\:mm");
            _zones.Add((id, $"UTC{offset}  {id.Replace('_', ' ')}"));
        }
        // One this computer doesn't know (set on another): kept as it is.
        if (current.Trim().Length > 0 && !_zones.Any(x => x.Id == current.Trim()))
            _zones.Add((current.Trim(), L.F("{0} (not known on this computer)", current.Trim())));
        TimeZoneBox.ItemsSource = _zones.Select(z => z.Name).ToList();
        TimeZoneBox.SelectedIndex = Math.Max(0, _zones.FindIndex(z => z.Id == current.Trim()));
    }

    List<StationInfo> _stations = new();

    /// <summary>The stations in the library, to choose this computer's (shown only when there are several).</summary>
    async Task LoadStations(long current)
    {
        if (Db is not { } db) return;
        try { _stations = await Task.Run(db.Stations); }
        catch { return; }
        if (_stations.Count < 2) return;
        StationBox.ItemsSource = _stations.Select(s => s.Name).ToList();
        StationBox.SelectedIndex = Math.Max(0, _stations.FindIndex(s => s.Id == current));
        StationChoicePanel.IsVisible = _scope == SettingsScope.Computer;
        StationBox.SelectionChanged += (_, _) => StationNote.Text = StationBox.SelectedIndex >= 0 && _stations[StationBox.SelectedIndex].Id != current
            ? L.T("This computer goes on air for that station the next time Aertonn Broadcast starts: its schedule, daily playlists and settings.")
            : "";
    }

    /// <summary>Opens at a tab, by its English name ("RDS", "GPIO"…), if it is shown here.</summary>
    public void ShowTab(string english)
    {
        if (_scope == SettingsScope.Station && (english is "RDS" or "Website")) english = "Metadata";
        if (this.GetLogicalDescendants().OfType<TabControl>().FirstOrDefault() is not { } tabs) return;
        if (tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.IsVisible && (t.Header as string) == L.T(english)) is { } tab) tabs.SelectedItem = tab;
    }

    void ApplyScope()
    {
        if (_scope == SettingsScope.Connection)
        {
            Title = L.T("Database connection");
            LibraryTab.Header = Title;
            foreach (var tab in this.GetLogicalDescendants().OfType<TabItem>())
                if (tab != LibraryTab) tab.IsVisible = false;
            foreach (var control in LibraryOptions.Children)
                if (control != DatabaseConnectionPanel) control.IsVisible = false;
            LibraryTab.IsSelected = true;
            return;
        }
        string hide = _scope == SettingsScope.Station ? "computer" : "station";
        foreach (var c in this.GetLogicalDescendants().OfType<Control>().Where(c => c.Classes.Contains(hide)).ToList())
            c.IsVisible = false;
        if (_scope == SettingsScope.Computer)
        {
            DatabaseConnectionPanel.IsVisible = _editLibraryConnection;
            StationTab.Header = L.T("General");
            if (LanguageBox.Parent is Control language) Grid.SetColumn(language, 0); // the station's parts beside it are hidden
        }
        else
        {
            Title = L.T("Station settings");
            MetadataTab.Header = L.T("Metadata");
            RdsPanel.IsEnabled = true; // its texts; whether this computer sends them is the playout's
        }
        if (this.GetLogicalDescendants().OfType<TabControl>().FirstOrDefault() is { } tabs)
            tabs.SelectedItem = tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.IsVisible);
    }
}
