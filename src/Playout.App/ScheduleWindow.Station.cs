using Playout.Library;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Playout.Engine;
namespace Playout.App;

/// <summary>Aertonn Production's station tools: its settings, categories, cartwalls and music import.</summary>
public partial class ScheduleWindow
{
    readonly Dictionary<TabItem, PageWindow> _pages = new();
    long _cartwallsVersion = -1;
    int _cartwallsLoad;

    /// <summary>
    /// The station's tools as pages in the middle (made the first time they are opened): Categories, Import music,
    /// Station settings and Cartwalls. Saving or cancelling the settings or the cartwalls shows them afresh.
    /// </summary>
    void WireStation(ScheduleStore? store)
    {
        bool online = store != null;
        foreach (var b in new[] { StationSettingsButton, CategoriesButton, CartwallsButton, ImportButton, NavStationSettings, NavCategories, NavCartwalls, NavImport })
            b.IsEnabled = online;
        MenuStationSettings.IsEnabled = MenuCategories.IsEnabled = MenuCartwalls.IsEnabled = MenuImport.IsEnabled = online;
        if (store == null) return;
        var db = store.Db;
        Tabs.SelectionChanged += async (_, _) =>
        {
            if (Tabs.SelectedItem is not TabItem tab || _pages.ContainsKey(tab)) return;
            if (tab == CategoriesTab && _library != null)
            {
                // The categories' folders are kept in the database; every playout scans them by itself.
                var folders = new CategoryFolders(() => _library.Db?.FolderCategories() ?? new(), (folder, id) => _library.Db?.SetFolderRule(folder, id), _ => { }, () => _library.NotifyChanged());
                Show(tab, new CategoriesWindow(_library, folders), hide: "CloseButton");
            }
            else if (tab == ImportTab)
            {
                var import = new ImportWindow(db, null);
                import.Imported += () => _library?.NotifyChanged(); // Songs, Categories and the templates see what came in
                Show(tab, import, hide: "CloseButton");
            }
            else if (tab == StationSettingsTab) await ShowStationSettings(new StationStore(db));
            else if (tab == CartwallsTab) await ShowCartwalls(new StationStore(db));
            else if (tab == UsersTab && tab.Content == null) tab.Content = new UsersView(new UserStore(db), _user);
            else if (tab == ErcTab && tab.Content == null) tab.Content = new ErcView(db, Who, _clockFormats);
            else if (tab == ListenersTab && tab.Content == null) tab.Content = new ListenersView(db, _clockFormats);
            else if (tab == StudiosTab && tab.Content == null) tab.Content = new StudiosLogView(db, formats: _clockFormats);
            else if (tab == DownloadsTab && tab.Content == null) tab.Content = new DownloadsView(new StationStore(db), Who, () => StationSettings.From(_settings ?? AppSettings.Load()));
            else if (tab == MusicReportTab && tab.Content == null) tab.Content = new MusicReportView(db, () => _data, _clockFormats);
        };
        ListenForCartwalls(db);
        Closed += (_, _) => { foreach (var page in _pages.Values) page.Discard(); };
    }

    void ListenForCartwalls(LibraryDb db)
    {
        if (!May(Permission.Station)) return;
        long station = CurrentStation.Id;
        var store = new StationStore(db, station);
        bool closed = false;
        void Refresh()
        {
            if (!closed && _pages.ContainsKey(CartwallsTab)) ShowCartwalls(store, refresh: true).Report();
        }

        StationChangeFeed? feed = null;
        try { feed = new StationChangeFeed(db, station, () => Dispatcher.UIThread.Post(Refresh)); }
        catch (Exception ex) { AppLog.Write($"Cartwall notifications unavailable: {ex.Message}"); }

        async Task Renew()
        {
            if (feed == null) return;
            try { await Task.Run(feed.Renew); }
            catch (Exception ex) { AppLog.Write($"Cartwall subscription not renewed: {ex.Message}"); }
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        Opened += async (_, _) => { timer.Start(); await Renew(); };
        timer.Tick += async (_, _) => { await Renew(); Refresh(); };
        Closed += (_, _) => { closed = true; _cartwallsLoad++; timer.Stop(); feed?.Dispose(); };
    }

    /// <summary>Puts a tool in its page (in place of what it showed), without the button that would close a window.</summary>
    void Show(TabItem tab, PageWindow window, string? hide = null)
    {
        if (_pages.Remove(tab, out var old)) old.Discard();
        var content = window.Embed();
        if (hide != null && content.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => b.Name == hide) is { } button) button.IsVisible = false;
        tab.Content = content;
        _pages[tab] = window;
    }

