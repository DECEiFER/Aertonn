using System.Collections.Concurrent;
using System.Diagnostics;
using ManagedBass;
using ManagedBass.Enc;
using ManagedBass.Mix;

namespace Playout.Engine;

/// <summary>
/// The on-air engine. Owns BASS, the main mixer, the playlist and the automation.
///
/// Threading: every command is posted to a single engine thread, so playlist state
/// is only ever touched there. BASS sync callbacks only enqueue work. The UI can hang
/// without stopping automation, and nothing in the UI ever calls BASS directly.
/// </summary>
public sealed class PlayoutEngine : IDisposable
{
    public const int DefaultAudioBufferMs = 50;
    public const int MinAudioBufferMs = 10;
    public const int MaxAudioBufferMs = 5000;

    const double StopFadeSeconds = 0.4;
    public const int CartStopFadeMilliseconds = 250;
    const double CueOutFadeSeconds = 0.05; // just enough to avoid a click when cutting at Cue Out
    const double StreamConnectLeadSeconds = 10; // connect to a stream this long before it is due, so connecting never means dead air
    const double SignalPrepSeconds = 3;    // schedule the time signal this long before it starts
    const double SignalFadeSeconds = 1;    // Stop mode: what is on air fades out over this, ending as the signal starts
    const int MaxSilenceSkips = 3;         // after this many silent items in a row the fault is not in the files: stop skipping, keep warning
    const int MaxStreamRetryDelay = 60;    // seconds between attempts to reconnect to the streaming server, at most
    const double FillRetrySeconds = 5;     // how often to try again when fill music couldn't be added
    const int FillAttempts = 10;           // files tried at a time (some may be unreadable)
    const int KeepPlayed = 500;            // played items kept above the cursor when fill music grows the playlist
    int? _playedRetention;
    const double EventFadeSeconds = 2;     // a hard scheduled event fades out what is on air over this
    static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(2); // a scheduled item this far past its latest start is left out
    const double StoppedBreakWarnSeconds = 10; // an ad break due while the player is stopped goes on air this long after the warning
    static readonly TimeSpan JustStarted = TimeSpan.FromSeconds(6); // on air less than this when the time signal takes over: played again after it
    const double BacktimeTolerance = 5;    // backtiming leaves an item this many seconds early or late alone
    const double BacktimeMinGap = 15;
    const double FillerMinGap = 2;         // a gap a filler fills (fillers can be faded at any point)      // a smaller gap before a backtimed break isn't filled: it starts that much early
    const int BacktimeFillTries = 8;       // fill songs looked at for one that fits a gap

    readonly BlockingCollection<Action> _commands = new();
    readonly List<(DateTime Due, Action Action)> _timers = new();
    readonly Thread _thread;

    // Strong references: BASS holds raw function pointers to these.
    readonly SyncProcedure _crossfadeSync;
    readonly SyncProcedure _endSync;
    readonly SyncProcedure _cueOutSync;
    readonly SyncProcedure _sourceStallSync;
    readonly DSPProcedure _gainDsp;

    readonly AudioGraph _graph;
    readonly Microphone _mic;
    readonly WaveformLoader _waveforms = new();
    readonly CueStore _cues;
    readonly LoudnessStore _loudnessStore;
    readonly LoudnessWorker _loudnessWorker;
    volatile LoudnessSettings _loudness = new();
    bool _autoCue;                       // auto cue on (engine thread)
    CueThresholds _cueThresholds = new();
    string? _autoCueing;                 // the file auto cue is looking at now (one at a time)
    Task? _autoCueLoad;                  // its waveform being read (may still hang after its minute)
    readonly HashSet<string> _autoCueFailed = new(); // files whose sound couldn't be read: not tried again
    readonly Queue<string> _importCueFiles = new();

    // Engine-thread state.
    readonly List<Track> _playlist = new();
    readonly HashSet<Guid> _played = new();
    int _cursorIndex = -1; // index of the last started item; survives removal of that item
    (Guid Id, int Handle)? _preload;
    /// <summary>The next items read into memory ahead (a network share stopping for a while is never heard).</summary>
    readonly FileCache _cache = new();
    /// <summary>The pre-opened next item plays from memory (not its file).</summary>
    bool _preloadInMemory;
    int _connectAttempt;   // bumped by every start and stop, so a late preparation is discarded
    Guid? _connecting;     // the item being opened or analyzed off the playout thread
    (Guid Id, Task<int> Handle)? _streamConnection; // connection to a stream item, opened ahead of its start
    sealed record VariableCues(WaveformLoader.FileVersion Version, CuePoints Cues);
    (Guid Id, CueThresholds Thresholds, Task<VariableCues?> Load)? _variableCuePreview;
    DateTime _retryPreconnect;
    readonly List<int> _playingOut = new(); // decks past their Mix marker, finishing under the next item
    readonly HashSet<int> _fading = new();  // decks fading out before they are freed
    readonly HashSet<string> _tagWriting = new(); // files whose tags are being written: not opened ahead of time meanwhile
    readonly ConcurrentDictionary<int, (long Start, long End, long? PausedPosition)> _carts = new();
    readonly HashSet<int> _fadingCarts = new();
    TimeSignalSettings _timeSignal = new();
    (DateTime Hour, double Seconds)? _signalLead; // where the hour falls in that hour's signal (seconds)
    DateTime? _signalHour;   // the next top of the hour that gets the signal (local time)
    bool _resumeAfterSignal; // Stop mode took the item off air: start the next one when the signal ends
    SilenceSettings _silence = new();
    DateTime? _silentSince;  // when the output last went quiet while an item was playing
    int _silenceSkips;       // silent items skipped in a row
    Guid? _silenceReported;  // item whose silence has been logged (ASSISTED, or too many skips)
    Func<string?>? _fill;    // gives a file to add when the playlist runs out in AUTO

    /// <summary>
    /// Songs to fill the gap before a break that ends at its time when the playlist would reach it early (null: the
    /// fill music, if it is on). The station's music, whatever fill music is set to.
    /// </summary>
    public Func<string?>? GapFill { get; set; }

    Func<string?>? Filler => _fill ?? GapFill;

    /// <summary>There is fill music (on, and its source found): AUTO adds a song when the playlist runs out (otherwise it stays silent until an item comes).</summary>
    public bool HasFill => Volatile.Read(ref _fill) != null;

    /// <summary>
    /// Short items (the Fillers category: beds, sweepers) for a gap before a break that ends at its time shorter than
    /// <see cref="FillerGapSeconds"/>: rather than a song that would only play a few seconds.
    /// </summary>
    public Func<string?>? FillerFill { get; set; }

    /// <summary>Gaps up to this long are filled with a filler (longer ones with a song).</summary>
    public double FillerGapSeconds { get; set; } = 120;

    /// <summary>
    /// When the coming scheduled events and breaks are due (UTC), set by the schedule: not those that end at their
    /// time (they are backtimed). Before one, as before the time signal, a small gap after the item on air is filled
    /// with one filler (see <see cref="FillGap"/>).
    /// </summary>
    public IReadOnlyList<DateTime> ExpectedEvents
    {
        get => _expected;
        set => _expected = value.ToArray();
    }

    volatile DateTime[] _expected = [];

    /// <summary>
    /// An ad break that came due while the player was stopped or paused: it goes on air at its time anyway (adverts
    /// are paid for), a few seconds after this warning. Null when there is none.
    /// </summary>
    public BreakWarning? StoppedBreak => _stoppedBreak;

    /// <summary>The <see cref="Track.Tag"/> of a filler put in a gap: one at a time, never a second after it.</summary>
    public const string FillerTag = "filler";

    const double FillerReach = 1;     // a filler "reaches" a gap if it ends at most this much before it ends
    const double GapLookSeconds = 15; // how long before the next item starts the gap after the item on air is looked at
    Guid? _gapLooked;                 // the item on air whose gap was looked at (once each)
    bool _gapFilling;                 // looking for a filler (off the engine thread)

    /// <summary>
    /// After the time signal (Stop): an item that belongs to the hour before (left over), not started — the app knows
    /// the hours the items were planned for.
    /// </summary>
    public Func<Track, bool>? OldHour { get; set; }

    /// <summary>Songs put before a break to be faded when it starts (longer than the gap): not moved after it.</summary>
    readonly HashSet<Guid> _fadedFills = new();
    readonly HashSet<string> _badFill = new(); // fill files that couldn't be opened: not tried again
    bool _waitingForFill;    // AUTO ran out with nothing to fill yet: start something as soon as there is
    DateTime _nextFillTry;
    DateTime _nextTimedCheck;      // items with a latest start are looked at twice a second
    Timer? _exactTimer;            // the start of an item that ends at a time, on the dot
    Guid? _exactFor;
    const double Exact = 0.005;    // that close to its start time is on time
    DateTime _nextBacktimeFill;    // looking for a song to fill a gap before a backtimed break: not too often
    bool _backtimeFilling;         // that search is running (off the engine thread)
    Guid? _noFillerFor;            // a backtimed break with no filler long enough for its gap: a song instead
    Guid? _backtimeReported;       // the backtimed item whose unfillable gap has been reported
    volatile BreakWarning? _stoppedBreak; // an ad break due while the player is stopped or paused, about to go on air
    string? _breakThenStop;        // the event of the ad break put on air that way: once it ends, the player stops again

    // Shared with polling readers; written only on the engine thread.
    volatile Deck? _current;
    readonly Deck?[] _outgoingDecks = new Deck?[DeckOutputs.Count];
    bool _deckMode;
    volatile int _nextDeck;
    volatile int _state = (int)PlayerState.Stopped;
    volatile int _encoder;
    bool _closed;                        // Dispose has run: no keeper made after it (guarded by _streamLock)
    volatile StreamKeeper? _keeper;            // the stream's own clock, made the first time the stream starts (guarded by _streamLock)
    volatile int _streamState = (int)StreamState.Off;
    volatile string? _streamError;
    int _streamAttempt;
    readonly object _streamLock = new(); // bumped by every start and stop, so a connection that completes after Stop is dropped
    StreamSettings? _streamWanted;       // streaming is switched on: reconnect when the connection fails (guarded by _streamLock)
    int _streamRetries;                  // failed attempts in a row, for the wait before the next one
    double _silenceSeconds;              // dead air so far (Volatile)
    long _heartbeat = Environment.TickCount64; // last time the engine thread was free to take commands (Volatile)

    volatile AutomationMode _mode;
    double _crossfadeSeconds = 5;
    double _otherCrossfadeSeconds;

    /// <param name="MixFade">How the deck fades once the next item starts at the mix point; null = it plays on to Cue Out (Mix marker).</param>
    /// <param name="Started">When it went on air (UTC).</param>
    /// <param name="GainDb">Loudness levelling applied to it.</param>
    sealed record Deck(int Handle, Track Track, double Length, int MixSync, int CueOutSync, double? MixFade, DateTime Started = default, double GainDb = 0,
        double MixAt = 0, DeckOverlap? Overlap = null, bool Repeat = false, long PlaybackId = 0, int OutputDeck = AudioGraph.SoloOutput,
        double? TerminalFadeEnd = null)
    {
        public int DisplayDeck => OutputDeck == AudioGraph.SoloOutput ? 0 : OutputDeck;
        public double End => Track.IsStream || CueOutSync != 0 ? Math.Min(Track.End, Length) : Length;
    }
    long _playbackId;

    public event Action<PlaylistSnapshot>? PlaylistChanged;
    public event Action<string>? Log;

    /// <summary>An item went on air (raised on the engine thread: hand slow work, such as writing history, to another thread).</summary>
    public event Action<Track>? OnAir;

    /// <summary>
    /// An item left the air: the next one took over, or the player stopped. With when it went on air and when it left
    /// (UTC). Raised on the engine thread, like <see cref="OnAir"/>.
    /// </summary>
    public event Action<Track, DateTime, DateTime>? OffAir;

