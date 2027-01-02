namespace Playout.Engine;

/// <summary>
/// Stream: another station's internet stream, played for <see cref="Track.Duration"/> seconds or, with 0, until Stop
/// or Next. Programme: speech and shows put on air by a scheduled event (news bulletins…): not a song for RDS, the
/// website or music reports. Voice: a voice track (the host's talk recorded ahead of time, between two songs): it can
/// start over the end of the song before it (<see cref="Track.Overlap"/>) and belongs to it (<see cref="Track.FollowsPrevious"/>).
/// Pause: no sound, for <see cref="Track.Duration"/> seconds or, with 0, until Next, while the presenter talks; its
/// title is what to talk about (see <see cref="Playout.Engine.Pause"/>). It plays like a stream.
/// </summary>
// These numbers are persisted in the library. Keep existing values when adding types.
public enum TrackKind
{
    Music = 0, Jingle = 1, Commercial = 2, Stream = 3, Programme = 4, Voice = 5, Pause = 6,
    Sweeper = 7, Other = 8, VariableDuration = 9, Podcast = 10, Request = 11, News = 12, Teaser = 13,
    Weather = 14, Traffic = 15, Package = 16, Sound = 17, Trailer = 18, Promo = 19, Sponsor = 20,
    Drop = 21, StationId = 22, Bed = 23, Instrumental = 24, Show = 25, Comedy = 26, VoiceClip = 27,
}