    async Task ShowStationSettings(StationStore store)
    {
        if (await LoadStation(store) is not var (station, version)) return;
        // The settings window works on a whole set of settings: the station's are put in a blank one.
        var edited = new AppSettings();
        station.ApplyTo(edited);
        var window = new SettingsWindow(edited, null, null, SettingsScope.Station, s =>
        {
            var updated = StationSettings.From(s);
            updated.Cartwalls = station.Cartwalls; // edited on their own (Cartwalls)
            updated.ErcAlias = station.ErcAlias; // and on the ERC page
            updated.ErcCountries = station.ErcCountries;
            updated.ErcPlan = station.ErcPlan;
            updated.Downloads = station.Downloads; // on their own page (Downloads)
            var problem = SaveStation(store, updated, version);
            if (problem == null) LibraryDb.UseAutoCues = updated.AutoCue;
            return problem;
        }, () => store.Db);
        window.Finished += async saved =>
        {
            if (saved is true) SavedText.Text = L.F("Station settings saved at {0:HH:mm:ss}.", StationTime.Now);
            await ShowStationSettings(store); // as saved now (or undone)
        };
        // The Test buttons of the website: what the studios played last, if it is still on air.
        window.OnAirForTest = () =>
        {
            if (store.Db.LastPlayFile() is not { } last || DateTime.UtcNow - last.At > TimeSpan.FromHours(3)) return null;
            double seconds = Playout.Engine.PlayoutEngine.IsUrl(last.Path) ? 0 : store.Db.GetByPath(last.Path)?.Duration ?? 0;
            // Ended a while ago, and nothing after it: nothing is on air.
            if (DateTime.UtcNow - last.At > TimeSpan.FromSeconds(seconds > 0 ? seconds + 60 : 15 * 60)) return null;
            var kind = last.Path.StartsWith(Playout.Engine.Pause.Path, StringComparison.Ordinal) ? Playout.Engine.TrackKind.Pause
                : Playout.Engine.PlayoutEngine.IsUrl(last.Path) ? Playout.Engine.TrackKind.Stream : Playout.Engine.TrackClassifier.Classify(last.Path);
            return new WebTestNow(new Playout.Engine.Track(Guid.NewGuid(), last.Path, last.Artist, last.Title, seconds, kind), last.At, null, null, Partial: true);
        };
        window.NotForWebForTest = path => store.Db.IsNotForWeb(path);
        window.LibraryAlbumForTest = path => store.Db.GetByPath(path)?.Album;
        Show(StationSettingsTab, window);
        if (window.FindControl<Button>("CancelButton") is { } cancel) cancel.Content = L.T("Undo changes");
    }

    async Task ShowCartwalls(StationStore store, bool refresh = false)
    {
        int load = ++_cartwallsLoad;
        if (await LoadStation(store) is not var (station, version)) return;
        if (load != _cartwallsLoad || (refresh && version == _cartwallsVersion)) return;
        var displayed = _pages.GetValueOrDefault(CartwallsTab) as CartwallsWindow;
        string? SavePages(List<CartwallPage> pages)
        {
            var updated = station.Clone();
            updated.Cartwalls = pages;
            return SaveStation(store, updated, version);
        }
        if (refresh && displayed != null)
        {
            if (displayed.RefreshFiles(station.Cartwalls, SavePages))
            {
                _cartwallsVersion = version;
                return;
            }
            if (displayed.HasEdits)
            {
                displayed.ShowExternalChange();
                return;
            }
        }
        var window = new CartwallsWindow(station.Cartwalls, _settings?.Routing ?? AudioRouting.Default, SavePages,
            _settings?.AudioBufferMs ?? PlayoutEngine.DefaultAudioBufferMs);
        window.Finished += async saved =>
        {
            if (saved is true) SavedText.Text = L.F("Cartwalls saved at {0:HH:mm:ss}.", StationTime.Now);
            await ShowCartwalls(store);
        };
        Show(CartwallsTab, window);
        _cartwallsVersion = version;
        if (displayed != null) window.RestoreSelection(displayed.Selection.Wall, displayed.Selection.Cart);
        if (window.FindControl<Button>("CancelButton") is { } cancel) cancel.Content = L.T("Undo changes");
    }

    /// <summary>The station's settings, as last saved (this computer's own, the first time).</summary>
    async Task<(StationSettings Settings, long Version)?> LoadStation(StationStore store)
    {
        try
        {
            var (settings, version) = await Task.Run(store.Load);
            return (settings ?? StationSettings.From(_settings ?? AppSettings.Load()), version);
        }
        catch (Exception ex)
        {
            ErrorText.Text = L.F("The station's settings can't be read: {0}", ex.Message);
            return null;
        }
    }

    /// <summary>Saves the station's settings over the version read; returns why not, or null.</summary>
    string? SaveStation(StationStore store, StationSettings settings, long version)
    {
        try
        {
            store.Save(settings, version, Who);
            return null;
        }
        catch (ScheduleStore.ChangedException ex)
        {
            return L.F("They were saved by {0} at {1:HH:mm} meanwhile: close and open them again.", ex.By.Length > 0 ? ex.By : L.T("another computer"), ex.At);
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
