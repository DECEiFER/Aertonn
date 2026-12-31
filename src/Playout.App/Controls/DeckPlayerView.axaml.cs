using Avalonia.Controls;
using Avalonia.Media;
using Playout.Engine;

namespace Playout.App.Controls;

public partial class DeckPlayerView : UserControl
{
    static readonly IBrush ActiveBorder = new SolidColorBrush(Color.Parse("#E5484D"));
    static readonly IBrush InactiveBorder = new SolidColorBrush(Color.Parse("#343A46"));
    static readonly IBrush DropBorder = new SolidColorBrush(Color.Parse("#7FB2FF"));

    long _playbackId;
    bool _isCurrent;
    bool _dropTarget;
    bool _showRequests = true;
    IBrush? _warning;
    Track? _track;

    public DeckPlayerView()
    {
        InitializeComponent();
        RequestLabel.Text = L.T("REQUEST");
        ScrollingWave.SeekRequested += Seek;
        OverviewWave.SeekRequested += Seek;
    }

    internal void SetLabel(int deck)
    {
        DeckLabel.Text = ((char)('A' + deck)).ToString();
        DeckBadge.Background = DeckLook.Deck(deck);
        ToolTip.SetTip(DeckBadge, L.F("DECK {0}", DeckLabel.Text));
    }

    internal double WaveformWindowSeconds { set => ScrollingWave.WindowSeconds = value; }

    internal event Action<double>? ZoomRequested
    {
        add => ScrollingWave.ZoomRequested += value;
        remove => ScrollingWave.ZoomRequested -= value;
    }

    internal void SetReducedMotion(bool reduced)
    {
        ScrollingWave.Mode = reduced ? WaveformMode.Overview : WaveformMode.Scrolling;
        ToolTip.SetTip(ScrollingWave, reduced ? null : L.T("Scroll to zoom the deck waveforms."));
        ScrollingWave.AnimatePlayhead = OverviewWave.AnimatePlayhead = !reduced;
        OverviewWave.IsVisible = !reduced;
        DeckLayout.RowDefinitions[3].Height = new GridLength(reduced ? 94 : 74);
        DeckLayout.RowDefinitions[4].Height = new GridLength(reduced ? 0 : 20);
    }

    internal void SetTextLayout(ScreenSettings settings)
    {
        Grid.SetRow(TrackTitle, settings.PlayerArtistFirst ? 2 : 1);
        Grid.SetRow(TrackArtist, settings.PlayerArtistFirst ? 1 : 2);
        TrackTitle.Classes.Set("muted", settings.PlayerArtistFirst);
        TrackArtist.Classes.Set("muted", !settings.PlayerArtistFirst);
        TrackTitle.FontSize = settings.PlayerTitleFontSize > 0 ? settings.PlayerTitleFontSize : 15;
        TrackArtist.FontSize = settings.PlayerArtistFontSize > 0 ? settings.PlayerArtistFontSize : 12;
        TrackTitle.FontWeight = settings.PlayerBoldTitle ? FontWeight.Bold : FontWeight.Normal;
        TrackArtist.FontWeight = settings.PlayerBoldArtist ? FontWeight.Bold : FontWeight.Normal;
        if (settings.DeckCounterFontSize > 0) TimeLabel.FontSize = Math.Clamp(settings.DeckCounterFontSize, 1, 36);
        else TimeLabel.ClearValue(TextBlock.FontSizeProperty);
        _showRequests = settings.ShowPlayerRequests;
        RequestBadge.IsVisible = _showRequests && RequestNote.IsRequest(_track);
    }

    internal void ApplyWaveformAppearance(ScreenSettings settings)
    {
        ScrollingWave.ApplyAppearance(settings);
        OverviewWave.ApplyAppearance(settings);
    }

    internal event Action<Guid, double>? SeekRequested;

    void Seek(double position)
    {
        if (_isCurrent && _track is { } track) SeekRequested?.Invoke(track.Id, position);
    }

    internal void HighlightDrop(bool highlight)
    {
        _dropTarget = highlight;
        UpdateBorder();
    }

    void UpdateBorder()
    {
        Frame.BorderBrush = _dropTarget ? DropBorder : _isCurrent ? ActiveBorder : InactiveBorder;
        WarningFrame.IsVisible = _warning != null && !_dropTarget;
        WarningFrame.BorderBrush = _warning;
    }

    internal void ShowTrack(PlayoutDeckStatus? status, Track? queued, PlayoutEngine? engine, bool next = false, IBrush? warning = null)
    {
        var track = status?.Track ?? queued;
        long id = status?.PlaybackId ?? 0;
        bool changed = id != _playbackId || track?.Id != _track?.Id;
        if (changed)
        {
            _playbackId = id;
            ScrollingWave.SetTrack(null, 0);
            OverviewWave.SetTrack(null, 0);
        }
        _track = track;

        _isCurrent = status?.IsCurrent == true;
        _warning = _isCurrent ? warning : null;
        (string label, IBrush? badge) = status switch
        {
            { State: PlayerState.Paused } => (L.T("PAUSED"), DeckLook.Paused),
            { IsCurrent: true } => (L.T("ON AIR"), DeckLook.OnAir),
            not null => (L.T("PLAYING OUT"), DeckLook.PlayingOut),
            _ when queued != null && next => (L.T("NEXT"), DeckLook.Next),
            _ when queued != null => (L.T("QUEUED"), DeckLook.Queued),
            _ => ("", null),
        };
        StateLabel.Text = label;
        StateBadge.Background = badge;
        StateBadge.IsVisible = badge != null;
        RequestBadge.IsVisible = _showRequests && RequestNote.IsRequest(track);
        UpdateBorder();
        TrackTitle.Text = track?.Title ?? L.T("Empty deck");
        TrackArtist.Text = string.IsNullOrWhiteSpace(track?.Artist) ? " " : track.Artist;

        double position = status?.Position ?? track?.Start ?? 0;
        double length = status?.Length ?? track?.Duration ?? 0;
        double end = status?.EffectiveEnd ?? Math.Min(track?.End ?? 0, length);
        TimeLabel.Text = track?.IsOpenEnded == true ? "∞" : end > 0 && double.IsFinite(end)
            ? Format.Countdown(Math.Ceiling(end - position)) : "";
        CueMarkers? markers = track is { IsStream: false } ? CueMarkers.For(track, 0) : null;
        if (markers is { } cues && status is { } playing)
            markers = cues with { CueOut = end, Mix = playing.MixAt ?? end, MixIsMarker = playing.MixAt != null && cues.MixIsMarker };

        bool seekable = _isCurrent && track is { IsStream: false };
        ScrollingWave.SeekOnDoubleClick = OverviewWave.SeekOnDoubleClick = seekable;
        bool advancing = status?.State == PlayerState.Playing;
        ScrollingWave.SetMarkers(markers);
        OverviewWave.SetMarkers(markers);
        ScrollingWave.UpdatePosition(position, advancing, changed);
        OverviewWave.UpdatePosition(position, advancing, changed);
        if (changed && track is { IsStream: false, IsTake: false } && engine != null)
            LoadWaveform(engine, track, length, id).Report();
    }

    async Task LoadWaveform(PlayoutEngine engine, Track track, double length, long id)
    {
        var wave = await engine.LoadWaveformAsync(track.Path);
        if (_playbackId != id || _track?.Id != track.Id) return;
        ScrollingWave.SetTrack(wave, length);
        OverviewWave.SetTrack(wave, length);
    }
}
