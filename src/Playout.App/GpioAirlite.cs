using System.Diagnostics;
using System.Threading.Channels;

namespace Playout.App;

public enum AirliteInputKind { Button, ChannelOn, Fader, ChannelStart, Cue, MicOn }
public enum AirliteLightColor { Off = 0, Red = 1, Green = 2 }
internal enum AirliteCartState { Empty, Loaded, Playing }

public sealed class AirliteInput
{
    public AirliteInputKind Kind { get; set; }
    public int Number { get; set; } = 1;
    public GpioAction On { get; set; }
    public GpioAction Off { get; set; }
    public int Cart { get; set; } = 1;
    public int TargetDeck { get; set; }
    public int PreviewDeck { get; set; }
}

public sealed class AirliteLight
{
    public int Button { get; set; } = 1;
    public GpioSignal Signal { get; set; } = GpioSignal.OnAir;
    public int Cart { get; set; }
    public AirliteLightColor LoadedColor { get; set; } = AirliteLightColor.Green;
    public AirliteLightColor PlayingColor { get; set; } = AirliteLightColor.Red;

    internal AirliteLightColor ColorFor(AirliteCartState state) => state switch
    {
        AirliteCartState.Loaded => LoadedColor,
        AirliteCartState.Playing => PlayingColor,
        _ => AirliteLightColor.Off,
    };
}

public sealed class AirliteSettings
{
    public bool Enabled { get; set; }
    public string SdkPath { get; set; } = "";
    public string Host { get; set; } = "127.0.0.1";
    public int ReceivePort { get; set; } = 19550;
    public int SendPort { get; set; } = 19551;
    public List<AirliteInput> Inputs { get; set; } = [];
    public List<AirliteLight> Lights { get; set; } = [];
}

/// <summary>Maps SDK callbacks to edges. Replies establish state and never start playback.</summary>
internal sealed class AirliteEdges
{
    readonly Dictionary<AirliteInputKind, int> _previous = new();

    public void Reset() => _previous.Clear();

    public IEnumerable<(GpioTrigger Trigger, int PreviewDeck, bool Active)> Update(
        AirliteInputKind kind, bool isEvent, int bits, List<AirliteInput> inputs)
    {
        bool known = _previous.TryGetValue(kind, out int before);
        if (known && !isEvent) yield break;
        _previous[kind] = bits;
        if (!known || !isEvent) yield break;
        int changed = before ^ bits;
        int max = kind == AirliteInputKind.Button ? 16 : kind == AirliteInputKind.MicOn ? 1 : 8;
        foreach (var input in inputs)
        {
            if (input.Kind != kind || input.Number < 1 || input.Number > max) continue;
            int mask = 1 << (input.Number - 1);
            if ((changed & mask) == 0) continue;
            bool active = (bits & mask) != 0;
            if (kind == AirliteInputKind.Cue && input.PreviewDeck is >= 1 and <= 3)
                yield return (default, input.PreviewDeck, active);
            else
            {
                var action = active ? input.On : input.Off;
                if (action != GpioAction.None) yield return (new(action, input.Cart, input.TargetDeck), 0, active);
            }
        }
    }
}

