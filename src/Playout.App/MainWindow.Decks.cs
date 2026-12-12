using Avalonia.Input;
using Playout.App.Controls;
using Playout.Engine;

namespace Playout.App;

public partial class MainWindow
{
    DeckPlayerView[] _deckPlayers = [];
    PlaylistSnapshot? _deckQueueSnapshot;
    int _deckQueueStart = -1;
    readonly Track?[] _queuedDecks = new Track?[DeckOutputs.Count];

    void WireDeckPlayers()
    {
        _deckPlayers = [DeckA, DeckB, DeckC];
        for (int i = 0; i < _deckPlayers.Length; i++)
        {
            var player = _deckPlayers[i];
            int index = i;
            player.SetLabel(L.F("DECK {0}", (char)('A' + i)));
            player.SeekRequested += (id, position) => SeekOnAir(position, id).Report();
            player.ZoomRequested += SetDeckWaveformWindow;
            player.AddHandler(DragDrop.DragOverEvent, (_, e) =>
            {
                bool rows = e.DataTransfer.Contains(RowDragFormat);
                bool files = DroppedFiles.HasPaths(e.DataTransfer);
                bool accept = !_locked && (rows || files);
                e.DragEffects = accept ? (rows ? DragDropEffects.Move : DragDropEffects.Copy) : DragDropEffects.None;
                player.HighlightDrop(accept);
            });
            player.AddHandler(DragDrop.DragLeaveEvent, (_, _) => player.HighlightDrop(false));
            player.AddHandler(DragDrop.DropEvent, (_, e) =>
            {
                player.HighlightDrop(false);
                if (_locked || _engine is not { } engine) return;
                if (e.DataTransfer.TryGetValue(RowDragFormat) is { } ids)
                {
                    engine.QueueDeckRows(index, ids);
                    e.Handled = true;
                    return;
                }
                var paths = DroppedFiles.Paths(e.DataTransfer);
                if (paths.Length == 0) return;
                e.Handled = true;
                QueueDeckDrop(engine, index, paths).Report();
            });
        }
    }

    async Task QueueDeckDrop(PlayoutEngine engine, int index, string[] paths)
    {
        var files = await Task.Run(() => DroppedFiles.Expand(paths));
        if (files.Length == 0) { LastLog.Text = L.T("No audio files were found in this drop."); return; }
        engine.QueueDeckFiles(index, files);
    }

    void ApplyDeckView()
    {
        bool decks = _settings.DeckMode;
        if (DeckPlayers.IsVisible != decks)
        {
            _wavePlaybackId = -1;
            if (decks)
            {
                _nextWave = null;
                WaveMain.Upcoming = null;
                WaveMain.ClearPrevious();
                WaveMain.SetTrack(null, 0);
                WaveOverview.SetTrack(null, 0);
                WaveMain.UpdatePosition(0, playing: false);
                WaveOverview.UpdatePosition(0, playing: false);
            }
            else
            {
                foreach (var player in _deckPlayers) player.ShowTrack(null, null, null);
            }
        }
        DeckPlayers.IsVisible = decks;
        DeckWithCover.IsVisible = !decks;
    }

    void UpdateDeckPlayers(bool repeating)
    {
        if (_engine is not { } engine) return;
        int nextIndex = engine.NextDeckIndex;
        if (!ReferenceEquals(_deckQueueSnapshot, _snapshot) || _deckQueueStart != nextIndex)
        {
            _deckQueueSnapshot = _snapshot;
            _deckQueueStart = nextIndex;
            Array.Clear(_queuedDecks);
            if (_snapshot is { NextId: { } nextId } playlist)
            {
                bool upcoming = false;
                int queued = 0;
                foreach (var track in playlist.Items)
                {
                    if (!upcoming && track.Id != nextId) continue;
                    upcoming = true;
                    // Follow the same rotation as playback, including manual assignments and pauses.
                    int deck = track.AssignedDeck ?? nextIndex;
                    if (_queuedDecks[deck] == null)
                    {
                        _queuedDecks[deck] = track;
                        if (++queued == DeckOutputs.Count) break;
                    }
                    if (!track.IsPause) nextIndex = (deck + 1) % DeckOutputs.Count;
                }
            }
        }
        for (int i = 0; i < _deckPlayers.Length; i++)
        {
            var status = engine.GetDeckStatus(i);
            var queued = _queuedDecks[i];
            bool nextHere = !repeating && queued != null && queued.Id == _snapshot?.NextId;
            _deckPlayers[i].ShowTrack(status, queued, engine, nextHere);
        }
    }
}
