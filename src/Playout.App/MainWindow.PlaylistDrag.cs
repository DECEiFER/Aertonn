using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Playout.App;

public partial class MainWindow
{
    void WirePlaylistRowDrag()
    {
        IPointer? pointer = null;
        Point start = default;
        Guid[] ids = [];
        int deck = -1;

        Playlist.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (_reorderingPlaylist) return;
            pointer = null;
            if (e.GetCurrentPoint(Playlist).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
                e.Source is not Visual source || source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not PlaylistRow row ||
                !CanMovePlaylistRow(row) || source.FindAncestorOfType<Button>(includeSelf: true) != null) return;
            var selection = Playlist.SelectedItems?.OfType<PlaylistRow>().Where(CanMovePlaylistRow).ToList() ?? [];
            ids = selection.Contains(row) ? selection.Select(item => item.Id).ToArray() : [row.Id];
            pointer = e.Pointer;
            start = e.GetPosition(this);
        }, RoutingStrategies.Tunnel);

        AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (e.Pointer != pointer) return;
            if (_locked || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { FinishDrag(); return; }
            if (!_reorderingPlaylist)
            {
                var distance = e.GetPosition(this) - start;
                if (Math.Abs(distance.X) < 6 && Math.Abs(distance.Y) < 6) return;
                // Keep the pointer gesture in this window so the playlist still receives wheel input.
                _reorderingPlaylist = true;
                e.Pointer.Capture(Playlist);
            }

            int nextDeck = DeckAt(e);
            if (nextDeck != deck)
            {
                if (deck >= 0) _deckPlayers[deck].HighlightDrop(false);
                if (nextDeck >= 0) _deckPlayers[nextDeck].HighlightDrop(true);
                deck = nextDeck;
            }
            if (_playlistScroll is { } scroll && new Rect(scroll.Viewport).Contains(e.GetPosition(scroll)))
                UpdatePlaylistDrop(e.GetPosition(scroll));
            else EndPlaylistDrop();
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.Pointer != pointer || e.InitialPressMouseButton != MouseButton.Left) return;
            if (!_reorderingPlaylist) { pointer = null; return; }
            if (!_locked && _engine is { } engine)
            {
                if (_playlistScroll is { } scroll && new Rect(scroll.Viewport).Contains(e.GetPosition(scroll)))
                {
                    int insertAt = EngineIndex(DropIndex(e.GetPosition(scroll)));
                    if (insertAt >= FirstUpcomingIndex()) engine.Move(ids, insertAt);
                }
                else if (DeckAt(e) is >= 0 and var targetDeck) engine.QueueDeckRows(targetDeck, ids);
            }
            FinishDrag();
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        Playlist.AddHandler(PointerCaptureLostEvent, (_, e) =>
        {
            if (_reorderingPlaylist && e.Source == Playlist) FinishDrag();
        }, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!_reorderingPlaylist || e.Key != Key.Escape) return;
            FinishDrag();
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        int DeckAt(PointerEventArgs e)
        {
            var target = this.GetVisualAt(e.GetPosition(this))?.FindAncestorOfType<Controls.DeckPlayerView>(includeSelf: true);
            return target == null ? -1 : Array.IndexOf(_deckPlayers, target);
        }

        void FinishDrag()
        {
            var active = pointer;
            pointer = null;
            if (!_reorderingPlaylist) return;
            _reorderingPlaylist = false;
            if (active?.Captured == Playlist) active.Capture(null);
            if (deck >= 0) _deckPlayers[deck].HighlightDrop(false);
            deck = -1;
            EndPlaylistDrop();
            if (_follow) ScrollToPlaying();
        }
    }
}
