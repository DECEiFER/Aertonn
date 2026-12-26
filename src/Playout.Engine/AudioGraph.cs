using ManagedBass;
using ManagedBass.Mix;
using System.Text.Json.Serialization;

namespace Playout.Engine;

/// <summary>Where a bus goes: a sound card (by name; empty = system default) and the first channel of a stereo pair (0 = outputs 1–2, 2 = 3–4, …).</summary>
public sealed record OutputRoute(string Device = "", int FirstChannel = 0)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DeviceId { get; init; }
}

public sealed record DeckOutputs(OutputRoute A, OutputRoute B, OutputRoute C)
{
    public const int Count = 3;
    internal OutputRoute this[int index] => index switch { 0 => A, 1 => B, 2 => C, _ => throw new ArgumentOutOfRangeException(nameof(index)) };
}

/// <summary>Output routing for solo music or three playout decks, plus Cartwall and Preview.</summary>
public sealed record AudioRouting(OutputRoute Music, OutputRoute Carts, OutputRoute Preview)
{
    public DeckOutputs? Decks { get; init; }
    public static AudioRouting Default => new(new OutputRoute(), new OutputRoute(), new OutputRoute());
}

internal enum AudioOutputEvent { Opening, Stalled, Resumed, DeviceLost, FormatChanged }

/// <summary>
/// The mixing graph:
/// <code>
///   tracks ─► deck bus ─┬─ split ─► device mixer (card A, channels n..n+1) ─► speakers / desk fader
///                       └─ split ─┐
///   carts ──► CartBus ──┬─ split ─► device mixer (card B, channels m..m+1)
///                       └─ split ─┴► Program (sum) ─► encoder (stream)
///   preview ► PreviewBus ───────► device mixer (card C, channels p..p+1)   (pre-listen; not in Program)
/// </code>
/// Buses and device mixers stay connected across solo and Deck mode changes. Program is attached silently to a
/// device mixer, so that card's
/// clock drives the stream. If the buses are on different cards their clocks can drift apart slightly over many
/// hours; the split buffer absorbs it, but for long-running setups on two cards a desk return input is the more
/// robust stream source.
/// </summary>
sealed class AudioGraph
{
    public const int SampleRate = 44100;
    public const int SoloOutput = DeckOutputs.Count;
    const int SplitBufferMs = 4000;

    const BassFlags BusFlags = BassFlags.Decode | BassFlags.Float | BassFlags.MixerNonStop | BassFlags.MixerPositionEx;
    public int CartBus { get; }
    public int Program { get; }
    public int PreviewBus { get; }

    sealed class MusicChannel(int bus, int output, int program)
    {
        public readonly int Bus = bus, Output = output, Program = program;
        public volatile DeviceOutput? Device;
    }
    sealed record DeviceOutput(int Mixer, int Channels, int FirstChannel);
    readonly MusicChannel?[] _music = new MusicChannel?[DeckOutputs.Count + 1];
    readonly int _cartOut, _cartProg;
    readonly int? _forcedDevice;
    // ManagedBass 4.0.2 does not name these native BASS sync types.
    const SyncFlags DeviceFailSync = (SyncFlags)14;
    const SyncFlags DeviceFormatSync = (SyncFlags)15;
    readonly SyncProcedure? _outputStall, _outputFail, _outputFormat;
    readonly Action<int, AudioOutputEvent>? _reportOutputEvent;
    readonly DSPProcedure _programGate;
    readonly DSPProcedure _processProgram;
    readonly DSPProcedure _testToneGate;
    ProgramProcessingSettings _processingSettings = new();
    volatile ProgramProcessor? _programProcessor;
    ProgramPlugins? _programPlugins;
    internal volatile Func<bool>? MayOutputProgram;
    volatile bool _routingReady = true;
    volatile bool _production;

    // One stable mixer per physical device, shared by every route on that device.
    readonly Dictionary<int, (int Mixer, int Channels)> _outputs = new();
    volatile DeviceOutput? _cartDevice, _previewDevice;
    volatile (int Mixer, int[] Pairs)[] _meterOutputs = [];
    DeviceOutput? _programClock;
    volatile int _primaryOutput = SoloOutput;
    volatile bool _previewOnAir;

