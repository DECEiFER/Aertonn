using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Playout.Engine;
using Playout.Library;
using System.Text.Json;

namespace Playout.App;

/// <summary>
/// The music library: search as you type, filter by category, and drag or double-click songs into the playlist.
/// Right-click sets the category and attributes (tempo, voice, language) of the selected songs.
/// </summary>
public partial class TrackLibraryView : UserControl
{
    static readonly (string Label, string? Value)[] Voices =
        [(L.T("Male"), "male"), (L.T("Female"), "female"), (L.T("Duo"), "duo"), (L.T("Group"), "group"), (L.T("Instrumental"), "instrumental")];

    LibraryService? _service;
    IReadOnlyList<LibraryCategory> _categories = [];
    readonly DispatcherTimer _searchDelay;
    string? _folder;
    int _queryVersion;
    bool _clearingFilters;
    sealed record LibraryColumns(bool Year = true, bool Category = true, bool Length = true, bool Bitrate = true,
        bool ArtistFirst = false, bool BoldArtist = false, bool BoldTitle = true, double ArtistShare = 0.5, bool Ramp1 = false);
    LibraryColumns _columns = new();
    static string ColumnsFile => Path.Combine(AppSettings.DataFolder, "library-columns.json");

    /// <summary>Paths to add; <c>asNext</c> means "play after the current item".</summary>
    public event Action<IReadOnlyList<string>, bool>? AddRequested;
    public event Action<string>? EditCuesRequested;
    /// <summary>Edit the tags of the selected songs (one, or several at once).</summary>
    public event Action<IReadOnlyList<string>>? EditTagsRequested;
    /// <summary>Make the selected songs' cue points from their sound (offered only where something does it).</summary>
    public event Action<IReadOnlyList<string>>? AutoCueRequested;
    /// <summary>Pre-listen to a song (offered in the menu only where something listens, e.g. the playlist manager).</summary>
    public event Action<string>? ListenRequested;
    internal event Action? SongSelectionChanged;
    internal event Action? FiltersChanged;

