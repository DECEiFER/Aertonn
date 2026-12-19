using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Playout.App.Controls;
using Playout.Library;

namespace Playout.App;

/// <summary>
/// Adds, renames, recolours, reorders and deletes the library's categories. Changes are saved to the library
/// straight away (other studios sharing it see them too).
/// </summary>
public partial class CategoriesWindow : PageWindow
{
    static readonly string[] Kinds = ["music", "jingle", "commercial", "other"];

    internal static readonly string[] Palette =
    [
        "#3E8EDE", "#2FA37A", "#D6A21E", "#B4232A", "#C2185B", "#7B5CC4",
        "#1F6F4A", "#E07B39", "#0097A7", "#6D7B8D", "#8D6E63", "#5C6BC0",
    ];

    readonly LibraryService? _service;
    readonly CategoryFolders? _folders;
    List<CategoryRow> _rows = new();
    string _color = Palette[0];
    readonly Dictionary<string, Button> _swatches = new();
    readonly ColorEditor _colorEditor;

    // Parameterless constructor for the XAML previewer.
    public CategoriesWindow() : this(null, null) { }

    internal CategoriesWindow(LibraryService? service, CategoryFolders? folders)
    {
        InitializeComponent();
        Localization.Apply(this);
        _service = service;
        _folders = folders;
        FoldersPanel.IsVisible = folders != null;
        AddFolderButton.Click += async (_, _) => await AddFolder();
        RemoveFolderButton.Click += async (_, _) => await RemoveFolder();
        FolderList.SelectionChanged += (_, _) => RemoveFolderButton.IsEnabled = FolderList.SelectedItem != null;
        ScanFoldersButton.Click += async (_, _) => await ScanFolders();

        _colorEditor = new ColorEditor(L.T("Color"), () => Palette[0], showLabel: false);
        _colorEditor.Changed += value => ShowColor(value ?? Palette[0], updateEditor: false);
        ColorChoices.Children.Insert(1, _colorEditor);
        foreach (var color in Palette)
        {
            var swatch = new Button { Background = new SolidColorBrush(Color.Parse(color)) };
            swatch.Classes.Add("swatch");
            swatch.Click += (_, _) => ShowColor(color);
            _swatches[color] = swatch;
            Swatches.Children.Add(swatch);
        }

        CategoryList.SelectionChanged += (_, _) => ShowSelected();
        AddChildButton.Click += async (_, _) => await AddCategory(Selected?.Category.Id);
        AddTopButton.Click += async (_, _) => await AddCategory(null);
        DeleteButton.Click += async (_, _) => await DeleteCategory();
        UpButton.Click += async (_, _) => await Move(-1);
        DownButton.Click += async (_, _) => await Move(1);
        ApplyButton.Click += async (_, _) => await SaveSelected();
        CloseButton.Click += (_, _) => Finish();
        Opened += async (_, _) => await Load(null);
        // A scan started by adding a folder: the songs counts follow when it ends.
        if (service != null)
        {
            bool wasScanning = service.IsScanning;
            void Changed()
            {
                // Raised on the UI thread: the scan's state as of this change.
                bool scanning = service.IsScanning;
                if (wasScanning && !scanning) Dispatcher.UIThread.Post(async () => await Load(Selected?.Category.Id, quiet: true));
                wasScanning = scanning;
            }
            service.Changed += Changed;
            Closed += (_, _) => service.Changed -= Changed;
        }
    }

    CategoryRow? Selected => CategoryList.SelectedItem as CategoryRow;

    IReadOnlyList<LibraryCategory> _all = [];

