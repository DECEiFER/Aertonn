using Avalonia.Controls;
using Playout.Engine;
using Playout.Library;

namespace Playout.App;

public partial class FileImportWindow : Window
{
    public FileImportWindow() => InitializeComponent();

    internal FileImportWindow(LibraryDb db, IReadOnlyList<string> paths, long? categoryId = null) : this()
    {
        Localization.Apply(this);
        ImportTrackType.Load(TrackTypeBox);
        FilesLabel.Text = L.F("{0:N0} files to import", paths.Count);
        FilesList.ItemsSource = paths;
        ImportCueTagsBox.IsVisible = paths.Count > 1;
        CancelButton.Click += (_, _) => Close();
        CategoryBox.SelectionChanged += () =>
        {
            long? selected = (CategoryBox.SelectedItem as Choice)?.Id;
            ExtraCategories.IsEnabled = selected != null;
            if (selected == null) ExtraCategories.SelectedItems?.Clear();
            else if (ExtraCategories.SelectedItems?.OfType<Choice>().FirstOrDefault(c => c.Id == selected) is { } same)
                ExtraCategories.SelectedItems.Remove(same);
        };

        bool importing = false;
        Closing += (_, e) => e.Cancel = importing;
        Opened += async (_, _) =>
        {
            try
            {
                var categories = await Task.Run(db.Categories);
                var choices = CategoryTree.Flatten(categories).Select(x =>
                    new Choice(x.Category.Id, CategoryTree.PathOf(categories, x.Category.Id))).ToList();
                var none = new Choice(null, L.T("No category"));
                ExtraCategories.ItemsSource = choices;
                CategoryBox.SetItems(choices.Prepend(none), choices.FirstOrDefault(c => c.Id == categoryId) ?? none);
                ImportButton.IsEnabled = true;
            }
            catch (Exception ex) { StatusText.Text = L.F("Library unavailable: {0}", ex.Message); }
        };
        ImportButton.Click += async (_, _) =>
        {
            long? primary = (CategoryBox.SelectedItem as Choice)?.Id;
            var type = ImportTrackType.Selected(TrackTypeBox);
            var extra = ExtraCategories.SelectedItems?.OfType<Choice>().Select(c => c.Id).OfType<long>().ToArray() ?? [];
            importing = true;
            ImportButton.IsEnabled = CancelButton.IsEnabled = CategoryBox.IsEnabled = ExtraCategories.IsEnabled = false;
            TrackTypeBox.IsEnabled = ImportCueTagsBox.IsEnabled = SkipRamp1Box.IsEnabled = false;
            StatusText.Text = L.T("Importing…");
            IReadOnlyList<string>? imported = null;
            try
            {
                bool importCueTags = ImportCueTagsBox.IsVisible && ImportCueTagsBox.IsChecked == true;
                bool detectRamp1 = SkipRamp1Box.IsChecked != true;
                if (paths is [var path] && type != TrackKind.VariableDuration && await Task.Run(() => CueTags.Read(path)) != null)
                    importCueTags = await Dialogs.Confirm(this, L.T("Import cue points from file tags"),
                        L.F("Use the cue points stored in “{0}”?", Path.GetFileName(path)), L.T("Use cue points"), enterConfirms: false);
                imported = await Task.Run(() => LibraryScanner.ImportFiles(db, paths, primary, extra, type, importCueTags, detectRamp1));
                if (imported.Count == 0) StatusText.Text = L.T("None of these files could be imported.");
            }
            catch (Exception ex) { StatusText.Text = L.F("The import stopped: {0}", ex.Message); }
            finally
            {
                importing = false;
                ImportButton.IsEnabled = CancelButton.IsEnabled = CategoryBox.IsEnabled = true;
                TrackTypeBox.IsEnabled = ImportCueTagsBox.IsEnabled = SkipRamp1Box.IsEnabled = true;
                ExtraCategories.IsEnabled = primary != null;
            }
            if (imported is { Count: > 0 }) Close(imported);
        };
    }

    sealed record Choice(long? Id, string Name)
    {
        public override string ToString() => Name;
    }
}

internal sealed record ImportTrackType(TrackKind? Kind, string Name)
{
    public override string ToString() => Name;

    internal static void Load(ComboBox box)
    {
        var choices = Enum.GetValues<TrackKind>().Where(TrackClassifier.IsFileType)
            .Select(kind => new ImportTrackType(kind, LibraryRow.TypeName(kind))).OrderBy(x => x.Name);
        box.ItemsSource = choices.Prepend(new ImportTrackType(null, L.T("Automatic (from folder)"))).ToArray();
        box.SelectedIndex = 0;
    }

    internal static TrackKind? Selected(ComboBox box) => (box.SelectedItem as ImportTrackType)?.Kind;
}