    public TrackLibraryView()
    {
        InitializeComponent();
        Localization.Apply(this);
        MenuCategoryPicker.UseAsMenu();
        Loaded += (_, _) => ReadColumns();
        LibraryColumnsButton.Click += (_, _) => ShowColumnChoices();
        LibraryNameDivider.DragCompleted += (_, _) => SaveNameWidths();
        LibraryNameDivider.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled && e.Key is Key.Left or Key.Right) SaveNameWidths();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        _searchDelay = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) =>
        {
            _searchDelay!.Stop();
            Query();
        });
        SearchBox.TextChanged += (_, _) =>
        {
            FiltersChanged?.Invoke();
            _searchDelay.Stop();
            _searchDelay.Start();
        };
        CategoryBox.SelectionChanged += Query;
        TrackTypeFilter.SelectionChanged += (_, _) => Query();
        ClearLibraryFiltersButton.Click += (_, _) => ClearCategoryAndTrackType();
        FolderFilterButton.Click += async (_, _) => await PickFolder();
        ClearFolderFilterButton.Click += (_, _) => FilterFolder(null);
        EditCategoriesButton.Click += async (_, _) => await EditCategories();
        RefreshButton.Click += (_, _) => _service?.NotifyChanged(); // everything showing the library reads it again
        RetryLibraryButton.Click += async (_, _) =>
        {
            if (_service is { } service) await service.RetryOpenAsync();
        };

        TrackList.DoubleTapped += (_, e) =>
        {
            if ((e.Source as Control)?.DataContext is not LibraryRow row) return;
            // On air it goes in the playlist; in Aertonn Production (nothing to add to) it is listened to.
            if (AddRequested != null) AddRequested.Invoke([row.Path], false);
            else ListenRequested?.Invoke(row.Path);
        };
        TrackList.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Selected() is not { Count: > 0 } rows) return;
            // Into the playlist where there is one; in Aertonn Production's Songs (none), Enter listens, as a double-click does.
            if (AddRequested != null) AddRequested(rows.Select(r => r.Path).ToList(), false);
            else ListenRequested?.Invoke(rows[0].Path);
            e.Handled = true;
        };
        TrackList.ContextMenu = new ContextMenu();
        TrackList.SelectionChanged += (_, _) => SongSelectionChanged?.Invoke();
        TrackList.ContextMenu.Opening += (_, e) =>
        {
            if (Selected().Count == 0) { e.Cancel = true; return; }
            BuildMenu(TrackList.ContextMenu);
        };
        DragHelper.Attach(TrackList, Selected,
            rows => DragHelper.Paths(rows.Select(r => r.Path)));
        WireFileDrops();
    }

    void ReadColumns()
    {
        _columns = SafeFile.Read(ColumnsFile, json => JsonSerializer.Deserialize<LibraryColumns>(json)) ?? new();
        RefreshColumns();
    }

    void ShowColumnChoices()
    {
        ReadColumns();
        var choices = new StackPanel { Spacing = 4 };
        Add(L.T("Year"), _columns.Year, value => _columns with { Year = value });
        Add(L.T("Category"), _columns.Category, value => _columns with { Category = value });
        Add(L.T("Length"), _columns.Length, value => _columns with { Length = value });
        Add(L.T("Ramp 1"), _columns.Ramp1, value => _columns with { Ramp1 = value });
        Add(L.T("Bitrate"), _columns.Bitrate, value => _columns with { Bitrate = value });
        Add(L.T("Show artist before title"), _columns.ArtistFirst, value => _columns with { ArtistFirst = value });
        Add(L.T("Artist in bold"), _columns.BoldArtist, value => _columns with { BoldArtist = value });
        Add(L.T("Title in bold"), _columns.BoldTitle, value => _columns with { BoldTitle = value });
        var flyout = new Flyout { Content = choices };
        flyout.ShowAt(LibraryColumnsButton);

        void Add(string name, bool shown, Func<bool, LibraryColumns> change)
        {
            var box = new CheckBox { Content = name, IsChecked = shown };
            box.IsCheckedChanged += (_, _) =>
            {
                _columns = change(box.IsChecked == true);
                SaveColumns();
            };
            choices.Children.Add(box);
        }
    }

    void SaveNameWidths()
    {
        var columns = LibraryColumnHeader.ColumnDefinitions;
        double total = columns[0].Width.Value + columns[1].Width.Value;
        if (total <= 0) return;
        double share = Math.Clamp(columns[_columns.ArtistFirst ? 0 : 1].Width.Value / total, 0.1, 0.9);
        if (Math.Abs(share - _columns.ArtistShare) < 0.0001)
        {
            RefreshColumns();
            return;
        }
        _columns = _columns with { ArtistShare = share };
        SaveColumns();
    }

    void SaveColumns()
    {
        try { SafeFile.WriteAllText(ColumnsFile, JsonSerializer.Serialize(_columns)); }
        catch (Exception ex) { StatusText.Text = L.F("Not saved: {0}", ex.Message); }
        RefreshColumns();
    }

    void RefreshColumns()
    {
        ApplyColumns(LibraryColumnHeader);
        foreach (var grid in TrackList.GetVisualDescendants().OfType<Grid>().Where(g => g.Classes.Contains("library-column-row")))
            ApplyColumns(grid);
    }

    void LibraryColumnRow_Loaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Grid grid) ApplyColumns(grid);
    }

    void ApplyColumns(Grid grid)
    {
        double artist = double.IsFinite(_columns.ArtistShare) ? Math.Clamp(_columns.ArtistShare, 0.1, 0.9) : 0.5;
        grid.ColumnDefinitions[0].Width = new GridLength(_columns.ArtistFirst ? artist : 1 - artist, GridUnitType.Star);
        grid.ColumnDefinitions[1].Width = new GridLength(_columns.ArtistFirst ? 1 - artist : artist, GridUnitType.Star);
        (int Width, bool Shown)[] columns =
        [
            (44, _columns.Year), (96, _columns.Category), (62, _columns.Length), (105, _columns.Bitrate),
            (62, _columns.Ramp1),
        ];
        for (int i = 0; i < columns.Length; i++)
            grid.ColumnDefinitions[i + 2].Width = new GridLength(columns[i].Shown ? columns[i].Width : 0);
        foreach (var child in grid.Children)
        {
            if (child is TextBlock text && (text.Classes.Contains("library-title") || text.Classes.Contains("library-artist")))
            {
                bool artistText = text.Classes.Contains("library-artist");
                bool second = artistText != _columns.ArtistFirst;
                Grid.SetColumn(text, second ? 1 : 0);
                text.Margin = new Avalonia.Thickness(second ? 8 : 0, 0, second ? 0 : 9, 0);
                if (grid != LibraryColumnHeader)
                {
                    bool bold = artistText ? _columns.BoldArtist : _columns.BoldTitle;
                    text.FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal;
                    text.Classes.Set("muted", !bold);
                }
                continue;
            }
            int column = Grid.GetColumn(child) - 2;
            if (column >= 0 && column < columns.Length) child.IsVisible = columns[column].Shown;
        }
    }

    internal void Attach(LibraryService service)
    {
        _service = service;
        service.Changed += Reload;
        Reload();
    }

    internal void EnableFilters(bool folders = false)
    {
        var types = new List<TypeFilterItem> { new(L.T("All track types"), null) };
        types.AddRange(Enum.GetValues<TrackKind>().Where(TrackClassifier.IsFileType)
            .OrderBy(kind => kind == TrackKind.Music ? "" : LibraryRow.TypeName(kind))
            .Select(kind => new TypeFilterItem(LibraryRow.TypeName(kind), kind)));
        TrackTypeFilter.ItemsSource = types;
        TrackTypeFilter.SelectedIndex = 0;
        FolderFilterButton.IsVisible = folders;
        LibraryFilters.IsVisible = true;
    }

    async Task PickFolder()
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("Choose music folder") });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is { } path) FilterFolder(path);
    }

    void FilterFolder(string? path)
    {
        _folder = path;
        FolderFilterText.Text = path;
        ToolTip.SetTip(FolderFilterText, path);
        ClearFolderFilterButton.IsVisible = path != null;
        Query();
    }

    void ClearCategoryAndTrackType()
    {
        _clearingFilters = true;
        try
        {
            CategoryBox.SelectedItem = CategoryBox.Items.OfType<FilterItem>().FirstOrDefault(f => f.Filter == CategoryFilter.All);
            TrackTypeFilter.SelectedIndex = 0;
        }
        finally { _clearingFilters = false; }
        _searchDelay?.Stop();
        Query();
    }

    internal Filter CurrentFilter => new(SearchBox.Text, (CategoryBox.SelectedItem as FilterItem)?.Filter ?? CategoryFilter.All,
        (TrackTypeFilter.SelectedItem as TypeFilterItem)?.Kind, _folder);

    internal readonly record struct Filter(string? Text, CategoryFilter Category, TrackKind? Kind, string? Folder)
    {
        public bool Active => !string.IsNullOrWhiteSpace(Text) || Category != CategoryFilter.All || Kind != null || Folder != null;

        public TrackPage Search(LibraryDb db)
        {
            var page = db.Search(Text, Category, limit: null, folder: Folder);
            if (Kind is not { } kind) return page;
            var tracks = page.Tracks.Where(track => track.FileType == kind).ToArray();
            return new TrackPage(tracks, tracks.Length);
        }
    }

    /// <summary>Puts the cursor in the search box, all text selected (Ctrl/Cmd+F).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    List<LibraryRow> Selected() => TrackList.SelectedItems?.OfType<LibraryRow>().ToList() ?? new();

    /// <summary>The song selected (the first of them), its file and "Artist - Title"; null: none.</summary>
    public (string Path, string Title)? SelectedSong =>
        Selected() is [var r, ..] ? (r.Path, r.Track.Artist.Length > 0 ? $"{r.Track.Artist} - {r.Track.Title}" : r.Track.Title) : null;

    // ───────────────────────── Loading ─────────────────────────

    /// <summary>The library opened, or its contents changed: reload the categories and the list.</summary>
    void Reload()
    {
        RetryLibraryButton.IsVisible = _service?.CanRetryOpen == true;
        if (_service?.Db is not { } db)
        {
            ++_queryVersion;
            ShowEmpty(_service?.Error ?? L.T("Opening the library…"));
            CategoryBox.SetItems([], null);
            StatusText.Text = "";
            return;
        }
        Task.Run(() => (db.Categories(), db.Stats())).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (_service?.Db != db) return;
            if (!t.IsCompletedSuccessfully)
            {
                ShowEmpty(L.F("Library unavailable: {0}", t.Exception?.InnerException?.Message));
                return;
            }
            var (categories, stats) = t.Result;
            _categories = categories;
            var previous = (CategoryBox.SelectedItem as FilterItem)?.Filter;
            var filters = new List<FilterItem> { new(L.T("All"), CategoryFilter.All) };
            // Keep the hierarchy in each label so filtered results can be identified without the surrounding rows.
            filters.AddRange(CategoryTree.Flatten(categories).Select(x =>
                new FilterItem(CategoryTree.PathOf(categories, x.Category.Id), new CategoryFilter(x.Category.Id))));
            filters.Add(new FilterItem(L.T("No category"), new CategoryFilter(Uncategorised: true)));
            filters.Add(new FilterItem(L.T("Missing files"), new CategoryFilter(MissingFiles: true)));
            CategoryBox.SetItems(filters, filters.FirstOrDefault(f => f.Filter == previous) ?? filters[0]);
            StatusText.Text = stats.Tracks == 0 ? "" :
                L.F("{0:N0} songs · {1:N0} h", stats.Tracks, stats.Hours) +
                (stats.Uncategorised > 0 ? L.F(" · {0:N0} without category", stats.Uncategorised) : "") +
                (stats.Missing > 0 ? L.F(" · {0:N0} missing", stats.Missing) : "");
            Query();
        }));
    }

    void Query()
    {
        if (_clearingFilters) return;
        var filter = CurrentFilter;
        ClearLibraryFiltersButton.IsEnabled = filter.Category != CategoryFilter.All || filter.Kind != null;
        FiltersChanged?.Invoke();
        if (_service?.Db is not { } db) return;
        int version = ++_queryVersion;
        var all = _categories;
        Task.Run(() => filter.Search(db)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (version != _queryVersion || !ReferenceEquals(_service?.Db, db)) return;
            if (!t.IsCompletedSuccessfully)
            {
                ShowEmpty(L.F("Library unavailable: {0}", t.Exception?.InnerException?.Message));
                return;
            }
            var page = t.Result;
            var selected = Selected().Select(r => r.Id).ToHashSet();
            // Every song of the category or search (the list draws only the rows on screen): Ctrl+A selects them all.
            var byCategory = all.ToDictionary(c => c.Id);
            var rows = page.Tracks.Select(x => new LibraryRow(x, all, byCategory)).ToList();
            // The old selection let go of at once: with thousands selected, the list would drop them one by one when
            // its songs are replaced (many seconds).
            TrackList.Selection.Clear();
            TrackList.ItemsSource = rows;
            // The songs selected before stay selected, in runs of neighbours (one by one is slow with thousands).
            if (selected.Count > 0)
            {
                TrackList.Selection.BeginBatchUpdate();
                try
                {
                    for (int i = 0; i < rows.Count; i++)
                    {
                        if (!selected.Contains(rows[i].Id)) continue;
                        int end = i;
                        while (end + 1 < rows.Count && selected.Contains(rows[end + 1].Id)) end++;
                        TrackList.Selection.SelectRange(i, end);
                        i = end;
                    }
                }
                finally { TrackList.Selection.EndBatchUpdate(); }
            }
            CountText.Text = L.F("{0:N0}", page.Total);
            if (page.Total == 0)
                ShowEmpty(!filter.Active
                    ? L.T("The library is empty.\nAdd your music folders in Settings → Library and click Scan now.")
                    : L.T("Nothing found."));
            else EmptyText.IsVisible = false;
        }));
    }

    void ShowEmpty(string message)
    {
        TrackList.ItemsSource = null;
        CountText.Text = "";
        EmptyText.Text = message;
        EmptyText.IsVisible = true;
    }

    // ───────────────────────── Menu ─────────────────────────

    void BuildMenu(ContextMenu menu)
    {
        var rows = Selected();
        var paths = rows.Select(r => r.Path).ToList();
        var ids = rows.Select(r => r.Id).ToList();
        string many = rows.Count > 1 ? L.F(" ({0} songs)", rows.Count) : "";
        menu.Items.Clear();

        if (ListenRequested != null && rows.Count == 1)
        {
            menu.Items.Add(Item(L.T("Listen"), () => ListenRequested?.Invoke(paths[0])));
            menu.Items.Add(new Separator());
        }
        // A playlist to add to (on air, the daily playlists); none in Aertonn Production's Songs.
        if (AddRequested != null)
        {
            menu.Items.Add(Item(L.T("Add to playlist"), () => AddRequested?.Invoke(paths, false)));
            menu.Items.Add(Item(L.T("Play next"), () => AddRequested?.Invoke(paths, true)));
            menu.Items.Add(new Separator());
        }

        if (CanEditTracks && rows.Count > 0)
        {
            var typeMenu = new MenuItem { Header = L.T("Type") + many };
            foreach (var type in Enum.GetValues<TrackKind>().Where(TrackClassifier.IsFileType).OrderBy(type => type == TrackKind.Music ? "" : LibraryRow.TypeName(type)))
                typeMenu.Items.Add(Item(Mark(LibraryRow.TypeName(type), rows.All(r => r.Track.TypeOverride == type)),
                    () => SetTrackType(ids, type)));
            typeMenu.Items.Add(new Separator());
            typeMenu.Items.Add(Item(Mark(L.T("Use folder type"), rows.All(r => r.Track.TypeOverride == null)),
                () => SetTrackType(ids, null)));
            menu.Items.Add(typeMenu);
        }

        menu.Items.Add(Item(L.T("Category") + many + "…", () => OpenCategoryMenu(rows, ids, additional: false)));
        menu.Items.Add(Item(L.T("Also in") + many + "…", () => OpenCategoryMenu(rows, ids, additional: true)));
        if (CanEditCategories) menu.Items.Add(Item(L.T("Edit categories…"), async () => await EditCategories()));

        var tempo = new MenuItem { Header = L.T("Tempo") + many };
        string[] tempos = [L.T("1 · Slow"), "2", L.T("3 · Medium"), "4", L.T("5 · Fast")];
        int? currentTempo = rows.Select(r => r.Track.Tempo).Distinct().Count() == 1 ? rows[0].Track.Tempo : -1;
        for (int i = 0; i < tempos.Length; i++)
        {
            int value = i + 1;
            tempo.Items.Add(Item(Mark(tempos[i], currentTempo == value), () => Edit(db => db.SetAttributes(ids, new TrackAttributes(Tempo: value)))));
        }
        tempo.Items.Add(new Separator());
        tempo.Items.Add(Item(L.T("Not set"), () => Edit(db => db.SetAttributes(ids, new TrackAttributes(ClearTempo: true)))));
        menu.Items.Add(tempo);

        var energy = new MenuItem { Header = L.T("Energy") + many };
        string[] energies = [L.T("1 · Calm"), "2", "3", "4", L.T("5 · Lively")];
        int? currentEnergy = rows.Select(r => r.Track.Energy).Distinct().Count() == 1 ? rows[0].Track.Energy : -1;
        for (int i = 0; i < energies.Length; i++)
        {
            int value = i + 1;
            energy.Items.Add(Item(Mark(energies[i], currentEnergy == value), () => Edit(db => db.SetAttributes(ids, new TrackAttributes(Energy: value)))));
        }
        energy.Items.Add(new Separator());
        energy.Items.Add(Item(L.T("Not set"), () => Edit(db => db.SetAttributes(ids, new TrackAttributes(ClearEnergy: true)))));
        menu.Items.Add(energy);

        var voice = new MenuItem { Header = L.T("Voice") + many };
        string? currentVoice = rows.Select(r => r.Track.Voice).Distinct().Count() == 1 ? rows[0].Track.Voice : "?";
        foreach (var (label, value) in Voices)
            voice.Items.Add(Item(Mark(label, currentVoice == value), () => Edit(db => db.SetAttributes(ids, new TrackAttributes(Voice: value)))));
        voice.Items.Add(new Separator());
        voice.Items.Add(Item(L.T("Not set"), () => Edit(db => db.SetAttributes(ids, new TrackAttributes(ClearVoice: true)))));
        menu.Items.Add(voice);

        menu.Items.Add(Item(L.T("Language") + many + "…", async () =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            string initial = rows.Select(r => r.Track.Language).Distinct().Count() == 1 ? rows[0].Track.Language ?? "" : "";
            var text = await Dialogs.AskText(owner, L.T("Language"), L.T("Language code, e.g. pt-PT, pt-BR, en, es (empty: not set)"), initial,
                t => t.Length > 10 ? L.T("Use a short code such as pt-PT or en") : null);
            if (text == null) return;
            // pt-pt → pt-PT, EN → en
            string code = text.Trim().Replace('_', '-') is var t2 && t2.Split('-', 2) is [var lang, var region] ? $"{lang.ToLowerInvariant()}-{region.ToUpperInvariant()}" : text.Trim().ToLowerInvariant();
            Edit(db => db.SetAttributes(ids, code.Length == 0
                ? new TrackAttributes(ClearLanguage: true)
                : new TrackAttributes(Language: code)));
        }));

        menu.Items.Add(Item(L.T("Restrictions") + many + "…", async () =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner || _service?.Db is not { } db) return;
            if (await new RestrictionsWindow(db, ids).ShowDialog<bool>(owner)) _service.NotifyChanged();
        }));
        static async Task<List<ErcCountry>> Countries(LibraryDb db)
        {
            try { return (await Task.Run(() => new StationStore(db).Load().Settings?.ErcCountries)) ?? Erc.DefaultCountries(); }
            catch { return Erc.DefaultCountries(); }
        }
        menu.Items.Add(Item(L.T("ERC classification") + many + "…", async () =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner || _service?.Db is not { } db) return;
            if (await new ErcSongWindow(db, ids, await Countries(db)).ShowDialog<bool>(owner)) _service.NotifyChanged();
        }));
        menu.Items.Add(Item(L.T("ERC: look up on MusicBrainz") + many + "…", async () =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner || _service?.Db is not { } db) return;
            if (await new ErcLookupWindow(db, ids, await Countries(db)).ShowDialog<bool>(owner)) _service.NotifyChanged();
        }));

        bool allEnabled = rows.All(r => r.Track.Enabled);
        menu.Items.Add(Item(Mark(L.T("Never pick automatically"), !allEnabled), () =>
            Edit(db => db.SetAttributes(ids, new TrackAttributes(Enabled: !allEnabled)))));
        bool allHidden = rows.All(r => r.Track.NotForWeb);
        menu.Items.Add(Item(Mark(L.T("Not on the website"), allHidden), () =>
            Edit(db => db.SetAttributes(ids, new TrackAttributes(NotForWeb: !allHidden)))));

        menu.Items.Add(new Separator());
        menu.Items.Add(Item(L.T("Edit tags") + many + "…", () => EditTagsRequested?.Invoke(paths)));
        if (EditCuesRequested != null && rows.Count == 1) menu.Items.Add(Item(L.T("Edit cue points…"), () => EditCuesRequested?.Invoke(paths[0])));
        if (AutoCueRequested != null) menu.Items.Add(Item(L.T("Auto cue points") + many + "…", () => AutoCueRequested?.Invoke(paths)));
        menu.Items.Add(Item(L.T("Copy Path"), async () =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(string.Join(Environment.NewLine, paths.Select(SharedPaths.ToLocal)));
                if (paths.Count == 1) StatusText.Text = SharedPaths.ToLocal(paths[0]);
            }
        }));
        if (CanEditTracks)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(L.T("Take out of the library") + many + "…", () => RemoveFromLibrary(rows).Report()));
        }
    }

    internal Func<bool>? MayEditTracks { get; set; }

    bool CanEditTracks => CanEditCategories || MayEditTracks?.Invoke() == true;

    void SetTrackType(IReadOnlyList<long> ids, TrackKind? type)
    {
        if (CanEditTracks) Edit(db => db.SetTrackType(ids, type));
    }

    /// <summary>Takes songs out of the library, after asking; their files stay where they are.</summary>
    async Task RemoveFromLibrary(List<LibraryRow> rows)
    {
        if (!CanEditTracks || TopLevel.GetTopLevel(this) is not Window owner || _service is not { Db: { } db } service || rows.Count == 0) return;
        string what = rows.Count == 1 ? $"“{(rows[0].Track.Artist.Length > 0 ? $"{rows[0].Track.Artist} - {rows[0].Track.Title}" : rows[0].Track.Title)}”" : L.F("{0} songs", rows.Count);
        string message = L.F("Take {0} out of the library? The files aren't deleted; the play history keeps them.", what)
            + "\n\n" + L.T("Scans skip these files until you import them individually again.");
        if (!await Dialogs.Confirm(owner, L.T("Take out of the library"), message, L.T("Take out"))) return;
        if (!CanEditTracks || !ReferenceEquals(db, service.Db)) return;
        var ids = rows.Select(r => r.Id).ToList();
        int removed = await Task.Run(() => db.RemoveTracks(ids, excludeFromScans: true));
        StatusText.Text = removed == 1 ? L.T("1 song taken out of the library") : L.F("{0} songs taken out of the library", removed);
        service.NotifyChanged();
    }

    /// <summary>The folders of each category, for the editor (set by the main window).</summary>
    internal Func<CategoryFolders>? CategoryFolders { get; set; }

    /// <summary>The categories can be edited from here (false in the playout: they are Aertonn Production's).</summary>
    public bool CanEditCategories
    {
        get => EditCategoriesButton.IsVisible;
        set => EditCategoriesButton.IsVisible = value;
    }

    async Task EditCategories()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || _service == null) return;
        await new CategoriesWindow(_service, CategoryFolders?.Invoke()).ShowDialog(owner);
    }

    static string Mark(string label, bool on) => on ? $"{label}  ✓" : label;

    void OpenCategoryMenu(IReadOnlyList<LibraryRow> rows, IReadOnlyList<long> ids, bool additional)
    {
        if (_service?.Db is not { } db) return;
        long? current = rows[0].CategoryId;
        bool sameCategory = rows.All(row => row.CategoryId == current);
        var choices = CategoryBox.Items.OfType<FilterItem>().Where(item => item.Filter.Id.HasValue)
            .Select(item => new CategoryChoice(item.Filter.Id, item.Name)).ToList();
        if (additional)
        {
            if (sameCategory) choices.RemoveAll(choice => choice.Id == current);
            for (int i = 0; i < choices.Count; i++)
            {
                var choice = choices[i];
                long id = choice.Id!.Value;
                bool included = rows.All(row => row.CategoryId == id || row.Track.AlsoIn.Contains(id));
                choices[i] = choice with { Included = included };
            }
        }
        else choices.Insert(0, new CategoryChoice(null, L.T("No category")));

        var selected = !additional && sameCategory ? choices.FirstOrDefault(choice => choice.Id == current) : null;
        var anchor = TrackList.SelectedIndex >= 0 ? TrackList.ContainerFromIndex(TrackList.SelectedIndex) : null;
        // Let the context menu dismiss first so it doesn't close the new popup or take back focus.
        Dispatcher.UIThread.Post(() =>
        {
            if (_service?.Db != db || TopLevel.GetTopLevel(this) == null) return;
            MenuCategoryPicker.SetItems(choices, selected);
            var target = anchor is { IsEffectivelyVisible: true } ? anchor : TrackList;
            MenuCategoryPicker.OpenMenu(target, TrackList, item =>
            {
                if (_service?.Db != db || item is not CategoryChoice choice) return;
                if (!additional) Edit(library => library.SetCategory(ids, choice.Id));
                else if (choice.Id is { } id)
                {
                    var targets = rows.Where(row => row.CategoryId != id).Select(row => row.Id).ToList();
                    Edit(library => library.SetAlsoIn(targets, id, !choice.Included));
                }
            });
        }, DispatcherPriority.Background);
    }

    sealed record CategoryChoice(long? Id, string Name, bool Included = false)
    {
        public override string ToString() => Mark(Name, Included);
    }

    static MenuItem Item(string header, Action click)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>Saves a change in the background, then shows the list again.</summary>
    void Edit(Action<LibraryDb> change)
    {
        if (_service?.Db is not { } db) return;
        Task.Run(() => change(db)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (!t.IsCompletedSuccessfully) StatusText.Text = L.F("Not saved: {0}", t.Exception?.InnerException?.Message);
            _service.NotifyChanged();
        }));
    }

    sealed record FilterItem(string Name, CategoryFilter Filter)
    {
        public override string ToString() => Name;
    }

    sealed record TypeFilterItem(string Name, TrackKind? Kind)
    {
        public override string ToString() => Name;
    }
}

