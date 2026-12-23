using Playout.Engine;

namespace Playout.App;

public partial class MainWindow
{
    PreviewPlayer? _airlitePreview;
    int _airlitePreviewDeck;

    void AirlitePfl(int deck, bool active)
    {
        if (!active && _airlitePreviewDeck != deck) return;
        if (active && (_locked || _editorOpen)) return;
        _airlitePreview?.Dispose();
        _airlitePreview = null;
        _airlitePreviewDeck = 0;
        if (!active || _engine is not { } engine) return;

        var track = _settings.DeckMode ? _queuedDecks.ElementAtOrDefault(deck - 1)
            : deck == 1 && _snapshot is { NextId: { } next } saved
                ? saved.Items.FirstOrDefault(t => t.Id == next) : null;
        if (track is not { IsStream: false, IsTake: false }) return;
        try
        {
            if (engine.OpenOffAirPreview(track.Path) is not { } preview) return;
            if (preview.PlayFrom(track.Start))
            {
                _airlitePreview = preview;
                _airlitePreviewDeck = deck;
            }
            else preview.Dispose();
        }
        catch (InvalidOperationException ex) { LastLog.Text = ex.Message; }
    }
}