    readonly HashSet<int> _initialised = new();
    /// <summary>
    /// How many graphs use each device. Several share a card in one program (Aertonn Production's listen bars, the cartwall
    /// editor, voice tracks): the card is opened by the first and let go by the last, not by whichever closes first.
    /// </summary>
    static readonly Dictionary<int, int> Users = new();
    static readonly object _initLock = new();

    internal static void ConfigurePlaybackBuffer(int milliseconds)
    {
        int buffer = Math.Clamp(milliseconds, PlayoutEngine.MinAudioBufferMs, PlayoutEngine.MaxAudioBufferMs);
        // The refill interval must stay below the playback buffer length.
        Bass.Configure(Configuration.UpdatePeriod, Math.Clamp(buffer / 4, 5, 100));
        Bass.Configure(Configuration.PlaybackBufferLength, buffer);
    }

    public AudioGraph(int? forcedDevice, Action<int, AudioOutputEvent>? reportOutputEvent = null)
    {
        _forcedDevice = forcedDevice;
        _reportOutputEvent = reportOutputEvent;
        _programGate = GateProgram;
        _processProgram = ProcessProgram;
        _testToneGate = GateTestTone;
        if (reportOutputEvent != null)
        {
            _outputStall = (_, _, data, user) => reportOutputEvent(user.ToInt32(),
                data == 0 ? AudioOutputEvent.Stalled : AudioOutputEvent.Resumed);
            _outputFail = (_, _, _, user) => reportOutputEvent(user.ToInt32(), AudioOutputEvent.DeviceLost);
            _outputFormat = (_, _, _, user) => reportOutputEvent(user.ToInt32(), AudioOutputEvent.FormatChanged);
        }
        EnsureInit(0); // the "no sound" device: lets decode channels exist before any card is opened
        Bass.CurrentDevice = 0;
        Bass.Configure(Configuration.SplitBufferLength, SplitBufferMs);

        CartBus = Check(BassMix.CreateMixerStream(SampleRate, 2, BusFlags), "cart bus");
        Program = Check(BassMix.CreateMixerStream(SampleRate, 2, BassFlags.Decode | BassFlags.Float | BassFlags.MixerNonStop), "program mixer");
        PreviewBus = Check(BassMix.CreateMixerStream(SampleRate, 2, BusFlags), "preview bus");

        _cartOut = Check(BassMix.CreateSplitStream(CartBus, BassFlags.Decode, null), "cart split");
        _cartProg = Check(BassMix.CreateSplitStream(CartBus, BassFlags.Decode, null), "cart program split");
        BassMix.MixerAddChannel(Program, _cartProg, BassFlags.Default);
        AddProgramGate(_cartOut);
        Check(Bass.ChannelSetDSP(Program, _processProgram, IntPtr.Zero, 0), "program processing");
        AddProgramGate(Program);
        AddProgramGate(PreviewBus);
    }

    void AddProgramGate(int channel) => Check(Bass.ChannelSetDSP(channel, _programGate, IntPtr.Zero, -100), "studio audio gate");

    public void ConfigureProgramProcessing(ProgramProcessingSettings settings)
    {
        settings = settings.Normalize();
        if (settings == _processingSettings) return;
        _processingSettings = settings;
        _programProcessor = settings.Enabled && (settings.AutomaticGain || settings.Compressor || settings.Limiter || settings.Equalizer)
            ? new ProgramProcessor(settings, SampleRate) : null;
    }

    public void OpenProgramPlugins(string folder, IReadOnlyCollection<string> enabled, Action<string> log) =>
        _programPlugins ??= ProgramPlugins.Open(Program, folder, enabled, log);

    unsafe void ProcessProgram(int _, int channel, IntPtr buffer, int length, IntPtr user)
    {
        if (length > 0 && _programProcessor is { } processor)
            processor.Process(new Span<float>((void*)buffer, length / sizeof(float)));
    }

