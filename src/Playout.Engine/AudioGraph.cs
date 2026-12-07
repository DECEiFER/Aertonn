using ManagedBass;
using ManagedBass.Mix;

namespace Playout.Engine;

/// <summary>Where a bus goes: a sound card (by name; empty = system default) and the first channel of a stereo pair (0 = outputs 1–2, 2 = 3–4, …).</summary>
public sealed record OutputRoute(string Device = "", int FirstChannel = 0);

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

/// <summary>
/// The mixing graph:
/// <code>
///   tracks ─► deck bus ─┬─ split ─► device mixer (card A, channels n..n+1) ─► speakers / desk fader
///                       └─ split ─┐
///   carts ──► CartBus ──┬─ split ─► device mixer (card B, channels m..m+1)
///                       └─ split ─┴► Program (sum) ─► encoder (stream)
///   preview ► PreviewBus ───────► device mixer (card C, channels p..p+1)   (pre-listen; not in Program)
/// </code>
/// Buses and Program are decode mixers that live for the whole session; only the device mixers are rebuilt when
/// the routing changes. Program is attached (silently, all-zero matrix) to the first deck's mixer, so that card's
/// clock drives the stream. If the buses are on different cards their clocks can drift apart slightly over many
/// hours; the split buffer absorbs it, but for long-running setups on two cards a desk return input is the more
/// robust stream source.
/// </summary>
sealed class AudioGraph
{
    public const int SampleRate = 44100;
    const int SplitBufferMs = 4000;

    const BassFlags BusFlags = BassFlags.Decode | BassFlags.Float | BassFlags.MixerNonStop | BassFlags.MixerPositionEx;
    public int MusicBus => MusicBusFor(0);
    public int CartBus { get; }
    public int Program { get; }
    public int PreviewBus { get; }

    sealed class MusicChannel(int bus, int output, int program)
    {
        public readonly int Bus = bus, Output = output, Program = program;
        public volatile DeviceOutput? Device;
    }
    sealed record DeviceOutput(int Mixer, int Channels);
    readonly MusicChannel?[] _music = new MusicChannel?[DeckOutputs.Count];
    readonly int _cartOut, _cartProg;
    readonly int? _forcedDevice;

    // device number -> (mixer handle, channel count). Rebuilt by Apply.
    readonly Dictionary<int, (int Mixer, int Channels)> _outputs = new();
    volatile int _cartDeviceMixer, _previewDeviceMixer;
    volatile int _cartDeviceChannels = 2, _previewDeviceChannels = 2;
    volatile bool _previewOnAir;

    readonly HashSet<int> _initialised = new();
    /// <summary>
    /// How many graphs use each device. Several share a card in one program (Aertonn Production's listen bars, the cartwall
    /// editor, voice tracks): the card is opened by the first and let go by the last, not by whichever closes first.
    /// </summary>
    static readonly Dictionary<int, int> Users = new();
    static readonly object _initLock = new();

    public AudioGraph(int? forcedDevice)
    {
        _forcedDevice = forcedDevice;
        EnsureInit(0); // the "no sound" device: lets decode channels exist before any card is opened
        Bass.CurrentDevice = 0;
        Bass.Configure(Configuration.SplitBufferLength, SplitBufferMs);

        CartBus = Check(BassMix.CreateMixerStream(SampleRate, 2, BusFlags), "cart bus");
        Program = Check(BassMix.CreateMixerStream(SampleRate, 2, BassFlags.Decode | BassFlags.Float | BassFlags.MixerNonStop), "program mixer");
        PreviewBus = Check(BassMix.CreateMixerStream(SampleRate, 2, BusFlags), "preview bus");
        _music[0] = CreateMusicChannel();

        _cartOut = Check(BassMix.CreateSplitStream(CartBus, BassFlags.Decode, null), "cart split");
        _cartProg = Check(BassMix.CreateSplitStream(CartBus, BassFlags.Decode, null), "cart program split");
        BassMix.MixerAddChannel(Program, _cartProg, BassFlags.Default);
    }

