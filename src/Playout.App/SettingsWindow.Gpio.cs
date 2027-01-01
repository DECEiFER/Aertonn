using System.IO.Ports;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Playout.App;

/// <summary>Settings → GPIO: the serial port, the network and MIDI — what each input does and what each output shows.</summary>
public partial class SettingsWindow
{
    CheckBox? _gpioBox;
    ComboBox? _gpioPortBox;
    readonly List<(ComboBox OnClose, ComboBox OnOpen, NumericUpDown Cart)> _gpioInputs = new();
    readonly List<ComboBox> _gpioOutputs = new();
    TextBlock? _gpioTest;
    /// <summary>The network and MIDI settings being edited (their rows change them in place).</summary>
    GpioSettings _gpioEdit = new();

    static readonly GpioAction[] GpioActions = Enum.GetValues<GpioAction>();
    static readonly GpioSignal[] GpioSignals = Enum.GetValues<GpioSignal>();

    static string ActionName(GpioAction a) => a switch
    {
        GpioAction.Play => L.T("Play (fader start)"),
        GpioAction.Next => L.T("Next"),
        GpioAction.Stop => L.T("Stop"),
        GpioAction.PlayPause => L.T("Pause / carry on"),
        GpioAction.Cart => L.T("Cart"),
        GpioAction.MicLive => L.T("Mic fader up (MIC LIVE)"),
        GpioAction.MicOff => L.T("Mic fader down"),
        _ => L.T("Nothing"),
    };

    static string SignalName(GpioSignal s) => s switch
    {
        GpioSignal.OnAir => L.T("On air (something playing)"),
        GpioSignal.Advert => L.T("A commercial on air"),
        GpioSignal.Live => L.T("A live input or stream on air"),
        GpioSignal.Silence => L.T("Silence (dead air)"),
        GpioSignal.MicLive => L.T("The ON AIR sign (mic live, live show or input)"),
        _ => L.T("Not used (held on: the supply for the inputs)"),
    };