/// <summary>
/// The usual radio markers for a file, in seconds from the start of the file. Null = not set.
/// <list type="bullet">
/// <item><b>Cue In</b>: where playback starts (skips silence or a count-in).</item>
/// <item><b>Intro</b>: end of the instrumental intro; the presenter can talk until here.</item>
/// <item><b>Outro</b>: start of the ending; the presenter can talk over the rest.</item>
/// <item><b>Mix</b>: where the next item starts. This item keeps playing, unfaded, until its Cue Out.
///   Without it, the next item starts one crossfade before Cue Out and this one fades out.</item>
/// <item><b>Cue Out</b>: where playback stops (cuts silence or a long fade).</item>
/// </list>
/// <b>Auto</b>: made by auto cue from the sound, not set by hand (all of them; none at all: the file was looked at and
/// has nothing to cut). Used only where the station has auto cue on; a hand edit replaces them. <b>FileSize</b>: the
/// file's size (bytes) they were made for: another file under the same name (a news bulletin fetched again) has them
/// made again.
/// </summary>
public sealed record CuePoints(double? CueIn = null, double? Intro = null, double? Outro = null, double? Mix = null, double? CueOut = null, bool Auto = false,
    long? FileSize = null)
{
    public static readonly CuePoints None = new();
    public double? Intro2 { get; init; }
    public double? Intro3 { get; init; }
    // Seconds from Cue In, Ramp 1's end and Ramp 2's end, respectively. Null means zero offset.
    public double? Ramp1StartOffset { get; init; }
    public double? Ramp2StartOffset { get; init; }
    public double? Ramp3StartOffset { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => this == None;

    /// <summary>Any cue point set (not only auto cue's mark that there is nothing to cut).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasValues => CueIn != null || Intro != null || Intro2 != null || Intro3 != null ||
        Outro != null || Mix != null || CueOut != null;

    public double? RampEnd(int number) => number switch { 1 => Intro, 2 => Intro2, 3 => Intro3, _ => null };

    public double RampAnchor(int number) => number switch
    {
        3 => Intro2 ?? Intro ?? (CueIn ?? 0),
        2 => Intro ?? (CueIn ?? 0),
        _ => CueIn ?? 0,
    };

    public double? RampStartOffset(int number) => (number switch
    {
        1 => Ramp1StartOffset,
        2 => Ramp2StartOffset,
        3 => Ramp3StartOffset,
        _ => null,
    }) is > 0 and var offset && double.IsFinite(offset) ? offset : null;

    public double? RampStart(int number)
    {
        if (RampEnd(number) is not { } end) return null;
        double cue = Math.Max(0, CueIn ?? 0);
        return Math.Clamp(RampAnchor(number) + (RampStartOffset(number) ?? 0), cue, Math.Max(cue, end));
    }

    public bool RampIsActive(int number, double position, double end) =>
        RampStart(number) is { } start && position >= start && RampEnd(number) is { } at && position < at && at < end;

    /// <summary>The first talk-over ramp that has started and has time remaining.</summary>
    public (int Number, double At)? NextIntro(double position, double end)
    {
        for (int number = 1; number <= 3; number++)
            if (RampIsActive(number, position, end)) return (number, RampEnd(number)!.Value);
        return null;
    }

    /// <summary>Auto cue's, made for a file of another size than <paramref name="size"/> (bytes): no longer this file's.</summary>
    public bool MadeForAnother(long size) => Auto && FileSize is { } made && size > 0 && made != size;
}

/// <summary>An audio file or internet stream known to the engine. Immutable; the playlist holds these.</summary>
public sealed record Track(Guid Id, string Path, string Artist, string Title, double Duration, TrackKind Kind = TrackKind.Music, CuePoints? Cues = null)
{
    public string Display => string.IsNullOrWhiteSpace(Artist) ? Title : $"{Artist} - {Title}";
    public bool UsesLibraryType { get; init; }

    /// <summary>A deck explicitly assigned by a drop. Cleared when the track goes on air.</summary>
    public int? AssignedDeck { get; init; }

    /// <summary>The scheduled event or ad break that put this item in the playlist (e.g. "Ad break 10:30"); null for the rest.</summary>
    public string? Event { get; init; }

    /// <summary>Who an advert is for, for the proof of broadcast.</summary>
    public string? Advertiser { get; init; }

    /// <summary>What the operator may do with it (set by the schedule): anything, move it, or nothing.</summary>
    public ItemLock Lock { get; init; }

    /// <summary>
    /// The latest it may start (UTC): if it hasn't started by then, what is on air fades out and it starts. Set on the
    /// first item of a scheduled event or break with a time limit; null for the rest.
    /// </summary>
    public DateTime? StartBy { get; init; }

    /// <summary>
    /// The playlist before it is adjusted (backtimed) so it starts at <see cref="StartBy"/>: songs that wouldn't fit
    /// are moved after it, and a gap is filled with a song that fits.
    /// </summary>
    public bool Backtime { get; init; }

    /// <summary>
    /// The time a scheduled break that went in early is for (UTC): with the player stopped it doesn't go on air before.
    /// </summary>
    public DateTime? NotBefore { get; init; }

    /// <summary>When it went on air (UTC); null while it hasn't.</summary>
    public DateTime? PlayedAt { get; init; }

    /// <summary>Part of an ad break (its adverts and the jingles of its running order), not of another event.</summary>
    public bool InBreak { get; init; }

    /// <summary>The app's own note on the item (e.g. the planned hour it came from); the engine only carries it.</summary>
    public string? Tag { get; init; }

    /// <summary>
    /// It starts this many seconds before the item before it ends, over it (a voice track over a song's ending); that
    /// item plays on unfaded to its end. 0 = it starts at the item before's mix point, as usual.
    /// </summary>
    public double Overlap { get; init; }

    /// <summary>It belongs to the item before it (a voice track about that song): removed with it.</summary>
    public bool FollowsPrevious { get; init; }

    /// <summary>A note for the presenter (from the daily playlists), shown on air before and while it plays; the engine only carries it.</summary>
    public string? Note { get; init; }
    /// <summary>A visual reminder shown before this item in the Broadcast playlist.</summary>
    public string? PlaylistMarker { get; init; }

    /// <summary>Not a file: a stream, or a pause (silence) that plays like one.</summary>
    public bool IsStream => Kind is TrackKind.Stream or TrackKind.Pause;

    public bool IsPause => Kind == TrackKind.Pause;

    /// <summary>A take: put together from its files when it starts (see <see cref="Takes"/>).</summary>
    public bool IsTake => Takes.IsTake(Path);

    /// <summary>A stream with no set play time: it stays on air until Stop or Next.</summary>
    public bool IsOpenEnded => IsStream && Duration <= 0;

    /// <summary>Where playback starts (Cue In).</summary>
    public double Start => Math.Max(0, Cues?.CueIn ?? 0);

    /// <summary>Where playback stops (Cue Out, else the end of the file).</summary>
    public double End => Math.Max(Start, Cues?.CueOut ?? Duration);

    /// <summary>How long the item is on air, Cue In to Cue Out.</summary>
    public double PlayLength => End - Start;

    /// <summary>When the next item starts: the Mix marker, else one crossfade before the end. Items no longer than two crossfades (stingers) play out in full.</summary>
    public double MixPoint(double crossfade)
    {
        if (Cues?.Mix is { } mix) return Math.Clamp(mix, Start, End);
        return crossfade > 0 && PlayLength > crossfade * 2 ? End - crossfade : End;
    }

    /// <summary>
    /// The seconds this starts over the end of <paramref name="before"/> (0: none). A voice track always does, over
    /// its song; another item only over the one before it in the same planned hour (the hour mix editor), never over
    /// an ad break, an event or a song that took another's place.
    /// </summary>
    public double OverlapOver(Track? before)
    {
        if (Overlap <= 0 || before == null) return 0;
        if (FollowsPrevious) return Overlap;
        static string? Hour(string? tag) => tag != null && tag.EndsWith(":opt", StringComparison.Ordinal) ? tag[..^4] : tag;
        return Tag != null && Hour(Tag) == Hour(before.Tag) && !before.InBreak && before.Kind != TrackKind.Commercial ? Overlap : 0;
    }
}

/// <summary>
/// An item a scheduled event puts in the playlist: a file, or (with <see cref="StreamName"/>) an internet stream played
/// for <see cref="StreamSeconds"/> (0 = until Stop or Next). <see cref="Kind"/> overrides what the file name says
/// (adverts are adverts wherever they are kept).
/// </summary>
/// <param name="StartBy">Restoring a saved playlist: the item's latest start (UTC), see <see cref="Track.StartBy"/>.</param>
/// <param name="Backtime">Restoring a saved playlist: see <see cref="Track.Backtime"/>.</param>
/// <param name="PlayedAt">Restoring a saved playlist: when it went on air (UTC).</param>
/// <param name="InBreak">Part of an ad break, see <see cref="Track.InBreak"/>.</param>
/// <param name="Tag">The app's own note, see <see cref="Track.Tag"/>.</param>
/// <param name="Overlap">See <see cref="Track.Overlap"/>.</param>
/// <param name="FollowsPrevious">See <see cref="Track.FollowsPrevious"/>.</param>
public sealed record ScheduledItem(string Path, TrackKind? Kind = null, string? StreamName = null, double StreamSeconds = 0, string? Advertiser = null,
    ItemLock Lock = ItemLock.Free, DateTime? StartBy = null, bool Backtime = false, DateTime? PlayedAt = null, bool InBreak = false, string? Tag = null,
    double Overlap = 0, bool FollowsPrevious = false, string? Note = null, int? AssignedDeck = null, bool UsesLibraryType = false,
    string? PlaylistMarker = null);

/// <summary>What the operator may do with a playlist item put there by the schedule.</summary>
public enum ItemLock
{
    /// <summary>Anything: remove, move, replace.</summary>
    Free,
    /// <summary>Move it, but not remove it.</summary>
    Movable,
    /// <summary>Neither move nor remove it (adverts, legal IDs).</summary>
    Locked,
}

/// <summary>
/// How a scheduled event or break starts. Soft: after the item on air ends (with <see cref="EventTiming.MaxDelay"/>,
/// at most that late: then what is on air fades out). Hard: at once, fading out what is on air. EndAt: it finishes
/// at <see cref="EventTiming.EndsAt"/>: it starts that much earlier, and the playlist before it is adjusted.
/// </summary>
public enum EventStart { Soft, Hard, EndAt }

/// <param name="NotBefore">The time it is for (UTC), when it goes in early (a soft one with a window): with the player
/// stopped, a break waits for it rather than going on air at once.</param>
public sealed record EventTiming(EventStart Start, TimeSpan? MaxDelay = null, DateTime? EndsAt = null, DateTime? NotBefore = null)
{
    public static readonly EventTiming Soft = new(EventStart.Soft);
    public static readonly EventTiming Hard = new(EventStart.Hard);
}

public enum PlayerState { Stopped, Playing, Paused }
public enum DeckCommand { Play, Next, Stop, TogglePause }

/// <summary>An ad break due while the player is stopped or paused: <paramref name="What"/> goes on air at <paramref name="At"/> (UTC).</summary>
public sealed record BreakWarning(Guid Id, string What, DateTime At);

public enum StreamState { Off, Connecting, OnAir, Failed }

/// <summary>Published by the engine whenever the playlist or the on-air cursor changes.</summary>
public sealed record PlaylistSnapshot(
    IReadOnlyList<Track> Items,
    Guid? CurrentId,
    Guid? NextId,
    IReadOnlySet<Guid> Played);

/// <summary>
/// Cheap, poll-able view of the on-air player (the UI reads it ~30 times a second). Silence: seconds of dead air so far
/// (0 = sound). StreamStalled: seconds the stream has gone on without sound from the card (0 = it follows the card);
/// StreamOnFallback: it sends the fallback file meanwhile.
/// </summary>
public readonly record struct PlayerStatus(
    PlayerState State,
    Track? Current,
    double Position,
    double Length,
    float LevelLeft,
    float LevelRight,
    StreamState Stream,
    string? StreamError,
    double Silence,
    double StreamStalled = 0,
    bool StreamOnFallback = false,
    DeckOverlap? Overlap = null,
    double? MixAt = null,
    bool RepeatCurrent = false,
    long PlaybackId = 0,
    double? PlaybackEnd = null)
{
    public double EffectiveEnd => PlaybackEnd ?? Math.Min(Current?.End ?? 0, Length);

    /// <summary>The armed handoff for an explicit Mix cue. A fallback crossfade has no cue marker.</summary>
    public double? ArmedMixCue => State != PlayerState.Stopped && Current?.Cues?.Mix != null && MixAt is { } at && at < EffectiveEnd
        ? at : null;
}

/// <summary>Which file is mixing out and how long it overlaps the incoming deck, in seconds.</summary>
public readonly record struct DeckOverlap(Guid OutgoingId, long Started, double Seconds);

/// <summary>Playback on one hardware output, including an outgoing track during a segue.</summary>
public readonly record struct PlayoutDeckStatus(Track Track, PlayerState State, double Position, double Length,
    double? MixAt, long PlaybackId, bool IsCurrent, double? PlaybackEnd = null)
{
    public double EffectiveEnd => PlaybackEnd ?? Math.Min(Track.End, Length);
}

/// <summary>
/// Dead air: while an item is playing and the output stays under <paramref name="ThresholdDb"/> (peak, dBFS) for
/// <paramref name="Seconds"/>, AUTO and ASSISTED skip to the next queued item. MANUAL only warns.
/// </summary>
public sealed record SilenceSettings(bool Enabled = true, double ThresholdDb = -45, double Seconds = 15)
{
    public const double BadgeSeconds = 5;
}

public enum AutomationMode { Auto, Assisted, Manual }

public enum StreamFormat { Mp3, Ogg }

public sealed record StreamSettings(
    string Host,
    int Port,
    string Mount,
    string Password,
    StreamFormat Format = StreamFormat.Mp3,
    int Bitrate = 128,
    string StationName = "Sintoniza",
    string Genre = "Various",
    bool Shoutcast = false,
    string? Url = null,
    string? Fallback = null,
    double FallbackSeconds = 10);