    MusicChannel CreateMusicChannel()
    {
        Bass.CurrentDevice = 0;
        // PositionEx lets the UI look back through the samples still queued on this deck's sound card.
        int bus = Check(BassMix.CreateMixerStream(SampleRate, 2, BusFlags), "music bus");
        int output = Check(BassMix.CreateSplitStream(bus, BassFlags.Decode, null), "music split");
        int program = Check(BassMix.CreateSplitStream(bus, BassFlags.Decode, null), "music program split");
        Check(BassMix.MixerAddChannel(Program, program, BassFlags.Default) ? program : 0, "music program input");
        return new(bus, output, program);
    }

    public int MusicBusFor(int index) => _music[index]!.Bus;

    /// <summary>(Re)builds the device side of the graph. Safe to call while playing; there is a short gap on the outputs.</summary>
    public void Apply(AudioRouting routing)
    {
        int cartDevice = Resolve(routing.Carts.Device);
        int previewDevice = Resolve(routing.Preview.Device);
        EnsureInit(cartDevice);
        EnsureInit(previewDevice);
        for (int i = 0; i < _music.Length; i++)
        {
            if (i > 0 && routing.Decks == null && _music[i] == null) break;
            EnsureInit(Resolve((routing.Decks?[i] ?? routing.Music).Device));
        }
        if (routing.Decks != null)
            for (int i = 1; i < _music.Length; i++)
                _music[i] ??= CreateMusicChannel();

        foreach (var music in _music)
            if (music != null) BassMix.MixerRemoveChannel(music.Output);
        BassMix.MixerRemoveChannel(_cartOut);
        BassMix.MixerRemoveChannel(Program);
        BassMix.MixerRemoveChannel(PreviewBus);
        foreach (var (mixer, _) in _outputs.Values)
            Bass.StreamFree(mixer);
        _outputs.Clear();

        var (cartMixer, cartChannels) = OutputFor(cartDevice);
        var (previewMixer, previewChannels) = OutputFor(previewDevice);

        bool previewOnAir = SamePair(previewDevice, routing.Preview, cartDevice, routing.Carts, cartChannels);
        for (int i = 0; i < _music.Length && _music[i] is { } music; i++)
        {
            // Existing playback on B or C can finish when the operator switches back to solo.
            var route = routing.Decks?[i] ?? routing.Music;
            int device = Resolve(route.Device);
            var (mixer, channels) = OutputFor(device);
            Attach(mixer, channels, music.Output, route.FirstChannel);
            music.Device = new(mixer, channels);
            previewOnAir |= SamePair(previewDevice, routing.Preview, device, route, channels);
        }
        Attach(cartMixer, cartChannels, _cartOut, routing.Carts.FirstChannel);
        Attach(previewMixer, previewChannels, PreviewBus, routing.Preview.FirstChannel);

        // Program rides along on the music card's mixer with an all-zero matrix: pulled in real time, never heard.
        var clock = _music[0]!.Device!;
        BassMix.MixerAddChannel(clock.Mixer, Program, BassFlags.MixerChanMatrix);
        BassMix.ChannelSetMatrix(Program, new float[clock.Channels, 2]);

        _cartDeviceMixer = cartMixer;
        _cartDeviceChannels = cartChannels;
        _previewDeviceMixer = previewMixer;
        _previewDeviceChannels = previewChannels;
        _previewOnAir = previewOnAir;
    }

    /// <summary>
    /// Opens only the Preview output (for a program that pre-listens but doesn't play on air, e.g. the playlist manager):
    /// the Music and Cartwall cards are left alone. <see cref="PreviewOnAir"/> still tells if Preview is one of their pairs.
    /// </summary>
    public void ApplyPreviewOnly(AudioRouting routing)
    {
        int previewDevice = Resolve(routing.Preview.Device);
        var (previewMixer, previewChannels) = OutputFor(previewDevice);
        Attach(previewMixer, previewChannels, PreviewBus, routing.Preview.FirstChannel);
        _previewDeviceMixer = previewMixer;
        _previewDeviceChannels = previewChannels;
        bool OnAir(OutputRoute route) => SamePair(previewDevice, routing.Preview, Resolve(route.Device), route, previewChannels);
        _previewOnAir = OnAir(routing.Carts) || (routing.Decks is { } decks
            ? OnAir(decks.A) || OnAir(decks.B) || OnAir(decks.C)
            : OnAir(routing.Music));
    }

