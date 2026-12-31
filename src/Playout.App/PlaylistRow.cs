using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Playout.App.Controls;
using Playout.Engine;

namespace Playout.App;

/// <summary>One playlist line in the UI. Rows are reused across engine snapshots so selection and scroll survive.</summary>
public sealed class PlaylistRow : INotifyPropertyChanged
{
    public PlaylistRow(Track track) => _track = track;

    Track _track;
    /// <summary>The engine replaces the item when its cue points or exact length change; the row stays.</summary>
    public Track Track
    {
        get => _track;
        set
        {
            if (Equals(_track, value)) return;
            bool kindChanged = _track.Kind != value.Kind;
            _track = value;
            foreach (var name in new[] { nameof(Track), nameof(Title), nameof(Artist), nameof(HasArtist), nameof(Length), nameof(Intro), nameof(Intro2), nameof(Intro3), nameof(BitratePath), nameof(HasCues), nameof(ShowCueEditor), nameof(CanPreviewEnd), nameof(CanEditRequest), nameof(ShowEventTag), nameof(HasEvent), nameof(EventTag), nameof(EventTip), nameof(IsLocked), nameof(LockTip), nameof(IsTimed), nameof(TimedTip), nameof(IsAdBreak), nameof(IsJingleRow), nameof(IsProgramme), nameof(IsStreamRow), nameof(IsPause) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            if (kindChanged)
            {
                foreach (var name in new[] { nameof(IsMusic), nameof(IsJingle), nameof(IsCommercial), nameof(IsStream) })
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
                foreach (var name in new[] { nameof(TrackTypeName), nameof(MusicGlyph), nameof(JingleGlyph), nameof(CommercialGlyph),
                    nameof(StreamGlyph), nameof(VoiceGlyph), nameof(PauseGlyph), nameof(AudioGlyph) })
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            }
            TextLayoutChanged();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PlaylistMarker)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasPlaylistMarker)));
        }
    }

    public Guid Id => Track.Id;
    public string? PlaylistMarker => Track.PlaylistMarker;
    public bool HasPlaylistMarker => !string.IsNullOrWhiteSpace(PlaylistMarker);

    /// <summary>
    /// A scheduled event or break shown ahead, where it will play: not in the engine's playlist yet (it is put there
    /// when it is due), so it can't be played, moved or removed from here.
    /// </summary>
    public bool IsPreview { get; init; }
    public string Title => Track.Title;
    /// <summary>
    /// The second line: the artist (a stream: its address). An advert: its advertiser. The first item of a scheduled
    /// break or event with a latest start: how it starts.
    /// </summary>
    public string Artist
    {
        get
        {
            if (IsPreview) return Track.Artist;
            string text = Track.IsPause ? L.T("Pause: no sound, the presenter talks") : Track.IsStream ? Track.Path : Track.Kind == TrackKind.Commercial && Track.Advertiser is { } a ? a : Track.Artist;
            if (Track.StartBy is { } by)
            {
                string how = Track.Backtime ? L.F("timed to start at {0:HH:mm:ss} and end on time", StationTime.FromUtc(by)) : L.F("can wait until {0:HH:mm:ss}", StationTime.FromUtc(by));
                text = text.Length > 0 ? $"{text} · {how}" : how;
            }
            return text;
        }
    }
    public bool HasArtist => !string.IsNullOrWhiteSpace(Artist);
    IBrush? _onAirBackground;
    public IBrush? OnAirBackground { get => _activeRamp == 0 ? _onAirBackground : RampBackgrounds[_activeRamp - 1]; internal set => Set(ref _onAirBackground, value); }
    IBrush? _playlistBackground;
    public IBrush? PlaylistBackground { get => _playlistBackground; internal set => Set(ref _playlistBackground, value); }
    bool _artistFirst, _boldArtist, _boldTitle;
    int _artistSize = 12, _titleSize = 14;
    bool ArtistOnTop => _artistFirst && !IsPreview && !IsTimed && !IsCommercial && !Track.IsStream &&
        !string.IsNullOrWhiteSpace(Track.Artist);
    public string PrimaryText => ArtistOnTop ? Track.Artist : Title;
    public string SecondaryText => ArtistOnTop ? Title : Artist;
    public bool HasSecondaryText => !string.IsNullOrWhiteSpace(SecondaryText);
    public double PrimaryFontSize => ArtistOnTop ? _artistSize : _titleSize;
    public double SecondaryFontSize => ArtistOnTop ? _titleSize : _artistSize;
    public FontWeight PrimaryFontWeight => (ArtistOnTop ? _boldArtist : _boldTitle)
        ? FontWeight.Bold : IsPlaying ? FontWeight.SemiBold : FontWeight.Normal;
    public FontWeight SecondaryFontWeight => (ArtistOnTop ? _boldTitle : _boldArtist) ? FontWeight.Bold : FontWeight.Normal;

    internal void ApplyTextLayout(ScreenSettings settings)
    {
        var layout = (settings.PlaylistArtistFirst, settings.PlaylistBoldArtist, settings.PlaylistBoldTitle,
            Math.Clamp(settings.PlaylistArtistFontSize, 10, 22), Math.Clamp(settings.PlaylistTitleFontSize, 10, 22));
        if ((_artistFirst, _boldArtist, _boldTitle, _artistSize, _titleSize) == layout) return;
        (_artistFirst, _boldArtist, _boldTitle, _artistSize, _titleSize) = layout;
        TextLayoutChanged();
    }

    void TextLayoutChanged()
    {
        foreach (var name in new[] { nameof(PrimaryText), nameof(SecondaryText), nameof(HasSecondaryText),
            nameof(PrimaryFontSize), nameof(SecondaryFontSize), nameof(PrimaryFontWeight), nameof(SecondaryFontWeight) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
    /// <summary>On-air length, Cue In to Cue Out; ∞ for a stream that plays until Stop or Next.</summary>
    public string Length => Track.IsOpenEnded ? "∞" : Format.Duration(Track.PlayLength);
    public string Intro => RampSeconds(Track.Cues?.Intro);
    public string Intro2 => RampSeconds(Track.Cues?.Intro2);
    public string Intro3 => RampSeconds(Track.Cues?.Intro3);
    string RampSeconds(double? cue) => cue is { } time && time >= Track.Start ? (time - Track.Start).ToString("0.#") : "";
    public string? BitratePath => Track.IsStream || Track.IsTake || Track.IsPause ? null : Track.Path;
    bool? _endingOverride;
    public bool? EndingOverride { get => _endingOverride; internal set => Set(ref _endingOverride, value); }
    public bool HasCues => Track.Cues != null;
    public bool ShowCueEditor => HasCues && !IsPreview && !Track.IsStream;
    public bool CanPreviewEnd => !IsPreview && !Track.IsStream && !Track.IsPause && !Track.IsTake;
    public bool CanEditRequest => !IsPreview && RequestNote.IsRequest(Track);
    public bool ShowEventTag => HasEvent && !CanEditRequest;
    /// <summary>Put in the playlist by a scheduled event or ad break: its name and time, shown on the row.</summary>
    public bool HasEvent => Track.Event != null;
    public string EventTag => Track.Event?.ToUpperInvariant() ?? "";
    public string EventTip => Track.Advertiser is { } a ? L.F("{0} · advertiser: {1}", Track.Event, a) : L.F("Scheduled: {0}", Track.Event);
    /// <summary>The schedule doesn't let the operator remove it (and, locked, not move it either).</summary>
    public bool IsLocked => Track.Lock != ItemLock.Free;
    public string LockTip => Track.Lock == ItemLock.Locked
        ? L.T("Locked by the schedule: it can't be removed or moved")
        : L.T("The schedule lets it be moved, but not removed");
    /// <summary>Has a latest start time: its start time is shown in colour.</summary>
    public bool IsTimed => Track.StartBy != null;
    public string? TimedTip => Track.StartBy is { } at
        ? Track.Backtime
            ? L.F("Starts at {0:HH:mm:ss} to end on time: the songs before it are adjusted, and what is on air then fades out", StationTime.FromUtc(at))
            : L.F("Starts by {0:HH:mm:ss} at the latest: what is on air then fades out", StationTime.FromUtc(at))
        : null;
    public bool IsMusic => Track.Kind == TrackKind.Music;
    public bool IsJingle => Track.Kind == TrackKind.Jingle;
    public bool IsCommercial => Track.Kind == TrackKind.Commercial;
    public bool IsProgramme => Track.Kind is TrackKind.Programme or TrackKind.Voice;

    /// <summary>Part of an ad break: an advert, or the jingles a break opens and closes with. Shown with its own background.</summary>
    public bool IsAdBreak => Track.Kind == TrackKind.Commercial || Track.InBreak;

    // Everything that isn't a song has its own background, so it stands out in the list.
    /// <summary>A jingle, promo or ID (not one of an ad break's).</summary>
    public bool IsJingleRow => Track.Kind == TrackKind.Jingle && !IsAdBreak;
    /// <summary>Another station's stream.</summary>
    public bool IsStreamRow => Track.Kind == TrackKind.Stream;
    /// <summary>A pause: no sound while the presenter talks; its title is what about.</summary>
    public bool IsPause => Track.IsPause;

    /// <summary>This computer's currency sign (€, $, £…).</summary>
    public static string SystemCurrency { get; } =
        System.Globalization.NumberFormatInfo.CurrentInfo.CurrencySymbol is { Length: > 0 and <= 2 } c && c != "¤" ? c : "€";

    /// <summary>The money sign on advert rows: the one set in Settings, else this computer's.</summary>
    public static string Currency { get; set; } = SystemCurrency;
    public string CurrencySign => Currency;

    /// <summary>The money sign changed in Settings.</summary>
    public void RefreshCurrency() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrencySign)));
    public bool IsStream => Track.Kind == TrackKind.Stream;

    double _progress;
    int _activeRamp;
    static readonly IBrush PlayingProgressBrush = new ImmutableSolidColorBrush(Color.Parse("#803A1E22"));
    static readonly IBrush[] RampBackgrounds = RampBrushes(0.13);
    static readonly IBrush[] RampFills = RampBrushes(0.21);
    static IBrush[] RampBrushes(double opacity) => Enumerable.Range(1, 3)
        .Select(number => (IBrush)new ImmutableSolidColorBrush(WaveformView.IntroBrush(number).Color, opacity)).ToArray();

    /// <summary>0..1 while on air, drives the row's background fill.</summary>
    public double Progress { get => _progress; private set => Set(ref _progress, value); }
    public IBrush ProgressBrush => _activeRamp == 0 ? PlayingProgressBrush : RampFills[_activeRamp - 1];

    internal void UpdateProgress(PlayerStatus status, bool showRamps)
    {
        var track = status.Current ?? Track;
        double start = track.Start;
        double end = status.ArmedMixCue ?? status.EffectiveEnd;
        double position = Math.Max(start, status.Position);
        int ramp = 0;
        if (showRamps && track.Cues is { } cues && cues.NextIntro(position, end) is { } upcoming)
        {
            // Each ramp fills the whole row from the preceding marker (or Cue In when it is the first).
            if (upcoming.Number > 1 && cues.Intro is { } first && first <= position) start = Math.Max(start, first);
            if (upcoming.Number > 2 && cues.Intro2 is { } second && second <= position) start = Math.Max(start, second);
            (ramp, end) = upcoming;
        }
        if (_activeRamp != ramp)
        {
            _activeRamp = ramp;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OnAirBackground)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProgressBrush)));
        }
        Progress = end > start ? Math.Clamp((position - start) / (end - start), 0, 1) : 0;
    }

    int _number;
    public int Number
    {
        get => _number;
        set
        {
            if (_number == value) return;
            Set(ref _number, value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NumberText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowNumberText)));
        }
    }
    /// <summary>The number shown: none for a scheduled preview (it isn't in the playlist yet).</summary>
    public string NumberText => IsPreview ? "" : _deck is { } deck ? $"{_number} {(char)('A' + deck)}" : _number.ToString();
    public string RowNumberText => IsPreview ? "" : _number.ToString();
    public string DeckLetter => _deck is { } deck ? ((char)('A' + deck)).ToString() : "";
    public bool HasDeck => !IsPreview && _deck != null;
    public IBrush? DeckBackground => _deck is { } deck ? DeckLook.Deck(deck) : null;

    int? _deck;
    public int? Deck
    {
        get => _deck;
        set
        {
            if (_deck == value) return;
            _deck = value;
            foreach (var name in new[] { nameof(NumberText), nameof(DeckLetter), nameof(HasDeck), nameof(DeckBackground) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    bool _isPlaying, _isNext, _isPlayed, _isEmptyBreak;
    /// <summary>A break shown ahead with no adverts booked: nothing will play.</summary>
    public bool IsEmptyBreak
    {
        get => _isEmptyBreak;
        set
        {
            if (_isEmptyBreak == value) return;
            Set(ref _isEmptyBreak, value);
            ButtonsChanged();
        }
    }
    public bool IsPlaying
    {
        get => _isPlaying;
        set
        {
            if (_isPlaying == value) return;
            Set(ref _isPlaying, value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PrimaryFontWeight)));
            ButtonsChanged();
        }
    }

    bool _assisted;
    /// <summary>The player is in ASSISTED: a song's row has ▶ to put it on air now, and the song on air a fade-out.</summary>
    public bool Assisted
    {
        get => _assisted;
        set
        {
            if (_assisted == value) return;
            _assisted = value;
            ButtonsChanged();
        }
    }

    /// <summary>ASSISTED: ▶ on a song not on air (nor a scheduled preview, not yet in the playlist).</summary>
    public bool ShowPlayButton => _assisted && !_isPlaying && !_isPlayed && !IsPreview && !IsEmptyBreak;
    /// <summary>ASSISTED: the song on air fades out.</summary>
    public bool ShowFadeButton => _assisted && _isPlaying;
    public string TrackTypeName => LibraryRow.TypeName(Track.Kind);
    public bool MusicGlyph => Track.Kind is TrackKind.Music or TrackKind.Request or TrackKind.Instrumental;
    public bool JingleGlyph => Track.Kind is TrackKind.Jingle or TrackKind.Sweeper or TrackKind.Teaser or TrackKind.Trailer
        or TrackKind.Promo or TrackKind.Drop or TrackKind.StationId;
    public bool CommercialGlyph => Track.Kind is TrackKind.Commercial or TrackKind.Sponsor;
    public bool StreamGlyph => IsStream;
    public bool VoiceGlyph => Track.Kind is TrackKind.Programme or TrackKind.Voice or TrackKind.Podcast or TrackKind.News
        or TrackKind.Weather or TrackKind.Traffic or TrackKind.Package or TrackKind.Show or TrackKind.Comedy or TrackKind.VoiceClip;
    public bool PauseGlyph => IsPause;
    public bool AudioGlyph => !MusicGlyph && !JingleGlyph && !CommercialGlyph && !StreamGlyph && !VoiceGlyph && !PauseGlyph;

    void ButtonsChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowPlayButton)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowFadeButton)));
    }
    public bool IsNext { get => _isNext; set => Set(ref _isNext, value); }
    public bool IsPlayed
    {
        get => _isPlayed;
        set
        {
            if (_isPlayed == value) return;
            Set(ref _isPlayed, value);
            ButtonsChanged();
        }
    }

    string _startTime = "";
    public string StartTime { get => _startTime; set => Set(ref _startTime, value); }
    string _eta = "";
    public string Eta { get => _eta; set => Set(ref _eta, value); }
    /// <summary>When it started or will start (local); null when not known (the player stopped).</summary>
    public DateTime? StartAt { get; set; }

    bool _isOverHour;
    /// <summary>A planned item that would start after its hour has ended: left out so the next hour starts on time.</summary>
    public bool IsOverHour
    {
        get => _isOverHour;
        set
        {
            if (_isOverHour == value) return;
            Set(ref _isOverHour, value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OverHourTip)));
        }
    }
    public string? OverHourTip => !_isOverHour ? null
        : CutBy is { } cut ? L.F("It would start after {0} has to start ({1:HH:mm:ss}): it won't play here (in AUTO a song is moved after it)", cut.Name, cut.At)
        : PlanPlayer.ReadTag(Track.Tag) is { } t ? L.F("Past the end of its hour: left out so {0:HH}:00 starts on time", t.Hour.AddHours(1)) : null;

    /// <summary>The timed item (a break, an event) that starts before this one could: it won't play where it is.</summary>
    public (string Name, DateTime At)? CutBy { get; set; }

    string _hourMark = "";
    /// <summary>The hour this item starts ("12:00"), when it is the first in a new hour; "" otherwise.</summary>
    public string HourMark
    {
        get => _hourMark;
        set
        {
            if (_hourMark == value) return;
            Set(ref _hourMark, value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasHourMark)));
        }
    }
    public bool HasHourMark => _hourMark.Length > 0;

    public event PropertyChangedEventHandler? PropertyChanged;

    void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