    unsafe void GateProgram(int _, int channel, IntPtr buffer, int length, IntPtr user)
    {
        if (length <= 0) return;
        bool needsLiveOutput = channel != PreviewBus || _previewOnAir;
        if (!_routingReady || (needsLiveOutput && MayOutputProgram is { } may && !may()))
            new Span<byte>((void*)buffer, length).Clear();
    }

    unsafe void GateTestTone(int _, int channel, IntPtr buffer, int length, IntPtr user)
    {
        if (length <= 0) return;
        if (_production) new Span<byte>((void*)buffer, length).Clear();
        else GateProgram(_, channel, buffer, length, user);
    }

    MusicChannel CreateMusicChannel()
    {
        Bass.CurrentDevice = 0;
        // PositionEx lets the UI look back through the samples still queued on this deck's sound card.
        int bus = Check(BassMix.CreateMixerStream(SampleRate, 2, BusFlags), "music bus");
        int output = Check(BassMix.CreateSplitStream(bus, BassFlags.Decode, null), "music split");
        int program = Check(BassMix.CreateSplitStream(bus, BassFlags.Decode, null), "music program split");
        AddProgramGate(output);
        var duck = Bass.ChannelGetAttribute(_cartOut, ChannelAttribute.Volume);
        Bass.ChannelSetAttribute(output, ChannelAttribute.Volume, duck);
        Bass.ChannelSetAttribute(program, ChannelAttribute.Volume, duck);
        Check(BassMix.MixerAddChannel(Program, program, BassFlags.Default) ? program : 0, "music program input");
        return new(bus, output, program);
    }

    public int MusicBusFor(int index) => _music[index]!.Bus;
    public int PrimaryOutput => _primaryOutput;

    /// <summary>Updates the configured routes while leaving the other mode's sources and device mixers connected.</summary>
    public void Apply(AudioRouting routing, bool production = false)
    {
        var liveRoutes = routing.Decks is { } decks ? new[] { decks.A, decks.B, decks.C } : new[] { routing.Music };
        int previewIndex = Resolve(routing.Preview);
        var preview = ResolveOutput(routing.Preview);
        bool previewFeedsProgram = liveRoutes.Append(routing.Music).Append(routing.Carts).Any(route =>
            SamePair(previewIndex, routing.Preview, Resolve(route), route, preview.Channels));
        if (production && previewFeedsProgram)
        {
            var (muted, channels) = OutputFor(0);
            preview = new DeviceOutput(muted, channels, 0);
        }
        var cart = production ? preview : ResolveOutput(routing.Carts);
        var outputs = liveRoutes.Select(route => production ? preview : ResolveOutput(route)).ToArray();
        _routingReady = false;
        int primary = routing.Decks == null ? SoloOutput : 0;
        var oldPrimary = _music[primary]?.Device;
        for (int i = 0; i < outputs.Length; i++)
        {
            var music = _music[primary + i] ??= CreateMusicChannel();
            Route(music.Output, music.Device, outputs[i]);
            music.Device = outputs[i];
        }
        if (production != _production)
        {
            // A deck from the previous layout can still be playing through its original mixer.
            for (int i = 0; i < _music.Length; i++)
            {
                if (i >= primary && i < primary + outputs.Length || _music[i] is not { } music) continue;
                Route(music.Output, music.Device, outputs[0]);
                music.Device = outputs[0];
            }
        }
        Route(_cartOut, _cartDevice, cart);
        Route(PreviewBus, _previewDevice, preview);

        // Keep the stream clock through a mode switch. Move it only if its device is explicitly rerouted.
        if (_programClock == null || production != _production || (primary == _primaryOutput && oldPrimary is { } previous &&
            previous.Mixer == _programClock.Mixer && previous.Mixer != outputs[0].Mixer))
        {
            if (_programClock != null) BassMix.MixerRemoveChannel(Program);
            BassMix.MixerAddChannel(outputs[0].Mixer, Program, BassFlags.MixerChanMatrix);
            BassMix.ChannelSetMatrix(Program, new float[outputs[0].Channels, 2]);
            _programClock = outputs[0];
        }

        _primaryOutput = primary;
        _cartDevice = cart;
        _previewDevice = preview;
        _meterOutputs = _music.Select(music => music?.Device).Append(cart).OfType<DeviceOutput>()
            .GroupBy(output => output.Mixer)
            .Select(group => (group.Key, group.Select(output => output.FirstChannel).Distinct().ToArray())).ToArray();
        _previewOnAir = production ? previewFeedsProgram : preview == cart || _music.Any(music => music?.Device == preview);
        _production = production;
        _routingReady = true;
    }

