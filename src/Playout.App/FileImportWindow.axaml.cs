using Avalonia.Controls;
using Playout.Library;

namespace Playout.App;

public partial class FileImportWindow : Window
{
    public FileImportWindow() => InitializeComponent();

    internal FileImportWindow(LibraryDb db, IReadOnlyList<string> paths, long? category = null) : this()
    {
        Localization.Apply(this);
        FilesLabel.Text = L.F("{0:N0} files to import", paths.Count);
        FilesList.ItemsSource = paths;
        CancelButton.Click += (_, _) => Close();
        CategoryBox.SelectionChanged += (_, _) =>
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
                CategoryBox.ItemsSource = choices.Prepend(none).ToList();
                ExtraCategories.ItemsSource = choices;
                CategoryBox.SelectedItem = choices.FirstOrDefault(c => c.Id == category) ?? none;
                ImportButton.IsEnabled = true;
            }
            catch (Exception ex) { StatusText.Text = L.F("Library unavailable: {0}", ex.Message); }
        };
        ImportButton.Click += async (_, _) =>
        {
            long? primary = (CategoryBox.SelectedItem as Choice)?.Id;
            var extra = ExtraCategories.SelectedItems?.OfType<Choice>().Select(c => c.Id).OfType<long>().ToArray() ?? [];
            importing = true;
            ImportButton.IsEnabled = CancelButton.IsEnabled = CategoryBox.IsEnabled = ExtraCategories.IsEnabled = false;
            StatusText.Text = L.T("Importing…");
            IReadOnlyList<string>? imported = null;
            try
            {
                imported = await Task.Run(() => LibraryScanner.ImportFiles(db, paths, primary, extra));
                if (imported.Count == 0) StatusText.Text = L.T("None of these files could be imported.");
            }
            catch (Exception ex) { StatusText.Text = L.F("The import stopped: {0}", ex.Message); }
            finally
            {
                importing = false;
                ImportButton.IsEnabled = CancelButton.IsEnabled = CategoryBox.IsEnabled = true;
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