/// <summary>A song in the library list.</summary>
public sealed class LibraryRow(LibraryTrack track, IReadOnlyList<LibraryCategory> categories, IReadOnlyDictionary<long, LibraryCategory>? byId = null)
{
    public string Ramp1 => Track.Ramp1 is { } ramp && ramp >= (Track.CueIn ?? 0)
        ? (ramp - (Track.CueIn ?? 0)).ToString("0.#") : "";

    internal static string TypeName(TrackKind kind) => kind switch
    {
        TrackKind.Jingle => L.T("Jingle"),
        TrackKind.Commercial => L.T("Commercial"),
        TrackKind.Programme => L.T("Program"),
        TrackKind.Voice => L.T("Voice track"),
        TrackKind.Stream => L.T("Stream"),
        TrackKind.Pause => L.T("Pause"),
        TrackKind.Sweeper => L.T("Sweeper"),
        TrackKind.Other => L.T("Other"),
        TrackKind.VariableDuration => L.T("Variable-duration file"),
        TrackKind.Podcast => L.T("Podcast"),
        TrackKind.Request => L.T("Request"),
        TrackKind.News => L.T("News"),
        TrackKind.Teaser => L.T("Teaser"),
        TrackKind.Weather => L.T("Weather"),
        TrackKind.Traffic => L.T("Traffic"),
        TrackKind.Package => L.T("Package"),
        TrackKind.Sound => L.T("Sound"),
        TrackKind.Trailer => L.T("Trailer"),
        TrackKind.Promo => L.T("Promo"),
        TrackKind.Sponsor => L.T("Sponsor"),
        TrackKind.Drop => L.T("Drop"),
        TrackKind.StationId => L.T("Station ID"),
        TrackKind.Bed => L.T("Bed"),
        TrackKind.Instrumental => L.T("Instrumental"),
        TrackKind.Show => L.T("Show"),
        TrackKind.Comedy => L.T("Comedy bit"),
        TrackKind.VoiceClip => L.T("Voice clip"),
        _ => L.T("Music"),
    };
    readonly LibraryCategory? _category = track.CategoryId is not { } own ? null
        : byId != null ? byId.GetValueOrDefault(own) : categories.FirstOrDefault(c => c.Id == own);

