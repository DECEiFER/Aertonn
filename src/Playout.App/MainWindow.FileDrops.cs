using Avalonia.Controls;
using Playout.Library;

namespace Playout.App;

public partial class MainWindow
{
    internal async Task DropIntoPlaylist(string[] paths, int index, Guid? before, Guid? after)
    {
        if (_engine is not { } engine) return;
        var db = _library.Db;
        if (!_settings.ImportPlaylistDrops || db == null)
        {
            AddPaths(paths, index, analyze: true, before: before, after: after, upcomingOnly: true);
            return;
        }
        var files = await Task.Run(() => DroppedFiles.Expand(paths));
        if (files.Length == 0)
        {
            DroppedFiles.Notify(this, L.T("No audio files were found in this drop."));
            return;
        }
        var known = await Task.Run(() => db.FindFiles(files));
        if (!ReferenceEquals(db, _library.Db)) return;
        var unknown = files.Where(p => !known.ContainsKey(p)).ToArray();
        IReadOnlyList<string>? imported = null;
        if (unknown.Length > 0 && await AuthorizeDropImport(this, db))
            imported = await DroppedFiles.Import(this, db, unknown);
        if (!ReferenceEquals(db, _library.Db)) return;
        if (imported is { Count: > 0 }) _library.NotifyChanged();

        var ready = new HashSet<string>(known.Keys, known.Comparer);
        if (imported != null) ready.UnionWith(imported);
        // Keep the drop's order even when some files needed an import first.
        if (ready.Count > 0)
        {
            var queued = files.Where(ready.Contains).ToArray();
            engine.AddFiles(queued, index, before, after, upcomingOnly: true);
            engine.AnalyzeImportedFiles(queued);
        }
    }

    async Task<bool> AuthorizeDropImport(Window owner, LibraryDb db)
    {
        if (!ReferenceEquals(db, _library.Db)) return false;
        if (_singleOperator || _user?.Can(Permission.Library) == true) return true;
        var login = new LoginWindow(db, AppInfo.ImportName, Permission.Library, L.T("Log in to import into the library."), _settings.StationName);
        return await login.ShowDialog<SintonizaUser?>(owner) != null && ReferenceEquals(db, _library.Db);
    }
}
