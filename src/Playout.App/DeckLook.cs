using Avalonia.Media;

namespace Playout.App;

internal static class DeckLook
{
    static readonly IBrush[] Decks = [Brush("#246A51"), Brush("#895027"), Brush("#345D94")];

    public static IBrush OnAir { get; } = Brush("#20694B");
    public static IBrush Next { get; } = Brush("#775616");
    public static IBrush Queued { get; } = Brush("#2B4767");
    public static IBrush Paused { get; } = Brush("#923D49");
    public static IBrush PlayingOut { get; } = Brush("#514567");
    public static IBrush Stopped { get; } = Brush("#3A3F4B");

    public static IBrush Deck(int index) => Decks[index];

    static IBrush Brush(string color) => new SolidColorBrush(Color.Parse(color));
}
