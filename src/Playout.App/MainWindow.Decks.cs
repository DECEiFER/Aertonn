using Playout.App.Controls;
using Playout.Engine;

namespace Playout.App;

public partial class MainWindow
{
    DeckPlayerView[] _deckPlayers = [];

    void WireDeckPlayers()
    {
        _deckPlayers = [DeckA, DeckB, DeckC];
        for (int i = 0; i < _deckPlayers.Length; i++)
        {
            var player = _deckPlayers[i];
            player.SetLabel(L.F("DECK {0}", (char)('A' + i)));
            player.SeekRequested += (id, position) => SeekOnAir(position, id).Report();
        }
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

    void UpdateDeckPlayers(Track? next)
    {
        if (_engine is not { } engine) return;
        int nextIndex = engine.NextDeckIndex;
        for (int i = 0; i < _deckPlayers.Length; i++)
        {
            var status = engine.GetDeckStatus(i);
            _deckPlayers[i].ShowTrack(status, i == nextIndex && status == null ? next : null, engine);
        }
    }
}