static class Format
{
    public static string Duration(double seconds)
    {
        if (seconds < 0 || double.IsNaN(seconds)) seconds = 0;
        var t = TimeSpan.FromSeconds(Math.Floor(seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
    }

    public static string Countdown(double seconds) => "-" + Duration(seconds);

    public static string CountdownToHour(DateTime now)
    {
        int seconds = 3600 - (now.Minute * 60 + now.Second);
        return $"-{seconds / 60:00}:{seconds % 60:00}";
    }

    /// <summary>Cue point time with tenths or hundredths of a second.</summary>
    public static string CueTime(double seconds, bool hundredths = false)
    {
        seconds = Math.Max(0, Math.Round(seconds, hundredths ? 2 : 1));
        int minutes = (int)(seconds / 60);
        return $"{minutes}:{(seconds - minutes * 60).ToString(hundredths ? "00.00" : "00.0", System.Globalization.CultureInfo.InvariantCulture)}";
    }

    /// <summary>Reads "1:23.4", "83.4" or "0:01:23.4" (a comma works as the decimal point too); null if it isn't a time.</summary>
    public static double? ParseCueTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        double total = 0;
        foreach (var part in text.Trim().Replace(',', '.').Split(':'))
        {
            if (!double.TryParse(part, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) || v < 0)
                return null;
            total = total * 60 + v;
        }
        return total;
    }
}