    public LibraryTrack Track { get; } = track;
    public long Id => Track.Id;
    public long? CategoryId => Track.CategoryId;
    public string Path => Track.Path;
    public string Title => Track.Title;
    public string Artist => Track.Artist.Length > 0 ? Track.Artist : "—";
    public string Length => Format.Duration(Track.Duration);
    public string Year => Track.Year is { } y and > 0 ? y.ToString() : "";
    /// <summary>Its own category, and "+2" when it is in two more.</summary>
    public string Category => _category == null ? "" : Track.AlsoIn.Count > 0 ? $"{_category.Name} +{Track.AlsoIn.Count}" : _category.Name;
    public bool HasCategory => Category.Length > 0;
    /// <summary>The title, marked ⏱ when the song has restrictions.</summary>
    public string ShownTitle => Track.Restrictions != null ? "⏱ " + Track.Title : Track.Title;
    /// <summary>The album, its tempo and energy, every category it is in (full names), and the file, on hover.</summary>
    public string Tip
    {
        get
        {
            var lines = new List<string>();
            lines.Add(L.F("Type: {0}", TypeName(Track.FileType)));
            if (Track.Album.Length > 0) lines.Add(Track.Album);
            if (Track.Tempo != null || Track.Energy != null)
                lines.Add(string.Join(" · ", new[] { Track.Tempo is { } t ? L.F("Tempo {0}", t) : null, Track.Energy is { } e ? L.F("Energy {0}", e) : null }.OfType<string>()));
            var all = (Track.CategoryId is { } own ? [own] : Array.Empty<long>()).Concat(Track.AlsoIn)
                .Select(id => CategoryTree.PathOf(categories, id)).Where(n => n.Length > 0).ToList();
            if (all.Count > 0) lines.Add(string.Join(", ", all));
            if (Track.Restrictions is { } r) lines.Add("⏱ " + Describe(r));
            lines.Add(Track.Path);
            return string.Join("\n", lines);
        }
    }
    /// <summary>A song's restrictions in words: "from 1/12 · until 6/1 · Mon–Fri · 07–19h · 2× a day".</summary>
    public static string Describe(SongRestrictions r)
    {
        var parts = new List<string>();
        if (r.From is { } from) parts.Add(L.F("from {0:d}", from));
        if (r.Until is { } until) parts.Add(L.F("until {0:d}", until));
        if (r.Days is { } days)
        {
            var names = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat;
            parts.Add(string.Join(" ", Enumerable.Range(0, 7).Where(i => days[i] == '1').Select(i => names.GetAbbreviatedDayName((DayOfWeek)((i + 1) % 7)))));
        }
        if (r.Hours is { } hours)
        {
            // Runs of hours: 07–19h, 22–23h
            var runs = new List<string>();
            for (int h = 0; h < 24; h++)
            {
                if (hours[h] != '1') continue;
                int end = h;
                while (end + 1 < 24 && hours[end + 1] == '1') end++;
                runs.Add(end == h ? $"{h:00}h" : $"{h:00}–{end:00}h");
                h = end;
            }
            parts.Add(string.Join(", ", runs));
        }
        if (r.MaxPerDay is { } d) parts.Add(L.F("{0}× a day", d));
        if (r.MaxPerWeek is { } w) parts.Add(L.F("{0}× a week", w));
        return string.Join(" · ", parts);
    }

    public IBrush CategoryBrush => _category?.Color is { } c && Color.TryParse(c, out var color) ? new SolidColorBrush(color) : new SolidColorBrush(Color.Parse("#4A5160"));
}