    /// <summary>Where a category can go: the top, or under any category but itself and those under it.</summary>
    sealed record ParentChoice(long? Id, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>Reads the categories (and how many songs each has) and selects <paramref name="selectId"/>.</summary>
    /// <summary>
    /// The categories again (changed elsewhere: an import, another computer), keeping the one selected — not while the
    /// selected one has changes not saved yet.
    /// </summary>
    public Task Refresh()
    {
        if (Selected is { } row && ((NameBox.Text?.Trim() ?? "") != row.Category.Name || _color != (row.Category.Color ?? Palette[0]))) return Task.CompletedTask;
        return Load(Selected?.Category.Id, quiet: true);
    }

    /// <param name="quiet">Leaves the status line as it is (a reload in the background).</param>
    async Task Load(long? selectId, bool quiet = false)
    {
        if (_service?.Db is not { } db)
        {
            StatusText.Text = _service?.Error ?? L.T("The library isn't open.");
            EditPanel.IsEnabled = false;
            return;
        }
        try
        {
            var (categories, counts, rules) = await Task.Run(() => (db.Categories(), db.CategoryCounts(), _folders?.Rules() ?? new()));
            _all = categories;
            // A category's songs with those of the categories under it (as choosing it anywhere takes them in).
            _rows = CategoryTree.Flatten(categories)
                .Select(x => new CategoryRow(x.Category, CategoryTree.WithDescendants(categories, [x.Category.Id]).Sum(id => counts.GetValueOrDefault(id)),
                    rules.Count(r => r.Value == x.Category.Id), x.Depth, counts.GetValueOrDefault(x.Category.Id))).ToList();
            long? keep = selectId ?? Selected?.Category.Id;
            CategoryList.ItemsSource = _rows;
            CategoryList.SelectedItem = _rows.FirstOrDefault(r => r.Category.Id == keep) ?? _rows.FirstOrDefault();
            if (!quiet) StatusText.Text = L.F("{0} categories", _rows.Count);
        }
        catch (Exception ex)
        {
            StatusText.Text = L.F("Library unavailable: {0}", ex.Message);
        }
        ShowSelected();
    }

    void ShowSelected()
    {
        ErrorText.Text = "";
        var row = Selected;
        EditPanel.IsEnabled = row != null;
        // The station's eight top-level categories: only their colour (and folders) change.
        bool isFixed = row?.Category.IsFixed == true;
        DeleteButton.IsEnabled = row != null && !isFixed;
        AddChildButton.IsEnabled = row != null;
        NameBox.IsEnabled = ParentBox.IsEnabled = KindBox.IsEnabled = !isFixed;
        FixedPanel.IsVisible = isFixed;
        if (FixedCategories.ByRole(row?.Category.Role) is { } f)
            FixedNote.Text = L.F("{0}: {1}. One of the station's eight categories: it can't be renamed, moved or deleted. Put your own categories under it (New under it), or beside it (New at the top).",
                f.Name, L.T(f.Help));
        var siblings = row == null || isFixed ? [] : Siblings(row);
        int index = row == null ? -1 : siblings.IndexOf(row);
        UpButton.IsEnabled = index > 0;
        DownButton.IsEnabled = index >= 0 && index < siblings.Count - 1;
        if (row == null) return;
        NameBox.Text = row.Category.Name;
        var inside = CategoryTree.WithDescendants(_all, [row.Category.Id]);
        var parents = new List<ParentChoice>();
        parents.Add(new ParentChoice(null, L.T("(top level)")));
        parents.AddRange(_rows.Where(r => !inside.Contains(r.Category.Id)).Select(r => new ParentChoice(r.Category.Id, CategoryTree.PathOf(_all, r.Category.Id))));
        ParentBox.ItemsSource = parents;
        ParentBox.SelectedItem = parents.FirstOrDefault(p => p.Id == row.Category.ParentId) ?? parents[0];
        KindBox.SelectedIndex = Math.Max(0, Array.IndexOf(Kinds, row.Category.Kind));
        ShowErc(row.Category);
        ShowColor(row.Category.Color ?? Palette[0]);
        ShowFolders();
    }

    // ───────────────────────── ERC ─────────────────────────

    /// <summary>An ERC default in a list: what it shows and what it sets (null: as the category above says).</summary>
    sealed record ErcChoice(string Label, object? Value)
    {
        public override string ToString() => Label;
    }

    List<ErcCountry>? _ercCountries;

    void ShowErc(LibraryCategory category)
    {
        _ercCountries ??= _service?.Db is { } db ? TryCountries(db) : Erc.DefaultCountries();
        var above = new ErcChoice(L.T("As the category above"), null);
        var portuguese = new List<ErcChoice> { above, new(L.T("Portuguese music"), true), new(L.T("Not Portuguese music"), false) };
        ErcPortugueseBox.ItemsSource = portuguese;
        ErcPortugueseBox.SelectedItem = portuguese.FirstOrDefault(c => Equals(c.Value, category.ErcPortuguese)) ?? above;
        var languages = new List<ErcChoice> { above };
        languages.AddRange(ErcSongWindow.Languages.Select(l => new ErcChoice($"{L.T(l.Name)} · {l.Code}", l.Code)));
        if (category.ErcLanguage is { Length: > 0 } own && languages.All(l => !Equals(l.Value, own))) languages.Add(new ErcChoice(own, own));
        ErcLanguageBox.ItemsSource = languages;
        ErcLanguageBox.SelectedItem = languages.FirstOrDefault(c => Equals(c.Value, category.ErcLanguage)) ?? above;
        var countries = new List<ErcChoice> { above };
        countries.AddRange(_ercCountries.Select(c => new ErcChoice($"{c.Name} · {c.Code}", c.Code)));
        if (category.ErcNationality is { Length: > 0 } code && countries.All(c => !Equals(c.Value, code))) countries.Add(new ErcChoice(L.F("Code {0}", code), code));
        ErcCountryBox.ItemsSource = countries;
        ErcCountryBox.SelectedItem = countries.FirstOrDefault(c => Equals(c.Value, category.ErcNationality)) ?? above;
    }

    static List<ErcCountry> TryCountries(LibraryDb db)
    {
        try { return new StationStore(db).Load().Settings?.ErcCountries is { Count: > 0 } list ? list : Erc.DefaultCountries(); }
        catch { return Erc.DefaultCountries(); }
    }

    // ───────────────────────── Folders ─────────────────────────

    void ShowFolders()
    {
        if (_folders == null) return;
        FolderList.ItemsSource = Selected is { } row
            ? _folders.Rules().Where(r => r.Value == row.Category.Id).Select(r => r.Key).Order(StringComparer.CurrentCultureIgnoreCase).ToList()
            : null;
    }

    /// <summary>The selected category's folders scanned now: songs added there since come into the library (and into it).</summary>
    async Task ScanFolders()
    {
        if (_service == null || _folders == null || Selected is not { } row) return;
        var folders = _folders.Rules().Where(r => r.Value == row.Category.Id).Select(r => r.Key).ToList();
        if (folders.Count == 0) { StatusText.Text = L.T("This category has no folders: add one first."); return; }
        if (_service.IsScanning) { StatusText.Text = L.T("A scan is running already: wait for it to finish."); return; }
        void Show(string message) => StatusText.Text = message;
        _service.Message += Show;
        ScanFoldersButton.IsEnabled = false;
        try { await _service.ScanAsync(folders, onlyThese: true); }
        finally
        {
            _service.Message -= Show;
            ScanFoldersButton.IsEnabled = true;
        }
    }

    /// <summary>A folder whose songs go in the selected category (now, and the new ones a scan finds there).</summary>
    async Task AddFolder()
    {
        if (_folders == null || Selected is not { } row || _service?.Db is not { } db) return;
        var picked = await Storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            { Title = L.F("Folder for {0}", row.Category.Name), AllowMultiple = true });
        var paths = picked.Select(f => f.TryGetLocalPath()).OfType<string>().Select(p => SharedPaths.ToLibrary(p.TrimEnd('/', '\\'))).ToList();
        if (paths.Count > 0) await AddFolders(row, db, paths);
    }

