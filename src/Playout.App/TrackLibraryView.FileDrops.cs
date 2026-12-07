using Avalonia.Controls;
using Avalonia.Input;
using Playout.Library;

namespace Playout.App;

public partial class TrackLibraryView
{
    internal Func<Window, LibraryDb, Task<bool>>? AuthorizeDropImport { get; set; }

    void WireFileDrops()
    {
        AddHandler(DragDrop.DragOverEvent, FileDragOver);
        AddHandler(DragDrop.DropEvent, FileDrop);
        // Items in the open picker can be hosted in a separate popup.
        CategoryBox.ContainerPrepared += (_, e) =>
        {
            DragDrop.SetAllowDrop(e.Container, true);
            e.Container.RemoveHandler(DragDrop.DragOverEvent, FileDragOver);
            e.Container.RemoveHandler(DragDrop.DropEvent, FileDrop);
            e.Container.AddHandler(DragDrop.DragOverEvent, FileDragOver);
            e.Container.AddHandler(DragDrop.DropEvent, FileDrop);
        };
    }

    static void FileDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DroppedFiles.HasPaths(e.DataTransfer) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void FileDrop(object? sender, DragEventArgs e)
    {
        var paths = DroppedFiles.Paths(e.DataTransfer);
        if (paths.Length == 0) return;
        e.Handled = true;
        var target = (sender as ComboBoxItem)?.DataContext as FilterItem ?? CategoryBox.SelectedItem as FilterItem;
        if (sender is ComboBoxItem) CategoryBox.IsDropDownOpen = false;
        DropIntoLibrary(paths, target?.Filter.Id).Report();
    }

    internal async Task DropIntoLibrary(string[] paths, long? category)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || _service is not { } service) return;
        if (service.Db is not { } db)
        {
            DroppedFiles.Notify(owner, L.T("The library is unavailable."));
            return;
        }
        var files = await Task.Run(() => DroppedFiles.Expand(paths));
        if (files.Length == 0)
        {
            DroppedFiles.Notify(owner, L.T("No audio files were found in this drop."));
            return;
        }

        var (known, name) = await Task.Run(() => (db.FindFiles(files),
            category is { } id ? CategoryTree.PathOf(db.Categories(), id) : null));
        if (!ReferenceEquals(db, service.Db)) return;
        if (category != null && string.IsNullOrEmpty(name))
        {
            service.NotifyChanged();
            DroppedFiles.Notify(owner, L.T("The selected category no longer exists."));
            return;
        }
        var tracks = known.Values.DistinctBy(t => t.Id).ToArray();
        int duplicates = tracks.Length;
        if (category is { } target && !string.IsNullOrEmpty(name))
        {
            var add = tracks.Where(t => t.CategoryId != target && !t.AlsoIn.Contains(target)).ToArray();
            duplicates -= add.Length;
            if (add.Length > 0)
            {
                string message = add.Length == 1
                    ? L.F("Add “{0}” to “{1}”? Its current categories will be kept.", add[0].Title, name)
                    : L.F("Add {0:N0} tracks to “{1}”? Their current categories will be kept.", add.Length, name);
                if (await Dialogs.Confirm(owner, L.T("Add to category"), message, L.T("Add to category"), enterConfirms: false)
                    && ReferenceEquals(db, service.Db))
                {
                    int added = await Task.Run(() => db.AddToCategory(add.Select(t => t.Id), target));
                    service.NotifyChanged();
                    DroppedFiles.Notify(owner, L.F("{0:N0} tracks added to “{1}”.", added, name));
                }
            }
        }

        var unknown = files.Where(p => !known.ContainsKey(p)).ToArray();
        if (unknown.Length > 0 && ReferenceEquals(db, service.Db))
        {
            bool allowed = AuthorizeDropImport is { } authorize ? await authorize(owner, db) : CanEditCategories;
            if (allowed && ReferenceEquals(db, service.Db))
            {
                IReadOnlyList<string>? imported = null;
                if (category is not { } importCategory)
                    imported = await DroppedFiles.Import(owner, db, unknown);
                else
                {
                    string message = unknown.Length == 1
                        ? L.F("Import “{0}” into “{1}”?", Path.GetFileName(unknown[0]), name)
                        : L.F("Import {0:N0} files into “{1}”?", unknown.Length, name);
                    if (await Dialogs.Confirm(owner, L.T("Import into category"), message, L.T("Import"), enterConfirms: false)
                        && ReferenceEquals(db, service.Db))
                        imported = await Task.Run(() => LibraryScanner.ImportFiles(db, unknown, importCategory, []));
                }
                if (imported != null && ReferenceEquals(db, service.Db))
                {
                    if (imported.Count > 0) service.NotifyChanged();
                    DroppedFiles.Notify(owner, L.F("{0:N0} of {1:N0} files imported.", imported.Count, unknown.Length));
                }
            }
            else if (!allowed && AuthorizeDropImport == null)
                DroppedFiles.Notify(owner, L.T("Importing requires the Library permission."));
        }

        if (duplicates > 0)
            DroppedFiles.Notify(owner, !string.IsNullOrEmpty(name)
                ? L.F("{0:N0} tracks already in “{1}”.", duplicates, name)
                : L.F("{0:N0} tracks already in the library.", duplicates));
    }
}