    /// <summary>
    /// Opens only the Preview output (for a program that pre-listens but doesn't play on air, e.g. the playlist manager):
    /// the Music and Cartwall cards are left alone. <see cref="PreviewOnAir"/> still tells if Preview is one of their pairs.
    /// </summary>
    public void ApplyPreviewOnly(AudioRouting routing)
    {
        int previewDevice = Resolve(routing.Preview);
        var preview = ResolveOutput(routing.Preview);
        Route(PreviewBus, _previewDevice, preview);
        _previewDevice = preview;
        bool OnAir(OutputRoute route) => SamePair(previewDevice, routing.Preview, Resolve(route), route, preview.Channels);
        _previewOnAir = OnAir(routing.Carts) || (routing.Decks is { } decks
            ? OnAir(decks.A) || OnAir(decks.B) || OnAir(decks.C)
            : OnAir(routing.Music));
    }

    static bool SamePair(int deviceA, OutputRoute a, int deviceB, OutputRoute b, int channels) =>
        deviceA == deviceB && Math.Clamp(a.FirstChannel & ~1, 0, channels - 2) == Math.Clamp(b.FirstChannel & ~1, 0, channels - 2);

    /// <summary>True when Preview comes out of the same card and pair as Music or Cartwall, i.e. it would be heard on air.</summary>
    public bool ProductionMonitorMuted => _production && _previewOnAir;
    public bool PreviewOnAir => _previewOnAir || (!_production && _previewDevice is { } preview && _music.Any(music =>
        music != null && music.Device == preview && BassMix.MixerGetChannels(music.Bus) is { Length: > 0 }));

    /// <summary>Bytes (in bus format) still queued on the music card, for latency-corrected positions.</summary>
    public int MusicDelayFor(int index) => _music[index]?.Device is { } device ? Delay(device.Mixer, device.Channels) : 0;

    public int CartDelay => _cartDevice is { } cart ? Delay(cart.Mixer, cart.Channels) : 0;

    public int PreviewDelay => _previewDevice is { } preview ? Delay(preview.Mixer, preview.Channels) : 0;

    /// <summary>Peaks of the actual mixed program output pairs. Across separate pairs, show the highest peak.</summary>
    public (float Left, float Right) OutputLevels()
    {
        float left = 0, right = 0;
        foreach (var (mixer, pairs) in _meterOutputs)
        {
            if (Bass.ChannelGetLevel(mixer, 0.035f, LevelRetrievalFlags.All) is not { } levels) continue;
            foreach (int pair in pairs)
            {
                if (pair + 1 >= levels.Length) continue;
                left = Math.Max(left, levels[pair]);
                right = Math.Max(right, levels[pair + 1]);
            }
        }
        return (left, right);
    }

    /// <summary>Peak levels of what is going out (music and carts combined, after ducking).</summary>
    public (float Left, float Right) Levels()
    {
        var levels = new float[2];
        BassMix.ChannelGetLevel(_cartOut, levels, 0.05f, LevelRetrievalFlags.Stereo);
        (float left, float right) = (levels[0], levels[1]);
        foreach (var music in _music)
        {
            if (music?.Device == null || BassMix.ChannelGetLevel(music.Output, levels, 0.05f, LevelRetrievalFlags.Stereo) == -1) continue;
            left += levels[0];
            right += levels[1];
        }
        float duck = (float)Bass.ChannelGetAttribute(_cartOut, ChannelAttribute.Volume);
        return (Math.Min(1f, left * duck), Math.Min(1f, right * duck));
    }