    static bool SamePair(int deviceA, OutputRoute a, int deviceB, OutputRoute b, int channels) =>
        deviceA == deviceB && Math.Clamp(a.FirstChannel & ~1, 0, channels - 2) == Math.Clamp(b.FirstChannel & ~1, 0, channels - 2);

    /// <summary>True when Preview comes out of the same card and pair as Music or Cartwall, i.e. it would be heard on air.</summary>
    public bool PreviewOnAir => _previewOnAir;

    /// <summary>Bytes (in bus format) still queued on the music card, for latency-corrected positions.</summary>
    public int MusicDelay => MusicDelayFor(0);

    public int MusicDelayFor(int index) => _music[index]?.Device is { } device ? Delay(device.Mixer, device.Channels) : 0;

    public int CartDelay => Delay(_cartDeviceMixer, _cartDeviceChannels);

    public int PreviewDelay => Delay(_previewDeviceMixer, _previewDeviceChannels);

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
        float duck = (float)Bass.ChannelGetAttribute(_music[0]!.Output, ChannelAttribute.Volume);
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

    /// <summary>Names of the enabled output devices (BASS device 1..n).</summary>
    public static IReadOnlyList<string> DeviceNames()
    {
        var list = new List<string>();
        for (int i = 1; Bass.GetDeviceInfo(i, out var info); i++)
            if (info.IsEnabled) list.Add(info.Name);
        return list;
    }

    /// <summary>Number of output channels a device offers (initialises it if needed). At least 2.</summary>
    public int ChannelCount(string device) => ChannelCount(Resolve(device));

    public int Resolve(string device)
    {
        if (_forcedDevice is { } forced) return forced;
        int fallback = -1;
        for (int i = 1; Bass.GetDeviceInfo(i, out var info); i++)
        {
            if (!info.IsEnabled) continue;
            if (!string.IsNullOrEmpty(device) && info.Name == device) return i;
            if (info.IsDefault && fallback < 0) fallback = i;
        }
        return fallback < 0 ? 1 : fallback;
    }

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
        Bass.ChannelPlay(mixer);
        return _outputs[device] = (mixer, channels);
    }

    static void Attach(int deviceMixer, int deviceChannels, int split, int firstChannel)
    {
        int first = Math.Clamp(firstChannel & ~1, 0, deviceChannels - 2);
        var matrix = new float[deviceChannels, 2];
        matrix[first, 0] = 1;
        matrix[first + 1, 1] = 1;
        // ChanBuffer keeps recent data so levels can be measured on the source.
        BassMix.MixerAddChannel(deviceMixer, split, BassFlags.MixerChanMatrix | BassFlags.MixerChanBuffer);
        BassMix.ChannelSetMatrix(split, matrix);
    }

    static int Delay(int deviceMixer, int deviceChannels)
    {
        if (deviceMixer == 0) return 0;
        int queued = Bass.ChannelGetData(deviceMixer, IntPtr.Zero, (int)DataFlags.Available);
        if (queued <= 0) return 0;
        int frames = queued / (deviceChannels * sizeof(float));
        return frames * 2 * sizeof(float);
    }

    // ───────────────────────── Test tone ─────────────────────────

    /// <summary>One second of 1 kHz at -12 dBFS on the given card and channel pair, independent of the buses.</summary>
    public void TestTone(OutputRoute route)
    {
        int device = Resolve(route.Device);
        int channels = ChannelCount(device);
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

        int h = Bass.CreateStream(SampleRate, channels, BassFlags.Float | BassFlags.AutoFree, StreamProcedureType.Push);
        if (h == 0) return;
        Bass.StreamPutData(h, data, (data.Length * sizeof(float)) | unchecked((int)0x80000000)); // last block: end of stream
        Bass.ChannelPlay(h);
    }

    static int Check(int handle, string what) =>
        handle != 0 ? handle : throw new InvalidOperationException(L.F("Could not create {0}: {1}", what, Bass.LastError));
}