/// <summary>Talks to the local x86 SDK helper over redirected standard input and output.</summary>
internal sealed class AirliteGpio : IGpioSource
{
    readonly AirliteSettings _settings;
    readonly Process _bridge;
    readonly Timer _poll;
    readonly Action<string> _log;
    readonly Channel<string> _commands = Channel.CreateBounded<string>(new BoundedChannelOptions(128)
        { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    readonly AirliteEdges _edges = new();
    readonly Dictionary<int, AirliteLightColor> _lights = new();
    readonly AirliteLight[] _lightMappings;
    int _closed;
    int _refreshLights;

    public event Action<GpioTrigger>? Fired;
    public event Action<int, bool>? PreviewChanged;

    public AirliteGpio(AirliteSettings settings, Action<string> log)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (!File.Exists(settings.SdkPath)) throw new FileNotFoundException(L.T("Choose the D&R SDK airlite.dll."));
        _settings = settings;
        _log = log;
        _lightMappings = settings.Lights.GroupBy(light => light.Button).Select(group => group.Last()).ToArray();
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "airlite", "Aertonn.AirliteBridge.exe"))
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string value in new[] { Path.GetFullPath(settings.SdkPath), settings.Host.Trim(),
            Math.Clamp(settings.ReceivePort, 1, 65535).ToString(System.Globalization.CultureInfo.InvariantCulture),
            Math.Clamp(settings.SendPort, 1, 65535).ToString(System.Globalization.CultureInfo.InvariantCulture) })
            start.ArgumentList.Add(value);
        _bridge = Process.Start(start) ?? throw new InvalidOperationException(L.T("The Airlite bridge could not start."));
        _ = ReadEvents(_bridge.StandardOutput);
        _ = ReadErrors(_bridge.StandardError);
        _bridge.StandardInput.AutoFlush = true;
        _ = WriteCommands(_bridge.StandardInput);
        _poll = new Timer(_ => Send("sync"), null, TimeSpan.Zero, TimeSpan.FromSeconds(3));
    }

    async Task ReadEvents(StreamReader reader)
    {
        long last = 0;
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                var fields = line.Split(' ');
                if (fields.Length != 3 || !int.TryParse(fields[0], out int id) ||
                    !int.TryParse(fields[1], out int type) || !int.TryParse(fields[2], out int bits)) continue;
                var kind = id switch
                {
                    0x22 => AirliteInputKind.Button, 0x60 => AirliteInputKind.ChannelOn,
                    0x61 => AirliteInputKind.Cue, 0x62 => AirliteInputKind.Fader,
                    0x66 => AirliteInputKind.MicOn, 0x6A => AirliteInputKind.ChannelStart,
                    _ => (AirliteInputKind?)null,
                };
                if (kind == null) continue;
                long now = Stopwatch.GetTimestamp();
                if (last == 0 || Stopwatch.GetElapsedTime(last, now) > TimeSpan.FromSeconds(8))
                {
                    _edges.Reset();
                    Interlocked.Exchange(ref _refreshLights, 1);
                }
                last = now;
                foreach (var (trigger, previewDeck, active) in _edges.Update(kind.Value, type == 1, bits, _settings.Inputs))
                {
                    if (previewDeck > 0) PreviewChanged?.Invoke(previewDeck, active);
                    else Fired?.Invoke(trigger);
                }
            }
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    async Task ReadErrors(StreamReader reader)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                _log(L.F("Airlite: {0}", line));
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    async Task WriteCommands(StreamWriter writer)
    {
        try
        {
            await foreach (string command in _commands.Reader.ReadAllAsync().ConfigureAwait(false))
                await writer.WriteLineAsync(command).ConfigureAwait(false);
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            try { writer.Dispose(); }
            catch (IOException) { }
        }
    }

    void Send(string command) => _commands.Writer.TryWrite(command);

    public void Show(GpioState state)
    {
        foreach (var light in _lightMappings)
            if (light.Cart == 0) SetLight(light.Button, state.Is(light.Signal) ? AirliteLightColor.Green : AirliteLightColor.Off);
    }

    public void ShowCarts(Func<int, AirliteCartState> state)
    {
        if (Interlocked.Exchange(ref _refreshLights, 0) != 0) _lights.Clear();
        foreach (var light in _lightMappings)
            if (light.Cart > 0) SetLight(light.Button, light.ColorFor(state(light.Cart - 1)));
    }

    void SetLight(int button, AirliteLightColor color)
    {
        if (button is < 1 or > 16 || (_lights.TryGetValue(button, out var was) && color == was)) return;
        _lights[button] = color;
        Send(FormattableString.Invariant($"led {button - 1} {(int)color}"));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        _poll.Dispose();
        _commands.Writer.TryComplete();
        try
        {
            if (!_bridge.WaitForExit(250)) _bridge.Kill();
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        finally { _bridge.Dispose(); }
    }
}
