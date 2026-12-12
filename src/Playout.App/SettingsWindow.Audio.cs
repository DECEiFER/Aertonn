using Avalonia.Controls;
using Playout.Engine;

namespace Playout.App;

public partial class SettingsWindow
{
    static readonly AudioDevice DefaultDevice = new(L.T("System default"));
    static readonly AudioDevice SystemRoute = new("");

    sealed record OutputControls(ComboBox Device, ComboBox Channel, Button Test, OutputRoute Route);

    sealed record StereoPair(int FirstChannel)
    {
        public override string ToString() => L.F("Out {0}–{1}", FirstChannel + 1, FirstChannel + 2);
    }

    void SetupAudioDevices(AppSettings settings, MicSettings mic)
    {
        var music = settings.MusicOutput ?? new();
        var decks = settings.DeckOutputRoutes ?? new(music, music, music);
        OutputControls[] outputs =
        [
            new(MusicDeviceBox, MusicChannelBox, MusicTestButton, music),
            new(DeckADeviceBox, DeckAChannelBox, DeckATestButton, decks.A),
            new(DeckBDeviceBox, DeckBChannelBox, DeckBTestButton, decks.B),
            new(DeckCDeviceBox, DeckCChannelBox, DeckCTestButton, decks.C),
            new(CartDeviceBox, CartChannelBox, CartTestButton, settings.CartOutput ?? new()),
            new(PreviewDeviceBox, PreviewChannelBox, PreviewTestButton, settings.PreviewOutput ?? new()),
        ];

        // Keep the configured routes usable by Save while the hardware is being discovered.
        SetDeviceChoices(MicDeviceBox, [], new(mic.Device, mic.DeviceId));
        MicDeviceBox.IsEnabled = false;
        foreach (var output in outputs)
        {
            SetDeviceChoices(output.Device, [], new(output.Route.Device, output.Route.DeviceId));
            SetChannelChoices(output.Channel, output.Route.FirstChannel, null);
            output.Device.IsEnabled = output.Test.IsEnabled = false;
        }
        if (_scope != SettingsScope.Computer) return;

        var lifetime = new CancellationTokenSource();
        Closed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
        };
        Opened += (_, _) =>
        {
            var token = lifetime.Token;
            LoadInputDevices(new(mic.Device, mic.DeviceId), token).Report();
            LoadOutputDevices(outputs, token).Report();
        };
    }

    async Task LoadInputDevices(AudioDevice configured, CancellationToken token)
    {
        var inputs = await Task.Run(() => ReadAudio(PlayoutEngine.GetInputDeviceChoices, Array.Empty<AudioDevice>()));
        if (token.IsCancellationRequested) return;
        SetDeviceChoices(MicDeviceBox, inputs, configured);
        MicDeviceBox.IsEnabled = true;
    }

    async Task LoadOutputDevices(OutputControls[] outputs, CancellationToken token)
    {
        var devices = await Task.Run(() => ReadAudio(PlayoutEngine.GetOutputDeviceChoices, Array.Empty<AudioDevice>()));
        var counts = new Dictionary<AudioDevice, Task<int?>>();

        Task<int?> Channels(AudioDevice device)
        {
            if (_engine is not { } engine || (device != SystemRoute && !devices.Contains(device))) return Task.FromResult<int?>(null);
            if (!counts.TryGetValue(device, out var query))
            {
                var route = new OutputRoute(device.Name) { DeviceId = device.Id };
                counts[device] = query = Task.Run(() => token.IsCancellationRequested
                    ? null : ReadAudio<int?>(() => engine.GetOutputChannelCount(route), null));
            }
            return query;
        }

        foreach (var output in outputs)
        {
            if (token.IsCancellationRequested) return;
            var configured = new AudioDevice(output.Route.Device, output.Route.DeviceId);
            var device = FindDevice(devices, configured);
            var channels = await Channels(device == DefaultDevice ? SystemRoute : device);
            if (token.IsCancellationRequested) return;
            SetDeviceChoices(output.Device, devices, configured);
            SetChannelChoices(output.Channel, output.Route.FirstChannel, channels);
            output.Device.IsEnabled = true;
            output.Test.IsEnabled = _engine != null;

            int selection = 0;
            output.Device.SelectionChanged += async (_, _) =>
            {
                if (token.IsCancellationRequested) return;
                var request = ++selection;
                var selected = SelectedDevice(output.Device);
                SetChannelChoices(output.Channel, 0, null);
                output.Test.IsEnabled = false;
                var selectedChannels = await Channels(selected);
                if (token.IsCancellationRequested || request != selection) return;
                SetChannelChoices(output.Channel, 0, selectedChannels);
                output.Test.IsEnabled = _engine != null;
            };
            output.Test.Click += (_, _) =>
            {
                try { _engine?.PlayTestTone(RouteFrom(output.Device, output.Channel)); }
                catch (Exception ex) { ToolTip.SetTip(output.Test, ex.Message); }
            };
        }
    }

    static T ReadAudio<T>(Func<T> read, T fallback)
    {
        try { return read(); }
        catch (Exception ex)
        {
            AppLog.Write($"Settings audio devices: {ex.Message}");
            return fallback;
        }
    }

    static AudioDevice FindDevice(IReadOnlyList<AudioDevice> devices, AudioDevice configured) =>
        string.IsNullOrEmpty(configured.Name) && string.IsNullOrEmpty(configured.Id)
            ? DefaultDevice
            : AudioDevice.Find(devices, configured.Name, configured.Id) ?? configured;

    static void SetDeviceChoices(ComboBox box, IReadOnlyList<AudioDevice> devices, AudioDevice configured)
    {
        var choices = devices.Prepend(DefaultDevice).ToList();
        var selected = FindDevice(devices, configured);
        if (!choices.Contains(selected)) choices.Add(selected); // keep routes to disconnected devices
        box.ItemsSource = choices;
        box.SelectedItem = selected;
    }

    static void SetChannelChoices(ComboBox box, int firstChannel, int? channels)
    {
        var pairs = channels is { } count
            ? Enumerable.Range(0, Math.Max(1, count / 2)).Select(p => new StereoPair(p * 2)).ToArray()
            : [new StereoPair(Math.Max(0, firstChannel & ~1))];
        box.ItemsSource = pairs;
        box.SelectedIndex = Math.Clamp(firstChannel / 2, 0, pairs.Length - 1);
        box.IsEnabled = pairs.Length > 1;
    }

    static AudioDevice SelectedDevice(ComboBox deviceBox) =>
        deviceBox.SelectedItem is AudioDevice device && device != DefaultDevice ? device : SystemRoute;

    static OutputRoute RouteFrom(ComboBox deviceBox, ComboBox channelBox)
    {
        var device = SelectedDevice(deviceBox);
        return new OutputRoute(device.Name, (channelBox.SelectedItem as StereoPair)?.FirstChannel ?? 0) { DeviceId = device.Id };
    }
}