    async Task AddFolders(CategoryRow row, LibraryDb db, List<string> paths)
    {
        if (_folders == null || _service == null) return;
        int count = 0;
        try
        {
            foreach (var path in paths)
            {
                _folders.Set(path, row.Category.Id);
                _folders.EnsureScanned(path);
                count += await Task.Run(() => db.SetFolderCategory(path, row.Category.Id));
            }
            _folders.Saved();
        }
        catch (Exception ex)
        {
            ErrorText.Text = L.F("Not saved: {0}", ex.Message);
            return;
        }
        await Load(row.Category.Id);
        _service.NotifyChanged();
        StatusText.Text = L.F("{0}: {1} in it now; the library is scanning the folder for the rest.", row.Category.Name, Plural(count, "{0} song", "{0} songs"));
    }

    async Task RemoveFolder()
    {
        if (_folders == null || Selected is not { } row || FolderList.SelectedItem is not string path || _service?.Db is not { } db) return;
        int count;
        try
        {
            count = await Task.Run(() => db.RemoveFolderCategory(path, row.Category.Id));
            _folders.Set(path, null);
            _folders.Saved();
        }
        catch (Exception ex)
        {
            ErrorText.Text = L.F("Not saved: {0}", ex.Message);
            return;
        }
        await Load(row.Category.Id);
        _service.NotifyChanged();
        StatusText.Text = L.F("{0}: {1} taken out of the category", Path.GetFileName(path), Plural(count, "{0} song", "{0} songs"));
    }