    /// <param name="routing">Where the music, cart and preview buses go.</param>
    /// <param name="cues">Cue points per file; applied when files are added.</param>
    /// <param name="forceDevice">Send every bus to this BASS device regardless of routing (0 = "no sound", for testing).</param>
    /// <param name="loudness">Measured loudness per file (loudness levelling); null = kept in the temp folder.</param>
    /// <param name="audioBufferMs">BASS playback buffer, in milliseconds, for newly created playback channels.</param>
    public PlayoutEngine(AudioRouting routing, CueStore cues, int? forceDevice = null, LoudnessStore? loudness = null,
        int audioBufferMs = DefaultAudioBufferMs, bool production = false)
    {
        LoadPlugins();
        AudioGraph.ConfigurePlaybackBuffer(audioBufferMs);
        _cues = cues;
        _loudnessStore = loudness ?? new LoudnessStore(Path.Combine(Path.GetTempPath(), "radio-playout-loudness.txt"));
        _graph = new AudioGraph(forceDevice, (device, kind) =>
        {
            long at = Environment.TickCount64;
            Post(() => ReportOutputEvent(device, kind, at));
        });
        _production = production;
        try { _graph.Apply(routing, production); }
        catch
        {
            _graph.Free(keepNoSound: true);
            throw;
        }
        _loudnessWorker = new LoudnessWorker(_loudnessStore);
        _deckMode = routing.Decks != null;
        _mic = new Microphone(_graph, After, Emit);

        _crossfadeSync = (sync, channel, _, _) => Post(() => OnCrossfadePoint(channel, sync));
        _endSync = (_, channel, _, _) => Post(() => OnTrackEnd(channel));
        _cueOutSync = (sync, channel, _, _) => Post(() => OnCueOut(channel, sync));
        _sourceStallSync = (_, channel, data, _) => Post(() =>
        {
            if (_current is not { } deck || deck.Handle != channel) return;
            Emit(data == 0 ? L.F("Audio buffer underrun on source: {0}", deck.Track.Display)
                : L.F("Audio source resumed: {0}", deck.Track.Display));
        });
        _gainDsp = ApplyGain;

        _thread = new Thread(Run) { Name = "PlayoutEngine", IsBackground = true, Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public static IReadOnlyList<AudioDevice> GetOutputDeviceChoices() => AudioDevice.Enumerate(false).Select(choice => choice.Device).ToArray();
    public static IReadOnlyList<string> GetOutputDevices() => AudioGraph.DeviceNames();

    const int OutputPrimingMs = 250;
    readonly Dictionary<int, long> _outputOpened = new();
    readonly Dictionary<int, long> _outputStalled = new();
    readonly Dictionary<int, long> _outputPriming = new();

    void ReportOutputEvent(int device, AudioOutputEvent kind, long at)
    {
        if (kind == AudioOutputEvent.Opening)
        {
            _outputOpened[device] = at;
            return;
        }
        string name = Bass.GetDeviceInfo(device, out var info) ? info.Name : device.ToString();
        switch (kind)
        {
            case AudioOutputEvent.Stalled:
                _outputStalled[device] = at;
                if (_outputOpened.Remove(device, out long opened) && at - opened <= OutputPrimingMs)
                {
                    _outputPriming[device] = at;
                    After(OutputPrimingMs / 1000.0, () =>
                    {
                        if (_outputPriming.TryGetValue(device, out long start) && start == at)
                        {
                            _outputPriming.Remove(device);
                            Emit(L.F("Audio buffer underrun on output: {0}", name));
                        }
                    });
                }
                else Emit(L.F("Audio buffer underrun on output: {0}", name));
                break;
            case AudioOutputEvent.Resumed:
                if (!_outputStalled.Remove(device, out long stalled))
                {
                    _outputOpened.Remove(device);
                    break;
                }
                bool priming = _outputPriming.Remove(device);
                if (priming && at - stalled <= OutputPrimingMs)
                    Emit(L.F("Audio output startup buffer primed: {0} ({1} ms)", name, at - stalled));
                else
                {
                    if (priming) Emit(L.F("Audio buffer underrun on output: {0}", name));
                    Emit(L.F("Audio output resumed: {0} ({1} ms stalled)", name, at - stalled));
                }
                break;
            case AudioOutputEvent.DeviceLost:
                Emit(L.F("Audio output device stopped unexpectedly: {0}", name));
                break;
            case AudioOutputEvent.FormatChanged:
                Emit(L.F("Audio output format changed: {0}", name));
                break;
        }
    }

    readonly object _previewRouting = new();
    PreviewPlayer? _offAirPreview;
    volatile bool _production;

    public bool ProductionMonitorMuted => _graph.ProductionMonitorMuted;
    public void GuardStudioAudio(Func<bool> mayOutput) => _graph.MayOutputProgram = mayOutput;

    /// <summary>How many output channels a sound card has (2 for plain stereo cards).</summary>
    public int GetOutputChannelCount(string device) => GetOutputChannelCount(new OutputRoute(device));
    public int GetOutputChannelCount(OutputRoute route) => _graph.ChannelCount(route);

    /// <summary>Applies routing. Solo and Deck mode changes keep already playing tracks on their outputs.</summary>
    public void ApplyRouting(AudioRouting routing) => Post(() =>
    {
        lock (_previewRouting)
        {
            _offAirPreview?.Dispose();
            _offAirPreview = null;
            _graph.Apply(routing, _production);
        }
        _deckMode = routing.Decks != null;
        _nextDeck = _current is { } deck ? (deck.DisplayDeck + 1) % DeckOutputs.Count : 0;
        Emit(L.T("Audio outputs updated"));
    });

    public Task ConfigureProductionMode(bool production, AudioRouting routing, bool keepPlayback = false)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(() =>
        {
            try
            {
                StopStreaming();
                if (!keepPlayback) StopInternal(0);
                _mic.Set(false);
                StopCartsImmediately();
                if (!keepPlayback)
                    foreach (int handle in _fading.ToArray()) FadeOutAndFree(handle, 0);
                lock (_previewRouting)
                {
                    _offAirPreview?.Dispose();
                    _offAirPreview = null;
                    _graph.Apply(routing, production);
                }
                _production = production;
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
        })) done.SetException(new ObjectDisposedException(nameof(PlayoutEngine)));
        return done.Task;
    }

    public static IReadOnlyList<AudioDevice> GetInputDeviceChoices() => AudioDevice.Enumerate(true).Select(choice => choice.Device).ToArray();
    public static IReadOnlyList<string> GetInputDevices() => Microphone.DeviceNames();

    /// <summary>Sets up the web radio microphone; null turns it off (FM: the mic goes through the desk).</summary>
    public void ConfigureMic(MicSettings? settings) => Post(() => _mic.Configure(settings));

    /// <summary>Opens (on air, music ducked) or closes the microphone.</summary>
    public void SetMic(bool on) => Post(() => _mic.Set(on && !_production && !Standby));

    /// <summary>True while the microphone is open.</summary>
    public bool MicLive => _mic.IsLive;

    /// <summary>Sets up the top of the hour time signal.</summary>
    public void ConfigureTimeSignal(TimeSignalSettings settings) => Post(() =>
    {
        _timeSignal = settings;
        _signalHour = null;
        _signalLead = null;
    });

    /// <summary>
    /// Plays the time signal on the Preview output, to check it off air: as it will sound at the next top of the
    /// hour, with that hour's announcement.
    /// </summary>
    public void PreviewTimeSignal(TimeSignalSettings settings)
    {
        var hour = TopOfHour(StationTime.Now);
        var (signal, announcement) = SignalFiles(settings, hour);
        int h = signal == null ? 0 : TimeSignal.Open(signal, Emit, out _, out double length);
        if (h != 0 && !BassMix.MixerAddChannel(_graph.PreviewBus, h, BassFlags.AutoFree)) { Bass.StreamFree(h); return; }
        double after = h != 0 ? Bass.ChannelBytes2Seconds(h, Bass.ChannelGetLength(h, PositionFlags.Bytes)) : 0;
        if (announcement == null) return;
        int a = Bass.CreateStream(SharedPaths.ToLocal(announcement), 0, 0, BassFlags.Decode | BassFlags.Float);
        if (a != 0 && !BassMix.MixerAddChannel(_graph.PreviewBus, a, BassFlags.AutoFree, Bass.ChannelSeconds2Bytes(_graph.PreviewBus, after), 0)) Bass.StreamFree(a);
    }

    /// <summary>
    /// What plays at <paramref name="hour"/>: the signal (a file or "" for the pips; null = none, the announcement
    /// takes its place and ends on the hour) and the announcement after it (or null).
    /// </summary>
    static (string? Signal, string? After) SignalFiles(TimeSignalSettings settings, DateTime hour)
    {
        var file = TimeSignal.HourFile(settings.HourFolder, hour);
        if (file == null) return (settings.File, null);
        return settings.HourAt == HourAnnouncement.Instead ? (file, null) : (settings.File, file);
    }

    /// <summary>Where the hour falls in what plays at <paramref name="hour"/> (seconds from its start), so it can start in time.</summary>
    double LeadFor(DateTime hour)
    {
        if (_signalLead is { } known && known.Hour == hour) return known.Seconds;
        var (signal, _) = SignalFiles(_timeSignal, hour);
        Bass.StreamFree(TimeSignal.Open(signal ?? "", Emit, out double hourAt, out _));
        _signalLead = (hour, hourAt);
        return hourAt;
    }

    /// <summary>Short 1 kHz tone on a card/channel pair, to find the right desk fader.</summary>
    public void PlayTestTone(OutputRoute route) => Post(() =>
    {
        if (!_production && !Standby) _graph.TestTone(route);
    });

    /// <summary>Called after the studio's live gate has been revoked, before releasing the station's lock.</summary>
    public Task WaitForStudioAudioDrain()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(() =>
        {
            try
            {
                StopStreaming();
                var drain = _graph.LiveOutputDrain();
                Task.Delay(drain).ContinueWith(_ => done.TrySetResult(), TaskScheduler.Default);
            }
            catch (Exception ex) { done.TrySetException(ex); }
        })) done.TrySetException(new ObjectDisposedException(nameof(PlayoutEngine)));
        return done.Task;
    }

    /// <summary>True when the Preview output is the same card and pair as Music or Cartwall, so pre-listening would be heard on air.</summary>
    public bool PreviewIsOnAir => _graph.PreviewOnAir;

    /// <summary>Open a library preview only when the Preview pair is separate from all on-air outputs.</summary>
    public PreviewPlayer? OpenOffAirPreview(string path)
    {
        lock (_previewRouting)
        {
            if (PreviewIsOnAir)
                throw new InvalidOperationException(L.T("Choose a separate Preview output in Settings → Audio to listen off air."));
            _offAirPreview?.Dispose();
            return _offAirPreview = OpenPreview(path);
        }
    }

    /// <summary>Opens a file for pre-listening on the Preview output (paused at the start), or null if it cannot be read.</summary>
    public PreviewPlayer? OpenPreview(string path)
    {
        int h = OpenStream(path, prescan: true);
        if (h == 0) return null;
        if (!BassMix.MixerAddChannel(_graph.PreviewBus, h, BassFlags.MixerChanPause))
        {
            Bass.StreamFree(h);
            return null;
        }
        return new PreviewPlayer(_graph, h);
    }

    /// <summary>Saved cue points for a file (empty if none).</summary>
    public CuePoints GetCues(string path) => _cues.Get(path) ?? CuePoints.None;

    /// <summary>
    /// Saves cue points for a file and applies them to every playlist item of that file. If the file is on air,
    /// the new Mix and Cue Out take effect straight away (if they are still ahead).
    /// </summary>
    public void SetCues(string path, CuePoints edited)
    {
        if (FileType(path) == TrackKind.VariableDuration) return;
        var cues = edited with { Auto = false, FileSize = null }; // set by hand now, also if they started as auto cue's
        _cues.Set(path, cues);
        Post(() =>
        {
            ApplyCues(path, cues);
            PlaylistUpdated();
        });
    }

    /// <summary>Cue points of these files changed in the cue store (set in another studio): apply them like <see cref="SetCues"/>.</summary>
    public void ReloadCues(IReadOnlyCollection<string> paths) => Post(() =>
    {
        foreach (var path in paths) ApplyCues(path, _cues.Get(path) ?? CuePoints.None);
        PlaylistUpdated();
    });

    void ApplyCues(string path, CuePoints cues, bool updateOnAir = true)
    {
        var comparer = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        for (int i = 0; i < _playlist.Count; i++)
            if (_playlist[i].Kind != TrackKind.VariableDuration && string.Equals(_playlist[i].Path, path, comparer))
                _playlist[i] = _playlist[i] with { Cues = cues.HasValues ? cues : null };

        if (updateOnAir && _current is { Track.Kind: not TrackKind.VariableDuration } deck && string.Equals(deck.Track.Path, path, comparer))
        {
            if (deck.MixSync != 0) BassMix.ChannelRemoveSync(deck.Handle, deck.MixSync);
            if (deck.CueOutSync != 0) BassMix.ChannelRemoveSync(deck.Handle, deck.CueOutSync);
            _current = deck with { Track = deck.Track with { Cues = cues.HasValues ? cues : null }, CueOutSync = 0, MixSync = 0 };
        }
    }

    /// <summary>
    /// Writes a file's tags (see <see cref="Tags.Write"/>) and shows the new artist and title on every playlist item of
    /// that file. Refused while the file can be heard (on air, playing out, on a cart): rewriting the tags can move
    /// the audio under the player. The file is written off the engine thread, so automation never waits for it.
    /// </summary>
    public Task SaveTagsAsync(string path, TrackTags tags, byte[]? cover) =>
        WriteFileTags(path, () => Tags.Write(path, tags, cover), tags);

    public Task SaveCueTagsAsync(string path, CuePoints cues) =>
        WriteFileTags(path, () => CueTags.Write(path, cues));

    Task WriteFileTags(string path, Action write, TrackTags? tags = null)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var comparer = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        Post(() =>
        {
            if (IsAudible(path, comparer) || IsAudible(SharedPaths.ToLocal(path), comparer) || _tagWriting.Contains(path))
            {
                done.SetException(new InvalidOperationException(L.T("This file is playing. Edit its tags once it has finished.")));
                return;
            }
            // The next item is opened ahead of time: let go of the file while it is rewritten.
            _tagWriting.Add(path);
            _cache.Forget(SharedPaths.ToLocal(path)); // what was read is the file before its new tags
            if (_preload is { } p && _playlist.Find(t => t.Id == p.Id) is { } pre && string.Equals(pre.Path, path, comparer))
            {
                Bass.StreamFree(p.Handle);
                _preload = null;
            }
            Task.Run(write).ContinueWith(result => Post(() =>
            {
                _tagWriting.Remove(path);
                _cache.Forget(SharedPaths.ToLocal(path)); // a read that ran meanwhile may be half old, half new
                if (result.IsCompletedSuccessfully && tags != null && !string.IsNullOrWhiteSpace(tags.Title))
                    for (int i = 0; i < _playlist.Count; i++)
                        if (string.Equals(_playlist[i].Path, path, comparer))
                            _playlist[i] = _playlist[i] with { Artist = tags.Artist.Trim(), Title = tags.Title.Trim() };
                PlaylistUpdated(); // opens the next item again
                if (result.IsCompletedSuccessfully)
                {
                    Emit(L.F("Tags saved: {0}", Path.GetFileName(path)));
                    done.SetResult();
                }
                else done.SetException(result.Exception!.InnerException ?? result.Exception);
            }));
        });
        return done.Task;
    }

    /// <summary>
    /// Puts a new file in the place of one the playlist may use (a news bulletin downloaded again): <paramref name="replace"/>
    /// runs off the engine thread once the file is let go (the copy read ahead and the one opened ahead). Refused while
    /// it can be heard (try again later). After it, auto cue's cue points for it are dropped (they were the old file's)
    /// and its playlist items take the new length.
    /// </summary>
    public Task ReplaceFileAsync(string path, Action replace)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var comparer = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        Post(() =>
        {
            // As the playlist has it, and as the sound library opened it (this computer's path).
            if (IsAudible(path, comparer) || IsAudible(SharedPaths.ToLocal(path), comparer) || _tagWriting.Contains(path))
            {
                done.SetException(new FilePlayingException());
                return;
            }
            _tagWriting.Add(path); // not opened ahead meanwhile
            _cache.Forget(SharedPaths.ToLocal(path));
            if (_preload is { } p && _playlist.Find(t => t.Id == p.Id) is { } pre && string.Equals(pre.Path, path, comparer))
            {
                Bass.StreamFree(p.Handle);
                _preload = null;
            }
            Task.Run(() =>
            {
                replace();
                return AudioProbe.Duration(path);
            }).ContinueWith(run => Post(() =>
            {
                _tagWriting.Remove(path);
                _cache.Forget(SharedPaths.ToLocal(path));
                if (run.IsCompletedSuccessfully)
                {
                    _waveforms.Forget(path);
                    _autoCueFailed.Remove(path);
                    if (_cues.GetAny(path) is { Auto: true } old)
                    {
                        _cues.DropAuto(path, old);
                        ApplyCues(path, CuePoints.None);
                    }
                    if (run.Result is > 0 and var seconds)
                        for (int i = 0; i < _playlist.Count; i++)
                            if (string.Equals(_playlist[i].Path, path, comparer) && _playlist[i].Id != _current?.Track.Id)
                                _playlist[i] = _playlist[i] with { Duration = seconds };
                }
                PlaylistUpdated(); // opens the next item again
                if (run.IsCompletedSuccessfully) done.SetResult();
                else done.SetException(run.Exception!.InnerException ?? run.Exception);
            }));
        });
        return done.Task;
    }

    /// <summary>
    /// Called on the engine thread before an item starts: a reason it mustn't go on air (a news bulletin too old), and
    /// it is passed over as a file that can't be played; null: it plays. Must be quick (no disk or network).
    /// </summary>
    public Func<string, string?>? Veto { get; set; }

    volatile IReadOnlyDictionary<string, TrackKind> _fileTypes = new Dictionary<string, TrackKind>();
    bool _fileTypesLoaded;

    public TrackKind FileType(string path) =>
        _fileTypes.TryGetValue(path, out var type) ? type : TrackClassifier.Classify(path);

    /// <summary>Refreshes file types for queued tracks without changing an item already on air.</summary>
    public void SetFileTypes(IReadOnlyDictionary<string, TrackKind> types) => Post(() =>
    {
        if (_fileTypesLoaded && types.Count == _fileTypes.Count &&
            types.All(pair => _fileTypes.TryGetValue(pair.Key, out var type) && type == pair.Value)) return;
        _fileTypes = types;
        _fileTypesLoaded = true;
        bool changed = false;
        for (int i = Math.Max(0, _cursorIndex + 1); i < _playlist.Count; i++)
        {
            var track = _playlist[i];
            if (!track.UsesLibraryType || track.Id == _current?.Track.Id) continue;
            var type = FileType(track.Path);
            if (track.Kind == type) continue;
            _playlist[i] = track with { Kind = type, Cues = type == TrackKind.VariableDuration ? null : _cues.Get(track.Path) };
            changed = true;
        }
        if (changed) PlaylistUpdated();
    });

    /// <summary>The file is being heard: on air, still fading or playing out under the next item, or on a cart.</summary>
    bool IsAudible(string path, StringComparison comparer)
    {
        if (_current is { } deck && string.Equals(deck.Track.Path, path, comparer)) return true;
        foreach (int h in _playingOut.Concat(_fading).Concat(_carts.Keys))
            if (Bass.ChannelIsActive(h) != PlaybackState.Stopped && string.Equals(Bass.ChannelGetInfo(h).FileName, path, comparer))
                return true;
        return false;
    }

    // ───────────────────────── Public API (thread-safe, non-blocking) ─────────────────────────

    /// <summary>
    /// Another computer is on air (a standby studio): nothing goes on air from this one, neither the playlist, fill
    /// music, carts or the time signal. Listening remains available on a separate Preview output.
    /// </summary>
    public bool Standby
    {
        get => _standby;
        set
        {
            if (_standby == value) return;
            _standby = value;
            if (value) Post(() =>
            {
                if (_current != null || _state != (int)PlayerState.Stopped) StopInternal();
                StopCartsImmediately();
                _mic.Set(false);
            });
        }
    }

    volatile bool _standby;

    public AutomationMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            Post(() =>
            {
                if (!AutoAdvance && _waitingForFill && _current == null && _connecting == null) StopInternal();
                else PlaylistUpdated();
            });
        }
    }

    public bool AutoAdvance
    {
        get => Mode != AutomationMode.Manual;
        set => Mode = value ? AutomationMode.Auto : AutomationMode.Manual;
    }

    public bool LoadsRotation => Mode == AutomationMode.Auto && _current?.Repeat != true;

    /// <summary>Sets up dead air detection.</summary>
    public void ConfigureSilence(SilenceSettings settings) => Post(() =>
    {
        _silence = settings;
        _silentSince = null;
    });

    /// <summary>
    /// Where music comes from when the playlist runs out in AUTO: called on the engine thread for a file to add
    /// (null = nothing). Null turns it off: the player stops at the end of the playlist.
    /// </summary>
    public void ConfigureFill(Func<string?>? source) => Post(() =>
    {
        _fill = source;
        _badFill.Clear();
        PlaylistUpdated();
    });

    /// <summary>Sets up loudness levelling. Switched on, the playlist's files are measured in the background.</summary>
    public void ConfigureProgramProcessing(ProgramProcessingSettings settings) =>
        Post(() => _graph.ConfigureProgramProcessing(settings));

    public void OpenProgramPlugins(string folder, IReadOnlyCollection<string> enabled) =>
        Post(() => _graph.OpenProgramPlugins(folder, enabled, Emit));

    public void ConfigureLoudness(LoudnessSettings settings) => Post(() =>
    {
        _loudness = settings;
        if (!settings.Enabled) return;
        foreach (var t in _playlist.Skip(Math.Max(0, _cursorIndex))) if (!t.IsStream && !t.IsTake) _loudnessWorker.Add(t.Path);
    });

    /// <summary>
    /// Auto cue: on, the songs coming up that have no cue points get them from their sound, one at a time in the
    /// background (Cue In past silence at the start, Cue Out before silence at the end, Mix on a fade-out), kept like
    /// cue points set by hand (shared through the library) but marked as auto cue's; hand-set ones are never touched.
    /// Off, auto cue's cue points are left out.
    /// </summary>
    public void ConfigureAutoCue(bool enabled, CueThresholds? thresholds = null) => Post(() =>
    {
        bool changed = _autoCue != enabled;
        _autoCue = enabled;
        _cueThresholds = thresholds ?? new();
        _cues.UseAuto = enabled;
        if (!changed) { PreAnalyzeVariableCues(NextTrack()); return; }
        var comparer = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        foreach (var path in _playlist.Where(t => !t.IsStream).Select(t => t.Path).Distinct(comparer).ToList())
            if (_cues.GetAny(path) is { Auto: true }) ApplyCues(path, _cues.Get(path) ?? CuePoints.None);
        PlaylistUpdated();
    });

    static long? FileSize(string path)
    {
        try { return new FileInfo(SharedPaths.ToLocal(path)).Length; }
        catch (Exception) { return null; }
    }

    /// <summary>How many coming items auto cue looks ahead to.</summary>
    const int AutoCueAhead = 10;

    public void AnalyzeImportedFiles(IEnumerable<string> paths)
    {
        var files = paths.ToList();
        Post(() =>
        {
            RequestAutoCues(files);
            AutoCueNext();
        });
    }

    void RequestAutoCues(IEnumerable<string> paths)
    {
        foreach (var path in paths)
            _importCueFiles.Enqueue(SharedPaths.ToLibrary(path));
    }

    /// <summary>Analyze an imported or upcoming file without cue points off the playout thread.</summary>
    void AutoCueNext()
    {
        // Only the computer on air (a standby one has the same from the library); and not while a load that ran out
        // of time (a share that doesn't answer) still hangs.
        if (_standby || _autoCueing != null || _autoCueLoad is { IsCompleted: false }) return;
        bool NeedsCues(string path) => FileType(path) != TrackKind.VariableDuration &&
            _cues.GetAny(path) == null && !_autoCueFailed.Contains(path);
        string? imported = null;
        while (_importCueFiles.TryDequeue(out var file))
        {
            if (!NeedsCues(file)) continue;
            imported = file;
            break;
        }
        // The ones after the item on air (that one has started from where it was).
        var thresholds = _cueThresholds;
        var upcoming = imported == null && _autoCue ? _playlist.Skip(_cursorIndex + 1).Take(AutoCueAhead)
            .FirstOrDefault(t => (t.Kind == TrackKind.Music || thresholds.UseExplicitDbfs && !t.IsStream) &&
                t.Kind != TrackKind.VariableDuration && !t.IsTake && !IsUrl(t.Path) && NeedsCues(t.Path)) : null;
        string? path = imported ?? upcoming?.Path;
        if (path == null) return;
        _autoCueing = path;
        // The waveform and vocal detector run off the playout thread. The file's size ties the cues to this version.
        var kind = thresholds.UseExplicitDbfs && upcoming != null ? upcoming.Kind : FileType(path);
        var load = Task.Run(() => AudioProbe.AnalyzeCuePoints(path, FileSize(path), thresholds, kind));
        _autoCueLoad = load;
        load.ContinueWith(_ => Post(AutoCueNext), TaskScheduler.Default); // also after it ran out of time
        // A file on a share that doesn't answer: passed over after a minute, so the others still get theirs.
        Task.WhenAny(load, Task.Delay(TimeSpan.FromMinutes(1))).ContinueWith(_ => Post(() =>
        {
            _autoCueing = null;
            if (load.IsCompletedSuccessfully && load.Result is { } cues)
            {
                if (!_cueThresholds.DetectIntro) cues = cues with { Intro = null };
                // Only if it still has none: set by hand (here or in another studio) meanwhile, those stay.
                if ((imported != null || _autoCue) && _cues.SetIfNone(path, cues))
                    ApplyCues(path, _cues.Get(path) ?? CuePoints.None);
            }
            else _autoCueFailed.Add(path);
            PlaylistUpdated(); // and the next one
        }), TaskScheduler.Default);
    }

    /// <summary>Measures these files' loudness in the background (carts, scheduled items), if levelling is on.</summary>
    public void MeasureLoudness(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        // On the engine thread: after a ConfigureLoudness posted just before.
        Post(() =>
        {
            if (!_loudness.Enabled) return;
            foreach (var path in list) _loudnessWorker.Add(path);
        });
    }

    /// <summary>A file's measured loudness, or null if it hasn't been measured (yet).</summary>
    public LoudnessInfo? GetLoudness(string path) => _loudnessStore.Get(path);

    /// <summary>
    /// A scheduled event (or ad break): puts its items in the playlist. Hard: after the item on air, and the first
    /// starts now (what is on air fades out). Soft: they follow the item on air (after other events still waiting),
    /// with a <see cref="EventTiming.MaxDelay"/> at most that late. EndAt: placed where the playlist will be when it
    /// has to start to end on time, and the playlist before it is backtimed (see <see cref="Backtime"/>). With the
    /// player stopped or paused they wait as next, for the operator.
    /// </summary>
    public void InsertEvent(string label, IReadOnlyList<ScheduledItem> items, EventTiming timing) => Post(() =>
    {
        // One that has to end at a time: its files measured exactly (a length from the file's header may be off by seconds).
        var tracks = Scheduled(label, items, exact: timing.Start == EventStart.EndAt);
        if (tracks.Count == 0)
        {
            Emit(L.F("{0}: nothing to play", label));
            return;
        }
        if (_loudness.Enabled) foreach (var t in tracks) if (!t.IsStream && !t.IsTake) _loudnessWorker.Add(t.Path);
        bool playing = State == PlayerState.Playing;
        if (!playing) DropStale(); // what came due earlier while stopped doesn't pile up

        if (timing is { Start: EventStart.EndAt, EndsAt: { } endsAt })
        {
            // On the hour with a time signal that stops what plays: it ends as the signal starts (the signal takes it
            // to the hour), not cut by it.
            var localEnd = StationTime.FromUtc(endsAt);
            if (_timeSignal.Mode == TimeSignalMode.Stop && localEnd.Minute == 0 && localEnd.Second == 0)
            {
                endsAt = endsAt.AddSeconds(-(LeadFor(localEnd) + SignalFadeSeconds));
                Emit(L.F("{0}: ends at {1:HH:mm:ss}, as the time signal for {2:HH:mm} starts", label, StationTime.FromUtc(endsAt), localEnd));
            }
            var startAt = endsAt - TimeSpan.FromSeconds(ChainLength(tracks));
            tracks[0] = tracks[0] with { StartBy = startAt, Backtime = true };
            double left = (startAt - DateTime.UtcNow).TotalSeconds;
            if (playing && left <= BacktimeTolerance)
            {
                // Already due (the app started late): now, ending late by as much.
                InsertAfterOnAir(tracks, afterWaiting: false);
                Emit(L.F("{0}: on air ({1:0} s late to end on time)", label, -left));
                FadePlayingOut(EventFadeSeconds);
                StartTrack(tracks[0], _current == null ? 0 : EventFadeSeconds);
                return;
            }
            int at = playing && AutoAdvance ? BacktimePosition(left, startAt) : -1;
            if (at < 0) InsertAfterOnAir(tracks, afterWaiting: true);
            else
            {
                _playlist.InsertRange(at, tracks);
                if (at <= _cursorIndex) _cursorIndex += tracks.Count;
            }
            Emit(L.F("{0}: starts at {1:HH:mm:ss} to end at {2:HH:mm:ss}", label, StationTime.FromUtc(startAt), StationTime.FromUtc(endsAt)));
            PlaylistUpdated();
            return;
        }

        bool hard = timing.Start == EventStart.Hard;
        bool isBreak = IsBreak(tracks[0]);
        // Gone in early (a window): not before its time while no song is ending to start it.
        var notBefore = timing.NotBefore is { } nb && nb > DateTime.UtcNow ? nb : (DateTime?)null;
        if (notBefore != null) tracks[0] = tracks[0] with { NotBefore = notBefore };
        if (!hard && timing.MaxDelay is { } delay && delay > TimeSpan.Zero)
            tracks[0] = tracks[0] with { StartBy = DateTime.UtcNow + delay };
        // A hard one waiting while the player is stopped is due now: started at Play soon after, left out if much later.
        // An ad break too, and it goes on air by itself after a warning (BreakWhileStopped) — at its time, if it came early.
        if ((hard || isBreak) && !playing) tracks[0] = tracks[0] with { StartBy = notBefore ?? DateTime.UtcNow };
        InsertAfterOnAir(tracks, afterWaiting: !hard);
        // A filler on air was only there to reach it: it fades and the event starts now.
        bool afterFiller = _current?.Track.Tag == FillerTag;
        if (playing && (hard || afterFiller || (_current == null && _connecting == null)))
        {
            Emit(L.F("{0}: on air", label));
            FadePlayingOut(EventFadeSeconds);
            StartTrack(tracks[0], _current == null ? 0 : EventFadeSeconds);
        }
        else if (isBreak && !playing) _nextTimedCheck = DateTime.MinValue; // announced at once
        else
        {
            Emit(playing ? L.F("{0}: plays next", label)
                : State == PlayerState.Paused ? L.F("{0}: waiting as next (the player is paused)", label)
                : L.F("{0}: waiting as next (the player is stopped)", label));
            PlaylistUpdated();
        }
    });

    /// <summary>
    /// Inserts items after the item on air (or after a stream that is about to go on air); with
    /// <paramref name="afterWaiting"/>, also after scheduled items still waiting there, so events play in the order
    /// they were due.
    /// </summary>
    void InsertAfterOnAir(List<Track> tracks, bool afterWaiting)
    {
        int at = _cursorIndex + 1;
        if (_connecting is { } connecting && _playlist.FindIndex(t => t.Id == connecting) is var c and >= 0) at = c + 1;
        at = Math.Clamp(at, 0, _playlist.Count);
        if (afterWaiting)
            while (at < _playlist.Count && _playlist[at].Event != null && !_played.Contains(_playlist[at].Id)) at++;
        _playlist.InsertRange(at, tracks);
        if (at <= _cursorIndex) _cursorIndex += tracks.Count;
    }

    /// <summary>Adds items a scheduled event put in the playlist, with their label as it was (a saved playlist).</summary>
    public void AddScheduled(string label, IReadOnlyList<ScheduledItem> items, int insertAt = -1) => Post(() =>
        Insert(Scheduled(label, items), insertAt));

    public static bool CanInsertVoiceBetween(Track before, Track after) =>
        Playable(before) && Playable(after) && before.Kind is not (TrackKind.Voice or TrackKind.Commercial) &&
        before.Lock == ItemLock.Free && after.Lock == ItemLock.Free && !before.InBreak && !after.InBreak &&
        !after.FollowsPrevious && after.StartBy == null;

    public void InsertVoiceTrack(Guid before, Guid after, string path, double overlap = 0, double? nextAt = null,
        Guid? replace = null) => Post(() =>
    {
        int index = _playlist.FindIndex(t => t.Id == before);
        int nextIndex = index + (replace == null ? 1 : 2);
        if (index <= _cursorIndex || index < 0 || nextIndex >= _playlist.Count ||
            _playlist[nextIndex].Id != after || !CanInsertVoiceBetween(_playlist[index], _playlist[nextIndex]) ||
            _connecting == before || _connecting == after ||
            (replace is { } id && (_playlist[index + 1] is not { Kind: TrackKind.Voice, FollowsPrevious: true, Lock: ItemLock.Free } existing ||
                existing.Id != id || _connecting == id || _played.Contains(id))))
        {
            Emit(L.T("The voice track needs two adjacent upcoming audio files."));
            return;
        }

        if (SafeProbe(path) is not { } voice) return;
        if (nextAt is >= 0 && nextAt < voice.Duration)
        {
            var cues = new CuePoints(Mix: Math.Max(0.01, nextAt.Value));
            _cues.Set(voice.Path, cues);
            voice = voice with { Cues = cues };
        }
        voice = voice with
        {
            Kind = TrackKind.Voice, UsesLibraryType = false, FollowsPrevious = true,
            Overlap = double.IsFinite(overlap) ? Math.Clamp(overlap, 0, _playlist[index].PlayLength) : 0,
        };
        if (replace == null) Insert([voice], index + 1);
        else
        {
            var old = _playlist[index + 1];
            _playlist[index + 1] = voice with { Id = old.Id, AssignedDeck = old.AssignedDeck, Note = old.Note, PlaylistMarker = old.PlaylistMarker };
            PlaylistUpdated();
        }
    });

    public Task SetVoiceTrackOverlapAsync(Guid before, Guid voice, double overlap)
    {
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(() =>
        {
            int at = _playlist.FindIndex(t => t.Id == voice);
            if (at <= _cursorIndex + 1 || at < 1 || _playlist[at - 1].Id != before ||
                _playlist[at] is not { Kind: TrackKind.Voice, FollowsPrevious: true, Lock: ItemLock.Free } track ||
                _played.Contains(voice) || _connecting == before || _connecting == voice)
            {
                saved.SetException(new InvalidOperationException(L.T("The voice track needs two adjacent upcoming audio files.")));
                return;
            }
            _playlist[at] = track with { Overlap = double.IsFinite(overlap) ? Math.Max(0, overlap) : 0 };
            saved.SetResult();
            PlaylistUpdated();
        })) saved.SetException(new ObjectDisposedException(nameof(PlayoutEngine)));
        return saved.Task;
    }

    /// <summary>
    /// Adds items at the end of the playlist, not part of an event, each with its kind (a smart playlist's songs and
    /// jingles: a jingle category's files are jingles wherever they are kept).
    /// </summary>
    public void AddItems(IReadOnlyList<ScheduledItem> items, bool rotationOnly = false) => Post(() =>
    {
        if (!rotationOnly || LoadsRotation) Insert(Scheduled(null, items), -1);
    });

    /// <summary>Adds items before the item <paramref name="before"/> (at the end if it isn't in the playlist any more).</summary>
    public void AddItemsBefore(IReadOnlyList<ScheduledItem> items, Guid before, bool rotationOnly = false) => Post(() =>
    {
        if (rotationOnly && !LoadsRotation) return;
        int at = _playlist.FindIndex(t => t.Id == before);
        Insert(Scheduled(null, items), at);
    });

    /// <summary>Opens the items of a scheduled event (files that can't be read are left out), labelled with it.</summary>
    List<Track> Scheduled(string? label, IReadOnlyList<ScheduledItem> items, bool exact = false)
    {
        var tracks = new List<Track>();
        foreach (var item in items)
        {
            Volatile.Write(ref _heartbeat, Environment.TickCount64);
            var track = item.StreamName != null
                ? new Track(Guid.NewGuid(), item.Path.Trim(), "", item.StreamName, Math.Max(0, item.StreamSeconds), StreamKind(item.Path))
                : Takes.KindOf(item.Path) is { } take
                    ? new Track(Guid.NewGuid(), item.Path, "", TakeTitle(take), Takes.Estimate(take), TrackKind.Jingle)
                : SafeProbe(item.Path, exact);
            if (track != null)
                tracks.Add(track with
                {
                    Kind = item.UsesLibraryType && _fileTypesLoaded ? track.Kind : item.Kind ?? track.Kind,
                    UsesLibraryType = track.UsesLibraryType && (item.UsesLibraryType || item.Kind == null),
                    Event = label, Advertiser = item.Advertiser,
                    Lock = item.Lock, StartBy = item.StartBy, Backtime = item.Backtime, PlayedAt = item.PlayedAt, InBreak = item.InBreak,
                    Tag = item.Tag, Overlap = Math.Max(0, item.Overlap), FollowsPrevious = item.FollowsPrevious, Note = item.Note,
                    PlaylistMarker = item.PlaylistMarker,
                    AssignedDeck = item.AssignedDeck is >= 0 and < DeckOutputs.Count ? item.AssignedDeck : null,
                });
        }
        return tracks;
    }

    /// <summary>
    /// After a restart: the items up to <paramref name="index"/> (the one that was on air) count as played, and with
    /// <paramref name="play"/> the one after it starts, so a file that brought the app down isn't played again.
    /// </summary>
    /// <returns>Completes once done; the playlist added before it is then complete.</returns>
    public Task Resume(int index, bool play)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { ResumeAt(index, play); }
            finally { done.SetResult(); }
        });
        return done.Task;
    }

    /// <summary>Copies the playlist after any edits already queued on the engine thread.</summary>
    public Task<IReadOnlyList<Track>?> GetPlaylistItemsAsync(bool includePlayed = true)
    {
        var done = new TaskCompletionSource<IReadOnlyList<Track>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(() => done.SetResult(includePlayed ? _playlist.ToArray()
                : _playlist.Where(track => !_played.Contains(track.Id)).ToArray()))) done.SetResult(null);
        return done.Task;
    }

    void ResumeAt(int index, bool play)
    {
        index = Math.Min(index, _playlist.Count - 1);
        for (int i = 0; i <= index; i++) _played.Add(_playlist[i].Id);
        _cursorIndex = index;
        PlaylistUpdated();
        if (DropStale()) PlaylistUpdated();
        if (!play || _current != null) return;
        Emit(L.T("Carrying on after a restart"));
        if (NextTrack() is { } next) StartTrack(next, 0);
        else if (!StartFill()) WaitForItems();
    }

    /// <summary>
    /// AUTO with nothing to play yet and no fill music (just started, the daily playlist on its way): on duty, and the
    /// first item put in the playlist goes on air (see <see cref="Insert"/>), instead of staying stopped.
    /// </summary>
    void WaitForItems()
    {
        if (!AutoAdvance || _standby) return;
        _waitingForFill = true;
        _state = (int)PlayerState.Playing;
        Emit(L.T("Waiting for something to play: the first item put in the playlist goes on air"));
        PlaylistUpdated();
    }

    /// <summary>False when the engine thread has been stuck for <paramref name="seconds"/>: automation has stopped.</summary>
    public bool IsResponsive(double seconds) => Environment.TickCount64 - Volatile.Read(ref _heartbeat) < seconds * 1000;

    /// <summary>Crossfade length in seconds. Applies to tracks started after the change.</summary>
    public double CrossfadeSeconds
    {
        get => Volatile.Read(ref _crossfadeSeconds);
        set => Volatile.Write(ref _crossfadeSeconds, Math.Clamp(value, 0, 15));
    }

    /// <summary>Crossfade into or out of jingles, adverts and programmes (0 = they start and end cleanly).</summary>
    public double OtherCrossfadeSeconds
    {
        get => Volatile.Read(ref _otherCrossfadeSeconds);
        set => Volatile.Write(ref _otherCrossfadeSeconds, Math.Clamp(value, 0, 15));
    }

    static bool IsSong(Track t) => t.Kind is TrackKind.Music or TrackKind.Stream;

    /// <summary>
    /// The crossfade from <paramref name="from"/> into <paramref name="to"/> (null: not known yet): song to song the
    /// crossfade, anything with a jingle, advert or programme on either side the other one; none into or out of a
    /// pause (it starts as the item before ends, and the next item as it ends).
    /// </summary>
    public double CrossfadeBetween(Track from, Track? to) =>
        from.IsPause || to?.IsPause == true ? 0 : IsSong(from) && (to == null || IsSong(to)) ? CrossfadeSeconds : OtherCrossfadeSeconds;

    /// <summary>The estimated end of a queued item, before opening its audio file.</summary>
    public static double PlannedEnd(Track track, Track? next) =>
        !track.IsStream && (next == null || next.IsPause) ? track.Duration : Math.Min(track.End, track.Duration);

    public double PlannedMixPoint(Track track, Track? next, double end)
    {
        if (next == null || next.IsPause || track.IsPause) return end;
        if (next is { Kind: TrackKind.Voice, FollowsPrevious: true }) return Math.Max(track.Start, end - next.Overlap);
        double mix = Math.Min(track.MixPoint(CrossfadeBetween(track, next)), end);
        double overlap = next.OverlapOver(track);
        return overlap > 0 ? Math.Max(track.Start, Math.Min(mix, end - overlap)) : mix;
    }

    public static bool CanRepeat(Track track) => Playable(track) && track.Kind != TrackKind.Commercial && !track.InBreak;

    public void ToggleRepeat(Guid id) => Post(() =>
    {
        if (_current is not { } deck || deck.Track.Id != id || !CanRepeat(deck.Track)) return;
        _current = deck with { Repeat = !deck.Repeat };
        PlaylistUpdated();
    });

    /// <summary>Adds files at an index, or between surviving neighbours when a drop needed an import dialog first.</summary>
    public void AddFiles(IEnumerable<string> paths, int insertAt = -1, Guid? before = null, Guid? after = null, bool upcomingOnly = false)
    {
        var list = paths.ToList();
        Post(() =>
        {
            // Adding a large folder can take a while: still alive.
            var tracks = list.Select(p => { Volatile.Write(ref _heartbeat, Environment.TickCount64); return SafeProbe(p); }).OfType<Track>().ToList();
            int right = before is { } r ? _playlist.FindIndex(t => t.Id == r) : -1;
            int left = after is { } l ? _playlist.FindIndex(t => t.Id == l) : -1;
            int at = right >= 0 ? right : left >= 0 ? left + 1 : insertAt;
            if (upcomingOnly && at >= 0) at = Math.Max(at, _cursorIndex + 1);
            if (upcomingOnly && tracks is [{ Kind: TrackKind.Voice } voice] && at > _cursorIndex + 1 && at > 0 &&
                at < _playlist.Count && CanInsertVoiceBetween(_playlist[at - 1], _playlist[at]))
                tracks[0] = voice with { FollowsPrevious = true, UsesLibraryType = false };
            Insert(tracks, at);
        });
    }

    public void QueueDeckFiles(int deck, IReadOnlyList<string> paths) => Post(() =>
    {
        if (!_deckMode || (uint)deck >= DeckOutputs.Count) return;
        var tracks = paths.Select(path => SafeProbe(path)).OfType<Track>().Select(t => t with { AssignedDeck = deck }).ToList();
        if (tracks.Count == 0) return;
        RequestAutoCues(tracks.Select(t => t.Path));
        Insert(tracks, DeckQueueIndex());
    });

    public void QueueDeckRows(int deck, IReadOnlyList<Guid> ids) => Post(() =>
    {
        if (!_deckMode || (uint)deck >= DeckOutputs.Count) return;
        var selected = ids.ToHashSet();
        var block = new List<Track>();
        var move = new HashSet<Guid>();
        for (int i = _cursorIndex + 1; i < _playlist.Count; i++)
        {
            var track = _playlist[i];
            if (!selected.Contains(track.Id) || track.IsPause || track.Id == _current?.Track.Id || _played.Contains(track.Id)) continue;
            if (track.Lock != ItemLock.Locked && !track.FollowsPrevious)
            {
                int end = i + 1;
                while (end < _playlist.Count && _playlist[end].FollowsPrevious) end++;
                if (_playlist.GetRange(i + 1, end - i - 1).Any(t => t.Lock == ItemLock.Locked || _played.Contains(t.Id))) continue;
                block.Add(track with { AssignedDeck = deck });
                move.Add(track.Id);
                while (i + 1 < end)
                {
                    var following = _playlist[++i];
                    block.Add(following);
                    move.Add(following.Id);
                }
            }
        }
        if (block.Count == 0) return;
        _playlist.RemoveAll(t => move.Contains(t.Id));
        Insert(block, DeckQueueIndex());
    });

    int DeckQueueIndex()
    {
        int at = _cursorIndex + 1;
        var active = _current?.Track;
        while (at < _playlist.Count && (_playlist[at].AssignedDeck != null || _playlist[at].FollowsPrevious ||
            (active is { InBreak: true } && _playlist[at].InBreak && active.Event == _playlist[at].Event))) at++;
        return at;
    }

    /// <summary>
    /// Adds another station's internet stream (http/https URL), an input or a pause (<see cref="Pause.Path"/>), played
    /// for <paramref name="seconds"/> or, with 0, until Stop or Next.
    /// </summary>
    public void AddStream(string url, string name, double seconds, int insertAt = -1) => Post(() =>
        Insert([new Track(Guid.NewGuid(), url.Trim(), "", string.IsNullOrWhiteSpace(name) ? url.Trim() : name.Trim(), Math.Max(0, seconds), StreamKind(url))], insertAt));

    /// <summary>Adds a pause: no sound for <paramref name="seconds"/> (0: until Next), with what to talk about as its title.</summary>
    public void AddPause(string comment, double seconds, int insertAt = -1) =>
        AddStream(Pause.Path, string.IsNullOrWhiteSpace(comment) ? L.T("Pause") : comment, seconds, insertAt);

    static TrackKind StreamKind(string path) => Pause.Is(path) ? TrackKind.Pause : TrackKind.Stream;

    void Insert(List<Track> tracks, int insertAt)
    {
        if (_fileTypesLoaded)
        {
            for (int i = 0; i < tracks.Count; i++)
            {
                var track = tracks[i];
                if (!track.UsesLibraryType) continue;
                var type = FileType(track.Path);
                if (type != track.Kind) tracks[i] = track with { Kind = type, Cues = type == TrackKind.VariableDuration ? null : _cues.Get(track.Path) };
            }
        }
        for (int i = 0; i < tracks.Count; i++)
            if (tracks[i] is { Kind: TrackKind.VariableDuration, Cues: not null } variable)
                tracks[i] = variable with { Cues = null };
        int at = insertAt < 0 || insertAt > _playlist.Count ? _playlist.Count : insertAt;
        _playlist.InsertRange(at, tracks);
        if (at <= _cursorIndex) _cursorIndex += tracks.Count;
        if (_loudness.Enabled) foreach (var t in tracks) if (!t.IsStream && !t.IsTake) _loudnessWorker.Add(t.Path);
        PlaylistUpdated();
        // AUTO ran out and was waiting for fill music (none could be had): what was just added goes on air now.
        if (_waitingForFill && _current == null && _connecting == null && AutoAdvance && !_standby && NextTrack() is { } next)
        {
            _waitingForFill = false;
            StartTrack(next, 0);
        }
    }

    public void Remove(Guid id) => Post(() =>
    {
        int i = _playlist.FindIndex(t => t.Id == id);
        if (i < 0) return;
        if (IsKept(_playlist[i]))
        {
            Emit(_playlist[i].Lock == ItemLock.Locked
                ? L.F("{0} can't be removed: the schedule locked it ({1})", _playlist[i].Display, _playlist[i].Event)
                : L.F("{0} can't be removed: the schedule only lets it be moved ({1})", _playlist[i].Display, _playlist[i].Event));
            return;
        }
        bool connecting = _playlist[i].Id == _connecting;
        _playlist.RemoveAt(i);
        // Keep the cursor pointing "between" items so Next still means the following track.
        if (i <= _cursorIndex) _cursorIndex--;
        if (connecting) CancelConnecting();
        // Its voice track goes with it: it talks about this item.
        while (i < _playlist.Count && _playlist[i].FollowsPrevious && !_played.Contains(_playlist[i].Id) && _current?.Track.Id != _playlist[i].Id)
        {
            _playlist.RemoveAt(i);
            if (i <= _cursorIndex) _cursorIndex--;
        }
        PlaylistUpdated();
    });

    /// <summary>Changes a pause that isn't on air yet: what to talk about, and how long (0: until Next).</summary>
    public void EditPause(Guid id, string comment, double seconds) => Post(() =>
    {
        int i = _playlist.FindIndex(t => t.Id == id);
        if (i < 0 || !_playlist[i].IsPause || _played.Contains(id) || _current?.Track.Id == id || _connecting == id) return;
        _playlist[i] = _playlist[i] with { Title = string.IsNullOrWhiteSpace(comment) ? L.T("Pause") : comment.Trim(), Duration = Math.Max(0, seconds) };
        PlaylistUpdated();
    });

    public void SetPlaylistMarker(Guid id, string? text) => Post(() =>
    {
        int index = _playlist.FindIndex(t => t.Id == id);
        if (index < 0 || (_played.Contains(id) && _current?.Track.Id != id)) return;
        var marker = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if (_playlist[index].PlaylistMarker == marker) return;
        _playlist[index] = _playlist[index] with { PlaylistMarker = marker };
        PublishPlaylist();
    });

    public void UpdatePlaylistNote(Guid id, string expectedTag, string tag, string label, string note) => Post(() =>
    {
        int index = _playlist.FindIndex(t => t.Id == id && t.Tag == expectedTag);
        if (index < 0 || (_played.Contains(id) && _current?.Track.Id != id)) return;
        _playlist[index] = _playlist[index] with { Tag = tag, Event = label, Note = note };
        if (_current is { } current && current.Track.Id == id)
            _current = current with { Track = current.Track with { Tag = tag, Event = label, Note = note } };
        PublishPlaylist();
    });

    public void MovePlaylistMarker(Guid from, Guid to) => Post(() =>
    {
        int source = _playlist.FindIndex(t => t.Id == from);
        int destination = _playlist.FindIndex(t => t.Id == to);
        if (source < 0 || destination < 0 || _playlist[source].PlaylistMarker is not { } marker ||
            _playlist[destination].PlaylistMarker != null ||
            (_played.Contains(from) && _current?.Track.Id != from) ||
            (_played.Contains(to) && _current?.Track.Id != to)) return;
        _playlist[source] = _playlist[source] with { PlaylistMarker = null };
        _playlist[destination] = _playlist[destination] with { PlaylistMarker = marker };
        PublishPlaylist();
    });

    /// <summary>
    /// Move items (kept in their current order) so they sit before the item now at
    /// <paramref name="insertAt"/>; an index past the end moves them to the bottom.
    /// </summary>
    public void Move(IReadOnlyCollection<Guid> ids, int insertAt) => Post(() =>
    {
        int firstUpcoming = _cursorIndex + 1;
        if (insertAt < firstUpcoming) return;
        var moving = _playlist.Skip(firstUpcoming)
            .Where(t => ids.Contains(t.Id) && !_played.Contains(t.Id) && t.Id != _current?.Track.Id)
            .Select(t => t.Id).ToHashSet();
        // An item's voice track moves with it.
        for (int i = 0; i + 1 < _playlist.Count; i++)
            if (moving.Contains(_playlist[i].Id) && _playlist[i + 1] is { FollowsPrevious: true } following &&
                !_played.Contains(following.Id) && following.Id != _current?.Track.Id) moving.Add(following.Id);
        foreach (var locked in _playlist.Where(t => moving.Contains(t.Id) && t.Lock == ItemLock.Locked).ToList())
        {
            Emit(L.F("{0} can't be moved: the schedule locked it ({1})", locked.Display, locked.Event));
            moving.Remove(locked.Id);
        }
        var block = _playlist.Where(t => moving.Contains(t.Id)).ToList();
        if (block.Count == 0) return;

        // Anchor on the first non-moving item at/after the drop point, so indices stay meaningful after removal.
        var anchor = _playlist.Skip(insertAt).FirstOrDefault(t => !moving.Contains(t.Id));

        _playlist.RemoveAll(t => moving.Contains(t.Id));
        int at = anchor == null ? _playlist.Count : _playlist.IndexOf(anchor);
        _playlist.InsertRange(at, block);

        PlaylistUpdated();
    });

    /// <summary>
    /// The stream being connected to was taken out of the list: it doesn't go on air when it connects. With nothing on
    /// air, AUTO goes on with the next item (or stops).
    /// </summary>
    void CancelConnecting()
    {
        _connectAttempt++;
        _connecting = null;
        DropConnection();
        if (_current != null) return;
        if (AutoAdvance && NextTrack() is { } next) StartTrack(next, 0);
        else StopInternal();
    }

    /// <summary>Clears the playlist, keeping the on-air item, protected scheduled items and optionally played items.</summary>
    public void Clear(bool keepPlayed = false) => Post(() =>
    {
        bool connecting = _connecting is { } c && !_playlist.Any(t => t.Id == c && IsKept(t));
        var current = _current?.Track;
        var kept = _playlist.Where(IsKept).ToList();
        _playlist.RemoveAll(t => !keepPlayed || !_played.Contains(t.Id) || t.Id == current?.Id);
        _played.IntersectWith(_playlist.Select(t => t.Id));
        if (current != null) { _playlist.Add(current); _played.Add(current.Id); }
        _cursorIndex = _playlist.Count - 1;
        _playlist.AddRange(kept.Where(t => t.Id != current?.Id));
        if (kept.Count > 0) Emit(L.F("Playlist cleared; {0} scheduled items the schedule keeps are still there", kept.Count));
        if (connecting) CancelConnecting();
        PlaylistUpdated();
    });

    /// <summary>An item still to play that the schedule doesn't let the operator remove (locked or movable only).</summary>
    bool IsKept(Track t) => t.Lock != ItemLock.Free && !_played.Contains(t.Id);

    /// <summary>Start playback. With an id, crossfade into that item now; otherwise resume or start the next item.</summary>
    public void Play(Guid? id = null, bool restartCurrent = true) => Post(() =>
    {
        if (!restartCurrent && id is { } requested && _current?.Track.Id == requested) return;
        _breakThenStop = null; // the operator plays: the playlist goes on after a break
        if (id is { } target)
        {
            var t = _playlist.FirstOrDefault(x => x.Id == target);
            if (t == null) return;
            CutShort(L.T("started another item"));
            KeepSkipped(t);
            FadePlayingOut(ManualFade);
            StartTrack(t, ManualFade);
            return;
        }
        if (_current != null && State == PlayerState.Paused) { SetPaused(false); return; }
        if (_current != null) return;
        if (DropStale()) PlaylistUpdated();
        // At the end of the list, Play starts again from the top; with nothing in it, fill music (in AUTO), or
        // the first item that comes.
        if ((NextTrack() ?? _playlist.FirstOrDefault()) is { } next) StartTrack(next, ManualFade);
        else if (!StartFill()) WaitForItems();
    });

    /// <summary>Crossfade into the next playlist item immediately.</summary>
    public void Next() => Post(() => NextInternal());

    void NextInternal(bool fadeOtherDecks = true)
    {
        _breakThenStop = null;
        CutShort(L.T("pressed Next"));
        if (NextTrack() is not { } next) { StopInternal(fadeOtherDecks: fadeOtherDecks); return; }
        if (fadeOtherDecks) FadePlayingOut(ManualFade);
        StartTrack(next, ManualFade);
    }

    public void Stop() => Post(() => StopByOperator());

    void StopByOperator(bool fadeOtherDecks = true)
    {
        CutShort(L.T("stopped the player"));
        StopInternal(fadeOtherDecks: fadeOtherDecks);
        BreaksStillDue();
    }

    /// <summary>Runs a transport command against a specific output in three-deck mode.</summary>
    public void ControlDeck(int deck, DeckCommand command) => Post(() =>
    {
        if (_standby || !_deckMode || (uint)deck >= DeckOutputs.Count) return;
        if (_current is { } current && current.DisplayDeck == deck)
        {
            if (State == PlayerState.Playing && current.Track.Kind == TrackKind.Commercial) return;
            switch (command)
            {
                case DeckCommand.Play when State == PlayerState.Paused:
                    _breakThenStop = null;
                    SetPaused(false);
                    break;
                case DeckCommand.Next: NextInternal(fadeOtherDecks: false); break;
                case DeckCommand.Stop:
                    StopDeckTail(deck);
                    StopByOperator(fadeOtherDecks: false);
                    break;
                case DeckCommand.TogglePause: TogglePauseInternal(fadeOtherDecks: false); break;
            }
            return;
        }
        if (_outgoingDecks[deck] != null)
        {
            if (command == DeckCommand.Stop) StopDeckTail(deck);
            return;
        }
        if (command != DeckCommand.Play || _current?.Track.Kind == TrackKind.Commercial) return;
        if (_current == null && DropStale()) PlaylistUpdated();
        PlayQueuedDeck(deck, QueuedDeckTracks(_playlist, NextTrack()?.Id, _nextDeck));
    });

    void StopDeckTail(int deck)
    {
        if (_outgoingDecks[deck] is not { } outgoing || outgoing.Track.Kind == TrackKind.Commercial) return;
        _playingOut.Remove(outgoing.Handle);
        FadeOutAndFree(outgoing.Handle, StopFadeSeconds);
    }

    void PlayQueuedDeck(int deck, Track?[] queuedDecks)
    {
        if (queuedDecks[deck] is not { } queued) return;
        int first = _cursorIndex + 1;
        int index = _playlist.FindIndex(t => t.Id == queued.Id);
        if (index < first) return;
        if (index > first)
        {
            // Move a freely queued item and its voice tracks together. Keep the skipped queue in order.
            if (queued.FollowsPrevious || _playlist[first].FollowsPrevious ||
                _playlist.GetRange(first, index - first).Any(t => t.Lock == ItemLock.Locked)) return;
            int end = index + 1;
            while (end < _playlist.Count && _playlist[end].FollowsPrevious) end++;
            var group = _playlist.GetRange(index, end - index);
            if (group.Any(t => t.Lock != ItemLock.Free || t.Event != null || _played.Contains(t.Id))) return;
            _playlist.RemoveRange(index, group.Count);
            _playlist.InsertRange(first, group);
            // Starting a deck out of order must leave the other visible queued items on their displayed decks.
            for (int other = 0; other < queuedDecks.Length; other++)
            {
                if (other == deck || _current?.DisplayDeck == other || _outgoingDecks[other] != null ||
                    queuedDecks[other] is not { AssignedDeck: null, IsPause: false } waiting) continue;
                int waitingIndex = _playlist.FindIndex(t => t.Id == waiting.Id);
                if (waitingIndex > first) _playlist[waitingIndex] = waiting with { AssignedDeck = other };
            }
        }
        _breakThenStop = null;
        StartTrack(queued with { AssignedDeck = deck }, ManualFade);
    }

    /// <summary>Fades what is on air out over <paramref name="seconds"/>, then the player is stopped (ASSISTED: the next waits).</summary>
    public void FadeOut(double seconds = 3, Guid? expectedTrack = null) => Post(() =>
    {
        if (expectedTrack != null && _current?.Track.Id != expectedTrack) return;
        CutShort(L.T("faded it out"));
        StopInternal(seconds);
        BreaksStillDue();
    });

    /// <summary>
    /// Stopped or paused while an ad break that is already due waits for the item on air to end: it is still due now,
    /// so it goes on air after the warning (<see cref="BreakWhileStopped"/>).
    /// </summary>
    void BreaksStillDue()
    {
        for (int i = Math.Max(0, _cursorIndex + 1); i < _playlist.Count; i++)
        {
            var t = _playlist[i];
            bool first = i == 0 || _playlist[i - 1].Event != t.Event; // not the rest of a break the operator stopped
            if (IsBreak(t) && first && t.StartBy == null && !_played.Contains(t.Id))
                _playlist[i] = t with { StartBy = t.NotBefore is { } nb && nb > DateTime.UtcNow ? nb : DateTime.UtcNow }; // came early: at its time
        }
        _nextTimedCheck = DateTime.MinValue;
    }

    /// <summary>An item of a scheduled ad break (an advert, or a jingle of its running order).</summary>
    static bool IsBreak(Track t) => t.Event != null && (t.InBreak || t.Kind == TrackKind.Commercial);

    /// <summary>The operator takes a locked item off air early: said in the log (the as-run log has how long it played).</summary>
    void CutShort(string how)
    {
        if (_current?.Track is { Lock: ItemLock.Locked } t) Emit(L.F("The operator {0} during {1}, which the schedule locked ({2})", how, t.Display, t.Event));
    }

    /// <summary>
    /// Before jumping to <paramref name="target"/>: the items still to play that it jumps over and the operator may
    /// not remove (locked, movable) are moved after it (and the rest of its event), so they still play.
    /// </summary>
    void KeepSkipped(Track target)
    {
        int ti = _playlist.FindIndex(t => t.Id == target.Id);
        if (ti <= _cursorIndex + 1) return;
        var skipped = _playlist.GetRange(_cursorIndex + 1, ti - _cursorIndex - 1).Where(IsKept).ToList();
        if (skipped.Count == 0) return;
        var ids = skipped.Select(t => t.Id).ToHashSet();
        _playlist.RemoveAll(t => ids.Contains(t.Id));
        int at = _playlist.FindIndex(t => t.Id == target.Id) + 1;
        while (at < _playlist.Count && target.Event != null && _playlist[at].Event == target.Event && !_played.Contains(_playlist[at].Id)) at++;
        _playlist.InsertRange(at, skipped);
        Emit(L.F("{0} scheduled items jumped over stay in the playlist, after {1}", skipped.Count, target.Display));
    }

    /// <summary>Move the named on-air file to a position from the start of the file, preserving Play or Pause.</summary>
    public void Seek(Guid trackId, double position) => Post(() =>
    {
        if (_standby || _current is not { } deck || deck.Track.Id != trackId || !Playable(deck.Track) || !double.IsFinite(position)) return;
        double end = deck.End;
        if (end <= deck.Track.Start) return;
        double target = Math.Clamp(position, deck.Track.Start, Math.Max(deck.Track.Start, end - 0.01));

        // Move only this source. Other decks, carts and the stream keep their own buffers.
        if (!BassMix.ChannelSetPosition(deck.Handle, Bass.ChannelSeconds2Bytes(deck.Handle, target), PositionFlags.Bytes))
        {
            Emit(L.F("Cannot seek in {0}: {1}", deck.Track.Display, Bass.LastError));
            return;
        }
        _silentSince = null;
        RearmMix(seeked: true);
    });

    public void TogglePause() => Post(() => TogglePauseInternal());

    void TogglePauseInternal(bool fadeOtherDecks = true)
    {
        if (_current == null) return;
        _breakThenStop = null;
        SetPaused(State != PlayerState.Paused, fadeOtherDecks);
        if (State == PlayerState.Paused) BreaksStillDue();
    }

    /// <summary>Fire a cart (jingle/ID) over whatever is on air. Returns a handle for <see cref="StopCart"/>.</summary>
    public int FireCart(string path, double cueIn = 0, double? cueOut = null)
    {
        if (Standby) return 0;
        int h = OpenStream(path, prescan: false);
        if (h == 0) { Emit(L.F("Cart failed: {0} ({1})", Path.GetFileName(path), Bass.LastError)); return 0; }

        long length = Bass.ChannelGetLength(h, PositionFlags.Bytes);
        long start = cueIn > 0 ? Bass.ChannelSeconds2Bytes(h, cueIn) : 0;
        long end = cueOut is { } at ? Math.Min(length, Bass.ChannelSeconds2Bytes(h, at)) : length;
        if (start < 0 || start >= end || (start > 0 && !Bass.ChannelSetPosition(h, start)))
            (start, end) = (0, length);
        long limit = end > start && end < length
            ? Bass.ChannelSeconds2Bytes(_graph.CartBus, Bass.ChannelBytes2Seconds(h, end - start)) : 0;
        SetGain(h, GainFor(path, isStream: false));
        if (!BassMix.MixerAddChannel(_graph.CartBus, h, BassFlags.AutoFree, 0, limit))
        {
            Emit(L.F("Cart failed: {0} ({1})", Path.GetFileName(path), Bass.LastError));
            Bass.StreamFree(h);
            return 0;
        }
        _carts[h] = (start, end, null);
        return h;
    }

    public void StopCart(int handle)
    {
        if (handle == 0) return;
        Post(() =>
        {
            if (!_carts.TryRemove(handle, out var span)) return;
            if (span.PausedPosition != null) { Bass.StreamFree(handle); return; }
            if (!Bass.ChannelSlideAttribute(handle, ChannelAttribute.Volume, 0, CartStopFadeMilliseconds))
            {
                Bass.StreamFree(handle);
                return;
            }
            _fadingCarts.Add(handle);
            After(CartStopFadeMilliseconds / 1000.0 + 0.2, () =>
            {
                if (_fadingCarts.Remove(handle)) Bass.StreamFree(handle);
            });
        });
    }

    void StopCartsImmediately()
    {
        foreach (int cart in _carts.Keys)
            if (_carts.TryRemove(cart, out _)) Bass.StreamFree(cart);
        foreach (int cart in _fadingCarts) Bass.StreamFree(cart);
        _fadingCarts.Clear();
    }

    /// <summary>Pauses or resumes only this cart's source. The mixer and microphone keep running.</summary>
    public bool SetCartPaused(int handle, bool paused)
    {
        if (!_carts.TryGetValue(handle, out var span)) return false;
        if (paused == (span.PausedPosition != null)) return true;
        var flags = BassMix.ChannelFlags(handle, paused ? BassFlags.MixerChanPause : BassFlags.Default, BassFlags.MixerChanPause);
        if (unchecked((int)flags) == -1) return false;
        long? position = paused ? BassMix.ChannelGetPosition(handle, PositionFlags.Bytes, _graph.CartDelay) : null;
        return _carts.TryUpdate(handle, (span.Start, span.End, position), span);
    }

    /// <summary>Seconds left on a cart and how much of it has played (0–1), or null when it has finished.</summary>
    public (double Left, double Played)? CartProgress(int handle)
    {
        if (!_carts.TryGetValue(handle, out var span)) return null;
        if (Bass.ChannelIsActive(handle) == PlaybackState.Stopped)
        {
            _carts.TryRemove(handle, out _);
            return null;
        }
        if (span.End <= span.Start) return (0, 0);
        // Until the mixer has rendered the first block there is no position yet.
        long pos = Math.Clamp(span.PausedPosition ?? BassMix.ChannelGetPosition(handle, PositionFlags.Bytes, _graph.CartDelay), span.Start, span.End);
        return (Bass.ChannelBytes2Seconds(handle, span.End - pos), (double)(pos - span.Start) / (span.End - span.Start));
    }

    /// <summary>Amplitude envelope for drawing; decoded off the on-air path and cached.</summary>
    public Task<Waveform?> LoadWaveformAsync(string path) =>
        IsUrl(path) ? Task.FromResult<Waveform?>(null) : _waveforms.LoadAsync(path);

    public void InvalidateWaveform(string path) => _waveforms.Forget(path);

    public static bool IsUrl(string path) =>
        path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>What plays as a stream item: an internet stream, or an input of this computer (<see cref="LiveInput"/>).</summary>
    public static bool IsStreamSource(string path) => IsUrl(path.Trim()) || LiveInput.Is(path.Trim());

    public PlayerStatus GetStatus()
    {
        var deck = _current;
        double pos = deck == null ? 0 : DeckPosition(deck);

        var (left, right) = _graph.Levels();
        float mic = _mic.Level();
        left = Math.Min(1, left + mic);
        right = Math.Min(1, right + mic);

        var keeper = _keeper;
        bool streaming = (StreamState)_streamState == StreamState.OnAir && keeper != null;
        return new PlayerStatus(State, deck?.Track, pos, deck?.Length ?? 0, left, right,
            (StreamState)_streamState, _streamError, Volatile.Read(ref _silenceSeconds),
            streaming ? keeper!.Stalled : 0, streaming && keeper!.OnFallback, deck?.Overlap,
            deck is { MixSync: not 0 } ? deck.MixAt : null, deck?.Repeat == true, deck?.PlaybackId ?? 0, deck?.End);
    }

    public (float Left, float Right) OutputLevels() => _graph.OutputLevels();

    public PlayoutDeckStatus? GetDeckStatus(int index)
    {
        var current = _current;
        bool isCurrent = current?.DisplayDeck == index;
        var deck = isCurrent ? current : Volatile.Read(ref _outgoingDecks[index]);
        return deck == null ? null : new(deck.Track, isCurrent ? State : PlayerState.Playing, DeckPosition(deck),
            deck.Length, deck.MixSync != 0 ? deck.MixAt : null, deck.PlaybackId, isCurrent, deck.End);
    }

    public int NextDeckIndex => _nextDeck;

    /// <summary>The first queued item each deck would display, using the same assignments as playout.</summary>
    public static Track?[] QueuedDeckTracks(IReadOnlyList<Track> items, Guid? nextId, int nextDeck)
    {
        var queued = new Track?[DeckOutputs.Count];
        if (nextId == null) return queued;
        bool upcoming = false;
        int count = 0;
        foreach (var track in items)
        {
            if (!upcoming && track.Id != nextId) continue;
            upcoming = true;
            int deck = track.AssignedDeck is { } assigned && (uint)assigned < DeckOutputs.Count ? assigned : nextDeck;
            if (queued[deck] == null)
            {
                queued[deck] = track;
                if (++count == DeckOutputs.Count) break;
            }
            if (!track.IsPause) nextDeck = (deck + 1) % DeckOutputs.Count;
        }
        return queued;
    }

    double DeckPosition(Deck deck)
    {
        // Correct for what is queued on this deck's sound card. Fall back to the decoded position less that queue
        // when the mixer has no frame history yet, or the card queues more audio than the mixer remembers.
        int delay = _graph.MusicDelayFor(deck.OutputDeck);
        long position = BassMix.ChannelGetPosition(deck.Handle, PositionFlags.Bytes, delay);
        if (position >= 0) return Bass.ChannelBytes2Seconds(deck.Handle, position);
        long decoded = BassMix.ChannelGetPosition(deck.Handle, PositionFlags.Bytes);
        if (decoded < 0) return 0;
        double queued = delay / (double)(AudioGraph.SampleRate * 2 * sizeof(float));
        double played = Bass.ChannelBytes2Seconds(deck.Handle, decoded);
        if (played > queued + 1 && Interlocked.Exchange(ref _delayReported, 1) == 0)
            Emit($"Position: the mixer can't look back over the card's queue ({queued:0.00} s, {Bass.LastError}); worked out instead");
        return Math.Max(0, played - queued);
    }

    public PlayerState State => (PlayerState)_state;

    int _delayReported;

    /// <summary>What the engine is doing, in one line for the log (when the display doesn't follow the sound).</summary>
    public string Diagnose()
    {
        var deck = _current;
        int output = deck?.OutputDeck ?? _graph.PrimaryOutput;
        int delay = _graph.MusicDelayFor(output);
        string current = deck == null ? "none" :
            $"{Path.GetFileName(deck.Track.Path)} handle {deck.Handle} active {Bass.ChannelIsActive(deck.Handle)} " +
            $"paused in mixer {(BassMix.ChannelFlags(deck.Handle, 0, 0) & BassFlags.MixerChanPause) != 0}, bus position {Bass.ChannelGetPosition(_graph.MusicBusFor(output))}, " +
            $"pos {BassMix.ChannelGetPosition(deck.Handle, PositionFlags.Bytes)} / delayed {BassMix.ChannelGetPosition(deck.Handle, PositionFlags.Bytes, delay)} ({Bass.LastError})";
        return $"state {State}, current {current}, card queue {delay} bytes, playing out {_playingOut.Count}, fading {_fading.Count}, " +
               $"connecting {_connecting?.ToString() ?? "no"}, auto {AutoAdvance}";
    }

    /// <summary>Connects to the streaming server. Until <see cref="StopStreaming"/>, a lost or failed connection is retried.</summary>
    public void StartStreaming(StreamSettings s)
    {
        if (_production || Standby) return;
        StopStreaming();
        lock (_streamLock)
        {
            _streamWanted = s;
            _streamRetries = 0;
        }
        ConnectStreaming(s);
    }

    /// <param name="retryOf">A reconnect: only if streaming is still wanted and nothing restarted it since this attempt.</param>
    void ConnectStreaming(StreamSettings s, int? retryOf = null)
    {
        int attempt;
        lock (_streamLock)
        {
            // Checked and claimed in one go, so a Stop at the same moment can't be overtaken by the reconnect.
            if (retryOf is { } failed && (failed != _streamAttempt || _streamWanted != s)) return;
            attempt = ++_streamAttempt;
            _streamState = (int)StreamState.Connecting;
            _streamError = null;
        }

        // CastInit blocks while connecting, so keep it off the engine thread.
        Task.Run(() =>
        {
            StreamKeeper? keeper;
            try
            {
                // Stopped or started again meanwhile, or the engine closed: not this attempt's to go on.
                lock (_streamLock)
                {
                    if (attempt != _streamAttempt || _closed) return;
                    keeper = _keeper;
                }
                if (keeper == null)
                {
                    // Made outside the lock: it waits for Program, which a card stuck on a share holds (a click on
                    // STREAM meanwhile must not wait with it).
                    var made = new StreamKeeper(_graph.Program, Emit, () => _encoder != 0);
                    bool keep;
                    lock (_streamLock)
                    {
                        keep = !_closed && attempt == _streamAttempt && _keeper == null;
                        if (keep) _keeper = made;
                        keeper = _keeper;
                    }
                    if (!keep) made.Dispose();
                    if (keeper == null || attempt != Volatile.Read(ref _streamAttempt)) return;
                }
                keeper.SetFallback(s.Fallback, TimeSpan.FromSeconds(s.FallbackSeconds)); // read in the background
            }
            catch (Exception ex) { FailStream(L.F("Encoder start failed: {0}", ex.Message), attempt); return; }
            // On the stream's own clock, not the card's: the stream goes on when the card stops.
            int enc = s.Format == StreamFormat.Mp3
                ? BassEnc_Mp3.Start(keeper.Handle, $"-b {s.Bitrate}", EncodeFlags.Default, null, IntPtr.Zero)
                : BassEnc_Ogg.Start(keeper.Handle, $"-b {s.Bitrate}", EncodeFlags.Default, null, IntPtr.Zero);
            if (enc == 0) { FailStream(L.F("Encoder start failed: {0}", Bass.LastError), attempt); return; }

            string mount = s.Mount.StartsWith('/') ? s.Mount : "/" + s.Mount;
            string server = s.Shoutcast ? $"{s.Host}:{s.Port}" : $"{s.Host}:{s.Port}{mount}";
            string mime = s.Format == StreamFormat.Mp3 ? BassEnc.MimeMp3 : BassEnc.MimeOgg;

            if (!BassEnc.CastInit(enc, server, s.Password, mime, s.StationName, s.Url, s.Genre, null, null, s.Bitrate, false))
            {
                var err = Bass.LastError;
                BassEnc.EncodeStop(enc);
                FailStream(L.F("Could not connect to {0} ({1}); check host, port, mount and password", server, err), attempt);
                return;
            }

            lock (_streamLock)
            {
                if (attempt != _streamAttempt)
                {
                    // Stopped while connecting: hang up instead of going on air.
                    BassEnc.EncodeStop(enc);
                    return;
                }
                _encoder = enc;
                _streamState = (int)StreamState.OnAir;
                _streamRetries = 0;
            }
            Emit(L.F("Streaming to {0} ({1} {2} kbps)", server, s.Format, s.Bitrate));
            if (_current?.Track is { IsPause: false } t) BassEnc.CastSetTitle(enc, t.Display, null);
        });
    }

    /// <summary>Stops streaming, cancels a connection in progress, or clears a stream error.</summary>
    public void StopStreaming()
    {
        int enc;
        bool connecting;
        lock (_streamLock)
        {
            _streamWanted = null;
            Interlocked.Increment(ref _streamAttempt);
            connecting = _streamState == (int)StreamState.Connecting;
            enc = Interlocked.Exchange(ref _encoder, 0);
            _streamState = (int)StreamState.Off;
            _streamError = null;
        }
        if (enc != 0) { BassEnc.EncodeStop(enc); Emit(L.T("Streaming stopped")); }
        else if (connecting) Emit(L.T("Streaming canceled"));
    }

    public void Dispose()
    {
        _exactTimer?.Dispose();
        StopStreaming();
        lock (_streamLock)
        {
            _closed = true;
            _keeper?.Dispose();
            _keeper = null;
        }
        _commands.CompleteAdding();
        _thread.Join(2000);
        _loudnessWorker.Dispose();
        _mic.Free();
        _graph.Free();
    }

    // ───────────────────────── Engine thread ─────────────────────────

    void Post(Action a) => TryPost(a);

    bool TryPost(Action a)
    {
        // Also from the sound library's own threads (its syncs): after Dispose the work is dropped, never thrown
        // there (an exception in a native callback ends the program).
        try { return _commands.TryAdd(a); }
        catch (InvalidOperationException) { return false; } // also ObjectDisposedException
    }

    void Run()
    {
        while (!_commands.IsCompleted)
        {
            Volatile.Write(ref _heartbeat, Environment.TickCount64);
            if (_commands.TryTake(out var cmd, 50))
                Safe(cmd);
            RunTimers();
            Safe(CheckSilence);
            Safe(RetryFill);
            WatchStream();
            Safe(PreconnectStream);
            Safe(FillGap);
            Safe(CheckTimeSignal);
            Safe(CheckTimed);
        }
    }

    void Safe(Action a)
    {
        try { a(); }
        catch (Exception ex) { Emit(L.F("Engine error: {0}", ex.Message)); }
    }

    void After(double seconds, Action a) => _timers.Add((DateTime.UtcNow.AddSeconds(seconds), a));

    void RunTimers()
    {
        var now = DateTime.UtcNow;
        for (int i = _timers.Count - 1; i >= 0; i--)
        {
            if (_timers[i].Due > now) continue;
            var a = _timers[i].Action;
            _timers.RemoveAt(i);
            Safe(a);
        }
    }

    void WatchStream()
    {
        int enc = _encoder;
        if (enc != 0 && BassEnc.EncodeIsActive(enc) == PlaybackState.Stopped
            && Interlocked.CompareExchange(ref _encoder, 0, enc) == enc) // not if Stop got there first
        {
            FailStream(L.T("Connection to the streaming server was lost"));
        }
    }

    /// <param name="attempt">The start this failure belongs to; ignored if streaming was stopped or restarted since.</param>
    void FailStream(string message, int? attempt = null)
    {
        StreamSettings? retry;
        int failed, delay;
        lock (_streamLock)
        {
            if (attempt is { } a && a != _streamAttempt) return;
            failed = _streamAttempt;
            retry = _streamWanted;
            delay = Math.Min(MaxStreamRetryDelay, 5 << Math.Min(_streamRetries++, 4)); // 5, 10, 20, 40, 60 s
            _streamState = (int)StreamState.Failed;
            _streamError = retry != null ? L.F("{0}. Trying again in {1} s", message, delay) : message;
        }
        Emit(_streamError);
        if (retry == null) return;
        Post(() => After(delay, () => ConnectStreaming(retry, failed)));
    }

    /// <summary>
    /// Where takes are and what the temperature is (null: no takes). Read on the engine thread when a take starts: must
    /// not wait (the temperature is the last one fetched).
    /// </summary>
    public Func<(string Folder, int? Temperature)>? TakeSource { get; set; }

    static string TakeTitle(TakeKind kind) => kind switch
    {
        TakeKind.Time => L.T("Take: the time"),
        TakeKind.Temperature => L.T("Take: the temperature"),
        _ => L.T("Take: the time and temperature"),
    };

    /// <summary>A take's files for now, as tracks in its place (the others follow the first); empty if there are none.</summary>
    List<Track> ResolveTake(Track take)
    {
        if (Takes.KindOf(take.Path) is not { } kind || TakeSource?.Invoke() is not var (folder, temperature)) return [];
        var parts = new List<Track>();
        foreach (var file in Takes.Files(folder, kind, StationTime.Now, temperature))
            if (SafeProbe(file, exact: true) is { } t)
                parts.Add(t with
                {
                    Kind = TrackKind.Jingle, Event = take.Event, Lock = take.Lock, Tag = take.Tag, InBreak = take.InBreak,
                    FollowsPrevious = parts.Count > 0 || take.FollowsPrevious, StartBy = parts.Count == 0 ? take.StartBy : null,
                });
        if (parts.Count == 0) return parts;
        string played = L.F("{0}: {1}", take.Title, string.Join(" + ", parts.Select(p => Path.GetFileNameWithoutExtension(p.Path))));
        // The time without its temperature: say why, so the file to add (or the place to set) is known.
        if (kind == TakeKind.TimeAndTemperature && Takes.Missing(folder, TakeKind.Temperature, StationTime.Now, temperature) is { } why)
            played += " — " + L.F("without the temperature: {0}", why);
        Emit(played);
        return parts;
    }

    Track? NextTrack()
    {
        int i = _cursorIndex + 1;
        return i >= 0 && i < _playlist.Count ? _playlist[i] : null;
    }

    /// <summary>Goes on to the next item by itself: in AUTO, and through an ad break put on air while the player was stopped.</summary>
    bool Advancing => AutoAdvance || _breakThenStop != null;

    /// <summary>The ad break put on air while the player was stopped ends before <paramref name="next"/>: the player stops then.</summary>
    bool StopsAfterBreak(Track next) => _breakThenStop != null && next.Event != _breakThenStop;

    /// <summary>Fade for the outgoing deck when the operator changes item by hand.</summary>
    double ManualFade => Math.Max(CrossfadeSeconds, StopFadeSeconds);

    void OnCrossfadePoint(int handle, int sync = 0)
    {
        if (_current is not { } deck || deck.Handle != handle || deck.Repeat) return;
        // A seek or a newly armed marker can overtake a callback already queued by the decoder.
        if (!deck.Track.IsStream && (sync == 0 || deck.MixSync != sync || DecodingBefore(deck, deck.MixAt))) return;
        if (Advancing && NextTrack() is { IsPause: false } next && next.Id != _connecting && !StopsAfterBreak(next))
            StartTrack(next, deck.MixFade);
    }

    void OnTrackEnd(int handle)
    {
        _playingOut.Remove(handle);
        ClearOutgoingDeck(handle);
        if (_current is not { } deck || deck.Handle != handle) return; // a faded-out deck finishing, nothing to do
        if (deck.Repeat && RepeatDeck(deck)) return;
        if (deck.Track is { IsStream: true, IsPause: false }) Emit(L.F("Stream ended: {0}", deck.Track.Title));
        if (Advancing && NextTrack() is { } next)
        {
            if (next.Id == _connecting) { SetCurrent(null); PlaylistUpdated(); return; } // on air as soon as it connects
            StartTrack(next, 0, outgoingFinished: true);
            return;
        }
        FinishAfterTrack();
    }

    static bool DecodingBefore(Deck deck, double seconds)
    {
        // MIXTIME callbacks fire while rendering. The position being heard may still be before the marker.
        long position = Bass.ChannelGetPosition(deck.Handle, PositionFlags.Bytes);
        return position >= 0 && position < Bass.ChannelSeconds2Bytes(deck.Handle, seconds);
    }

    /// <summary>A deck reached its Cue Out during a segue or repeat.</summary>
    void OnCueOut(int handle, int sync = 0)
    {
        if (_current?.Handle != handle)
        {
            // Playing out after its Mix point, or still fading: nothing past Cue Out may be heard.
            _playingOut.Remove(handle);
            FadeOutAndFree(handle, CueOutFadeSeconds);
            return;
        }
        if (_current is { } deck && !deck.Track.IsStream &&
            (sync == 0 || deck.CueOutSync != sync || DecodingBefore(deck, Math.Min(deck.Track.End, deck.Length)))) return;
        if (_current is { Repeat: true } repeating && RepeatDeck(repeating)) return;
        if (Advancing && NextTrack() is { } next)
        {
            if (next.Id == _connecting)
            {
                FadeOutAndFree(handle, CueOutFadeSeconds);
                SetCurrent(null);
                PlaylistUpdated();
                return;
            }
            StartTrack(next, CueOutFadeSeconds, outgoingFinished: true);
            return;
        }
        FinishAfterTrack(CueOutFadeSeconds);
    }

    void FinishAfterTrack(double? fade = null)
    {
        if (fade is > 0 && _current is { } deck) FadeOutAndFree(deck.Handle, fade.Value);
        SetCurrent(null);
        if (_breakThenStop == null && StartFill()) return; // a break put on air while stopped: stopped again after it
        _breakThenStop = null;
        _state = (int)PlayerState.Stopped;
        PlaylistUpdated();
    }

    /// <param name="outgoingFade">How the deck now on air leaves: fade time in seconds (0 = cut), or null to let it play on to its Cue Out.</param>
    void StartTrack(Track track, double? outgoingFade, bool outgoingFinished = false)
    {
        if (_standby)
        {
            if (_current == null) StopInternal();
            return;
        }
        if (StopsAfterBreak(track))
        {
            Emit(L.F("{0}: over; the player stops again, as it was", _breakThenStop!));
            if (_current is { } deck) { FadeOutAndFree(deck.Handle, outgoingFade ?? StopFadeSeconds); SetCurrent(null); }
            StopInternal();
            return;
        }
        _connectAttempt++;
        _connecting = null;
        if (track.IsStream) { ConnectStream(track, outgoingFade, outgoingFinished); return; }
        if (track.IsTake)
        {
            // Put together now, for the time it goes on air: its files in its place, the first started.
            var parts = ResolveTake(track);
            int at = _playlist.FindIndex(t => t.Id == track.Id);
            if (parts.Count == 0 || at < 0)
            {
                var source = TakeSource?.Invoke();
                Skip(track, outgoingFade, Takes.KindOf(track.Path) is { } kind && source is var (folder, temperature)
                    ? Takes.Missing(folder, kind, StationTime.Now, temperature) ?? L.T("no take files for it")
                    : L.T("no take files for it"), outgoingFinished);
                return;
            }
            _playlist.RemoveAt(at);
            _playlist.InsertRange(at, parts);
            if (at <= _cursorIndex) _cursorIndex += parts.Count - 1;
            track = parts[0] with { AssignedDeck = track.AssignedDeck };
        }

        if (Veto?.Invoke(track.Path) is { } vetoed)
        {
            Skip(track, outgoingFade, vetoed, outgoingFinished);
            return;
        }
        if (track.Kind == TrackKind.VariableDuration && _autoCue)
        {
            StartVariableTrack(track, outgoingFade, outgoingFinished);
            return;
        }
        StartPreparedFile(track, outgoingFade, outgoingFinished);
    }

    void StartPreparedFile(Track track, double? outgoingFade, bool outgoingFinished, VariableCues? analyzed = null)
    {
        int source = track.Kind == TrackKind.VariableDuration ? OpenStream(track.Path, prescan: true)
            : TakePreload(track.Id) ?? OpenForPlay(track.Path);
        var (handle, prepared, length, error) = PrepareFileStart(track, source, analyzed);
        if (handle == 0)
        {
            Skip(track, outgoingFade, error!, outgoingFinished);
            return;
        }

        if (prepared != track)
        {
            int index = _playlist.FindIndex(t => t.Id == track.Id);
            if (index >= 0) _playlist[index] = track.Kind == TrackKind.VariableDuration ? prepared with { Cues = null } : prepared;
        }
        Begin(prepared, handle, length, outgoingFade);
    }

    void PreAnalyzeVariableCues(Track? next)
    {
        if (!_autoCue || _standby || next is not { Kind: TrackKind.VariableDuration } ||
            next.Id == _connecting || _tagWriting.Contains(next.Path))
        {
            _variableCuePreview = null;
            return;
        }
        if (_variableCuePreview is { } preview && preview.Id == next.Id && preview.Thresholds == _cueThresholds) return;
        var thresholds = _cueThresholds;
        _variableCuePreview = (next.Id, thresholds, Task.Run(() => AnalyzeVariableCues(next.Path, thresholds)));
    }

    static VariableCues? AnalyzeVariableCues(string path, CueThresholds thresholds)
    {
        if (WaveformLoader.GetFileVersion(path) is not { } version) return null;
        var cues = AudioProbe.AnalyzeCuePoints(path, version.Length, thresholds, TrackKind.VariableDuration);
        return cues != null && WaveformLoader.GetFileVersion(path) == version ? new(version, cues) : null;
    }

    static async Task<VariableCues?> ResolveVariableCues(Track track, CueThresholds thresholds, Task<VariableCues?>? ahead)
    {
        if (ahead != null && await ahead.ConfigureAwait(false) is { } preview &&
            WaveformLoader.GetFileVersion(track.Path) == preview.Version)
            return preview;
        return AnalyzeVariableCues(track.Path, thresholds);
    }

    void StartVariableTrack(Track track, double? outgoingFade, bool outgoingFinished, Deck? repeating = null)
    {
        if (repeating != null && _connecting == track.Id) return;
        int attempt = _connectAttempt;
        _connecting = track.Id;
        var thresholds = _cueThresholds;
        var ahead = _variableCuePreview is { } preview && preview.Id == track.Id && preview.Thresholds == thresholds ? preview.Load : null;
        if (ahead != null) _variableCuePreview = null;
        // Keep the outgoing deck playing while the replacement is checked. If decoding takes too long,
        // play the current file from the beginning instead of stalling automation or using older markers.
        var load = Task.Run(() => ResolveVariableCues(track, thresholds, ahead)).WaitAsync(TimeSpan.FromSeconds(2));
        _ = load.ContinueWith(t =>
        {
            var analyzed = t.IsCompletedSuccessfully ? t.Result : null;
            if (t.IsFaulted) _ = t.Exception;
            Post(() =>
            {
                if (attempt != _connectAttempt) return;
                _connecting = null;
                var cues = _autoCue && thresholds == _cueThresholds ? analyzed : null;
                if (repeating == null)
                {
                    if (_playlist.FirstOrDefault(item => item.Id == track.Id) is { } queued)
                    {
                        // Keep the output chosen at launch when the decoder was opened asynchronously.
                        StartPreparedFile(queued with { AssignedDeck = track.AssignedDeck ?? queued.AssignedDeck },
                            outgoingFade, outgoingFinished, cues);
                    }
                    return;
                }
                if (_current is { } deck && deck.Handle == repeating.Handle &&
                    (!deck.Repeat || !FinishRepeat(deck, OpenStream(deck.Track.Path, prescan: true), cues)))
                    OnTrackEnd(deck.Handle);
            });
        }, TaskScheduler.Default);
    }

    // ManagedBass 4.0.2 does not name BASS_FILEPOS_SIZE (8). END is the audio payload length,
    // which excludes e.g. ID3 tags and WAVE headers and cannot be compared to FileInfo.Length.
    const FileStreamPosition TotalFileSize = (FileStreamPosition)8;

    (int Handle, Track Track, double Length, string? Error) PrepareFileStart(Track track, int handle, VariableCues? analyzed = null)
    {
        string? error = null;
        bool reopened = false;
        while (handle != 0)
        {
            // Studio sync can update the store before the engine receives its playlist update.
            bool variable = track.Kind == TrackKind.VariableDuration;
            var cues = variable
                ? (!reopened && analyzed != null && WaveformLoader.GetFileVersion(track.Path) == analyzed.Version ? analyzed.Cues : null)
                : _cues.Get(track.Path);
            var mismatched = !variable && cues is { Auto: true, FileSize: not null }
                && cues.MadeForAnother(Bass.StreamGetFilePosition(handle, TotalFileSize));
            if (!mismatched || reopened)
            {
                if (mismatched)
                {
                    // This path now holds a different file. Leave a previous version already on air alone.
                    _cues.DropAuto(track.Path, cues!);
                    cues = _cues.Get(track.Path);
                    ApplyCues(track.Path, cues ?? CuePoints.None, updateOnAir: false);
                }
                double length = Bass.ChannelBytes2Seconds(handle, Bass.ChannelGetLength(handle, PositionFlags.Bytes));
                var prepared = track with { Cues = cues, Duration = length };
                error = SeekToCueIn(handle, prepared.Start, length);
                if (error == null) return (handle, prepared, length, null);
            }

            Bass.StreamFree(handle);
            if (reopened) return (0, track, 0, error);
            // A cached decoder may be obsolete or unable to seek. Try the actual file once before skipping.
            reopened = true;
            handle = OpenStream(track.Path, prescan: true);
        }
        return (0, track, 0, error ?? Bass.LastError.ToString());
    }

    static string? SeekToCueIn(int handle, double start, double length)
    {
        if (start == 0) return null;
        if (!double.IsFinite(start) || (length > 0 && start >= length))
            return L.F("Cue In at {0:0.##} s is outside the file.", start);
        long position = Bass.ChannelSeconds2Bytes(handle, start);
        if (position < 0 || !Bass.ChannelSetPosition(handle, position, PositionFlags.Bytes))
            return L.F("Could not seek to Cue In at {0:0.##} s ({1}).", start, Bass.LastError);
        long actual = Bass.ChannelGetPosition(handle, PositionFlags.Bytes);
        if (actual >= 0 && Math.Abs(Bass.ChannelBytes2Seconds(handle, actual) - start) > 0.02)
            return L.F("Cue In seek landed at {0:0.##} s instead of {1:0.##} s.", Bass.ChannelBytes2Seconds(handle, actual), start);
        return null;
    }

    /// <summary>An item that can't be played: mark it played and, in AUTO, go on to the one after it.</summary>
    void Skip(Track track, double? outgoingFade, string reason, bool outgoingFinished = false)
    {
        Emit(L.F("Cannot play {0}: {1}; skipping", track.Display, reason));
        _played.Add(track.Id);
        _cursorIndex = _playlist.FindIndex(t => t.Id == track.Id);
        // Its voice track would talk about a song that didn't play: skipped too.
        while (_cursorIndex >= 0 && _cursorIndex + 1 < _playlist.Count && _playlist[_cursorIndex + 1].FollowsPrevious)
            _played.Add(_playlist[++_cursorIndex].Id);
        if (Advancing && NextTrack() is { } after && after.Id != track.Id) StartTrack(after, outgoingFade, outgoingFinished);
        else if (outgoingFinished) FinishAfterTrack(outgoingFade);
        else PlaylistUpdated();
    }

    /// <summary>
    /// Connects to an internet stream off the engine thread (it can take seconds); whatever is on air keeps playing
    /// until it is ready. A later start or stop cancels it.
    /// </summary>
    void ConnectStream(Track track, double? outgoingFade, bool outgoingFinished)
    {
        int attempt = _connectAttempt;
        _connecting = track.Id;
        var connection = Connection(track);
        if (!connection.IsCompleted) Emit(L.F("Connecting to {0}…", track.Title));
        connection.ContinueWith(t => Post(() =>
        {
            if (attempt != _connectAttempt) return; // superseded; PlaylistUpdated or Stop drops the connection
            _connecting = null;
            if (_streamConnection is { } c && c.Handle == t) _streamConnection = null; // taken: it's ours now
            if (t.IsCompletedSuccessfully) Begin(track, t.Result, track.Duration, outgoingFade);
            else Skip(track, outgoingFade, L.F("could not connect ({0})", t.Exception?.InnerException?.Message), outgoingFinished);
        }));
    }

    /// <summary>The connection to a stream item: the one already opened ahead of time, or a new one.</summary>
    Task<int> Connection(Track track)
    {
        // Opened ahead and still good (one that failed is tried again: the network may be back).
        if (_streamConnection is { } c && c.Id == track.Id && !c.Handle.IsFaulted && !c.Handle.IsCanceled) return c.Handle;
        DropConnection();
        var task = Pause.Is(track.Path) ? Silence() : Task.Run(() =>
        {
            // An input of this computer (live): captured from now on.
            if (LiveInput.Is(track.Path)) return LiveInput.Open(track.Path);
            int handle = Bass.CreateStream(track.Path, 0, BassFlags.Decode | BassFlags.Float, null, IntPtr.Zero);
            return handle != 0 ? handle : throw new IOException(Bass.LastError.ToString());
        });
        _streamConnection = (track.Id, task);
        return task;
    }

    /// <summary>A pause: its silence, at once (nothing to connect to).</summary>
    static Task<int> Silence()
    {
        try { return Task.FromResult(Pause.Open()); }
        catch (Exception ex) { return Task.FromException<int>(ex); }
    }

    void DropConnection()
    {
        if (_streamConnection is not { } c) return;
        _streamConnection = null;
        c.Handle.ContinueWith(t => { if (t.IsCompletedSuccessfully) Bass.StreamFree(t.Result); });
    }

    /// <summary>In AUTO, opens the connection to a stream that is next up shortly before the current item reaches its mix point.</summary>
    void PreconnectStream()
    {
        // Failed ahead of time: tried again every few seconds (the network may be back by its start).
        if (_streamConnection is { Handle.IsFaulted: true } && DateTime.UtcNow >= _retryPreconnect)
        {
            DropConnection();
            _retryPreconnect = DateTime.UtcNow.AddSeconds(3);
        }
        if (!AutoAdvance || _connecting != null || _streamConnection != null) return;
        if (_current is not { } deck || deck.Track.IsOpenEnded || NextTrack() is not { IsStream: true } next) return;
        long bytes = BassMix.ChannelGetPosition(deck.Handle, PositionFlags.Bytes);
        if (bytes < 0) return;
        double mixAt = Math.Min(deck.Track.MixPoint(CrossfadeBetween(deck.Track, next)), deck.Track.IsStream ? deck.Track.End : deck.Length);
        if (mixAt - Bass.ChannelBytes2Seconds(deck.Handle, bytes) <= StreamConnectLeadSeconds) Connection(next);
    }

    /// <summary>Puts an opened item on air, taking over from the current one.</summary>
    bool RepeatDeck(Deck deck)
    {
        if (deck.Track.Kind != TrackKind.VariableDuration) return FinishRepeat(deck, OpenForPlay(deck.Track.Path));
        if (_connecting is { } pending && pending != deck.Track.Id) return false;
        if (!_autoCue) return FinishRepeat(deck, OpenStream(deck.Track.Path, prescan: true));
        StartVariableTrack(deck.Track, 0, outgoingFinished: true, repeating: deck);
        return true;
    }

    bool FinishRepeat(Deck deck, int source, VariableCues? analyzed = null)
    {
        var (handle, track, length, error) = PrepareFileStart(deck.Track, source, analyzed);
        if (handle == 0)
        {
            _current = deck with { Repeat = false };
            Emit(L.F("Cannot repeat {0}: {1}", deck.Track.Display, error));
            RearmMix();
            return false;
        }
        return Begin(track, handle, length, 0, repeat: true);
    }

    bool Begin(Track track, int handle, double length, double? outgoingFade, bool repeat = false)
    {
        int outputDeck = repeat ? _current!.OutputDeck
            : _deckMode ? track.AssignedDeck ?? _nextDeck : AudioGraph.SoloOutput;
        // Mixer syncs can only be set on a channel that is already a mixer source,
        // so add it paused, attach the syncs, then let it go. Before the item on air is let go: if the mixer
        // won't take it, what is on air plays on and this one is passed over.
        if (!BassMix.MixerAddChannel(_graph.MusicBusFor(outputDeck), handle, BassFlags.AutoFree | BassFlags.MixerChanPause))
        {
            Emit(L.F("Mixer rejected {0}: {1}", track.Display, Bass.LastError));
            Bass.StreamFree(handle);
            if (repeat && _current is { } kept)
            {
                _current = kept with { Repeat = false };
                RearmMix();
                return false;
            }
            _played.Add(track.Id);
            if (_playlist.FindIndex(t => t.Id == track.Id) is var skipped and >= 0) _cursorIndex = skipped;
            if (_current == null && AutoAdvance && NextTrack() is { } next) StartTrack(next, 0);
            else PlaylistUpdated();
            return false;
        }

        DeckOverlap? overlap = null;
        if (_current is { } old)
        {
            if (!repeat && State == PlayerState.Playing && Playable(old.Track) && Playable(track) && NextTrack()?.Id == track.Id)
            {
                long position = BassMix.ChannelGetPosition(old.Handle, PositionFlags.Bytes);
                if (position >= 0)
                {
                    double tail = old.End - Bass.ChannelBytes2Seconds(old.Handle, position);
                    double seconds = Math.Min(tail, outgoingFade ?? tail);
                    if (seconds > 0) overlap = new(old.Track.Id, Stopwatch.GetTimestamp(), seconds);
                }
            }
            // Manual changes while paused should not un-pause the old deck into a fade.
            if (State == PlayerState.Paused) FadeOutAndFree(old.Handle, 0);
            else if (outgoingFade is { } fade) FadeOutAndFree(old.Handle, fade);
            else _playingOut.Add(old.Handle); // keeps playing; its Cue Out (or end) sync frees it
        }

        // For a stream, End means the connection dropped.
        BassMix.ChannelSetSync(handle, SyncFlags.End | SyncFlags.Mixtime, 0, _endSync);
        if (!track.IsPause) BassMix.ChannelSetSync(handle, SyncFlags.Stalled | SyncFlags.Mixtime, 0, _sourceStallSync);
        double gainDb = GainFor(track.Path, track.IsStream);
        SetGain(handle, gainDb);
        var deck = (track.IsStream ? ArmStream(handle, track) : new Deck(handle, track, length, 0, 0, null)) with
        {
            Started = repeat ? _current!.Started : DateTime.UtcNow, GainDb = gainDb, Overlap = overlap,
            Repeat = repeat, PlaybackId = ++_playbackId, OutputDeck = outputDeck,
        };
        if (!repeat)
        {
            _played.Add(track.Id);
            _cursorIndex = _playlist.FindIndex(t => t.Id == track.Id);
            if (_cursorIndex >= 0) _playlist[_cursorIndex] = _playlist[_cursorIndex] with { PlayedAt = DateTime.UtcNow, AssignedDeck = null };
        }
        SetCurrent(deck);
        RearmMix();
        BassMix.ChannelFlags(handle, BassFlags.Default, BassFlags.MixerChanPause);
        if (_deckMode && !repeat && !track.IsPause) _nextDeck = (outputDeck + 1) % DeckOutputs.Count;
        _state = (int)PlayerState.Playing;
        _waitingForFill = false;
        _silentSince = null; // a new item gets the full time before it counts as silent
        if (repeat)
        {
            PlaylistUpdated();
            return true;
        }
        if (_encoder is var enc and not 0 && !track.IsPause) BassEnc.CastSetTitle(enc, track.Display, null); // a pause's notes are for the presenter
        Emit(L.F("On air: {0}", track.Display));
        OnAir?.Invoke(track);

        PlaylistUpdated();
        return true;
    }

    /// <summary>Puts a deck on air (or none), and tells <see cref="OffAir"/> about the one it replaces.</summary>
    void SetCurrent(Deck? deck)
    {
        var old = _current;
        if (old != null && old.Handle != deck?.Handle && !old.Track.IsPause && (_playingOut.Contains(old.Handle) || _fading.Contains(old.Handle)))
            Volatile.Write(ref _outgoingDecks[old.DisplayDeck], old);
        _current = deck;
        if (old != null && old.Track.Id != deck?.Track.Id) OffAir?.Invoke(old.Track, old.Started, DateTime.UtcNow);
    }

    void ClearOutgoingDeck(int handle)
    {
        for (int i = 0; i < _outgoingDecks.Length; i++)
            if (_outgoingDecks[i]?.Handle == handle)
                Volatile.Write(ref _outgoingDecks[i], null);
    }

    // ───────────────────────── Loudness levelling ─────────────────────────

    /// <summary>
    /// How much to raise or lower a file (dB) to bring it to the target loudness: 0 when levelling is off, for streams,
    /// and for files not measured yet (they are queued, for next time).
    /// </summary>
    double GainFor(string path, bool isStream)
    {
        var s = _loudness;
        if (!s.Enabled || isStream) return 0;
        if (_loudnessStore.Get(path) is not { } info)
        {
            _loudnessWorker.Add(path);
            return 0;
        }
        double db = s.TargetLufs - info.Lufs;
        // Raised only as far as the peaks allow (-1 dBFS), and at most by the set amount.
        if (db > 0) db = Math.Min(db, Math.Max(0, Math.Min(s.MaxBoostDb, -1 - info.PeakDb)));
        return Math.Round(Math.Max(db, -30), 2);
    }

    /// <summary>Applies a gain to a channel's samples (a DSP: unlike the volume, it can raise them, and fades still work on top).</summary>
    void SetGain(int handle, double db)
    {
        if (Math.Abs(db) < 0.05) return;
        float gain = (float)Math.Pow(10, db / 20);
        Bass.ChannelSetDSP(handle, _gainDsp, BitConverter.SingleToInt32Bits(gain), 1);
    }

    static unsafe void ApplyGain(int handle, int channel, IntPtr buffer, int length, IntPtr user)
    {
        float gain = BitConverter.Int32BitsToSingle((int)user);
        var samples = new Span<float>((void*)buffer, length / sizeof(float));
        for (int i = 0; i < samples.Length; i++) samples[i] *= gain;
    }

    /// <summary>
    /// Arms the on-air deck's transition for the next item. With no audio next, the current file plays to its end.
    /// </summary>
    void RearmMix(bool seeked = false)
    {
        if (_current is not { } deck || deck.Track.IsStream) return;
        var next = Advancing ? NextTrack() : null;
        if (next != null && StopsAfterBreak(next)) next = null;
        bool playOut = !deck.Repeat && (next == null || next.IsPause);
        double cueOut = Math.Min(deck.Track.End, deck.Length);
        // Keep an armed sync until it fires. If an item is queued after its Cue Out, let the current file finish.
        bool useCueOut = !playOut && cueOut < deck.Length - 0.01 &&
            (deck.CueOutSync != 0 || DecodingBefore(deck, cueOut));
        if (useCueOut != (deck.CueOutSync != 0))
        {
            if (deck.CueOutSync != 0) BassMix.ChannelRemoveSync(deck.Handle, deck.CueOutSync);
            int cueOutSync = useCueOut
                ? BassMix.ChannelSetSync(deck.Handle, SyncFlags.Position | SyncFlags.Mixtime, Bass.ChannelSeconds2Bytes(deck.Handle, cueOut), _cueOutSync)
                : 0;
            _current = deck = deck with { CueOutSync = cueOutSync };
        }
        double end = deck.End;
        double? terminalEnd = playOut ? end : null;
        if (terminalEnd != deck.TerminalFadeEnd || (seeked && terminalEnd != null))
        {
            ConfigureTerminalFade(deck.Handle, _graph.MusicBusFor(deck.OutputDeck), deck.Track.Start, terminalEnd);
            _current = deck = deck with { TerminalFadeEnd = terminalEnd };
        }
        double mixAt = deck.Repeat ? end : PlannedMixPoint(deck.Track, next, end);
        double? fade = deck.Track.Cues?.Mix != null || next?.OverlapOver(deck.Track) > 0 ||
            next is { Kind: TrackKind.Voice, FollowsPrevious: true } ? null : end - mixAt;
        if (!seeked && mixAt == deck.MixAt && deck.MixFade == fade &&
            (mixAt < end - 0.01) == (deck.MixSync != 0)) return;
        if (mixAt < end - 0.01 && !DecodingBefore(deck, mixAt)) mixAt = end;
        if (deck.MixSync != 0) BassMix.ChannelRemoveSync(deck.Handle, deck.MixSync);
        int mixSync = mixAt < end - 0.01
            ? BassMix.ChannelSetSync(deck.Handle, SyncFlags.Position | SyncFlags.Mixtime, Bass.ChannelSeconds2Bytes(deck.Handle, mixAt), _crossfadeSync)
            : 0;
        _current = deck with { MixSync = mixSync, MixFade = fade, MixAt = mixAt };
    }

    internal static bool ConfigureTerminalFade(int handle, int mixer, double cueIn, double? end)
    {
        if (end is not { } stop || stop <= cueIn)
            return BassMix.ChannelSetEnvelope(handle, MixEnvelope.Volume, [], 0);

        double position = Bass.ChannelBytes2Seconds(handle, Math.Max(0, Bass.ChannelGetPosition(handle, PositionFlags.Bytes)));
        double fade = Math.Min(StopFadeSeconds, (stop - cueIn) / 4);
        double start = stop - fade;
        long stopBytes = Bass.ChannelSeconds2Bytes(mixer, Math.Max(0, stop - position));
        long startBytes = Bass.ChannelSeconds2Bytes(mixer, Math.Max(0, start - position));
        var nodes = new List<MixerNode> { new() { Position = 0, Value = (float)Math.Clamp((stop - position) / fade, 0, 1) } };
        if (startBytes > 0) nodes.Add(new MixerNode { Position = startBytes, Value = 1 });
        if (stopBytes > startBytes) nodes.Add(new MixerNode { Position = stopBytes, Value = 0 });
        return BassMix.ChannelSetEnvelope(handle, MixEnvelope.Volume, nodes.ToArray(), nodes.Count);
    }

    /// <summary>
    /// A stream has no length to put syncs on, so its play time runs on timers: the next item starts one crossfade
    /// before the end, and at the end it goes (like Cue Out). An open-ended stream waits for Stop or Next.
    /// </summary>
    Deck ArmStream(int handle, Track track)
    {
        if (track.IsOpenEnded) return new Deck(handle, track, 0, 0, 0, CrossfadeSeconds);
        double mixAt = track.MixPoint(CrossfadeBetween(track, null));
        if (mixAt < track.End) After(mixAt, () => OnCrossfadePoint(handle));
        // Only while still on air: once the next item has started, its crossfade fades this one out.
        After(track.End, () => { if (_current?.Handle == handle) OnCueOut(handle); });
        return new Deck(handle, track, track.Duration, 0, 0, track.End - mixAt);
    }

    /// <summary>Fades decks that are still playing out under the current item (the operator took over).</summary>
    void FadePlayingOut(double seconds)
    {
        foreach (int h in _playingOut) FadeOutAndFree(h, seconds);
        _playingOut.Clear();
    }

    void StopInternal(double fade = StopFadeSeconds, bool fadeOtherDecks = true)
    {
        _resumeAfterSignal = false;
        _breakThenStop = null;
        _waitingForFill = false;
        _connectAttempt++;
        _connecting = null;
        DropConnection();
        if (fadeOtherDecks) FadePlayingOut(fade);
        if (_current is { } deck) FadeOutAndFree(deck.Handle, State == PlayerState.Paused ? 0 : fade);
        SetCurrent(null);
        _state = (int)PlayerState.Stopped;
        PlaylistUpdated();
    }

    void SetPaused(bool paused, bool fadeOtherDecks = true)
    {
        if (_current is not { } deck) return;
        if (paused && fadeOtherDecks) FadePlayingOut(StopFadeSeconds);
        BassMix.ChannelFlags(deck.Handle, paused ? BassFlags.MixerChanPause : BassFlags.Default, BassFlags.MixerChanPause);
        _state = (int)(paused ? PlayerState.Paused : PlayerState.Playing);
    }

    void FadeOutAndFree(int handle, double seconds)
    {
        if (seconds <= 0) { _fading.Remove(handle); Bass.StreamFree(handle); ClearOutgoingDeck(handle); return; }
        Bass.ChannelSlideAttribute(handle, ChannelAttribute.Volume, 0, (int)(seconds * 1000));
        _fading.Add(handle);
        After(seconds + 0.2, () =>
        {
            if (!_fading.Remove(handle)) return;
            Bass.StreamFree(handle);
            ClearOutgoingDeck(handle);
        });
    }

    // ───────────────────────── Dead air ─────────────────────────

    /// <summary>
    /// Watches the output while an item is playing. After the set time under the threshold, AUTO moves on to the next
    /// item; after a few silent items in a row the fault is elsewhere (sound card, output), so it only keeps warning.
    /// </summary>
    void CheckSilence()
    {
        // Waiting for fill music counts too: nothing is on air although the player should be playing.
        bool watching = _silence.Enabled && State == PlayerState.Playing && (_current != null || _waitingForFill)
                        && _connecting == null && !_mic.IsLive && _current?.Track.IsPause != true; // a pause is silent on purpose
        double threshold = Math.Pow(10, _silence.ThresholdDb / 20);
        if (watching)
        {
            var (left, right) = _graph.Levels();
            if (Math.Max(left, right) >= threshold)
            {
                watching = false;
                _silenceSkips = 0;
            }
        }
        if (!watching)
        {
            _silentSince = null;
            _silenceReported = null; // a new silence is reported again
            Volatile.Write(ref _silenceSeconds, 0);
            return;
        }

        var now = DateTime.UtcNow;
        _silentSince ??= now;
        double silent = (now - _silentSince.Value).TotalSeconds;
        // Classify the tail before publishing the silence duration that drives the earlier on-screen badge.
        if (silent >= Math.Min(SilenceSettings.BadgeSeconds, _silence.Seconds) &&
            _current is { TerminalFadeEnd: { } end } terminal &&
            _silenceReported != terminal.Track.Id && IsQuietFileTail(terminal, end, threshold, silent))
        {
            _silentSince = null;
            Volatile.Write(ref _silenceSeconds, 0);
            return;
        }
        Volatile.Write(ref _silenceSeconds, silent);
        if (silent < _silence.Seconds) return;

        if (_current is not { } deck)
        {
            if (_silenceReported != Guid.Empty)
                Emit(_fill == null
                    ? L.F("Silence on air for {0:0} s: nothing to play and no fill music", silent)
                    : L.F("Silence on air for {0:0} s: waiting for fill music", silent));
            _silenceReported = Guid.Empty;
            return;
        }
        var track = deck.Track;
        if (!AutoAdvance || deck.Repeat || _silenceSkips >= MaxSilenceSkips || NextTrack() is not { } next || next.Id == _connecting)
        {
            if (_silenceReported != track.Id)
                Emit(_silenceSkips >= MaxSilenceSkips
                    ? L.F("Silence on air for {0:0} s after skipping {1} items: check the sound card and outputs", silent, _silenceSkips)
                    : L.F("Silence on air for {0:0} s during {1}", silent, track.Display));
            _silenceReported = track.Id;
            return;
        }
        Emit(L.F("Silence on air for {0:0} s during {1}: skipping to the next item", silent, track.Display));
        _silenceSkips++;
        _silentSince = null;
        FadePlayingOut(StopFadeSeconds);
        StartTrack(next, StopFadeSeconds);
    }

    bool IsQuietFileTail(Deck deck, double end, double threshold, double silent)
    {
        // Only use analysis already available. A silent output with audible source audio still needs an alert.
        if (_waveforms.Ready(deck.Track.Path) is not { } wave || wave.Duration < end - 0.1) return false;
        double sourceThreshold = threshold / Math.Pow(10, deck.GainDb / 20);
        int first = Math.Max(0, (int)Math.Ceiling(deck.Track.Start * wave.PointsPerSecond));
        int last = Math.Min(wave.Peak.Length, (int)Math.Ceiling(end * wave.PointsPerSecond)) - 1;
        if (last < first) return false;
        int lastSound = Array.FindLastIndex(wave.Peak, last, last - first + 1, peak => peak >= sourceThreshold);
        // Require audible material before the tail, and allow for the output and analysis clock granularity.
        return lastSound >= first &&
            (lastSound + 1) / wave.PointsPerSecond <= DeckPosition(deck) - silent + 0.25;
    }

    /// <summary>
    /// In AUTO, once the item on air is the last one, adds one from the fill source so the playlist never runs out.
    /// True when it added one (and so has already published the playlist).
    /// </summary>
    bool Fill()
    {
        if (!LoadsRotation || (_current == null && _connecting == null) || NextTrack() != null) return false;
        if (FillTrack() is not { } track) return false;
        TrimPlayed();
        Emit(L.F("Playlist ran out: added {0}", track.Display));
        Insert([track], -1);
        return true;
    }

    /// <summary>
    /// AUTO ran out of items with nothing on air: start a fill song now if there is one, otherwise keep trying
    /// (<see cref="RetryFill"/>) until one can be played. False when there is no fill music, or not in AUTO.
    /// </summary>
    bool StartFill()
    {
        if (Mode != AutomationMode.Auto || _fill == null || _standby) return false;
        _waitingForFill = true;
        _state = (int)PlayerState.Playing; // still on duty: what's on air is coming
        if (FillTrack() is { } track)
        {
            TrimPlayed();
            Emit(L.F("Playlist ran out: added {0}", track.Display));
            _waitingForFill = false; // started here, not by Insert
            Insert([track], -1);
            StartTrack(track, 0);
        }
        else
        {
            Emit(L.T("Playlist ran out and no fill music could be played yet; trying again"));
            PlaylistUpdated();
        }
        return true;
    }

    /// <summary>
    /// A few times a minute: the last item is on air and nothing could be added after it, or AUTO is waiting for
    /// fill music (folder still being read, network share away). Try again.
    /// </summary>
    void RetryFill()
    {
        if (_fill == null || Mode != AutomationMode.Auto || DateTime.UtcNow < _nextFillTry) return;
        _nextFillTry = DateTime.UtcNow.AddSeconds(FillRetrySeconds);
        if (_current != null && _connecting == null && NextTrack() == null) PlaylistUpdated(); // runs Fill
        else if (_waitingForFill && _current == null && _connecting == null)
        {
            // Something was put in meanwhile: that, not a fill song after it.
            if (NextTrack() is { } next)
            {
                _waitingForFill = false;
                StartTrack(next, 0);
            }
            else if (FillTrack() is { } track)
            {
                Emit(L.F("Fill music: {0}", track.Display));
                _waitingForFill = false; // started here, not by Insert
                Insert([track], -1);
                StartTrack(track, 0);
            }
        }
    }

    Track? FillTrack()
    {
        if (_fill == null) return null;
        for (int attempt = 0; attempt < FillAttempts; attempt++) // some files may be unreadable
        {
            string? path;
            try { path = _fill(); }
            catch (Exception ex) { Emit(L.F("Fill music: {0}", ex.Message)); return null; }
            if (path == null) return null;
            if (_badFill.Contains(path)) continue;
            // Not a song already waiting in the playlist, while the source has others.
            if (attempt < FillAttempts - 1 && _playlist.Skip(Math.Max(0, _cursorIndex)).Any(t => t.Path == path)) continue;
            if (SafeProbe(path) is { } track) return track;
            _badFill.Add(path);
        }
        return null;
    }

    /// <summary>Null uses the existing history policy. A negative limit retains all played items.</summary>
    public void ConfigurePlayedRetention(int? limit) => Post(() =>
    {
        if (_playedRetention == limit) return;
        _playedRetention = limit;
        PlaylistUpdated();
    });

    // Fill uses the existing cap by default, so an unattended station's queue doesn't grow without end.
    void TrimPlayed()
    {
        if (_playedRetention is < 0) return;
        if (_playedRetention is { } limit)
        {
            if (_cursorIndex < limit) return;
            var history = _playlist.Take(_cursorIndex + 1)
                .Where(t => _played.Contains(t.Id) && t.Id != _current?.Track.Id && t.Id != _connecting)
                .Select(t => t.Id).ToList();
            int remove = history.Count - limit;
            if (remove <= 0) return;
            var discarded = history.Take(remove).ToHashSet();
            _playlist.RemoveAll(t => discarded.Contains(t.Id));
            _played.ExceptWith(discarded);
            _cursorIndex -= remove;
            return;
        }
        int extra = _cursorIndex - KeepPlayed;
        if (extra <= 0) return;
        var gone = _playlist.Take(extra).ToList();
        // Above the cursor: played, or jumped over (they won't play now; the schedule's own were moved after the
        // jump). Not the one on air.
        if (gone.Any(t => t.Id == _current?.Track.Id || t.Id == _connecting || IsKept(t))) return;
        _playlist.RemoveRange(0, extra);
        foreach (var t in gone) _played.Remove(t.Id);
        _cursorIndex -= extra;
    }

    // ───────────────────────── Timed items and backtiming ─────────────────────────

    /// <summary>
    /// Twice a second while playing: the first upcoming item with a latest start (<see cref="Track.StartBy"/>). Once
    /// that time comes, what is on air fades out and it starts. Before that, in AUTO, a backtimed item gets the
    /// playlist before it adjusted so it starts on time.
    /// </summary>
    void CheckTimed()
    {
        var now = DateTime.UtcNow;
        if (now < _nextTimedCheck) return;
        _nextTimedCheck = now.AddSeconds(0.5);
        if (State != PlayerState.Playing)
        {
            BreakWhileStopped(now);
            return;
        }
        _stoppedBreak = null;
        if (DropStale()) PlaylistUpdated();
        // The one due first, wherever it is in the list: one queued behind another timed item (an event with a
        // shorter delay after a break) is kept to its time too, not left to go stale.
        int ti = -1;
        for (int i = Math.Max(0, _cursorIndex + 1); i < _playlist.Count; i++)
            if (_playlist[i].StartBy is { } by && !_played.Contains(_playlist[i].Id) && (ti < 0 || by < _playlist[ti].StartBy!.Value)) ti = i;
        if (ti < 0) return;
        var timed = _playlist[ti];
        if (timed.Id == _connecting) return; // on its way
        double left = (timed.StartBy!.Value - now).TotalSeconds;
        // One that ends at a time starts on the dot: a timer for the last moment (the loop looks only twice a second).
        if (timed.Backtime && left > Exact && left <= 0.6 && _exactFor != timed.Id)
        {
            _exactFor = timed.Id;
            var id = timed.Id;
            _exactTimer?.Dispose();
            _exactTimer = new Timer(_ => Post(() =>
            {
                if (_playlist.FindIndex(t => t.Id == id) is var i && i > _cursorIndex && !_played.Contains(id)) { _nextTimedCheck = DateTime.MinValue; CheckTimed(); }
            }), null, TimeSpan.FromSeconds(left), Timeout.InfiniteTimeSpan);
        }
        if (left <= (timed.Backtime ? Exact : 0))
        {
            Emit(L.F("{0}: on air (its latest start time)", timed.Event ?? timed.Display));
            KeepSkipped(timed);
            FadePlayingOut(EventFadeSeconds);
            StartTrack(timed, _current == null ? 0 : EventFadeSeconds);
            return;
        }
        if (timed.Backtime && AutoAdvance && _connecting == null) Backtime(ti, left);
    }

    /// <summary>
    /// Twice a second while the player is stopped or paused: an ad break that comes due (or was due, waiting) is
    /// announced (<see cref="StoppedBreak"/>) and goes on air <see cref="StoppedBreakWarnSeconds"/> later, whatever is
    /// paused; once it ends the player stops again. Play before then starts it at once, and the playlist goes on.
    /// </summary>
    void BreakWhileStopped(DateTime now)
    {
        // Off air only for the time signal (Stop mode): what comes next starts after it.
        if (_standby || _connecting != null || _resumeAfterSignal) { _stoppedBreak = null; return; }
        int bi = -1;
        for (int i = Math.Max(0, _cursorIndex + 1); i < _playlist.Count; i++)
            if (IsBreak(_playlist[i]) && _playlist[i].StartBy is { } by && !_played.Contains(_playlist[i].Id) && (bi < 0 || by < _playlist[bi].StartBy!.Value)) bi = i;
        if (bi < 0 || (_playlist[bi].StartBy!.Value - now).TotalSeconds > StoppedBreakWarnSeconds)
        {
            _stoppedBreak = null;
            return;
        }
        var t = _playlist[bi];
        if (_stoppedBreak is not { } warning || warning.Id != t.Id)
        {
            var at = new DateTime(Math.Max(t.StartBy!.Value.Ticks, now.AddSeconds(StoppedBreakWarnSeconds).Ticks), DateTimeKind.Utc);
            _stoppedBreak = new BreakWarning(t.Id, t.Event!, at);
            Emit(State == PlayerState.Paused
                ? L.F("{0}: the player is paused; the break goes on air anyway in {1:0} s", t.Event!, (at - now).TotalSeconds)
                : L.F("{0}: the player is stopped; the break goes on air anyway in {1:0} s", t.Event!, (at - now).TotalSeconds));
            return;
        }
        if (now < warning.At) return;
        _stoppedBreak = null;
        Emit(L.F("{0}: on air although the player was stopped; it stops again after the break", t.Event!));
        KeepSkipped(t);
        _breakThenStop = t.Event;
        StartTrack(t, _current == null ? 0 : EventFadeSeconds);
    }

    /// <summary>
    /// Scheduled items still waiting whose latest start passed more than <see cref="StaleAfter"/> ago (the player was
    /// stopped or paused then, or the app wasn't running) are taken out with the rest of their event, not played late
    /// one after the other. Returns whether any were.
    /// </summary>
    bool DropStale()
    {
        var now = DateTime.UtcNow;
        var left = new List<string>();
        for (int i = _playlist.Count - 1; i > _cursorIndex; i--)
        {
            var t = _playlist[i];
            if (t.StartBy is not { } by || now - by < StaleAfter || _played.Contains(t.Id) || t.Id == _connecting || t.Id == _current?.Track.Id) continue;
            int end = i + 1;
            while (end < _playlist.Count && t.Event != null && _playlist[end].Event == t.Event && _playlist[end].StartBy == null && !_played.Contains(_playlist[end].Id)) end++;
            _playlist.RemoveRange(i, end - i);
            left.Add(t.Event ?? t.Display);
        }
        if (left.Count == 0) return false;
        left.Reverse();
        Emit(L.F("Left out, their time passed while the player wasn't playing: {0}", string.Join(", ", left)));
        return true;
    }

    /// <summary>
    /// A few seconds before the next item starts (AUTO): when a scheduled event or break is due, or the time signal
    /// comes, a short gap after the item on air (up to <see cref="FillerGapSeconds"/>) gets one filler rather than a
    /// song — the shortest filler that reaches it (it fades when the event, break or signal comes). None that long: the
    /// next item plays as usual (an event that can wait waits for it, up to its limit). Never a second filler after one.
    /// </summary>
    void FillGap()
    {
        if (Mode != AutomationMode.Auto || _standby || _gapFilling || FillerFill is not { } fillers || _current is not { } deck || _connecting != null) return;
        if (deck.Track.Tag == FillerTag || _gapLooked == deck.Track.Id) return;
        if (Upcoming() is not { Count: > 0 } upcoming) return;
        var (nextIndex, nextIn) = upcoming[0];
        if (nextIn > GapLookSeconds) return;
        _gapLooked = deck.Track.Id; // looked at once for this item, whatever comes of it
        var next = nextIndex < _playlist.Count ? _playlist[nextIndex] : null;
        // The event's own items come next (it is in already), or a timed item: nothing to fill.
        if (next is { } n && (n.Event != null || n.StartBy != null || n.Tag == FillerTag)) return;
        if (GapMoment() is not { } moment) return;
        double gap = (moment.At - DateTime.UtcNow).TotalSeconds - nextIn;
        if (gap < FillerMinGap || gap > FillerGapSeconds) return;

        var paths = new List<string>();
        for (int i = 0; i < BacktimeFillTries; i++)
        {
            string? path;
            try { path = fillers(); } catch { break; }
            if (path == null) break;
            if (!_badFill.Contains(path) && !paths.Contains(path)) paths.Add(path);
        }
        if (paths.Count == 0) return;
        _gapFilling = true;
        var onAirId = deck.Track.Id;
        Task.Run(() => paths.Select(p => SafeProbe(p)).OfType<Track>().ToList()).ContinueWith(probed => Post(() =>
        {
            _gapFilling = false;
            if (!probed.IsCompletedSuccessfully || _current?.Track.Id != onAirId || Upcoming() is not { Count: > 0 } now) return;
            var (index, startsIn) = now[0];
            double stillGap = (moment.At - DateTime.UtcNow).TotalSeconds - startsIn;
            if (stillGap < FillerMinGap) return;
            // The shortest that reaches it (a longer one fades then); none: the next item plays, as without fillers.
            var best = probed.Result.Where(t => Step(t) >= stillGap - FillerReach).MinBy(t => Step(t));
            if (best == null)
            {
                Emit(L.F("{0:0} s before {1}: no filler that long; the next item plays", stillGap, moment.What));
                return;
            }
            var filler = best with { Kind = TrackKind.Jingle, Tag = FillerTag };
            _playlist.Insert(Math.Min(index, _playlist.Count), filler);
            if (_loudness.Enabled) _loudnessWorker.Add(filler.Path);
            Emit(L.F("{0:0} s before {1}: filler {2}", stillGap, moment.What, filler.Display));
            PlaylistUpdated();
        }));
    }

    /// <summary>What the gap after the item on air is up to: the next event or break due, or the time signal.</summary>
    (DateTime At, string What)? GapMoment()
    {
        var now = DateTime.UtcNow;
        (DateTime At, string What)? moment = null;
        foreach (var at in _expected)
            if (at > now && (moment == null || at < moment.Value.At)) moment = (at, L.F("the event at {0:HH:mm:ss}", StationTime.FromUtc(at)));
        if (_timeSignal.Mode != TimeSignalMode.Off && _signalHour is { } hour)
        {
            var signal = StationTime.ToUtc(hour).AddSeconds(-LeadFor(hour));
            if (signal > now && (moment == null || signal < moment.Value.At)) moment = (signal, L.F("the time signal for {0:HH:mm}", hour));
        }
        return moment;
    }

    /// <summary>
    /// Backtiming: the item at <paramref name="ti"/> has to start in <paramref name="left"/> seconds. If the playlist
    /// would get there late, the last song before it that the operator may change goes after it (when that brings it
    /// closer); what is left over is faded at the time. If it would get there early, a fill song that fits the gap is
    /// put before it; a gap under <see cref="BacktimeMinGap"/> s is left (it starts that much early).
    /// </summary>
    void Backtime(int ti, double left)
    {
        if (Upcoming() is not { } upcoming) return;
        var timed = _playlist[ti];
        double error = upcoming.First(u => u.Index == ti).At - left; // > 0: late, < 0: early
        if (error > BacktimeTolerance)
        {
            for (int j = ti - 1; j > _cursorIndex; j--)
            {
                var song = _playlist[j];
                if (_fadedFills.Contains(song.Id))
                {
                    // Put there to be faded when the break starts. If it is late even without it (songs were added since),
                    // it isn't needed: out, and the songs that don't fit go after the break as usual.
                    if (error - Step(song) <= BacktimeTolerance) return;
                    _playlist.RemoveAt(j);
                    _fadedFills.Remove(song.Id);
                    Emit(L.F("Backtiming {0}: {1} taken out, no longer needed to fill the gap", timed.Event, song.Display));
                    PlaylistUpdated();
                    return;
                }
                if (song.Lock != ItemLock.Free || song.Event != null || song.Kind != TrackKind.Music) continue;
                if (Math.Abs(error - Step(song)) >= error) continue; // wouldn't help
                _playlist.RemoveAt(j);
                int after = _playlist.FindIndex(t => t.Id == timed.Id) + 1;
                while (after < _playlist.Count && _playlist[after].Event == timed.Event && !_played.Contains(_playlist[after].Id)) after++;
                _playlist.Insert(after, song);
                Emit(L.F("Backtiming {0}: {1} moved after it ({2:0} s too long)", timed.Event, song.Display, error));
                PlaylistUpdated();
                return;
            }
            return; // what is on air then is faded at the time
        }
        // A short gap: one filler (from a few seconds); a longer one, or no filler long enough: a song.
        bool fillerIn = _current?.Track.Tag == FillerTag
                        || Enumerable.Range(_cursorIndex + 1, Math.Max(0, ti - _cursorIndex - 1)).Any(i => _playlist[i].Tag == FillerTag);
        bool useFillers = FillerFill != null && -error < FillerGapSeconds && !fillerIn && _noFillerFor != timed.Id;
        double minGap = useFillers ? FillerMinGap : BacktimeMinGap;
        if (error >= -minGap || (useFillers ? FillerFill : Filler) is not { } filler || _backtimeFilling || DateTime.UtcNow < _nextBacktimeFill) return;
        _nextBacktimeFill = DateTime.UtcNow.AddSeconds(useFillers ? 2 : 10);
        double gap = -error;
        // Fill songs (or fillers), then the one that fits best, opened off the engine thread (files can be slow to open).
        List<string> Candidates(Func<string?> source, bool fillers)
        {
            var list = new List<string>();
            for (int i = 0; i < BacktimeFillTries; i++)
            {
                string? path;
                try { path = source(); } catch { break; }
                if (path == null) break;
                // Not a song already waiting in the playlist (it would play twice); a filler may come again.
                if (!_badFill.Contains(path) && !list.Contains(path) && (fillers || !_playlist.Skip(Math.Max(0, _cursorIndex)).Any(t => t.Path == path)))
                    list.Add(path);
            }
            return list;
        }
        var candidates = Candidates(filler, useFillers);
        if (candidates.Count == 0 && useFillers && gap >= BacktimeMinGap && Filler is { } songs)
        {
            useFillers = false; // no fillers: a song
            candidates = Candidates(songs, false);
        }
        if (candidates.Count == 0) return;
        _backtimeFilling = true;
        var timedId = timed.Id;
        Task.Run(() => candidates.Select(p => SafeProbe(p)).OfType<Track>().ToList()).ContinueWith(probed => Post(() =>
        {
            _backtimeFilling = false;
            int index = _playlist.FindIndex(t => t.Id == timedId);
            if (!probed.IsCompletedSuccessfully || index <= _cursorIndex || Upcoming() is not { } now) return;
            double stillLeft = (_playlist[index].StartBy!.Value - DateTime.UtcNow).TotalSeconds;
            double stillGap = stillLeft - now.First(u => u.Index == index).At;
            Track? best;
            bool faded = false;
            if (useFillers)
            {
                // One filler: the shortest that reaches the break (it fades as the break starts); none: a song instead.
                best = probed.Result.Where(t => Step(t) >= stillGap - FillerReach).MinBy(t => Step(t));
                if (best == null)
                {
                    _noFillerFor = timedId;
                    _nextBacktimeFill = DateTime.MinValue;
                    return;
                }
                faded = Step(best) > stillGap + BacktimeTolerance;
            }
            else best = probed.Result.Where(t => Step(t) <= stillGap + BacktimeTolerance).MaxBy(t => Step(t));
            if (best == null)
            {
                // None short enough: the shortest longer one, faded out when the break has to start (it starts on time).
                best = probed.Result.Where(t => Step(t) > stillGap).MinBy(t => Step(t));
                faded = best != null;
            }
            if (best == null)
            {
                if (_backtimeReported != timedId)
                    Emit(L.F("Backtiming {0}: no fill song short enough for {1:0} s; it starts that much early", _playlist[index].Event, stillGap));
                _backtimeReported = timedId;
                return;
            }
            if (useFillers) best = best with { Kind = TrackKind.Jingle, Lock = ItemLock.Locked, Tag = FillerTag }; // not a song (reports, ERC); stays where it is
            _playlist.Insert(index, best);
            if (faded) _fadedFills.Add(best.Id);
            if (_loudness.Enabled) _loudnessWorker.Add(best.Path);
            Emit(faded
                ? L.F("Backtiming {0}: added {1} for {2:0} s; it fades out when the break starts", _playlist[index + 1].Event, best.Display, stillGap)
                : L.F("Backtiming {0}: added {1} to fill {2:0} s", _playlist[index + 1].Event, best.Display, stillGap));
            PlaylistUpdated();
        }));
    }

    /// <summary>How long after an item starts the next one does (in AUTO): its play length less its overlap with the next.</summary>
    double Step(Track t, Track? next = null)
    {
        return PlannedMixPoint(t, next, t.End) - t.Start;
    }

    /// <summary>
    /// When each item after the one on air will start (seconds from now) if nothing changes, as the playlist's start
    /// times show; the last entry (index = count) is when the playlist runs out. Null when it can't be known: nothing
    /// on air, a stream connecting, or a stream that plays until Stop on air.
    /// </summary>
    List<(int Index, double At)>? Upcoming()
    {
        if (_current is not { } deck || deck.Track.IsOpenEnded || _connecting != null) return null;
        double position = deck.Track.IsStream
            ? (DateTime.UtcNow - deck.Started).TotalSeconds
            : Bass.ChannelBytes2Seconds(deck.Handle, Math.Max(0, BassMix.ChannelGetPosition(deck.Handle, PositionFlags.Bytes)));
        double mixAt = deck.Track.IsStream ? Math.Min(deck.Track.MixPoint(CrossfadeBetween(deck.Track, null)), deck.Track.End) : deck.MixAt;
        double at = Math.Max(0, mixAt - position);
        var list = new List<(int, double)>();
        // After the item on air; if it was taken out of the list while playing, after where it was (the cursor).
        int onAir = _playlist.FindIndex(t => t.Id == deck.Track.Id);
        int first = (onAir >= 0 ? onAir : _cursorIndex) + 1;
        for (int i = Math.Max(0, first); i < _playlist.Count; i++)
        {
            list.Add((i, at));
            if (_playlist[i].IsOpenEnded) return list; // nothing after it has a time
            var item = _playlist[i];
            var next = i + 1 < _playlist.Count ? _playlist[i + 1] : null;
            at += PlannedMixPoint(item, next, PlannedEnd(item, next)) - item.Start;
        }
        list.Add((_playlist.Count, at));
        return list;
    }

    /// <summary>How long items played one after another take, from the first starting to the last ending.</summary>
    double ChainLength(IReadOnlyList<Track> tracks) =>
        Enumerable.Range(0, tracks.Count - 1).Sum(i => Step(tracks[i], tracks[i + 1])) + tracks[^1].PlayLength;

    /// <summary>
    /// Where a backtimed event goes: before the upcoming item whose start is nearest to when it has to start (in
    /// <paramref name="left"/> seconds), but not inside another event's items nor before an earlier timed item.
    /// Late means fading the end of a song, so a gap a fill song can close counts for less than the same time late.
    /// -1 when there is nothing to go by.
    /// </summary>
    int BacktimePosition(double left, DateTime startAt)
    {
        if (Upcoming() is not { } upcoming) return -1;
        int best = -1;
        double bestError = double.MaxValue;
        foreach (var (index, at) in upcoming)
        {
            if (index < _playlist.Count && _playlist[index].StartBy is { } other && other > startAt) break; // keep timed items in order
            bool insideEvent = index > 0 && index < _playlist.Count && _playlist[index].Event != null && _playlist[index].Event == _playlist[index - 1].Event;
            if (insideEvent) continue;
            double error = at > left ? at - left
                : left - at >= BacktimeMinGap && (Filler != null || FillerFill != null) ? (left - at) / 4
                : left - at;
            if (error < bestError) { best = index; bestError = error; }
        }
        // Not before an earlier timed item.
        int lastTimed = -1;
        for (int i = _cursorIndex + 1; i < _playlist.Count; i++)
            if (_playlist[i].StartBy is { } t && t <= startAt && !_played.Contains(_playlist[i].Id)) lastTimed = i;
        if (lastTimed >= 0 && best <= lastTimed)
        {
            best = lastTimed + 1;
            while (best < _playlist.Count && _playlist[best].Event != null && _playlist[best].Event == _playlist[lastTimed].Event) best++;
        }
        return best;
    }

    // ───────────────────────── Time signal ─────────────────────────

    /// <summary>Shortly before each top of the hour, schedules the time signal so the hour falls exactly on the hour.</summary>
    void CheckTimeSignal()
    {
        if (_production) return;
        if (_timeSignal.Mode == TimeSignalMode.Off || _standby) return;
        var now = StationTime.Now;
        // The first hour that still leaves time to prepare (switched on at 59:58, it starts with the next hour). How
        // early it starts depends on that hour's sound (an hour announcement in place of the signal has its own length).
        if (_signalHour == null)
        {
            var next = TopOfHour(now);
            if ((next - now).TotalSeconds < LeadFor(next) + SignalPrepSeconds) next = next.AddHours(1);
            _signalHour = next;
        }
        double lead = LeadFor(_signalHour.Value);
        double untilHour = (_signalHour.Value - now).TotalSeconds;
        if (untilHour > lead + SignalPrepSeconds) return;
        var hour = _signalHour.Value;
        bool late = untilHour < lead; // too late for this one (the computer was asleep, the clock jumped)
        _signalHour = hour.AddHours(1);
        if (!late) StartTimeSignal(hour, untilHour);
    }

    static DateTime TopOfHour(DateTime after) => new DateTime(after.Year, after.Month, after.Day, after.Hour, 0, 0, after.Kind).AddHours(1);

    void StartTimeSignal(DateTime hour, double untilHour)
    {
        var (signal, announcement) = SignalFiles(_timeSignal, hour);
        if (!string.IsNullOrWhiteSpace(_timeSignal.HourFolder) && TimeSignal.HourFile(_timeSignal.HourFolder, hour) == null)
            Emit(L.F("Hour announcement: no file for {0:HH} in {1}", hour, _timeSignal.HourFolder));
        int h = TimeSignal.Open(signal ?? "", Emit, out double hourAt, out double length);
        if (h == 0) { Emit(L.F("Time signal: {0}", Bass.LastError)); return; }

        // Mixed in with a delay so it is heard, after what is still queued on the card, exactly on time.
        double cartLatency = Bass.ChannelBytes2Seconds(_graph.CartBus, _graph.CartDelay);
        double startIn = Math.Max(0, untilHour - hourAt - cartLatency);
        if (!BassMix.MixerAddChannel(_graph.CartBus, h, BassFlags.AutoFree, Bass.ChannelSeconds2Bytes(_graph.CartBus, startIn), 0))
        {
            Emit(L.F("Time signal: {0}", Bass.LastError));
            Bass.StreamFree(h);
            return;
        }
        // The hour announcement right after the signal.
        if (announcement != null)
        {
            int a = Bass.CreateStream(SharedPaths.ToLocal(announcement), 0, 0, BassFlags.Decode | BassFlags.Float | BassFlags.Prescan);
            if (a != 0 && BassMix.MixerAddChannel(_graph.CartBus, a, BassFlags.AutoFree, Bass.ChannelSeconds2Bytes(_graph.CartBus, startIn + length), 0))
                length += Bass.ChannelBytes2Seconds(a, Bass.ChannelGetLength(a, PositionFlags.Bytes));
            else
            {
                Emit(L.F("Hour announcement: cannot play {0} ({1})", Path.GetFileName(announcement), Bass.LastError));
                if (a != 0) Bass.StreamFree(a);
            }
        }
        Emit(signal != null && announcement == null && signal != (_timeSignal.File ?? "")
            ? L.F("Hour announcement for {0:HH:mm}: {1}", hour, Path.GetFileName(signal))
            : announcement != null ? L.F("Time signal and hour announcement for {0:HH:mm}: {1}", hour, Path.GetFileName(announcement))
            : L.F("Time signal for {0:HH:mm}", hour));
        if (_timeSignal.Mode != TimeSignalMode.Stop) return;

        int musicOutput = _current?.OutputDeck ?? _graph.PrimaryOutput;
        double musicLatency = Bass.ChannelBytes2Seconds(_graph.MusicBusFor(musicOutput), _graph.MusicDelayFor(musicOutput));
        double signalStart = untilHour - hourAt; // when it is heard
        After(signalStart - SignalFadeSeconds - musicLatency, TakeOffAirForSignal);
        After(signalStart + length - musicLatency, ResumeAfterSignal);
    }

    /// <summary>Stop mode: fades out the item on air and any carts, so the time signal is heard on its own.</summary>
    void TakeOffAirForSignal()
    {
        foreach (int cart in _carts.Keys) StopCart(cart);
        bool playing = State == PlayerState.Playing && (_current != null || _connecting != null);
        if (!playing) return; // stopped or paused: the operator is in charge
        _resumeAfterSignal = Advancing;
        _connectAttempt++; // a stream still connecting is not put on air; the next item takes its connection
        _connecting = null;
        FadePlayingOut(SignalFadeSeconds);
        if (_current is { } deck)
        {
            FadeOutAndFree(deck.Handle, SignalFadeSeconds);
            // Only just started (the next hour's opening jingle, crossfaded in as a break ending on the hour ended):
            // it plays after the signal, from the start, rather than being lost.
            if (AutoAdvance && DateTime.UtcNow - deck.Started < JustStarted && !deck.Track.IsStream && deck.Track.Tag != FillerTag
                && _playlist.FindIndex(t => t.Id == deck.Track.Id) is var i and >= 0 && i == _cursorIndex)
            {
                _played.Remove(deck.Track.Id);
                _playlist[i] = _playlist[i] with { PlayedAt = null };
                _cursorIndex = i - 1;
                Emit(L.F("{0}: plays after the time signal (it had only just started)", deck.Track.Display));
            }
        }
        SetCurrent(null);
        _state = (int)PlayerState.Stopped;
        PlaylistUpdated();
    }

    void ResumeAfterSignal()
    {
        if (!_resumeAfterSignal) return;
        _resumeAfterSignal = false;
        // Not if the operator started something during the signal.
        if (_current != null || _connecting != null) return;
        // The hour has turned: what was left of the hour before (songs that didn't get to play) doesn't start now.
        var skipped = new List<string>();
        while (NextTrack() is { } old && OldHour?.Invoke(old) == true)
        {
            _playlist.RemoveAt(_cursorIndex + 1);
            skipped.Add(old.Display);
        }
        if (skipped.Count > 0)
        {
            Emit(L.F("Left out after the time signal (the hour before): {0}", string.Join(", ", skipped)));
            PlaylistUpdated();
        }
        if (NextTrack() is { } next) StartTrack(next, 0);
        else StartFill(); // nothing left of the hour, the next not in yet: fill music, never silence
    }

    /// <summary>Publish a snapshot and pre-open the next file so the crossfade point never waits on disk.</summary>
    void PlaylistUpdated()
    {
        if (_playedRetention != null) TrimPlayed();
        if (Fill()) return; // Insert published the playlist
        var next = NextTrack();
        RearmMix();
        if (_preload is { } p && (p.Id != next?.Id || next?.Kind == TrackKind.VariableDuration))
        {
            Bass.StreamFree(p.Handle);
            _preload = null;
        }
        if (_streamConnection is { } sc && sc.Id != next?.Id) DropConnection();
        PreloadNext(next);
        PreAnalyzeVariableCues(next);
        AutoCueNext();

        PublishPlaylist();
    }

    void PublishPlaylist() => PlaylistChanged?.Invoke(new PlaylistSnapshot(
        _playlist.ToList(), _current?.Track.Id, NextTrack()?.Id, _played.ToHashSet()));

    /// <summary>
    /// The next item (and the one after it) read into memory, off this thread. The next is pre-opened at once as before
    /// (from memory if it is read already, else from its file), so the crossfade point never waits on the disk or the
    /// network, and swapped for the copy in memory when its read is over (<see cref="PreloadFromMemory"/>).
    /// </summary>
    void PreloadNext(Track? next)
    {
        var ahead = new List<Track>();
        if (next != null && Playable(next))
        {
            if (Preloadable(next)) ahead.Add(next);
            int at = _playlist.FindIndex(t => t.Id == next.Id);
            if (at >= 0 && _playlist.Skip(at + 1).FirstOrDefault(Playable) is { } after && Preloadable(after)) ahead.Add(after);
        }
        _cache.Keep(ahead.Select(t => SharedPaths.ToLocal(t.Path)).ToList());
        foreach (var t in ahead.Where(t => !_tagWriting.Contains(t.Path)))
            // The next: once read, its pre-opened file is swapped for the copy in memory (back on this thread).
            _cache.Prefetch(SharedPaths.ToLocal(t.Path), t == next ? () => Post(() => PreloadFromMemory(t.Id)) : null);
        if (next == null || !Preloadable(next) || _preload != null || _current == null || _tagWriting.Contains(next.Path)) return;
        // Opened ahead as before (from memory if it is there already, else from the file): never later than it was.
        int h = OpenForPlay(next.Path);
        if (h != 0)
        {
            _preload = (next.Id, h);
            _preloadInMemory = _cache.Ready(SharedPaths.ToLocal(next.Path)) != null;
        }
        _ = _waveforms.LoadAsync(next.Path); // warm the cache so the waveform is ready at the transition
    }

    /// <summary>The next item's read is over: its pre-opened file swapped for the copy in memory, if it is still next and not started.</summary>
    void PreloadFromMemory(Guid id)
    {
        if (NextTrack() is not { } next || next.Id != id || !Preloadable(next) || _tagWriting.Contains(next.Path)) return;
        if (_preload is { } p && (p.Id != id || _preloadInMemory)) return;
        if (_preload == null && _current == null) return; // nothing on air: opened when it is needed
        if (_cache.Ready(SharedPaths.ToLocal(next.Path)) is not { } bytes) return; // not read (too large, unreadable): as it is
        int h = FileCache.Open(bytes, BassFlags.Decode | BassFlags.Float | BassFlags.Prescan);
        if (h == 0) return;
        if (_preload is { } old) Bass.StreamFree(old.Handle); // the file it was opened from: let go
        _preload = (id, h);
        _preloadInMemory = true;
    }

    static bool Playable(Track t) => !t.IsStream && !t.IsTake && !Pause.Is(t.Path) && !LiveInput.Is(t.Path);

    static bool Preloadable(Track track) => Playable(track) && track.Kind != TrackKind.VariableDuration;

    /// <summary>An item to play: from memory when it has been read ahead, else from its file.</summary>
    int OpenForPlay(string path)
    {
        var flags = BassFlags.Decode | BassFlags.Float | BassFlags.Prescan;
        if (_cache.Ready(SharedPaths.ToLocal(path)) is { } bytes && FileCache.Open(bytes, flags) is var h and not 0) return h;
        return OpenStream(path, prescan: true);
    }

    int? TakePreload(Guid id)
    {
        if (_preload is not { } p) return null;
        _preload = null;
        if (p.Id == id) return p.Handle;
        Bass.StreamFree(p.Handle);
        return null;
    }

    static int OpenStream(string path, bool prescan)
    {
        var flags = BassFlags.Decode | BassFlags.Float;
        if (prescan) flags |= BassFlags.Prescan;
        return Bass.CreateStream(SharedPaths.ToLocal(path), 0, 0, flags);
    }

    /// <summary>Like <see cref="Probe"/>, but a file that fails is reported and skipped instead of failing the whole add.</summary>
    /// <param name="exact">The length read through the whole file (slower) rather than from its header.</param>
    Track? SafeProbe(string path, bool exact = false)
    {
        try { return Probe(path, exact); }
        catch (Exception ex)
        {
            Emit(L.F("Skipped {0}: {1}", Path.GetFileName(path), ex.Message));
            return null;
        }
    }

    Track? Probe(string path, bool exact = false)
    {
        path = SharedPaths.ToLibrary(path); // a track keeps the library's path; it is opened as this computer's
        int h = OpenStream(path, prescan: exact);
        if (h == 0)
        {
            Emit(L.F("Unsupported or unreadable: {0} ({1})", Path.GetFileName(path), Bass.LastError));
            return null;
        }
        try
        {
            double len = Bass.ChannelBytes2Seconds(h, Bass.ChannelGetLength(h, PositionFlags.Bytes));
            // TagLib, like the tag editor and the library: BASS's tag reader garbles UTF-16 ID3v2.3 text (what the
            // tag editor and many other programs write).
            TrackTags? tags = null;
            try { tags = Tags.Read(path); }
            catch (Exception ex)
            {
                // Malformed tags (e.g. a corrupt ID3v2 frame): fall back to the filename.
                Emit(L.F("Unreadable tags, using the filename: {0} ({1})", Path.GetFileName(path), ex.Message));
            }
            string title = tags?.Title ?? "";
            string artist = tags?.Artist ?? "";
            if (string.IsNullOrWhiteSpace(title))
            {
                // Fall back to "Artist - Title.mp3" style filenames.
                var name = Path.GetFileNameWithoutExtension(path);
                var parts = name.Split(" - ", 2);
                (artist, title) = parts.Length == 2 ? (parts[0], parts[1]) : ("", name);
            }
            return new Track(Guid.NewGuid(), path, artist.Trim(), title.Trim(), len, FileType(path), _cues.Get(path))
                { UsesLibraryType = true };
        }
        finally
        {
            Bass.StreamFree(h);
        }
    }

    internal static void LoadPlugins()
    {
        // FLAC needs bassflac everywhere. Windows and macOS decode AAC/M4A through the OS; Linux needs bass_aac.
        string[] files = OperatingSystem.IsWindows() ? ["bassflac.dll"]
            : OperatingSystem.IsMacOS() ? ["libbassflac.dylib"]
            : ["libbassflac.so", "libbass_aac.so"];
        foreach (var file in files)
        {
            string full = Path.Combine(AppContext.BaseDirectory, file);
            if (File.Exists(full)) Bass.PluginLoad(full);
        }
    }

    void Emit(string message) => Log?.Invoke($"{StationTime.Now:HH:mm:ss}  {message}");
}

/// <summary>A file can't be replaced now: it is being heard (<see cref="PlayoutEngine.ReplaceFileAsync"/>).</summary>
public sealed class FilePlayingException() : InvalidOperationException(L.T("This file is playing."));
