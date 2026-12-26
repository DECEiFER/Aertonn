using Avalonia.Platform.Storage;
using Playout.Engine;

namespace Playout.App;

public partial class MainWindow
{
    sealed record VoiceJoin(Track Before, Track After, Track? Existing);

    VoiceJoin? VoiceTrackJoin(PlaylistRow? row)
    {
        if (_locked || _editorOpen || _engine == null || _snapshot is not { } snapshot ||
            row is not { IsPreview: false, IsPlaying: false, IsPlayed: false } ||
            row.Number < 1 || row.Number >= snapshot.Items.Count || snapshot.Items[row.Number - 1].Id != row.Id)
            return null;

        var current = snapshot.Items[row.Number - 1];
        bool replacing = current is { Kind: TrackKind.Voice, FollowsPrevious: true, Lock: ItemLock.Free };
        if (replacing && row.Number < 2) return null;
        var before = replacing ? snapshot.Items[row.Number - 2] : current;
        var after = snapshot.Items[row.Number];
        return before.Id != snapshot.CurrentId && !snapshot.Played.Contains(before.Id) && !snapshot.Played.Contains(after.Id) &&
            PlayoutEngine.CanInsertVoiceBetween(before, after) ? new(before, after, replacing ? current : null) : null;
    }

    async Task InsertPlaylistVoiceTrack()
    {
        if (_engine is not { } engine || VoiceTrackJoin(Playlist.SelectedItem as PlaylistRow) is not { } join) return;
        _editorOpen = true;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = join.Existing == null ? L.T("Insert voice track…") : L.T("Replace voice track from file…"),
                FileTypeFilter = [new FilePickerFileType(L.T("Audio")) { Patterns = AudioFiles.Patterns }],
            });
            if (!_locked && files.FirstOrDefault()?.TryGetLocalPath() is { } path)
                engine.InsertVoiceTrack(join.Before.Id, join.After.Id, path, overlap: join.Existing?.Overlap ?? 0, replace: join.Existing?.Id);
        }
        finally { _editorOpen = false; }
    }

    string _voiceTrackInput = "";

    async Task RecordPlaylistVoiceTrack()
    {
        if (_engine is not { } engine || VoiceTrackJoin(Playlist.SelectedItem as PlaylistRow) is not { } join) return;
        if (engine.PreviewIsOnAir)
        {
            LastLog.Text = L.T("Choose a separate Preview output in Settings → Audio to listen off air.");
            return;
        }
        _editorOpen = true;
        try
        {
            string folder = string.IsNullOrWhiteSpace(_settings.VoiceTrackFolder)
                ? AppSettings.StationFile("voice-tracks") : _settings.VoiceTrackFolder;
            var window = new VoiceTrackWindow(SegueHost.For(engine),
                new SegueItem(join.Before.Path, join.Before.Display, join.Before.Kind),
                new SegueItem(join.After.Path, join.After.Display, join.After.Kind),
                folder, _voiceTrackInput.Length > 0 ? _voiceTrackInput : _settings.Mic?.Device ?? "");
            var take = await window.ShowDialog<VoiceTake?>(this);
            _voiceTrackInput = window.Input;
            if (take == null) return;
            string suffix = Guid.NewGuid().ToString("N")[..8];
            string name = $"VT {StationTime.Now:yyyy-MM-dd HHmmss}-{suffix}.mp3";
            string path = Path.Combine(Path.GetDirectoryName(take.File)!, name);
            File.Move(take.File, path);
            LastLog.Text = L.F("Voice track saved: {0}", path);
            if (!_locked)
                engine.InsertVoiceTrack(join.Before.Id, join.After.Id, SharedPaths.ToLibrary(path), take.Overlap, take.NextAt, join.Existing?.Id);
        }
        catch (Exception ex) { LastLog.Text = L.F("The voice track isn't saved: {0}", ex.Message); }
        finally { _editorOpen = false; }
    }
}
