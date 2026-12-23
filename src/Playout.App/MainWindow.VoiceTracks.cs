using Avalonia.Platform.Storage;
using Playout.Engine;

namespace Playout.App;

public partial class MainWindow
{
    (Guid Before, Guid After)? VoiceTrackJoin(PlaylistRow? row)
    {
        if (_locked || _editorOpen || _engine == null || _snapshot is not { } snapshot ||
            row is not { IsPreview: false, IsPlaying: false, IsPlayed: false } ||
            row.Number < 1 || row.Number >= snapshot.Items.Count || snapshot.Items[row.Number - 1].Id != row.Id)
            return null;

        var before = snapshot.Items[row.Number - 1];
        var after = snapshot.Items[row.Number];
        return PlayoutEngine.CanInsertVoiceBetween(before, after) ? (before.Id, after.Id) : null;
    }

    async Task InsertPlaylistVoiceTrack()
    {
        if (_engine is not { } engine || VoiceTrackJoin(Playlist.SelectedItem as PlaylistRow) is not { } join) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("Insert voice track…"),
            FileTypeFilter = [new FilePickerFileType(L.T("Audio")) { Patterns = AudioFiles.Patterns }],
        });
        if (!_locked && files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            engine.InsertVoiceTrack(join.Before, join.After, path);
    }
}