    /// <summary>Fades music and carts, on the outputs and in the stream, to a level (1 = normal), e.g. under the microphone.</summary>
    public void Duck(float level, int milliseconds)
    {
        foreach (var music in _music)
        {
            if (music == null) continue;
            Bass.ChannelSlideAttribute(music.Output, ChannelAttribute.Volume, level, milliseconds);
            Bass.ChannelSlideAttribute(music.Program, ChannelAttribute.Volume, level, milliseconds);
        }
        Bass.ChannelSlideAttribute(_cartOut, ChannelAttribute.Volume, level, milliseconds);
        Bass.ChannelSlideAttribute(_cartProg, ChannelAttribute.Volume, level, milliseconds);
    }

    // ───────────────────────── Devices ─────────────────────────

    public static IReadOnlyList<string> DeviceNames() =>
        AudioDevice.Enumerate(false).Select(choice => choice.Device.Name).ToArray();

    /// <summary>Number of output channels a device offers (initialises it if needed). At least 2.</summary>
    public int ChannelCount(OutputRoute route)
    {
        // Settings probes on a worker that can outlive the window. Don't reopen a card after Free.
        lock (_initLock)
        {
            ObjectDisposedException.ThrowIf(_initialised.Count == 0, this);
            return ChannelCount(Resolve(route));
        }
    }

    int Resolve(OutputRoute route) => _forcedDevice ?? AudioDevice.ResolveIndex(false, route.Device, route.DeviceId);

    void EnsureInit(int device)
    {
        lock (_initLock)
        {
            if (_initialised.Contains(device)) return;
            if (!Bass.Init(device, SampleRate) && Bass.LastError != Errors.Already)
                throw new InvalidOperationException(L.F("Cannot open audio device {0}: {1}", device, Bass.LastError));
            _initialised.Add(device);
            Users[device] = Users.GetValueOrDefault(device) + 1;
        }
    }

    /// <summary>Frees every device this graph opened (with <paramref name="keepNoSound"/>, not device 0, which others may use).</summary>
    public void Free(bool keepNoSound = false)
    {
        lock (_initLock)
        {
            // A card can still be in use by another graph, so free this graph's streams even when the device stays open.
            foreach (var (mixer, _) in _outputs.Values) Bass.StreamFree(mixer);
            _outputs.Clear();
            _programPlugins?.Dispose();
            _programPlugins = null;
            Bass.StreamFree(Program);
            Bass.StreamFree(PreviewBus);
            foreach (var music in _music)
                if (music != null) Bass.StreamFree(music.Bus); // also frees its splits
            Bass.StreamFree(CartBus);
            foreach (int device in _initialised)
            {
                int left = Users.GetValueOrDefault(device) - 1;
                if (left > 0)
                {
                    Users[device] = left; // another graph still plays on it
                    continue;
                }
                Users.Remove(device);
                if (keepNoSound && device == 0) continue;
                Bass.CurrentDevice = device;
                Bass.Free();
            }
            _initialised.Clear();
        }
    }

    int ChannelCount(int device)
    {
        EnsureInit(device);
        Bass.CurrentDevice = device;
        return Math.Max(2, Bass.Info.SpeakerCount);
    }

    (int Mixer, int Channels) OutputFor(int device)
    {
        if (_outputs.TryGetValue(device, out var existing)) return existing;
        int channels = ChannelCount(device);
        Bass.CurrentDevice = device;
        int mixer = Check(BassMix.CreateMixerStream(SampleRate, channels, BassFlags.Float | BassFlags.MixerNonStop), $"output mixer on device {device}");
        if (device != 0 && _outputStall != null)
        {
            var user = new IntPtr(device);
            Bass.ChannelSetSync(mixer, SyncFlags.Stalled, 0, _outputStall, user);
            Bass.ChannelSetSync(mixer, DeviceFailSync, 0, _outputFail!, user);
            Bass.ChannelSetSync(mixer, DeviceFormatSync, 0, _outputFormat!, user);
            _reportOutputEvent?.Invoke(device, AudioOutputEvent.Opening);
        }
        Bass.ChannelPlay(mixer);
        return _outputs[device] = (mixer, channels);
    }

    DeviceOutput ResolveOutput(OutputRoute route)
    {
        var (mixer, channels) = OutputFor(Resolve(route));
        return new(mixer, channels, Math.Clamp(route.FirstChannel & ~1, 0, channels - 2));
    }