    static string Plural(int n, string one, string many) => L.F(n == 1 ? one : many, n);

    void ShowColor(string color, bool updateEditor = true)
    {
        _color = color;
        if (updateEditor) _colorEditor.Show(color);
        foreach (var (c, swatch) in _swatches) swatch.Classes.Set("chosen", c.Equals(color, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Runs a change on the library, then reloads the list and tells the library panel.</summary>
    async Task<bool> Change(Action<LibraryDb> change, long? selectId = null)
    {
        if (_service?.Db is not { } db) return false;
        try
        {
            await Task.Run(() => change(db));
        }
        catch (Exception ex)
        {
            ErrorText.Text = IsDuplicate(ex) ? L.T("There is already a category with this name.") : L.F("Not saved: {0}", ex.Message);
            return false;
        }
        await Load(selectId);
        _service.NotifyChanged();
        return true;
    }

    static bool IsDuplicate(Exception ex) =>
        ex.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("Duplicate", StringComparison.OrdinalIgnoreCase);

    async Task SaveSelected()
    {
        if (Selected is not { } row) return;
        string name = NameBox.Text?.Trim() ?? "";
        if (name.Length == 0)
        {
            ErrorText.Text = L.T("Give the category a name.");
            return;
        }
        long? parent = (ParentBox.SelectedItem as ParentChoice)?.Id;
        if (_rows.Any(r => r != row && r.Category.ParentId == parent && r.Category.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            ErrorText.Text = L.T("There is already a category with this name.");
            return;
        }
        var updated = new LibraryCategory
        {
            Id = row.Category.Id,
            ParentId = parent,
            Name = name,
            Kind = Kinds[Math.Max(0, KindBox.SelectedIndex)],
            Color = _color,
            SortOrder = row.Category.SortOrder,
            ErcPortuguese = (ErcPortugueseBox.SelectedItem as ErcChoice)?.Value as bool?,
            ErcLanguage = (ErcLanguageBox.SelectedItem as ErcChoice)?.Value as string,
            ErcNationality = (ErcCountryBox.SelectedItem as ErcChoice)?.Value as string,
        };
        if (await Change(db => db.UpdateCategory(updated), row.Category.Id)) StatusText.Text = L.F("Saved {0}", name);
    }

    /// <summary>A new category at the top, or under <paramref name="parentId"/> (with its kind and colour).</summary>
    async Task AddCategory(long? parentId)
    {
        var parent = _all.FirstOrDefault(c => c.Id == parentId);
        string name = L.T("New category");
        for (int i = 2; _rows.Any(r => r.Category.ParentId == parentId && r.Category.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); i++)
            name = L.F("New category {0}", i);
        // A colour not used yet, if there is one.
        string color = parent?.Color
            ?? Palette.FirstOrDefault(p => _rows.All(r => !p.Equals(r.Category.Color, StringComparison.OrdinalIgnoreCase))) ?? Palette[0];
        long id = 0;
        if (!await Change(db => id = db.AddCategory(name, parent?.Kind ?? "music", color, parentId))) return;
        await Load(id);
        NameBox.Focus();
        NameBox.SelectAll();
    }

    async Task DeleteCategory()
    {
        if (Selected is not { } row || _service?.Db is not { } db) return;
        // Its songs that are in no other category leave the library (their files stay); the ones also in another
        // category stay there; the categories under it move up with theirs.
        List<(long Id, string Path)> only;
        int onDisk;
        try
        {
            only = await Task.Run(() => db.SongsOnlyIn(row.Category.Id));
            onDisk = await Task.Run(() => only.Count(s => SharedPaths.FileExists(s.Path)));
        }
        catch (Exception ex)
        {
            ErrorText.Text = L.F("Not saved: {0}", ex.Message);
            return;
        }
        int elsewhere = Math.Max(0, row.Own - only.Count);
        var lines = new List<string>
        {
            only.Count switch
            {
                0 => L.T("No song is only in it."),
                1 => L.T("The 1 song that is only in it leaves the library (its file isn't deleted)."),
                _ => L.F("The {0:N0} songs that are only in it leave the library (their files aren't deleted).", only.Count),
            },
        };
        if (elsewhere > 0) lines.Add(elsewhere == 1 ? L.T("1 song also in another category stays there.") : L.F("{0:N0} songs also in another category stay there.", elsewhere));
        if (_rows.Any(r => r.Category.ParentId == row.Category.Id)) lines.Add(L.T("The categories under it move up to where it is now."));
        if (onDisk > 0) lines.Add(L.T("Files still in a scanned folder come back at the next scan, in the category of their folder: move or delete them on disk too."));
        if (!await Dialogs.Confirm(DialogOwner, L.T("Delete category"), L.F("Delete \"{0}\"?", row.Category.Name) + "\n\n" + string.Join("\n", lines), L.T("Delete"))) return;
        int index = _rows.IndexOf(row);
        long? next = _rows.ElementAtOrDefault(index + 1)?.Category.Id ?? _rows.ElementAtOrDefault(index - 1)?.Category.Id;
        int removed = 0;
        if (await Change(d => removed = d.DeleteCategoryAndSongs(row.Category.Id), next))
            StatusText.Text = removed == 0 ? L.F("Deleted {0}", row.Category.Name) : L.F("Deleted {0}; {1} taken out of the library", row.Category.Name, Plural(removed, "{0} song", "{0} songs"));
    }

    /// <summary>The categories beside it (at the top: the station's own, after the eight fixed ones, which keep their order).</summary>
    List<CategoryRow> Siblings(CategoryRow row) => _rows.Where(r => r.Category.ParentId == row.Category.ParentId && !r.Category.IsFixed).ToList();

    /// <summary>Moves the selected category up or down among its siblings; their order is saved as 1, 2, 3….</summary>
    async Task Move(int by)
    {
        if (Selected is not { } row) return;
        var siblings = Siblings(row);
        int index = siblings.IndexOf(row), to = index + by;
        if (to < 0 || to >= siblings.Count) return;
        var order = siblings.Select(r => r.Category).ToList();
        (order[index], order[to]) = (order[to], order[index]);
        var changed = new List<LibraryCategory>();
        int first = row.Category.ParentId == null ? FixedCategories.All.Count + 1 : 1; // at the top, after the eight
        for (int i = 0; i < order.Count; i++)
        {
            if (order[i].SortOrder == first + i) continue;
            order[i].SortOrder = first + i;
            changed.Add(order[i]);
        }
        await Change(db => { foreach (var c in changed) db.UpdateCategory(c); }, row.Category.Id);
    }
}

/// <summary>
/// The folders whose songs go in a category (folder → category id, in the library database), and how the editor makes
/// sure the library scans a folder it adds, saves, and starts a scan.
/// </summary>
sealed class CategoryFolders(Func<Dictionary<string, long>> rules, Action<string, long?> set, Action<string> ensureScanned, Action saved)
{
    public Func<Dictionary<string, long>> Rules { get; } = rules;
    /// <summary>Gives a folder to a category, or (null) takes it away.</summary>
    public Action<string, long?> Set { get; } = set;
    public Action<string> EnsureScanned { get; } = ensureScanned;
    public Action Saved { get; } = saved;
}

/// <summary>A category in the editor's list.</summary>
public sealed class CategoryRow(LibraryCategory category, int count, int folders = 0, int depth = 0, int? own = null)
{
    /// <summary>Its own songs (<see cref="Count"/> also has those of the categories under it).</summary>
    public int Own { get; } = own ?? count;
    /// <summary>Sub-categories are shown indented under theirs.</summary>
    public Avalonia.Thickness Indent { get; } = new(18 * depth, 0, 0, 0);
    public LibraryCategory Category { get; } = category;
    public int Count { get; } = count;
    public string Name => Category.IsFixed ? Category.Name + "  🔒" : Category.Name;
    public string KindText => (Category.Kind switch
    {
        "jingle" => L.T("Jingle"),
        "commercial" => L.T("Commercial"),
        "other" => L.T("Other"),
        _ => L.T("Music"),
    }) + (folders == 0 ? "" : " · " + (folders == 1 ? L.T("1 folder") : L.F("{0} folders", folders)));
    public string CountText => Count == 1 ? L.T("1 song") : L.F("{0:N0} songs", Count);
    public IBrush Brush { get; } = Color.TryParse(category.Color, out var c) ? new SolidColorBrush(c) : new SolidColorBrush(Color.Parse("#4A5160"));
}