    void BuildGpio(GpioSettings g)
    {
        _gpioEdit = g.Clone();
        GpioPanel.Children.Clear();
        GpioPanel.Children.Add(Heading(L.T("SERIAL PORT")));
        _gpioInputs.Clear();
        _gpioOutputs.Clear();
        _gpioBox = new CheckBox { Content = L.T("Use GPIO on a serial port: the desk's faders and buttons start the playout, and lights show what is on air"), IsChecked = g.Enabled, FontWeight = FontWeight.SemiBold };
        GpioPanel.Children.Add(_gpioBox);

        var portBox = new ComboBox { ItemsSource = g.Port.Length > 0 ? new[] { g.Port } : [],
            SelectedItem = g.Port.Length > 0 ? g.Port : null, MinWidth = 220, IsEnabled = false };
        _gpioPortBox = portBox;
        GpioPanel.Children.Add(Row(L.T("Serial port"), portBox));
        if (_scope == SettingsScope.Computer) Opened += async (_, _) =>
        {
            var ports = await Task.Run(SafePorts);
            if (!IsVisible) return;
            if (g.Port.Length > 0 && !ports.Contains(g.Port)) ports.Insert(0, g.Port);
            portBox.ItemsSource = ports;
            portBox.SelectedItem = g.Port.Length > 0 ? g.Port : ports.FirstOrDefault();
            portBox.IsEnabled = true;
        };

        GpioPanel.Children.Add(new TextBlock { Classes = { "label" }, Text = L.T("Inputs: a contact between the line and DTR or RTS (DB-9 pins)"), Margin = new Avalonia.Thickness(0, 6, 0, 0) });
        foreach (var (name, input) in new[] { ("CTS (8)", g.Cts), ("DSR (6)", g.Dsr), ("DCD (1)", g.Dcd) })
        {
            var onClose = new ComboBox { ItemsSource = GpioActions.Select(ActionName).ToList(), SelectedIndex = Array.IndexOf(GpioActions, input.OnClose), MinWidth = 170 };
            var onOpen = new ComboBox { ItemsSource = GpioActions.Select(ActionName).ToList(), SelectedIndex = Array.IndexOf(GpioActions, input.OnOpen), MinWidth = 170 };
            var cart = new NumericUpDown { Minimum = 1, Maximum = AppSettings.MaxCartCount, Value = Math.Clamp(input.Cart, 1, AppSettings.MaxCartCount), FormatString = "0", Width = 110 };
            ToolTip.SetTip(cart, L.T("For Cart: which cart of the cartwall on screen (1 = the first)"));
            _gpioInputs.Add((onClose, onOpen, cart));
            var line = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
            line.Children.Add(new TextBlock { Text = name, Width = 70, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold });
            line.Children.Add(new TextBlock { Text = L.T("closes:"), VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(onClose);
            line.Children.Add(new TextBlock { Text = L.T("opens:"), VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(onOpen);
            line.Children.Add(new TextBlock { Text = L.T("cart"), VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(cart);
            GpioPanel.Children.Add(line);
        }

        GpioPanel.Children.Add(new TextBlock { Classes = { "label" }, Text = L.T("Outputs: on while…"), Margin = new Avalonia.Thickness(0, 6, 0, 0) });
        foreach (var (name, signal) in new[] { ("DTR (4)", g.Dtr), ("RTS (7)", g.Rts) })
        {
            var box = new ComboBox { ItemsSource = GpioSignals.Select(SignalName).ToList(), SelectedIndex = Array.IndexOf(GpioSignals, signal), MinWidth = 300 };
            _gpioOutputs.Add(box);
            GpioPanel.Children.Add(Row(name, box));
        }

        var test = new Button { Content = L.T("Test the inputs") };
        _gpioTest = new TextBlock { Classes = { "note" }, VerticalAlignment = VerticalAlignment.Center };
        test.Click += async (_, _) => await TestGpio();
        var testRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        testRow.Children.Add(test);
        testRow.Children.Add(_gpioTest);
        GpioPanel.Children.Add(testRow);
        GpioPanel.Children.Add(new TextBlock
        {
            Classes = { "note" },
            Text = L.T("Fader start: wire the fader's contact to CTS and choose Play on close; when it opens again (fader down), Next or nothing. A short press counts once (a contact that bounces is ignored). Next and Stop aren't done while a commercial is on air, as on screen. A USB serial adapter works; the port must not be used by anything else (e.g. RDS)."),
        });
        BuildNetworkGpio(_gpioEdit.Network);
        BuildMidiGpio(_gpioEdit.Midi);
        if (OperatingSystem.IsWindows()) BuildAirliteGpio(_gpioEdit.Airlite);
    }

    void BuildAirliteGpio(AirliteSettings settings)
    {
        GpioPanel.Children.Add(Heading("D&R AIRLITE"));
        var enabled = new CheckBox { Content = L.T("Use D&R Airlite Control"), IsChecked = settings.Enabled };
        enabled.IsCheckedChanged += (_, _) => settings.Enabled = enabled.IsChecked == true;
        GpioPanel.Children.Add(enabled);
        var sdk = Text(settings.SdkPath, "airlite.dll", value => settings.SdkPath = value, 310);
        var browse = new Button { Content = L.T("Browse…") };
        browse.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.T("Choose the D&R SDK airlite.dll."),
                FileTypeFilter = [new FilePickerFileType("airlite.dll") { Patterns = ["airlite.dll"] }],
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) sdk.Text = path;
        };
        GpioPanel.Children.Add(Line(Label(L.T("D&R SDK")), sdk, browse));
        GpioPanel.Children.Add(Line(
            Line(Label(L.T("Host")), Text(settings.Host, "127.0.0.1", value => settings.Host = value)),
            Line(Label(L.T("Receive port")), Number(1, 65535, settings.ReceivePort, value => settings.ReceivePort = value, 150)),
            Line(Label(L.T("Send port")), Number(1, 65535, settings.SendPort, value => settings.SendPort = value, 150))));
        GpioPanel.Children.Add(Heading(L.T("Airlite inputs")));
        static string InputName(AirliteInputKind kind) => kind switch
        {
            AirliteInputKind.Button => L.T("Control button"),
            AirliteInputKind.ChannelOn => L.T("Channel ON"),
            AirliteInputKind.Fader => L.T("Fader"),
            AirliteInputKind.ChannelStart => L.T("Channel start"),
            AirliteInputKind.Cue => L.T("Channel CUE"),
            _ => L.T("Mic on"),
        };
        GpioPanel.Children.Add(Rows(settings.Inputs, input =>
        {
            var kind = Choice(Enum.GetValues<AirliteInputKind>(), InputName, input.Kind, value => input.Kind = value);
            var number = Number(1, 16, input.Number, value => input.Number = value, 115);
            var on = Choice(GpioActions, ActionName, input.On, value => input.On = value, 150);
            var off = Choice(GpioActions, ActionName, input.Off, value => input.Off = value, 150);
            var pfl = Choice(DeckChoices, deck => deck == 0 ? L.T("Nothing") : DeckName(deck),
                input.PreviewDeck, value => input.PreviewDeck = value, 110);
            var onField = GpioField(L.T("On"), on);
            var offField = GpioField(L.T("Off"), off);
            var target = TargetDeckField(input.TargetDeck, value => input.TargetDeck = value);
            var cart = GpioField(L.T("Cart"), Number(1, AppSettings.MaxCartCount, input.Cart, value => input.Cart = value, 115));
            var preview = GpioField(L.T("PFL deck (CUE only)"), pfl);
            void ShowApplicableFields()
            {
                int max = input.Kind == AirliteInputKind.Button ? 16 : input.Kind == AirliteInputKind.MicOn ? 1 : 8;
                number.Maximum = max;
                number.Value = Math.Clamp(input.Number, 1, max);
                preview.IsVisible = input.Kind == AirliteInputKind.Cue;
                bool actions = !preview.IsVisible || input.PreviewDeck == 0;
                onField.IsVisible = offField.IsVisible = actions;
                target.IsVisible = actions && (GpioTrigger.DeckAction(input.On) != null || GpioTrigger.DeckAction(input.Off) != null);
                cart.IsVisible = actions && (input.On == GpioAction.Cart || input.Off == GpioAction.Cart);
            }
            kind.SelectionChanged += (_, _) => ShowApplicableFields();
            on.SelectionChanged += (_, _) => ShowApplicableFields();
            off.SelectionChanged += (_, _) => ShowApplicableFields();
            pfl.SelectionChanged += (_, _) => ShowApplicableFields();
            ShowApplicableFields();
            return [GpioField(L.T("Kind"), kind), GpioField(L.T("Number"), number), onField, offField, target, cart, preview];
        }, () => new AirliteInput(), L.T("+ Add an input"), pinRemove: true));

        GpioPanel.Children.Add(Heading(L.T("Airlite button lights")));
        static string ColorName(AirliteLightColor color) => color switch
        {
            AirliteLightColor.Red => L.T("Red"),
            AirliteLightColor.Green => L.T("Green"),
            _ => L.T("Off"),
        };
        var colors = Enum.GetValues<AirliteLightColor>();
        GpioPanel.Children.Add(Rows(settings.Lights, light =>
        {
            var cart = Number(0, AppSettings.MaxCartCount, light.Cart, value => light.Cart = value, 115);
            var signal = Choice(GpioSignals[1..], SignalName, light.Signal, value => light.Signal = value, 230);
            var loaded = Line(Label(L.T("Loaded color")), Choice(colors, ColorName, light.LoadedColor, value => light.LoadedColor = value, 100));
            var playing = Line(Label(L.T("Playing color")), Choice(colors, ColorName, light.PlayingColor, value => light.PlayingColor = value, 100));
            void ShowSource()
            {
                signal.IsVisible = light.Cart == 0;
                loaded.IsVisible = playing.IsVisible = light.Cart > 0;
            }
            cart.ValueChanged += (_, _) => ShowSource();
            ShowSource();
            return [
                Line(Label(L.T("Control button")), Number(1, 16, light.Button, value => light.Button = value, 115)),
                Line(Label(L.T("Cart (0 = use signal)")), cart), signal, loaded, playing,
            ];
        }, () => new AirliteLight(), L.T("+ Add a light")));

        GpioPanel.Children.Add(new TextBlock
        {
            Classes = { "note" },
            Text = L.T("Run Airlite Control with USB running. Buttons 1–8 are bank A and 9–16 are bank B. Console channels are 1–8; use 1 for Mic on. Assign a PFL deck to a Channel CUE row to preview its upcoming track on the separate Preview output."),
        });
        GpioPanel.Children.Add(new TextBlock
        {
            Classes = { "note" },
            Text = L.T("For deck transport, use one Channel start mapping per USB module. Choose the matching target deck, and set actions for module start and stop. Map Channel CUE separately for PFL."),
        });
    }

    static TextBlock Heading(string text) => new() { Classes = { "label" }, Text = text, FontWeight = FontWeight.SemiBold, Margin = new Avalonia.Thickness(0, 14, 0, 0) };

    static ComboBox Choice<T>(T[] values, Func<T, string> name, T value, Action<T> set, double width = 170)
    {
        var box = new ComboBox { ItemsSource = values.Select(name).ToList(), SelectedIndex = Math.Max(0, Array.IndexOf(values, value)), MinWidth = width };
        box.SelectionChanged += (_, _) => set(values[Math.Max(0, box.SelectedIndex)]);
        return box;
    }

    static NumericUpDown Number(int min, int max, int value, Action<int> set, double width = 100)
    {
        var box = new NumericUpDown { Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), FormatString = "0", Width = width };
        box.ValueChanged += (_, _) => set((int)(box.Value ?? min));
        return box;
    }

    static TextBox Text(string value, string placeholder, Action<string> set, double width = 180)
    {
        var box = new TextBox { Text = value, PlaceholderText = placeholder, Width = width };
        box.TextChanged += (_, _) => set(box.Text ?? "");
        return box;
    }

    static WrapPanel Line(params Control[] controls)
    {
        var line = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        foreach (var c in controls)
        {
            if (c is TextBlock t) t.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(c);
        }
        return line;
    }

    static TextBlock Label(string text) => new() { Text = text };

    /// <summary>A list of rows, each with ✕, and "+ Add".</summary>
    static StackPanel Rows<T>(List<T> items, Func<T, Control[]> row, Func<T> add, string addText, bool pinRemove = false)
    {
        var panel = new StackPanel { Spacing = pinRemove ? 12 : 6 };
        void Show()
        {
            panel.Children.Clear();
            foreach (var item in items.ToList())
            {
                var remove = new Button { Content = "✕", Padding = new Avalonia.Thickness(8, 2) };
                remove.Click += (_, _) => { items.Remove(item); Show(); };
                var fields = row(item);
                if (!pinRemove)
                {
                    panel.Children.Add(Line([.. fields, remove]));
                    continue;
                }
                var layout = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
                remove.VerticalAlignment = VerticalAlignment.Bottom;
                AutomationProperties.SetName(remove, L.T("Remove mapping"));
                Grid.SetColumn(remove, 1);
                layout.Children.Add(Line(fields));
                layout.Children.Add(remove);
                panel.Children.Add(layout);
            }
            var plus = new Button { Content = addText, HorizontalAlignment = HorizontalAlignment.Left };
            plus.Click += (_, _) => { items.Add(add()); Show(); };
            panel.Children.Add(plus);
        }
        Show();
        panel.Tag = (Action)Show;
        return panel;
    }

    // ───────────────────────── Network ─────────────────────────

    void BuildNetworkGpio(NetGpioSettings n)
    {
        GpioPanel.Children.Add(Heading(L.T("NETWORK")));
        var on = new CheckBox { Content = L.T("Network GPIO: texts that arrive (TCP or UDP) start the playout, and texts go out when what is on air changes"), IsChecked = n.Enabled };
        on.IsCheckedChanged += (_, _) => n.Enabled = on.IsChecked == true;
        GpioPanel.Children.Add(on);
        GpioPanel.Children.Add(Line(Label(L.T("Port (TCP and UDP)")), Number(1, 65535, n.Port, v => n.Port = v, 130),
            Label(L.T("Only from")), Text(n.AllowFrom, L.T("192.168.1.20, … (empty: any)"), v => n.AllowFrom = v, 240)));
        GpioPanel.Children.Add(Line(Label(L.T("Outputs also by UDP to")), Text(n.SendTo, "192.168.1.30:9101", v => n.SendTo = v, 200)));

        GpioPanel.Children.Add(new TextBlock { Classes = { "label" }, Text = L.T("When this text arrives…") });
        var inputs = Rows(n.Inputs, i => [
            Text(i.Text, "FADER1_ON", v => i.Text = v),
            Choice(GpioActions, ActionName, i.Action, v => i.Action = v),
            Label(L.T("cart")), Number(1, AppSettings.MaxCartCount, i.Cart, v => i.Cart = v),
        ], () => new NetGpioInput { Action = GpioAction.Play }, L.T("+ Add a text"));
        GpioPanel.Children.Add(inputs);

        GpioPanel.Children.Add(new TextBlock { Classes = { "label" }, Text = L.T("Send when it starts / when it ends") });
        GpioPanel.Children.Add(Rows(n.Outputs, o => [
            Choice(GpioSignals[1..], SignalName, o.Signal, v => o.Signal = v, 230),
            Text(o.OnText, "ONAIR_ON", v => o.OnText = v, 150),
            Text(o.OffText, "ONAIR_OFF", v => o.OffText = v, 150),
        ], () => new NetGpioOutput { Signal = GpioSignal.OnAir }, L.T("+ Add an output")));

        // Listen: what arrives on the port, to add it without typing it.
        var heard = new TextBlock { Classes = { "note" }, VerticalAlignment = VerticalAlignment.Center };
        var listen = new ToggleButton { Content = L.T("Listen") };
        var addIt = new Button { Content = L.T("Add the last received"), IsEnabled = false };
        string? last = null;
        NetGpio? listener = null;
        listen.IsCheckedChanged += (_, _) =>
        {
            listener?.Dispose();
            listener = null;
            if (listen.IsChecked != true) { GpioTestRequested?.Invoke(false); heard.Text = ""; return; }
            GpioTestRequested?.Invoke(true);
            try
            {
                listener = new NetGpio(new NetGpioSettings { Port = n.Port, AllowFrom = n.AllowFrom });
                heard.Text = L.F("Listening on port {0}…", n.Port);
                listener.Received += (text, from) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    last = text;
                    heard.Text = L.F("Received \"{0}\" from {1}", text, from);
                    addIt.IsEnabled = true;
                });
            }
            catch (Exception ex)
            {
                heard.Text = L.F("The port can't be used: {0}", ex.Message);
                GpioTestRequested?.Invoke(false);
            }
        };
        addIt.Click += (_, _) =>
        {
            if (last == null) return;
            n.Inputs.Add(new NetGpioInput { Text = last, Action = GpioAction.Play });
            (inputs.Tag as Action)?.Invoke();
        };
        Closed += (_, _) => listener?.Dispose();
        GpioPanel.Children.Add(Line(listen, addIt, heard));
        GpioPanel.Children.Add(new TextBlock
        {
            Classes = { "note" },
            Text = L.T("A GPIO-to-network box or a desk sends a text (a line by TCP, or a UDP message) for each contact: set what each does. Outputs go to every TCP connection and, if set, by UDP. Anyone who can reach the port can press Play: fill in Only from, and keep it to the station's network."),
        });
    }

    // ───────────────────────── MIDI ─────────────────────────

    static string KindName(MidiKind k) => k == MidiKind.Control ? L.T("Controller (CC)") : L.T("Note");

    static readonly int[] DeckChoices = [0, 1, 2, 3];
    static string DeckName(int deck) => deck == 0 ? L.T("Main transport") : L.F("Deck {0}", (char)('A' + deck - 1));

    static Control TargetDeckField(int deck, Action<int> set) =>
        GpioField(L.T("Target deck"), Choice(DeckChoices, DeckName, deck, set, 146));

    static Control GpioField(string label, Control control)
    {
        AutomationProperties.SetName(control, label);
        return new StackPanel
        {
            Spacing = 3,
            Children = { new TextBlock { Text = label, Classes = { "label" } }, control },
        };
    }

    void BuildMidiGpio(MidiGpioSettings m)
    {
        GpioPanel.Children.Add(Heading("MIDI"));
        if (!MidiPorts.Supported)
        {
            GpioPanel.Children.Add(new TextBlock { Classes = { "note" }, Text = L.T("MIDI isn't available on this system yet (Linux and Windows only).") });
            return;
        }
        var on = new CheckBox { Content = L.T("MIDI GPIO: a desk or controller's notes and faders start the playout, and its lights show what is on air"), IsChecked = m.Enabled };
        on.IsCheckedChanged += (_, _) => m.Enabled = on.IsChecked == true;
        GpioPanel.Children.Add(on);
        string none = L.T("(none)");
        void SetPorts(ComboBox box, IReadOnlyList<string> ports, string value)
        {
            var list = ports.Prepend(none).ToList();
            if (value.Length > 0 && !list.Contains(value)) list.Add(value);
            box.ItemsSource = list;
            box.SelectedItem = value.Length > 0 ? value : none;
        }
        ComboBox Port(string value, Action<string> set)
        {
            var box = new ComboBox { MinWidth = 260, IsEnabled = false };
            SetPorts(box, [], value);
            box.SelectionChanged += (_, _) =>
            {
                if (box.IsEnabled) set(box.SelectedItem as string is { } v && v != none ? v : "");
            };
            return box;
        }
        var inputPort = Port(m.Input, v => m.Input = v);
        var outputPort = Port(m.Output, v => m.Output = v);
        GpioPanel.Children.Add(Line(GpioField(L.T("Input"), inputPort), GpioField(L.T("Output (lights)"), outputPort)));
        if (_scope == SettingsScope.Computer) Opened += async (_, _) =>
        {
            var (ins, outs) = await Task.Run(() =>
            {
                try { return (MidiPorts.Inputs(), MidiPorts.Outputs()); }
                catch { return (Array.Empty<string>(), Array.Empty<string>()); }
            });
            if (!IsVisible) return;
            SetPorts(inputPort, ins, m.Input);
            SetPorts(outputPort, outs, m.Output);
            inputPort.IsEnabled = outputPort.IsEnabled = true;
        };

        GpioPanel.Children.Add(new TextBlock { Classes = { "label" }, Text = L.T("Notes and controllers") });
        var kinds = Enum.GetValues<MidiKind>();
        var inputs = Rows(m.Inputs, i =>
        {
            var kind = Choice(kinds, KindName, i.Kind, v => i.Kind = v, 140);
            var press = Choice(GpioActions, ActionName, i.OnPress, v => i.OnPress = v, 150);
            var release = Choice(GpioActions, ActionName, i.OnRelease, v => i.OnRelease = v, 150);
            var trigger = GpioField(L.T("CC trigger value"), Number(-1, 127, i.ControlTriggerValue ?? -1,
                v => i.ControlTriggerValue = v < 0 ? null : v, 120));
            var cart = GpioField(L.T("Cart"), Number(1, AppSettings.MaxCartCount, i.Cart, v => i.Cart = v, 115));
            var target = TargetDeckField(i.TargetDeck, value => i.TargetDeck = value);
            void ShowApplicableFields()
            {
                trigger.IsVisible = i.Kind == MidiKind.Control;
                cart.IsVisible = i.OnPress == GpioAction.Cart || i.OnRelease == GpioAction.Cart;
                target.IsVisible = GpioTrigger.DeckAction(i.OnPress) != null || GpioTrigger.DeckAction(i.OnRelease) != null;
            }
            kind.SelectionChanged += (_, _) => ShowApplicableFields();
            press.SelectionChanged += (_, _) => ShowApplicableFields();
            release.SelectionChanged += (_, _) => ShowApplicableFields();
            ShowApplicableFields();
            return [
                GpioField(L.T("Channel (0 = any)"), Number(0, 16, i.Channel, v => i.Channel = v, 115)),
                GpioField(L.T("Kind"), kind), GpioField(L.T("Number"), Number(0, 127, i.Number, v => i.Number = v, 120)),
                trigger, GpioField(L.T("On press"), press), GpioField(L.T("On release"), release), target, cart,
            ];
        }, () => new MidiGpioInput { Kind = MidiKind.Note, OnPress = GpioAction.Play }, L.T("+ Add a note or controller"), pinRemove: true);
        GpioPanel.Children.Add(inputs);

        GpioPanel.Children.Add(new TextBlock { Classes = { "label" }, Text = L.T("Lights: sent on (127) when it starts, off when it ends") });
        GpioPanel.Children.Add(Rows(m.Outputs, o => [
            GpioField(L.T("Signal"), Choice(GpioSignals[1..], SignalName, o.Signal, v => o.Signal = v, 230)),
            GpioField(L.T("Channel"), Number(1, 16, o.Channel, v => o.Channel = v, 115)),
            GpioField(L.T("Kind"), Choice(kinds, KindName, o.Kind, v => o.Kind = v, 140)),
            GpioField(L.T("Number"), Number(0, 127, o.Number, v => o.Number = v, 120)),
        ], () => new MidiGpioOutput { Signal = GpioSignal.OnAir }, L.T("+ Add a light"), pinRemove: true));

        var heard = new TextBlock { Classes = { "note" }, VerticalAlignment = VerticalAlignment.Center };
        var listen = new ToggleButton { Content = L.T("Listen") };
        var addIt = new Button { Content = L.T("Add the last received"), IsEnabled = false };
        (MidiKind Kind, int Channel, int Number)? last = null;
        MidiGpio? listener = null;
        listen.IsCheckedChanged += (_, _) =>
        {
            listener?.Dispose();
            listener = null;
            if (listen.IsChecked != true) { GpioTestRequested?.Invoke(false); heard.Text = ""; return; }
            if (m.Input.Length == 0) { heard.Text = L.T("Choose the input first."); listen.IsChecked = false; return; }
            GpioTestRequested?.Invoke(true);
            try
            {
                listener = new MidiGpio(new MidiGpioSettings { Input = m.Input });
                heard.Text = L.T("Listening: press a button or move a fader…");
                listener.Received += (kind, channel, number, value) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    last = (kind, channel, number);
                    heard.Text = L.F("{0} {1} · channel {2} · value {3}", KindName(kind), number, channel, value);
                    addIt.IsEnabled = true;
                });
            }
            catch (Exception ex)
            {
                heard.Text = L.F("The MIDI input can't be opened: {0}", ex.Message);
                GpioTestRequested?.Invoke(false);
            }
        };
        addIt.Click += (_, _) =>
        {
            if (last is not { } l) return;
            m.Inputs.Add(new MidiGpioInput { Kind = l.Kind, Channel = l.Channel, Number = l.Number, OnPress = GpioAction.Play });
            (inputs.Tag as Action)?.Invoke();
        };
        Closed += (_, _) => listener?.Dispose();
        GpioPanel.Children.Add(Line(listen, addIt, heard));
        GpioPanel.Children.Add(new TextBlock
        {
            Classes = { "note" },
            Text = L.T("Listen, then press a button or move a fader. Add the last received puts it in the list, set to Play. A CC trigger value of −1 uses the fader's halfway point. For a CC button, enter its exact value to trigger the press action on every matching message. The release action applies to notes and faders."),
        });
    }

    static List<string> SafePorts()
    {
        try { return SerialPort.GetPortNames().Order().ToList(); }
        catch { return new(); }
    }

    static Control Row(string label, Control control)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(new TextBlock { Text = label, Width = 120, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(control);
        return row;
    }

    GpioSettings GpioFromUi()
    {
        GpioInput Input(int i) => new()
        {
            OnClose = GpioActions[Math.Max(0, _gpioInputs[i].OnClose.SelectedIndex)],
            OnOpen = GpioActions[Math.Max(0, _gpioInputs[i].OnOpen.SelectedIndex)],
            Cart = (int)(_gpioInputs[i].Cart.Value ?? 1),
        };
        return new GpioSettings
        {
            Enabled = _gpioBox?.IsChecked == true,
            Port = _gpioPortBox?.SelectedItem as string ?? "",
            Cts = Input(0), Dsr = Input(1), Dcd = Input(2),
            Dtr = GpioSignals[Math.Max(0, _gpioOutputs[0].SelectedIndex)],
            Rts = GpioSignals[Math.Max(0, _gpioOutputs[1].SelectedIndex)],
            Network = _gpioEdit.Network,
            Midi = _gpioEdit.Midi,
            Airlite = _gpioEdit.Airlite,
        };
    }

    /// <summary>Opens the port for five seconds and shows the inputs as they change (the playout's own use of it pauses meanwhile).</summary>
    async Task TestGpio()
    {
        if (_gpioTest == null) return;
        var settings = GpioFromUi();
        if (settings.Port.Length == 0) { _gpioTest.Text = L.T("Choose the serial port."); return; }
        GpioTestRequested?.Invoke(true);
        try
        {
            using var gpio = await Task.Run(() => new GpioService(new SerialPins(settings.Port), settings, poll: false));
            for (int i = 0; i < 50; i++)
            {
                gpio.Poll();
                var (cts, dsr, dcd) = gpio.Inputs;
                string State(bool on) => on ? L.T("closed") : L.T("open");
                _gpioTest.Text = L.F("CTS {0} · DSR {1} · DCD {2}", State(cts), State(dsr), State(dcd));
                await Task.Delay(100);
            }
        }
        catch (Exception ex)
        {
            _gpioTest.Text = L.F("The port can't be opened: {0}", ex.Message);
        }
        finally
        {
            GpioTestRequested?.Invoke(false);
        }
    }

    /// <summary>The test wants the port (true) or is done with it (false): the playout lets go of it meanwhile.</summary>
    public event Action<bool>? GpioTestRequested;
}