    static void Route(int source, DeviceOutput? previous, DeviceOutput next)
    {
        if (previous == next) return;
        if (previous?.Mixer != next.Mixer)
        {
            if (previous != null) BassMix.MixerRemoveChannel(source);
            // ChanBuffer keeps recent data so levels can be measured on the source.
            Check(BassMix.MixerAddChannel(next.Mixer, source, BassFlags.MixerChanMatrix | BassFlags.MixerChanBuffer) ? source : 0,
                "audio output route");
        }
        var matrix = new float[next.Channels, 2];
        matrix[next.FirstChannel, 0] = 1;
        matrix[next.FirstChannel + 1, 1] = 1;
        Check(BassMix.ChannelSetMatrix(source, matrix) ? source : 0, "audio output channel pair");
    }

    static int Delay(int deviceMixer, int deviceChannels)
    {
        if (deviceMixer == 0) return 0;
        int queued = Bass.ChannelGetData(deviceMixer, IntPtr.Zero, (int)DataFlags.Available);
        if (queued <= 0) return 0;
        int frames = queued / (deviceChannels * sizeof(float));
        return frames * 2 * sizeof(float);
    }

    /// <summary>After the live gate closes, wait for the already-rendered samples on each device.</summary>
    internal TimeSpan LiveOutputDrain()
    {
        double milliseconds = 0;
        int previous = Bass.CurrentDevice;
        try
        {
            foreach (var (device, (mixer, channels)) in _outputs)
            {
                if (device == 0) continue;
                Bass.CurrentDevice = device;
                Check(Bass.ChannelLock(mixer, true) ? mixer : 0, "locked audio output");
                try
                {
                    int queued = Bass.ChannelGetData(mixer, IntPtr.Zero, (int)DataFlags.Available);
                    bool found = Bass.GetInfo(out var info);
                    Check(queued >= 0 && found ? mixer : 0, "audio output buffer");
                    double buffered = 1000.0 * queued / (SampleRate * channels * sizeof(float));
                    milliseconds = Math.Max(milliseconds, Math.Max(buffered, info.Latency) + 2 * Bass.UpdatePeriod);
                }
                finally { Bass.ChannelLock(mixer, false); }
            }
        }
        finally { Bass.CurrentDevice = previous; }
        return TimeSpan.FromMilliseconds(Math.Ceiling(milliseconds));
    }

    // ───────────────────────── Test tone ─────────────────────────

    /// <summary>One second of 1 kHz at -12 dBFS on the given card and channel pair, independent of the buses.</summary>
    public void TestTone(OutputRoute route)
    {
        int device = Resolve(route);
        var (mixer, channels) = OutputFor(device);
        Bass.CurrentDevice = device;
        int first = Math.Clamp(route.FirstChannel & ~1, 0, channels - 2);

        int frames = SampleRate;
        var data = new float[frames * channels];
        for (int i = 0; i < frames; i++)
        {
            double env = Math.Min(1, Math.Min(i, frames - i) / (SampleRate * 0.02)); // 20 ms fades, no clicks
            float v = (float)(0.25 * env * Math.Sin(2 * Math.PI * 1000 * i / SampleRate));
            data[i * channels + first] = v;
            data[i * channels + first + 1] = v;
        }

        int h = Bass.CreateStream(SampleRate, channels, BassFlags.Float | BassFlags.Decode, StreamProcedureType.Push);
        if (h == 0) return;
        if (Bass.ChannelSetDSP(h, _testToneGate, IntPtr.Zero, -100) == 0) { Bass.StreamFree(h); return; }
        Bass.StreamPutData(h, data, (data.Length * sizeof(float)) | unchecked((int)0x80000000)); // last block: end of stream
        if (!BassMix.MixerAddChannel(mixer, h, BassFlags.AutoFree)) Bass.StreamFree(h);
    }

    static int Check(int handle, string what) =>
        handle != 0 ? handle : throw new InvalidOperationException(L.F("Could not create {0}: {1}", what, Bass.LastError));
}
