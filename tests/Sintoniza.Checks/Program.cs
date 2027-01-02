// Sintoniza's checks before a release (scripts/check.sh): the on-air engine, the on-air program and Aertonn Production,
// headless and with no sound (the "no sound" device), on a library and audio files of their own. Each check says what
// it looks at; the program ends with 1 if any failed. Run it with its own settings folder (XDG_CONFIG_HOME): it writes
// settings there.
using Avalonia;
using Avalonia.Controls;
using ToggleButton = Avalonia.Controls.Primitives.ToggleButton;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Playout.App;
using Playout.Engine;
using Playout.Library;

if (args is ["--vocal-regressions", var recordings])
    return VocalRegressions.Run(recordings);

string work = args.FirstOrDefault(a => !a.StartsWith("--")) ?? Path.Combine(Path.GetTempPath(), "sintoniza-checks");
string media = Path.Combine(work, "media");
string[] songs = Audio.Make(media, 4);
int fails = 0, passes = 0;
void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "  ✓ " : "  ✗ ") + what);
    if (ok) passes++; else fails++;
}
bool Wait(Func<bool> until, double seconds)
{
    var end = DateTime.Now.AddSeconds(seconds);
    while (!until() && DateTime.Now < end) Thread.Sleep(50);
    return until();
}

AppBuilder.Configure<App>()
    .UseSkia()
    .WithInterFont()
    .With(new Avalonia.Media.FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();
void Pump(int n = 10) { for (int i = 0; i < n; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(40); } }
bool WaitUi(Func<bool> until, double seconds)
{
    var end = DateTime.Now.AddSeconds(seconds);
    while (!until() && DateTime.Now < end) Pump(2);
    return until();
}

{
    var colors = new PlaylistColors
    {
        Music = "#202224",
        ByType = { [TrackKind.News] = "#18213A" },
        OnAirByType = { [TrackKind.News] = "#211619" },
    };
    using var exported = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(AppearanceTheme.Export(colors)));
    var imported = AppearanceTheme.ImportAsync(exported).GetAwaiter().GetResult();
    Check(imported.Music == colors.Music && imported.ByType.GetValueOrDefault(TrackKind.News) == "#18213A"
        && imported.OnAirByType.GetValueOrDefault(TrackKind.News) == "#211619"
        && !imported.ByType.ContainsKey(TrackKind.Music), "theme files preserve shared colors, per-type colors and inherited defaults");

    foreach (string invalid in new[] { """{"version":2,"playlistColors":{}}""", """{"version":1,"playlistColors":{"music":"bad hex"}}""" })
    {
        using var file = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(invalid));
        bool rejected = false;
        try { AppearanceTheme.ImportAsync(file).GetAwaiter().GetResult(); }
        catch (System.Text.Json.JsonException) { rejected = true; }
        Check(rejected, "theme import rejects unsupported versions and invalid colors");
    }
}

{
    var time = new TextBlock { Text = "-11:11", FontSize = 30, Classes = { "digits" } };
    var window = new Window { Content = time };
    window.Show();
    Pump(4);
    double width = time.DesiredSize.Width;
    time.Text = "-88:88";
    Pump(4);
    Check(width > 0 && Math.Abs(time.DesiredSize.Width - width) < 0.1, "changing time digits keeps the counter width steady");
    window.Close();
}

{
    var picker = new Playout.App.Controls.CategoryPicker { Width = 170 };
    var window = new Window { Width = 640, Height = 440, Content = picker };
    var options = new[] { "All" }.Concat(Enumerable.Range(1, 150).Select(i => $"Category {i}"))
        .Concat(["Music › 80s › Pop", "Music › 90s › Pop"])
        .Append("International › Canção and the longest category name in this library").ToArray();
    picker.SetItems(options, options[0]);
    window.Show();
    Pump(4);
    var toggle = picker.FindControl<ToggleButton>("PickerButton")!;
    toggle.IsChecked = true;
    toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    var popup = picker.FindControl<Avalonia.Controls.Primitives.Popup>("OptionsPopup")!;
    var panel = picker.FindControl<Border>("OptionsPanel")!;
    var search = picker.FindControl<TextBox>("CategorySearch")!;
    Pump(4);
    double width = panel.Width;
    double renderedWidth = panel.Bounds.Width;
    picker.DropList.ScrollIntoView(options.Length - 1);
    Pump(4);
    Check(popup.IsOpen && picker.DropList.ItemCount == options.Length && width > 320 && renderedWidth > 320 &&
        panel.Width == width && panel.Bounds.Width == renderedWidth,
        "the category popup measures the longest label before scrolling and keeps its width");
    search.Text = "Pop";
    Check(WaitUi(() => picker.DropList.ItemCount == 2, 2) &&
        picker.DropList.Items.OfType<string>().SequenceEqual(["Music › 80s › Pop", "Music › 90s › Pop"]),
        "same-named categories are identified by their parent paths in search results");
    search.Text = "90s > Pop";
    Check(WaitUi(() => picker.DropList.Items.OfType<string>().SequenceEqual(["Music › 90s › Pop"]), 2),
        "category search accepts parent and leaf names together");
    search.Text = "CANCAO";
    Check(WaitUi(() => picker.DropList.Items.OfType<string>().SequenceEqual([options[^1]]), 2) && panel.Width == width,
        "category search ignores case and accents and keeps the full-list width");
    search.Text = "80s Pop";
    search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
    Check(!popup.IsOpen && Equals(picker.SelectedItem, "Music › 80s › Pop"),
        "Enter uses the latest query even before the list refreshes");
    window.Close();
}
{
    var path = Path.Combine(work, "reopen-size.json");
    var window = new Window { Width = 720, Height = 480 };
    WindowPlacement.Remember(window, path);
    window.Show();
    window.Width = 810;
    window.Height = 520;
    Pump(5);
    window.WindowState = WindowState.Maximized;
    Pump(5);
    window.Close();

    var reopened = new Window();
    WindowPlacement.Remember(reopened, path);
    bool normalSizeSaved = reopened.Width == 810 && reopened.Height == 520;
    reopened.Show();
    Pump(4);
    Check(reopened.WindowState == WindowState.Maximized && normalSizeSaved,
        "reopening restores the maximized state and preserves the previous normal window size");
    reopened.Close();
}

{
    var view = new Playout.App.Controls.WaveformView { Height = 72 };
    float[] first = Enumerable.Repeat(0.7f, 600).ToArray();
    float[] second = Enumerable.Repeat(0.3f, 600).ToArray();
    var next = new Waveform(second, second, 50);
    view.Measure(new Size(480, 72));
    view.Arrange(new Rect(0, 0, 480, 72));
    view.SetTrack(new Waveform(first, first, 50), 12);
    view.SetMarkers(new Playout.App.Controls.CueMarkers(0, null, null, 4.2, 12, true));
    view.UpdatePosition(4, playing: false, trackChanged: true);
    var preview = new Playout.App.Controls.WaveformView.UpcomingWave(next,
        new Playout.App.Controls.CueMarkers(1, 2, 9, 10, 11, true), 4.2);
    using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(480, 72));
    using var pixels = new Avalonia.Media.Imaging.WriteableBitmap(bitmap.PixelSize, bitmap.Dpi,
        Avalonia.Platform.PixelFormat.Rgba8888, Avalonia.Platform.AlphaFormat.Premul);
    int ReadMixPixel()
    {
        using (var context = bitmap.CreateDrawingContext()) view.Render(context);
        using var buffer = pixels.Lock();
        bitmap.CopyPixels(buffer);
        return System.Runtime.InteropServices.Marshal.ReadInt32(buffer.Address, 54 * buffer.RowBytes + 128 * 4);
    }
    int mixWithoutPreview = ReadMixPixel();
    view.Upcoming = preview;
    Check(mixWithoutPreview == unchecked((int)0xff24a5f5) && ReadMixPixel() == mixWithoutPreview,
        "the on-air Mix line keeps its full colour above the muted upcoming track");
    view.UpdatePosition(4, playing: true, trackChanged: true);
    var aligned = view.HandoffPosition(preview);
    view.KeepPrevious(preview);
    view.SetTrack(next, 12);
    view.Upcoming = null;
    view.UpdatePosition(1, playing: true, trackChanged: true, continuousPosition: aligned);
    using (var context = bitmap.CreateDrawingContext()) view.Render(context);
    Check(!new ScreenSettings().BlendWaveforms && aligned is > 0.75 and < 0.95 && view.HasPreviousWave,
        "waveform blending reuses the visible position at the cue and retains the previous file");
    view.UpdatePosition(12, playing: true);
    Check(!view.HasPreviousWave, "the previous waveform is released after it scrolls past the edge");

    view.Mode = Playout.App.Controls.WaveformMode.Overview;
    view.SetTrack(new Waveform(Enumerable.Repeat(1f, 600).ToArray(),
        Enumerable.Repeat(0.2f, 300).Concat(Enumerable.Repeat(0.75f, 300)).ToArray(), 50), 12);
    view.SetMarkers(null);
    view.UpdatePosition(0, playing: false, trackChanged: true);
    using (var context = bitmap.CreateDrawingContext()) view.Render(context);
    using var rendered = pixels.Lock();
    bitmap.CopyPixels(rendered);
    int Pixel(int x, int y) => System.Runtime.InteropServices.Marshal.ReadInt32(rendered.Address, y * rendered.RowBytes + x * 4);
    Check(Pixel(60, 2) == Pixel(300, 2) && Pixel(60, 2) != Pixel(60, 20) && Pixel(60, 20) != Pixel(300, 20),
        "overview leaves headroom and shows changes in average energy even when every peak is full-scale");
}

// ───────────────────────── The on-air engine ─────────────────────────

Console.WriteLine("The on-air engine");
PlayoutEngine NewEngine() => new(AudioRouting.Default, new CueStore(Path.Combine(work, $"cues-{Guid.NewGuid():N}.json")), 0);

{
    const int rate = 44100;
    float[] input = [2, -1, 0.25f, -0.125f];
    var untouched = input.ToArray();
    new ProgramProcessor(new() { AutomaticGain = true, Compressor = true, Equalizer = true, BassDb = 9 }, rate).Process(untouched);
    Check(untouched.SequenceEqual(input), "the Program processing master defaults to bypass");
    var limited = input.ToArray();
    new ProgramProcessor(new() { Enabled = true }, rate).Process(limited);
    Check(limited.Select(Math.Abs).Max() <= 0.89126f && Math.Abs(limited[0] + 2 * limited[1]) < 0.00001f,
        "the peak limiter caps both sides with linked stereo gain");
    var quiet = Enumerable.Repeat(0.06f, rate * 2 * 6).ToArray();
    new ProgramProcessor(new() { Enabled = true, AutomaticGain = true, Limiter = false }, rate).Process(quiet);
    Check(quiet[^1] > 0.09f && quiet[^1] < 0.14f, "AGC raises a quiet sustained level with other stages disabled");
    var loud = Enumerable.Repeat(0.8f, rate * 2).ToArray();
    new ProgramProcessor(new() { Enabled = true, Compressor = true, CompressorPreset = DynamicsPreset.Hard, Limiter = false }, rate).Process(loud);
    Check(loud[^1] > 0.12f && loud[^1] < 0.16f, "the compressor works independently of AGC and the limiter");
    var loudProgram = new ProgramProcessingSettings { Enabled = true, Compressor = true, CompressorPreset = DynamicsPreset.Soft, BassDb = -3 };
    var restored = new AppSettings();
    StationSettings.From(new AppSettings { ProgramProcessing = loudProgram }).ApplyTo(restored);
    Check(restored.ProgramProcessing == loudProgram, "Program processing settings are shared with the station");

    string pluginFolder = Directory.CreateDirectory(Path.Combine(work, "program-plugins")).FullName;
    foreach (string file in new[] { "01-EQ.dll", "02-Comp.DLL", "bass_vst.dll", "notes.txt" })
        File.WriteAllText(Path.Combine(pluginFolder, file), "");
    Check(ProgramPlugins.Available(pluginFolder).SequenceEqual(["01-EQ.dll", "02-Comp.DLL"]),
        "Program DSP discovery lists local effects in order and excludes the host DLL");
}

{
    var edges = new AirliteEdges();
    var inputs = new List<AirliteInput>
    {
        new() { Kind = AirliteInputKind.Button, Number = 9, On = GpioAction.Cart, Cart = 5 },
        new() { Kind = AirliteInputKind.ChannelStart, Number = 4, On = GpioAction.Play, Off = GpioAction.Stop, TargetDeck = 1 },
        new() { Kind = AirliteInputKind.Cue, Number = 5, PreviewDeck = 2 },
    };
    bool seeded = !edges.Update(AirliteInputKind.ChannelStart, false, 8, inputs).Any();
    bool released = edges.Update(AirliteInputKind.ChannelStart, true, 0, inputs).SequenceEqual([(new GpioTrigger(GpioAction.Stop, 1, 1), 0, false)]);
    bool started = edges.Update(AirliteInputKind.ChannelStart, true, 8, inputs).SequenceEqual([(new GpioTrigger(GpioAction.Play, 1, 1), 0, true)]);
    bool unchanged = !edges.Update(AirliteInputKind.ChannelStart, true, 8, inputs).Any();
    Check(seeded && released && started && unchanged, "Airlite baselines do not start playback and channel edges carry the target deck once");
    edges.Update(AirliteInputKind.Button, false, 0, inputs).ToList();
    edges.Update(AirliteInputKind.Cue, false, 0, inputs).ToList();
    Check(edges.Update(AirliteInputKind.Button, true, 1 << 8, inputs).SequenceEqual([(new GpioTrigger(GpioAction.Cart, 5), 0, true)]) &&
        edges.Update(AirliteInputKind.Cue, true, 1 << 4, inputs).SequenceEqual([(default(GpioTrigger), 2, true)]) &&
        edges.Update(AirliteInputKind.Cue, true, 0, inputs).SequenceEqual([(default(GpioTrigger), 2, false)]),
        "Airlite maps the first B-bank cart and both edges of an assigned PFL switch");
    inputs.Add(new() { Kind = AirliteInputKind.ChannelStart, Number = 5, On = GpioAction.Play, Off = GpioAction.Stop, TargetDeck = 2 });
    inputs.Add(new() { Kind = AirliteInputKind.ChannelStart, Number = 6, On = GpioAction.Play, Off = GpioAction.Stop, TargetDeck = 3 });
    const int module4 = 1 << 3, module5 = 1 << 4, module6 = 1 << 5;
    Check(edges.Update(AirliteInputKind.ChannelStart, true, module4 | module6, inputs)
            .SequenceEqual([(new GpioTrigger(GpioAction.Play, 1, 3), 0, true)]) &&
        edges.Update(AirliteInputKind.ChannelStart, true, module4 | module5 | module6, inputs)
            .SequenceEqual([(new GpioTrigger(GpioAction.Play, 1, 2), 0, true)]) &&
        edges.Update(AirliteInputKind.ChannelStart, true, module5 | module6, inputs)
            .SequenceEqual([(new GpioTrigger(GpioAction.Stop, 1, 1), 0, false)]),
        "Airlite modules route to independently configured deck targets even with several channels started");
    var oldLight = System.Text.Json.JsonSerializer.Deserialize<AirliteLight>("""{"Button":1,"Cart":1}""")!;
    Check(oldLight.ColorFor(AirliteCartState.Loaded) == AirliteLightColor.Green &&
        oldLight.ColorFor(AirliteCartState.Playing) == AirliteLightColor.Red &&
        oldLight.ColorFor(AirliteCartState.Empty) == AirliteLightColor.Off,
        "Airlite keeps the cart lamp colors of older mappings");
}

{
    var port = new TestMidiPort();
    using var gpio = new MidiGpio(new MidiGpioSettings
    {
        Inputs =
        [
            new() { Channel = 1, Kind = MidiKind.Control, Number = 17, ControlTriggerValue = 1, OnPress = GpioAction.Next },
            new() { Channel = 1, Kind = MidiKind.Control, Number = 7, OnPress = GpioAction.Play, OnRelease = GpioAction.Stop, TargetDeck = 2 },
        ],
        Outputs =
        [
            new() { Signal = GpioSignal.OnAir, Number = 60 },
            new() { Signal = GpioSignal.OnAir, Number = 61 },
        ],
    }, port, port);
    var actions = new List<GpioTrigger>();
    gpio.Fired += actions.Add;
    port.Receive(new(0xB0, 17, 1));
    port.Receive(new(0xB0, 17, 1));
    port.Receive(new(0xB0, 17, 0));
    port.Receive(new(0xB1, 17, 1));
    foreach (byte value in new byte[] { 0, 63, 64, 127, 63, 0 })
        port.Receive(new(0xB0, 7, value));
    Check(actions.SequenceEqual([new(GpioAction.Next, 1), new(GpioAction.Next, 1), new(GpioAction.Play, 1, 2), new(GpioAction.Stop, 1, 2)]),
        "MIDI keeps main transport for old bindings and sends the selected deck on both fader edges");

    gpio.Show(new GpioState(true, false, false, false));
    gpio.Show(new GpioState(true, false, false, false));
    gpio.Show(new GpioState(false, false, false, false));
    Check(port.Sent.SequenceEqual([new(0x90, 60, 127), new(0x90, 61, 127), new(0x80, 60, 0), new(0x80, 61, 0)]),
        "all MIDI outputs subscribed to the same signal show each state change");
}
string? OnAir(PlayoutEngine e) => e.GetStatus().Current?.Path;
{
    var file = Audio.SilentEdges(Path.Combine(work, "incoming-auto-cue.wav"), seconds: 26);
    var store = new CueStore(Path.Combine(work, "incoming-cues.json"));
    store.Set(file, new CuePoints(CueIn: 2, Auto: true, FileSize: new FileInfo(file).Length));
    using var engine = new PlayoutEngine(AudioRouting.Default, store, 0);
    engine.Mode = AutomationMode.Auto;
    engine.ConfigureAutoCue(true);
    engine.SetCues(songs[0], new CuePoints(Mix: 1, CueOut: 3));
    engine.AddFiles([songs[0], file]);
    engine.Play();
    Check(Wait(() => engine.GetStatus() is { Current: { Path: var path, Cues: { CueIn: 2, Auto: true } }, Position: >= 1.95 }
        && path == file, 5), "an incoming preloaded WAV keeps its auto Cue In and starts there");
}
{
    using var engine = NewEngine();
    engine.Mode = AutomationMode.Auto;
    engine.CrossfadeSeconds = 0;
    engine.SetCues(songs[0], new CuePoints(CueOut: 1));
    engine.SetCues(songs[1], new CuePoints(CueIn: 99));
    bool invalidPlayed = false;
    string? failure = null;
    engine.OnAir += track => invalidPlayed |= track.Path == songs[1];
    engine.Log += line => { if (line.Contains("outside the file")) failure = line; };
    engine.AddFiles(songs.Take(2));
    engine.Play();
    Check(Wait(() => failure != null && engine.State == PlayerState.Stopped && OnAir(engine) == null, 5) && !invalidPlayed,
        "an invalid incoming Cue In is reported and an ended outgoing track clears without playing from zero");
}
{
    var outputA = new OutputRoute("Deck test A", 0);
    var outputB = new OutputRoute("Deck test B", 2);
    var outputC = new OutputRoute("Deck test C", 4);
    var settings = new AppSettings { DeckMode = true, DeckOutputRoutes = new(outputA, outputB, outputC) };
    var routing = settings.Routing;
    Check(routing.Decks == new DeckOutputs(outputA, outputB, outputC) && new AppSettings().Routing.Decks == null,
        "Deck mode is optional and has a separate route for each of the three decks");
    using var engine = new PlayoutEngine(routing, new CueStore(Path.Combine(work, "deck-cues.json")), forceDevice: 0);
    engine.CrossfadeSeconds = 0.75;
    engine.SetCues(songs[0], new CuePoints(CueIn: 0.3, Intro: 0.75, Mix: 1.5, CueOut: 3.75));
    PlaylistSnapshot? snapshot = null;
    engine.PlaylistChanged += state => Volatile.Write(ref snapshot, state);
    engine.AddItems([new(songs[0], Tag: "deck"), new(songs[1], Tag: "deck"),
        new(songs[2], Tag: "deck", Overlap: 1.5), new(songs[3], Tag: "deck"), new(songs[1])]);
    engine.Play();
    Check(Wait(() => engine.GetDeckStatus(0) is { IsCurrent: true, MixAt: 1.5, Track.Cues.Intro: 0.75 }, 3),
        "Deck A uses the first song's Intro and Mix cues");
    var first = engine.GetStatus();
    var graph = typeof(PlayoutEngine).GetField("_graph", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(engine)!;
    int program = (int)graph.GetType().GetProperty("Program")!.GetValue(graph)!;
    int primary() => (int)graph.GetType().GetProperty("PrimaryOutput")!.GetValue(graph)!;
    var busFor = graph.GetType().GetMethod("MusicBusFor")!;
    int busA = (int)busFor.Invoke(graph, [0])!;
    int clock = ManagedBass.Mix.BassMix.ChannelGetMixer(program);
    var sources = ManagedBass.Mix.BassMix.MixerGetChannels(busA)!;
    engine.ApplyRouting(AudioRouting.Default);
    bool soloContinues = Wait(() => primary() == DeckOutputs.Count, 3) && engine.GetStatus().PlaybackId == first.PlaybackId
        && ManagedBass.Mix.BassMix.ChannelGetMixer(program) == clock
        && ManagedBass.Mix.BassMix.MixerGetChannels(busA)!.SequenceEqual(sources);
    engine.ApplyRouting(routing);
    Check(soloContinues && Wait(() => primary() == 0, 3) && engine.GetStatus().PlaybackId == first.PlaybackId
        && ManagedBass.Mix.BassMix.ChannelGetMixer(program) == clock
        && ManagedBass.Mix.BassMix.MixerGetChannels(busA)!.SequenceEqual(sources),
        "live solo and Deck mode changes preserve the playing source and device mixer in both directions");
    engine.Play(first.Current?.Id, restartCurrent: false);
    engine.TogglePause();
    Check(Wait(() => engine.GetDeckStatus(0) is { IsCurrent: true, State: PlayerState.Paused } paused && paused.PlaybackId == first.PlaybackId, 3),
        "activating the on-air row with restart disabled keeps the same playback, including while paused");
    engine.TogglePause();
    Check(Wait(() => engine.GetDeckStatus(1) is { IsCurrent: true, MixAt: 2.5 } &&
        engine.GetDeckStatus(0) is { IsCurrent: false, MixAt: 1.5, Position: >= 1.3 }, 4),
        "the Mix cue starts Deck B while Deck A plays out, and Deck B uses the saved segue overlap");
    Check(Wait(() => engine.GetDeckStatus(2) is { IsCurrent: true, MixAt: 3.25 } &&
        engine.GetDeckStatus(1) is { IsCurrent: false, Position: >= 2.3 }, 5),
        "the saved overlap starts Deck C while Deck B plays out, then Deck C uses the normal crossfade setting");
    Check(Wait(() => engine.GetDeckStatus(0) is { IsCurrent: true, Track.Path: var path } && path == songs[3], 5),
        "the normal crossfade hands back to Deck A after Deck C");
    engine.Clear(keepPlayed: true);
    Check(Wait(() => Volatile.Read(ref snapshot) is { Items.Count: 4, Played.Count: 4, NextId: null }, 3),
        "clearing with history enabled keeps played rows and removes upcoming unlocked items");
    engine.Stop();
    engine.Clear();
    Check(Wait(() => Volatile.Read(ref snapshot) is { Items.Count: 0, Played.Count: 0 }, 3),
        "clearing with the default behavior removes the history from the playlist");

    engine.Mode = AutomationMode.Assisted;
    engine.AddFiles([songs[0], songs[1], songs[2]]);
    Check(Wait(() => Volatile.Read(ref snapshot)?.Items.Count == 3, 3), "playlist files are ready to load into decks");
    var beforeDrop = Volatile.Read(ref snapshot)!;
    Guid moved = beforeDrop.Items[2].Id;
    string loaded = Audio.SilentEdges(Path.Combine(work, "deck-drop.wav"));
    engine.QueueDeckRows(2, [moved]);
    engine.QueueDeckFiles(1, [loaded]);
    Check(Wait(() => Volatile.Read(ref snapshot) is { Items.Count: 4 } queued &&
        queued.Items[0] is { AssignedDeck: 2 } c && c.Id == moved && queued.Items[1] is { AssignedDeck: 1 } b && b.Path == loaded &&
        queued.Items[2].Id == beforeDrop.Items[0].Id && queued.Items[3].Id == beforeDrop.Items[1].Id, 3),
        "dropping a playlist row and a library file puts both ahead of the normal queue in load order");
    Check(PlaylistEntry.From(Volatile.Read(ref snapshot)!.Items[0]).ToScheduled().AssignedDeck == 2,
        "a queued row retains its deck assignment in the saved playlist");
    engine.Play();
    Check(Wait(() => engine.GetDeckStatus(2) is { IsCurrent: true } c && c.Track.Id == moved, 3),
        "the playlist drop plays on its assigned deck even when automatic rotation would choose another");
    Check(Wait(() => engine.GetDeckStatus(1) is { IsCurrent: true } b && b.Track.Path == loaded, 6),
        "Assisted segues into the library drop on its assigned deck before resuming the ordinary playlist");

    engine.Mode = AutomationMode.Manual;
    engine.Stop();
    engine.Clear();
    engine.AddFiles(songs.Take(3));
    Check(Wait(() => Volatile.Read(ref snapshot) is { Items.Count: 3, CurrentId: null } &&
        Enumerable.Range(0, DeckOutputs.Count).All(d => engine.GetDeckStatus(d) == null), 3),
        "the three decks are idle before using an independent transport command");
    var original = Volatile.Read(ref snapshot)!;
    var queuedDecks = PlayoutEngine.QueuedDeckTracks(original.Items, original.NextId, engine.NextDeckIndex);
    int firstDeck = Array.FindIndex(queuedDecks, track => track?.Id == original.Items[0].Id);
    int target = Array.FindIndex(queuedDecks, track => track?.Id == original.Items[1].Id);
    engine.ControlDeck(target, DeckCommand.Play);
    bool deckStarted = target >= 0 && Wait(() => engine.GetDeckStatus(target) is { IsCurrent: true } data &&
        data.Track.Id == original.Items[1].Id && Volatile.Read(ref snapshot)?.NextId == original.Items[0].Id, 3);
    var startedQueue = Volatile.Read(ref snapshot)!;
    bool firstKeptItsDeck = firstDeck >= 0 &&
        PlayoutEngine.QueuedDeckTracks(startedQueue.Items, startedQueue.NextId, engine.NextDeckIndex)[firstDeck]?.Id == original.Items[0].Id;
    long playback = engine.GetStatus().PlaybackId;
    engine.ControlDeck((target + 1) % DeckOutputs.Count, DeckCommand.Stop);
    engine.ControlDeck(target, DeckCommand.TogglePause);
    bool paused = Wait(() => engine.GetStatus() is { State: PlayerState.Paused } state && state.PlaybackId == playback, 3);
    engine.ControlDeck(target, DeckCommand.Play);
    bool resumed = Wait(() => engine.GetStatus() is { State: PlayerState.Playing } state && state.PlaybackId == playback, 3);
    engine.ControlDeck(target, DeckCommand.Stop);
    Check(deckStarted && firstKeptItsDeck && paused && resumed && Wait(() => engine.State == PlayerState.Stopped, 3),
        "deck transport starts the selected item, keeps the skipped item on its deck, ignores another deck's stop, and resumes the same playback");

    string bulletin = Audio.SilentEdges(Path.Combine(work, "deck-variable-bulletin.wav"), seconds: 4, silenceStart: 0.6);
    engine.Clear();
    engine.ConfigureAutoCue(true, new CueThresholds { UseExplicitDbfs = true, DetectIntro = false });
    engine.AddItems([new ScheduledItem(songs[0]), new ScheduledItem(bulletin, TrackKind.VariableDuration)]);
    var variableQueue = engine.GetPlaylistItemsAsync().GetAwaiter().GetResult()!;
    int bulletinDeck = (engine.NextDeckIndex + 1) % DeckOutputs.Count;
    Check(Wait(() => Enumerable.Range(0, DeckOutputs.Count).All(d => engine.GetDeckStatus(d) == null), 3),
        "the decks are clear before starting a variable-duration item");
    engine.ControlDeck(bulletinDeck, DeckCommand.Play);
    Check(variableQueue is [_, { AssignedDeck: null }] &&
        Wait(() => engine.GetDeckStatus(bulletinDeck) is { IsCurrent: true } data && data.Track.Path == bulletin, 5),
        "a deck selected out of order stays the output after asynchronous variable-duration auto cue analysis");
}
{
    using var engine = NewEngine();
    Check(ManagedBass.Bass.PlaybackBufferLength == 50 && ManagedBass.Bass.UpdatePeriod < 50,
        "BASS uses the default 50 ms playback buffer and a shorter refill interval");
    var cart = Audio.SilentEdges(Path.Combine(work, "trimmed-cart.wav"));
    var wave = engine.LoadWaveformAsync(cart).GetAwaiter().GetResult()!;
    var (start, end) = CueDetector.CartBounds(wave);
    Check(Math.Abs(start - 0.94) < 0.03 && Math.Abs(end - 2) < 0.03,
        "cart cues trim edge silence while leaving a short lead-in before the first sound");
    int handle = engine.FireCart(cart, start, end);
    var progress = engine.CartProgress(handle);
    Check(handle != 0 && progress is { Left: > 0.8 and <= 1.07, Played: < 0.2 }, "cart progress counts only the trimmed region");
    bool paused = Wait(() => engine.CartProgress(handle) is { Played: > 0.15 }, 1) && engine.SetCartPaused(handle, true);
    var held = engine.CartProgress(handle);
    bool keptPlaying = Wait(() => engine.CartProgress(handle) != held, 1.2);
    Check(paused && held is { Left: > 0 } && !keptPlaying && engine.SetCartPaused(handle, false),
        "a paused cart holds its position past the original finish time and can resume");
    Check(Wait(() => engine.CartProgress(handle) == null, 2), "cart stops at Cue Out before the trailing silence");
    var beforeEdit = File.GetLastWriteTimeUtc(cart);
    Audio.SilentEdges(cart, silenceStart: 0.1);
    File.SetLastWriteTimeUtc(cart, beforeEdit.AddSeconds(2));
    var editedWave = engine.LoadWaveformAsync(cart).GetAwaiter().GetResult();
    Check(editedWave != null && !ReferenceEquals(wave, editedWave) && CueDetector.CartBounds(editedWave).Start == 0,
        "rewriting a cart at the same path and file size invalidates its cached waveform and trim");
}
{
    float[] levels = [.. Enumerable.Repeat(0.5f, 260), .. Enumerable.Repeat(0.02f, 20),
        .. Enumerable.Repeat(0.005f, 20), .. Enumerable.Repeat(0.0001f, 20)];
    var wave = new Waveform(levels, levels, 10);
    var keepTail = new CueThresholds { JinglesKeepFadeTail = true };
    Check(CueDetector.Detect(wave, CuePoints.None, kind: TrackKind.Jingle).CueOut == 28 &&
        CueDetector.Detect(wave, CuePoints.None, keepTail, TrackKind.Music).CueOut == 28 &&
        CueDetector.Detect(wave, CuePoints.None, keepTail, TrackKind.Jingle) is { CueOut: 30, Mix: 26 } &&
        CueDetector.Detect(wave, CuePoints.None, keepTail, TrackKind.StationId).CueOut == 30 &&
        CueDetector.Auto(wave, kind: TrackKind.StationId) is { CueOut: 28, Mix: 26 } &&
        CueDetector.Auto(wave, thresholds: keepTail, kind: TrackKind.StationId) is { CueOut: 30, Mix: 26 } &&
        CueDetector.CartBounds(wave).End == 28, "jingle and station ID Auto-Cue can keep the audible tail without changing Mix or cart trim");
    float[] hardEnding = [.. Enumerable.Repeat(0.5f, 280), .. levels[280..]];
    var hardWave = new Waveform(hardEnding, hardEnding, 10);
    Check(CueDetector.Auto(hardWave, kind: TrackKind.Jingle) is { CueOut: 28, Mix: null } &&
        CueDetector.Auto(hardWave, thresholds: keepTail, kind: TrackKind.Jingle) is { CueOut: 30, Mix: null },
        "keeping the quiet fade tail does not create an automatic Mix marker on a hard ending");

    float[] shortFade = [.. Enumerable.Repeat(0.5f, 20), 0.06f, 0.05f, 0.04f, 0.032f, 0.025f, 0.019f, 0.012f,
        .. Enumerable.Repeat(0.005f, 5), .. Enumerable.Repeat(0f, 8)];
    var shortWave = new Waveform(shortFade, shortFade, 10);
    Check(CueDetector.Auto(shortWave, kind: TrackKind.Jingle).Mix == null &&
        CueDetector.Auto(shortWave, thresholds: keepTail, kind: TrackKind.Music).Mix == null &&
        CueDetector.Auto(shortWave, thresholds: keepTail, kind: TrackKind.Jingle) is { Mix: 2, CueOut: 3.2 } &&
        CueDetector.Auto(shortWave, thresholds: keepTail, kind: TrackKind.StationId) is { Mix: 2, CueOut: 3.2 },
        "short fades get a Mix marker only for jingles and station IDs with fade tails enabled");
    float[] shortHardEnding = [.. Enumerable.Repeat(0.5f, 27), .. shortFade[27..]];
    var shortHardWave = new Waveform(shortHardEnding, shortHardEnding, 10);
    Check(CueDetector.Auto(shortHardWave, thresholds: keepTail, kind: TrackKind.Jingle) is { Mix: null, CueOut: 3.2 },
        "a quiet tail below normal Cue Out and trailing silence cannot create a Mix marker for a short hard ending");
    float[] flatTail = [.. shortFade[..20], .. Enumerable.Repeat(0.02f, 7), .. shortFade[27..]];
    var flatWave = new Waveform(flatTail, flatTail, 10);
    Check(CueDetector.Auto(flatWave, thresholds: keepTail, kind: TrackKind.StationId).Mix == null,
        "a flat quiet section does not qualify as a short fade");

    float[] decay = Enumerable.Range(0, 75).Select(i => (float)(0.16 * Math.Pow(10, -1.65 * i / 50))).ToArray();
    float[] reverbEnding = [.. Enumerable.Repeat(0.5f, 100), .. decay, .. Enumerable.Repeat(0f, 25)];
    var reverbWave = new Waveform(reverbEnding, reverbEnding, 50);
    var explicitTail = keepTail with { UseExplicitDbfs = true };
    Check(CueDetector.Auto(reverbWave, thresholds: explicitTail, kind: TrackKind.Jingle) is { Mix: 2, CueOut: 3.34 } &&
        CueDetector.Auto(reverbWave, thresholds: explicitTail, kind: TrackKind.StationId) is { Mix: 2, CueOut: 3.34 } &&
        CueDetector.Auto(reverbWave, thresholds: explicitTail, kind: TrackKind.Music) is { Mix: 2, CueOut: 2.38 } &&
        CueDetector.Auto(reverbWave, thresholds: keepTail with { CueOutDbfs = -28 }, kind: TrackKind.Jingle) is
            { Mix: 2.16, CueOut: 3.34 },
        "short jingle and station ID fades can keep decaying past the configured Cue Out threshold");

    float[] flatAfterDrop = [.. reverbEnding[..119], .. Enumerable.Repeat(0.004f, 56), .. reverbEnding[175..]];
    var flatAfterDropWave = new Waveform(flatAfterDrop, flatAfterDrop, 50);
    Check(CueDetector.Auto(flatAfterDropWave, thresholds: explicitTail, kind: TrackKind.Jingle) is { Mix: null, CueOut: 3.5 },
        "a short drop followed by a flat low-level tail does not create Mix");
    float[] endingWithNoise = [.. Enumerable.Repeat(0.5f, 100), .. Enumerable.Repeat(0.006f, 50)];
    Check(CueDetector.EndingFades(reverbWave) == true &&
        CueDetector.EndingFades(shortHardWave) == false && CueDetector.EndingFades(flatAfterDropWave) == false &&
        CueDetector.EndingFades(new Waveform(endingWithNoise, endingWithNoise, 50)) == false &&
        CueDetector.EndingFades(new Waveform(new float[50], new float[50], 50)) == null,
        "the playlist Ending column recognizes a real decay, treats hard endings and flat tails as cold, and leaves silence blank");
}
{
    float[] peaks = [.. Enumerable.Repeat(0.03f, 10), .. Enumerable.Repeat(0.07f, 10), .. Enumerable.Repeat(0.3f, 35),
        .. Enumerable.Repeat(0.15f, 5), .. Enumerable.Repeat(0.08f, 5), .. Enumerable.Repeat(0.03f, 10), .. Enumerable.Repeat(0f, 5)];
    var wave = new Waveform(peaks, peaks.Select(peak => peak * 0.2f).ToArray(), 10);
    var explicitDbfs = new CueThresholds { UseExplicitDbfs = true };
    var relativeCart = CueDetector.CartBounds(wave, new() { CueOutDbfs = -28 });
    var explicitCart = CueDetector.CartBounds(wave, explicitDbfs);
    Check(relativeCart == (0, 6.5) && Math.Abs(explicitCart.Start - 0.94) < 0.001 && explicitCart.End == 6.5,
        "cart trim uses the relative Cue Out or the two explicit peak thresholds, with a short lead-in");
    Check(new[] { TrackKind.Music, TrackKind.Bed, TrackKind.Programme, TrackKind.Commercial, TrackKind.Jingle, TrackKind.StationId }
        .All(kind => CueDetector.Auto(wave, thresholds: explicitDbfs, kind: kind) is { CueIn: 1, Mix: 5.5, CueOut: 6.5 }),
        "explicit Auto-Cue uses peak dBFS and applies to short items across track types");
    Check(CueDetector.Auto(wave) is { CueIn: null, Mix: null, CueOut: null } &&
        CueDetector.Detect(wave, new CuePoints(Outro: 4) { Intro2 = 2 },
            explicitDbfs with { ExplicitCueInDbfs = -20, ExplicitMixDbfs = -20, ExplicitCueOutDbfs = -24 }) is
            { CueIn: 2, Mix: 6, CueOut: 6.5, Outro: 4, Intro2: 2 },
        "explicit cue thresholds can be edited independently and legacy Auto-Cue retains its defaults");
    float[] hard = [.. Enumerable.Repeat(0.5f, 30), .. Enumerable.Repeat(0f, 10)];
    var hardWave = new Waveform(hard, hard, 10);
    var quiet = Enumerable.Repeat(0.03f, 40).ToArray();
    var quietWave = new Waveform(quiet, quiet, 10);
    Check(CueDetector.Auto(hardWave, thresholds: explicitDbfs) is { CueOut: 3, Mix: null } &&
        CueDetector.Auto(quietWave, thresholds: explicitDbfs) is { CueIn: null, CueOut: null, Mix: null },
        "explicit Auto-Cue skips a Mix at a hard ending and leaves a file below all thresholds playable");
    Check(CueDetector.Auto(hardWave, thresholds: new() { JinglesKeepFadeTail = true }, kind: TrackKind.StationId) is
        { CueOut: 3, Mix: null }, "long-tail Auto-Cue trims real silence on a short hard-stop station ID without adding Mix");
}
{
    var row = new PlaylistRow(new Track(Guid.NewGuid(), songs[0], "", "Intro check", 80));
    bool changed = false;
    row.PropertyChanged += (_, e) => changed |= e.PropertyName == nameof(PlaylistRow.Intro);
    Check(row.Intro == "", "playlist intro is blank when the cue is unset");
    row.Track = row.Track with { Cues = new CuePoints(Intro: 32.5) };
    Check(changed && row.Intro == 32.5.ToString("0.#"), "playlist intro updates in seconds when cue points change");
    row.Number = 12;
    row.Deck = 1;
    Check(row.NumberText == "12 B" && row.RowNumberText == "12" && row.DeckLetter == "B" &&
        ReferenceEquals(row.DeckBackground, DeckLook.Deck(1)), "a track's deck badge matches the deck beside its playlist number");
    row.Track = row.Track with { Artist = "Test artist" };
    row.ApplyTextLayout(new ScreenSettings { PlaylistArtistFirst = true, PlaylistArtistFontSize = 19, PlaylistBoldArtist = true });
    Check(row.PrimaryText == "Test artist" && row.SecondaryText == "Intro check" && row.PrimaryFontSize == 19 &&
        row.PrimaryFontWeight == Avalonia.Media.FontWeight.Bold, "the playlist can swap and enlarge the artist line");
    row.ApplyTextLayout(new ScreenSettings { PlaylistArtistFirst = true, PlaylistTitleFontSize = 21, PlaylistBoldTitle = true });
    Check(row.SecondaryFontSize == 21 && row.SecondaryFontWeight == Avalonia.Media.FontWeight.Bold,
        "title size and bold follow the title when artist is above it");

    row.Track = row.Track with { Cues = new CuePoints(CueIn: 4, Intro: 14) { Intro2 = 22, Intro3 = 30 } };
    var status = new PlayerStatus(PlayerState.Playing, row.Track, 9, 80, 0, 0, StreamState.Off, null, 0, PlaybackEnd: 80);
    var idle = row.ProgressBrush;
    row.UpdateProgress(status, showRamps: true);
    var ramp1 = row.ProgressBrush;
    bool firstRamp = row.Progress == 0.5 && !ReferenceEquals(idle, ramp1);
    row.UpdateProgress(status with { Position = 18 }, showRamps: true);
    var ramp2 = row.ProgressBrush;
    bool secondRamp = row.Progress == 0.5 && !ReferenceEquals(ramp1, ramp2);
    row.UpdateProgress(status with { Position = 26 }, showRamps: true);
    bool thirdRamp = row.Progress == 0.5 && !ReferenceEquals(ramp2, row.ProgressBrush);
    row.UpdateProgress(status with { Position = 31 }, showRamps: true);
    Check(firstRamp && secondRamp && thirdRamp && row.Progress == 27.0 / 76 && ReferenceEquals(idle, row.ProgressBrush),
        "playlist ramp fills use separate intervals from Cue In and restore ordinary progress after the last ramp");
    row.UpdateProgress(status, showRamps: false);
    Check(row.Progress == 5.0 / 76 && ReferenceEquals(idle, row.ProgressBrush),
        "turning off playlist ramps shows ordinary elapsed progress even within a ramp");

    var marked = row.Track with { Cues = new CuePoints(CueIn: 4, Mix: 44, CueOut: 64) };
    var live = status with { Current = marked, Position = 24, MixAt = 44, PlaybackEnd = 64 };
    row.UpdateProgress(live, showRamps: false);
    bool firstMix = row.Progress == 0.5;
    row.UpdateProgress(live with { Current = marked with { Cues = marked.Cues! with { Mix = 54 } }, MixAt = 54 }, showRamps: false);
    bool movedMix = row.Progress == 0.4;
    row.UpdateProgress(live with { Current = marked with { Cues = marked.Cues! with { Mix = null } }, MixAt = 59 }, showRamps: false);
    bool cueOut = row.Progress == 20.0 / 60;
    row.UpdateProgress(live with { MixAt = null, PlaybackEnd = 80 }, showRamps: false);
    Check(firstMix && movedMix && cueOut && row.Progress == 20.0 / 76,
        "live playlist progress follows an edited Mix and falls back to Cue Out or the file end when Mix is unarmed");
}
{
    var db = LibraryDb.Open(new LibrarySettings { File = Path.Combine(work, "file-drops.db") });
    long main = db.AddCategory("Main", "Music", null);
    long extra = db.AddCategory("Extra", "Music", null);
    long target = db.AddCategory("Target", "Music", null);
    var path = SharedPaths.ToLibrary(songs[0]);
    Check(db.FindFiles([path]).Count == 0, "an audio file on disk without a library row is unknown");
    LibraryScanner.ImportFiles(db, [path], main, [extra], TrackKind.Bed);
    var found = db.FindFiles(songs);
    Check(found.Count == 1 && found[path].CategoryId == main && found[path].AlsoIn.Contains(extra) && found[path].TypeOverride == TrackKind.Bed,
        "importing a drop adds only the named file and the selected categories");
    LibraryScanner.ImportFiles(db, [path], main, [extra], TrackKind.Jingle);
    Check(db.FindFiles([path])[path].TypeOverride == TrackKind.Bed,
        "importing an existing track does not replace its type");
    long id = found[path].Id;
    Check(db.AddToCategory([id], target) == 1 && db.AddToCategory([id], target) == 0 &&
        db.FindFiles([path])[path] is { } updated && updated.CategoryId == main && updated.AlsoIn.ToHashSet().SetEquals([extra, target]),
        "adding an existing drop to another category keeps both original memberships without duplication");
    var silent = Audio.SilentEdges(Path.Combine(work, "import-cues.wav"), seconds: 26);
    var importedPath = LibraryScanner.ImportFiles(db, [silent], null, []).Single();
    Check(db.CueChanges(null).Any(c => c.Path == importedPath && c.Cues is { Auto: true, Intro: null, CueIn: > 0.9 and < 1.1, CueOut: > 23.9 and < 24.1 }),
        "import trims an instrumental's silence and leaves its Intro blank even while use of automatic cues is off");
    db.SetCues(importedPath, new CuePoints(CueIn: 0.3));
    LibraryScanner.ImportFiles(db, [silent], null, []);
    Check(db.GetCues(importedPath) == new CuePoints(CueIn: 0.3), "reimporting preserves manually edited cue points");
    var portableFolder = Directory.CreateDirectory(Path.Combine(work, "portable-cues")).FullName;
    var portable = Audio.SilentEdges(Path.Combine(portableFolder, "tagged.wav"), seconds: 26);
    var portableCues = new CuePoints(CueIn: 0.35, Intro: 2, Outro: 18, Mix: 20, CueOut: 23) { Intro2 = 4, Intro3 = 6 };
    Tags.Write(portable, new TrackTags(Title: "A cue-tagged bulletin", Artist: "Fixture"), null);
    CueTags.Write(portable, portableCues);
    Check(CueTags.Read(portable) == portableCues && Tags.Read(portable) is { Title: "A cue-tagged bulletin", Artist: "Fixture" } &&
        AudioProbe.Duration(portable) is > 25.99 and < 26.01, "writing cue tags preserves ordinary tags and the playable audio duration");
    var ignore = Path.Combine(portableFolder, "ignore-tag.wav");
    File.Copy(portable, ignore, overwrite: true);
    string ignoredTag = LibraryScanner.ImportFiles(db, [ignore], null, [], importCueTags: false).Single();
    Check(db.GetCues(ignoredTag, includeAuto: true) is { Auto: true, CueIn: > 0.9 and < 1.1 },
        "turning off cue-tag import still generates normal Auto-Cue markers");
    var portableScan = LibraryScanner.Scan(db, [portableFolder], analyzeCues: true, importCueTags: true);
    string portablePath = SharedPaths.ToLibrary(portable);
    Check(portableScan.Added == 1 && db.GetCues(portablePath, includeAuto: true) == portableCues,
        "bulk import prefers embedded markers when the library entry has no cues");
    db.SetCues(portablePath, new CuePoints(CueIn: 0.5));
    LibraryScanner.ImportFiles(db, [portable], null, []);
    Check(db.GetCues(portablePath) == new CuePoints(CueIn: 0.5), "cue-tag imports preserve saved library markers");
    CueTags.Write(portable, CuePoints.None);
    Check(CueTags.Read(portable) == null && Tags.Read(portable)?.Title == "A cue-tagged bulletin",
        "clearing exported cue tags removes only the cue metadata");
    var pendingFolder = Directory.CreateDirectory(Path.Combine(work, "cue-scan")).FullName;
    var single = Audio.SilentEdges(Path.Combine(pendingFolder, "single.wav"), seconds: 26);
    LibraryScanner.ScanFile(db, single);
    Check(db.CueChanges(null).Any(c => c.Path == SharedPaths.ToLibrary(single) && c.Cues is { Auto: true, Intro: null, CueIn: > 0.9 }),
        "single-file imports analyze cue points");
    var pending = Audio.SilentEdges(Path.Combine(pendingFolder, "pending.wav"), seconds: 26);
    LibraryScanner.ScanFile(db, pending, analyzeCues: false);
    var rescanned = LibraryScanner.Scan(db, [pendingFolder]);
    Check(rescanned is { Added: 0, Updated: 0 } &&
        !db.CueChanges(null).Any(c => c.Path == SharedPaths.ToLibrary(pending)),
        "a routine folder scan leaves unchanged tracks alone even when they have no cues");
    var bulk = Audio.SilentEdges(Path.Combine(pendingFolder, "bulk.wav"), seconds: 26);
    Check(LibraryScanner.Scan(db, [pendingFolder], analyzeCues: true).Added == 1 &&
        db.CueChanges(null).Any(c => c.Path == SharedPaths.ToLibrary(bulk) && c.Cues is { Auto: true, CueIn: > 0.9 }),
        "an explicit folder import analyzes newly imported files");
    var changed = Audio.SilentEdges(Path.Combine(pendingFolder, "changed.wav"), seconds: 26);
    LibraryScanner.ScanFile(db, changed, analyzeCues: false);
    File.SetLastWriteTimeUtc(changed, File.GetLastWriteTimeUtc(changed).AddSeconds(10));
    var renamed = Audio.SilentEdges(Path.Combine(pendingFolder, "moved.wav"), seconds: 26);
    LibraryScanner.ScanFile(db, renamed, analyzeCues: false);
    var moved = Path.Combine(Directory.CreateDirectory(Path.Combine(pendingFolder, "subfolder")).FullName, Path.GetFileName(renamed));
    File.Move(renamed, moved);
    var hot = Audio.SilentEdges(Path.Combine(pendingFolder, "hot-folder.wav"), seconds: 26);
    var saved = new CuePoints(CueIn: 0.4, Mix: 19, CueOut: 23);
    db.SetCues(SharedPaths.ToLibrary(single), saved);
    File.SetLastWriteTimeUtc(single, File.GetLastWriteTimeUtc(single).AddSeconds(10));
    var watched = LibraryScanner.Scan(db, [pendingFolder], analyzeCues: true, cueNewTracksOnly: true);
    Check(watched is { Added: 1, Updated: 2, Moved: 1 } &&
        db.GetCues(SharedPaths.ToLibrary(hot), includeAuto: true) is { Auto: true, CueIn: > 0.9 and < 1.1 } &&
        db.GetCues(SharedPaths.ToLibrary(single), includeAuto: true) == saved &&
        new[] { pending, changed, moved }.All(file => db.GetCues(SharedPaths.ToLibrary(file), includeAuto: true).IsEmpty),
        "hot-folder scans cue newly inserted tracks and preserve existing cues or blanks, even after an edit or move");
    Check(!db.TrySetMissingCues(SharedPaths.ToLibrary(bulk), new CuePoints(Intro: 5)) &&
        db.TrySetMissingCues(SharedPaths.ToLibrary(pending), new CuePoints(Intro: 5)),
        "a no-overwrite cue batch keeps existing automatic cues and can fill missing ones");
    string cuePath = SharedPaths.ToLibrary(single);
    db.SetCues(cuePath, saved with { Intro = 4, Intro2 = 9, Intro3 = 13, Outro = 18 });
    Check(db.SetCueGroups(cuePath, new CuePoints(CueIn: 1, Mix: 20), ordinary: true, intro: false) &&
        db.GetCues(cuePath) is { CueIn: 1, Mix: 20, CueOut: null, Intro: 4, Intro2: 9, Intro3: 13, Outro: 18 },
        "overwriting regular cues keeps Outro and all Intro markers");
    Check(db.SetCueGroups(cuePath, new CuePoints(Intro: 6), ordinary: false, intro: true) &&
        db.GetCues(cuePath) is { CueIn: 1, Mix: 20, CueOut: null, Intro: 6, Intro2: 9, Intro3: 13, Outro: 18 },
        "overwriting Intro 1 keeps the other markers");
    Check(db.SetCueGroups(cuePath, new CuePoints(CueIn: 2, Intro: 7, Mix: 21, CueOut: 25), ordinary: true, intro: true) &&
        db.GetCues(cuePath) is { CueIn: 2, Mix: 21, CueOut: 25, Intro: 7, Intro2: 9, Intro3: 13, Outro: 18 },
        "overwriting both groups keeps Intro 2, Intro 3 and Outro");
    var beforeBatch = db.GetCues(cuePath);
    db.SetCues(cuePath, beforeBatch with { Mix = 22, Intro2 = 10 });
    Check(!db.SetCueGroups(cuePath, new CuePoints(CueIn: 1, Mix: 19), ordinary: true, intro: false, expected: beforeBatch) &&
        db.SetCueGroups(cuePath, new CuePoints(Intro: 5), ordinary: false, intro: true, expected: beforeBatch) &&
        db.GetCues(cuePath) is { CueIn: 2, Mix: 22, CueOut: 25, Intro: 5, Intro2: 10, Intro3: 13, Outro: 18 },
        "a running batch keeps newer manual edits and can still update an untouched marker group");
    string noMix = SharedPaths.ToLibrary(pending);
    string noCues = SharedPaths.ToLibrary(moved);
    var beforeFill = new CuePoints(CueIn: 0.4, Intro: 5, Outro: 18, CueOut: 23) { Intro2 = 9, Intro3 = 13 };
    db.SetCues(noMix, beforeFill);
    string[] scope = [cuePath, noMix, noCues];
    Check(db.AutoCueCandidates(scope, AutoCueMarkers.None).SequenceEqual([noCues]) &&
        db.AutoCueCandidates(scope, AutoCueMarkers.Mix).SequenceEqual([noMix, noCues]) &&
        db.AutoCueCandidates(scope, AutoCueMarkers.CueIn | AutoCueMarkers.Mix).SequenceEqual([noMix, noCues]),
        "batch selects only tracks with the requested blank markers in its database scope");
    var detected = new CuePoints(CueIn: 1, Intro: 6, Mix: 20, CueOut: 24);
    Check(db.TryFillCueMarkers(noMix, detected, AutoCueMarkers.Mix) &&
        db.GetCues(noMix) == beforeFill with { Mix = 20 } &&
        !db.TryFillCueMarkers(noMix, detected with { Mix = 21 }, AutoCueMarkers.Mix),
        "filling missing Mix preserves all other cues and cannot overwrite a marker saved before the update");
    Check(db.TryFillCueMarkers(noCues, detected, AutoCueMarkers.CueIn | AutoCueMarkers.CueOut) &&
        db.GetCues(noCues) is { CueIn: 1, CueOut: 24, Mix: null, Intro: null },
        "a batch can fill two selected cues and leave the other fields blank");
    var subfolder = Path.GetDirectoryName(moved)!;
    long folderCategory = db.AddCategory("Filtered cues", "jingle", null);
    var inFolder = db.GetByPath(noCues)!;
    var outsideFolder = db.GetByPath(noMix)!;
    db.SetTrackType([inFolder.Id, outsideFolder.Id], TrackKind.Jingle);
    db.SetAlsoIn([inFolder.Id, outsideFolder.Id], folderCategory, true);
    var filter = new TrackLibraryView.Filter(null, new CategoryFilter(folderCategory), TrackKind.Jingle, subfolder);
    Check(filter.Search(db).Tracks.Select(track => track.Path).SequenceEqual([noCues]) &&
        (filter with { Kind = TrackKind.Music }).Search(db).Total == 0,
        "the library's category, effective track type and folder combine in one results scope");
    var now = DateTime.UtcNow;
    db.RecordPlay(path, "Artist", "Uncounted playback", now, "playlist", countsForRotation: false);
    Check(db.LastPlayFile()?.Path == path && db.PlaysSince(now.AddMinutes(-1)).Count == 1 &&
        db.PlaysSince(now.AddMinutes(-1), rotationOnly: true).Count == 0 && db.RotationTracks([main]).Single().LastPlayed == null,
        "nonrotation playback can still be recorded in play history");
    db.RecordPlay(path, "Artist", "Auto trial", now, "playlist");
    Check(db.PlaysSince(now.AddMinutes(-1), rotationOnly: true).Count == 1 && db.RotationTracks([main]).Single().LastPlayed != null,
        "Auto plays still count in rotation");
    db.RemoveTracks([id], excludeFromScans: true);
    db = LibraryDb.Open(new LibrarySettings { File = Path.Combine(work, "file-drops.db") });
    LibraryScanner.Scan(db, [media]);
    db.Refresh(path);
    Check(File.Exists(songs[0]) && db.FindFiles([path]).Count == 0 && db.PlaysSince(now.AddMinutes(-1)).Count == 2,
        "a manual removal survives reopening, scanning and tag refresh while keeping the file and play history");
    Check(LibraryScanner.ImportFiles(db, [path], main, []).SequenceEqual([path]) && db.FindFiles([path]).Count == 1,
        "an explicit file import restores a previously removed file");
    long restoredId = db.FindFiles([path])[path].Id;
    db.SetTrackType([restoredId], TrackKind.Jingle);
    db = LibraryDb.Open(new LibrarySettings { File = Path.Combine(work, "file-drops.db") });
    db.Refresh(path);
    Check(db.FindFiles([path])[path].FileType == TrackKind.Jingle && db.TrackTypes()[path] == TrackKind.Jingle
        && db.RotationTracks([main]).Single(t => t.Id == restoredId).TypeOverride == TrackKind.Jingle,
        "an explicit library type survives reopening and tag refresh and is available for playlist generation");
    var line = new TemplateLine { CategoryId = main, Kind = "music" };
    var generator = new PlaylistGenerator(db, new ScheduleData(), new PlaylistGenerator.Options(0, 0, TimeSpan.Zero, TimeSpan.Zero));
    Check(generator.Another(line, line, StationTime.Now.AddHours(1), [])?.Kind == TrackKind.Jingle,
        "a file's explicit type takes precedence over its category when picking it for a new plan");
    db.SetTrackType([restoredId], TrackKind.News);
    Check((int)TrackKind.Music == 0 && (int)TrackKind.Voice == 5 && (int)TrackKind.News == 12 &&
        db.TrackTypes().GetValueOrDefault(path) == TrackKind.News && db.GetByPath(path)?.FileType == TrackKind.News,
        "expanded types round-trip through the database without renumbering existing migration codes");
    db.SetTrackType([restoredId], null);
    Check(db.GetByPath(path)?.FileType == TrackClassifier.Classify(path) && !db.TrackTypes().ContainsKey(path),
        "clearing a type restores the original folder classification");
    var ramps = new CuePoints(Intro: 1) { Intro2 = 2, Intro3 = 3 };
    db.SetCues(path, ramps);
    db.SetCues(path, new CuePoints(Mix: 3, Auto: true));
    Check(db.GetCues(path) == ramps && db.CueChanges(null).Any(c => c.Path == path && c.Cues == ramps) &&
        ramps.NextIntro(1, 4) == (2, 2d) && ramps.NextIntro(2, 4) == (3, 3d) && ramps.NextIntro(3, 4) == null,
        "all intro cues sync, survive auto cueing, and advance in playback order");
    var floating = new CuePoints(CueIn: 1, Intro: 4)
        { Intro2 = 8, Intro3 = 12, Ramp1StartOffset = 1, Ramp2StartOffset = 2, Ramp3StartOffset = 1 };
    db.SetCues(path, floating);
    Check(db.GetCues(path) == floating && db.CueChanges(null).Any(c => c.Path == path && c.Cues == floating) &&
        floating.RampStart(1) == 2 && floating.RampStart(2) == 6 && floating.RampStart(3) == 9 &&
        floating.NextIntro(1.5, 15) == null && floating.NextIntro(4, 15) == null &&
        floating.NextIntro(7.5, 15) == (2, 8d) && floating.NextIntro(8, 15) == null && floating.NextIntro(9, 15) == (3, 12d),
        "floating ramp offsets round-trip and leave countdown gaps");
    db.SetCueGroups(path, floating with { CueIn = 1.5 }, ordinary: true, intro: false, expected: floating);
    Check(db.GetCues(path).RampStart(1) == 2.5 && db.GetCues(path).Ramp2StartOffset == 2,
        "updating Cue In moves the relative start and preserves the other ramp offsets");
    var earlierOffset = floating with { Ramp1StartOffset = -1, Ramp2StartOffset = -2, Ramp3StartOffset = -3 };
    db.SetCues(path, earlierOffset);
    Check(earlierOffset.RampStart(1) == 1 && earlierOffset.RampStart(2) == 4 && earlierOffset.RampStart(3) == 8 &&
        db.GetCues(path) == floating with { Ramp1StartOffset = null, Ramp2StartOffset = null, Ramp3StartOffset = null },
        "negative ramp offsets use their anchors and save as zero offsets");
    db.SetCues(path, ramps);
    Check(db.GetEndingOverride(path) == null, "existing tracks default to automatic ending detection");
    db.SetEndingOverride(path, true);
    Check(db.GetEndingOverride(path) == true && db.GetCues(path) == ramps,
        "a manual fade label leaves the cue points intact");
    db.SetEndingOverride(path, false);
    db.Refresh(path);
    db = LibraryDb.Open(new LibrarySettings { File = Path.Combine(work, "file-drops.db") });
    Check(db.GetEndingOverride(path) == false && db.EndingOverrides().TryGetValue(path, out bool fades) && !fades,
        "a manual cold label replaces a fade and survives a library refresh and reopen");
    db.SetEndingOverride(path, null);
    Check(db.GetEndingOverride(path) == null && !db.EndingOverrides().ContainsKey(path) && db.GetCues(path) == ramps,
        "choosing automatic clears the manual ending label without changing cues");
}
{
    using var engine = NewEngine();
    PlaylistSnapshot? snapshot = null;
    engine.PlaylistChanged += value => snapshot = value;
    var file = SharedPaths.ToLibrary(songs[0]);
    engine.SetFileTypes(new Dictionary<string, TrackKind> { [file] = TrackKind.Commercial });
    engine.AddFiles([file]);
    engine.AddItems([new ScheduledItem(file, TrackKind.Programme)]);
    Check(Wait(() => snapshot?.Items.Select(t => t.Kind).SequenceEqual([TrackKind.Commercial, TrackKind.Programme]) == true, 3),
        "ordinary queue entries use the library type and explicit scheduled types take precedence");
    engine.SetFileTypes(new Dictionary<string, TrackKind>());
    Check(Wait(() => snapshot?.Items.Select(t => t.Kind).SequenceEqual([TrackClassifier.Classify(file), TrackKind.Programme]) == true, 3),
        "changing a library type refreshes the queued file without changing the scheduled type");
}
{
    using var engine = NewEngine();
    PlaylistSnapshot? snapshot = null;
    engine.PlaylistChanged += value => snapshot = value;
    engine.ConfigurePlayedRetention(-1);
    engine.AddFiles(songs);
    engine.Resume(2, play: false).GetAwaiter().GetResult();
    Check(snapshot is { Items.Count: 4, Played.Count: 3 }, "Keep all retains played tracks at resume");
    var next = snapshot?.NextId;
    engine.ConfigurePlayedRetention(1);
    Check(Wait(() => snapshot is { Items.Count: 2, Played.Count: 1 } && snapshot.NextId == next, 3),
        "fixed history retains the requested count and keeps the next track in place");
    engine.ConfigurePlayedRetention(0);
    Check(Wait(() => snapshot is { Items.Count: 1, Played.Count: 0 } && snapshot.NextId == next, 3),
        "zero retained tracks removes played history from the queue");
}
{
    using var engine = NewEngine();
    engine.Mode = AutomationMode.Manual;
    engine.ConfigureAutoCue(true, new CueThresholds { UseExplicitDbfs = true, DetectIntro = false });
    string bulletin = Path.Combine(work, "variable-bulletin.wav");
    Audio.SilentEdges(bulletin, seconds: 4, silenceStart: 0.6, silenceEnd: 0.6);
    var oldCues = new CuePoints(CueIn: 0.2, CueOut: 2);
    engine.SetCues(bulletin, oldCues);
    engine.AddItems([new ScheduledItem(bulletin, TrackKind.VariableDuration)]);
    var queued = engine.GetPlaylistItemsAsync().GetAwaiter().GetResult()!;
    Check(queued is [{ Cues: null }], "variable-duration playlist rows ignore saved cues");
    var originalWriteTime = File.GetLastWriteTimeUtc(bulletin);
    var replacement = Audio.SilentEdges(bulletin + ".replacement", seconds: 4, silenceStart: 1.2, silenceEnd: 0.8);
    File.Move(replacement, bulletin, overwrite: true);
    File.SetLastWriteTimeUtc(bulletin, originalWriteTime.AddSeconds(5));
    engine.Play();
    Check(Wait(() => engine.GetStatus() is
        { Current.Cues: { CueIn: > 1.17 and < 1.23, CueOut: > 3.17 and < 3.23 }, Position: >= 1.17 }, 5),
        "variable-duration playback seeks to the replacement's Cue In and uses its generated end");
    Check(engine.GetCues(bulletin) == oldCues, "variable-duration playout keeps generated cues out of the cue store");
    engine.Stop();
    engine.ConfigureAutoCue(false);
    engine.AddItems([new ScheduledItem(bulletin, TrackKind.VariableDuration)]);
    engine.Play();
    Check(Wait(() => engine.GetStatus() is { Current: { Kind: TrackKind.VariableDuration, Cues: null }, Position: < 1 }, 3),
        "variable-duration playback starts at the file beginning when on-air Auto-Cue is off");
}
{
    using var engine = NewEngine();
    engine.Mode = AutomationMode.Assisted;
    engine.CrossfadeSeconds = 1.2;
    engine.AddFiles([songs[0], songs[1]]);
    engine.AddItems([new ScheduledItem(songs[3])], rotationOnly: true);
    Thread.Sleep(200);
    engine.Play();
    Wait(() => OnAir(engine) == songs[0], 3);
    var outgoing = engine.GetStatus().Current?.Id;
    Check(!engine.LoadsRotation && Wait(() => OnAir(engine) == songs[1], 6) &&
        engine.GetStatus().Overlap is { Seconds: > 0.2 } mix && mix.OutgoingId == outgoing,
        "Assisted advances and reports the previous deck while two files overlap");
    engine.Mode = AutomationMode.Manual;
    engine.AddFiles([songs[2]]);
    Check(Wait(() => engine.State == PlayerState.Stopped, 6), "Manual waits when the current item ends");
    engine.Play();
    Check(Wait(() => OnAir(engine) == songs[2], 3), "Play starts the waiting Manual item");
}
{
    using var engine = NewEngine();
    engine.AddFiles(songs);
    engine.Resume(1, play: false).GetAwaiter().GetResult();
    var before = engine.GetPlaylistItemsAsync().GetAwaiter().GetResult()!;
    engine.Move([before[0].Id], before.Count);
    engine.Move([before[3].Id], 1);
    Check(engine.GetPlaylistItemsAsync().GetAwaiter().GetResult()!.SequenceEqual(before),
        "playlist reordering leaves history in place and rejects insertion into it");
    engine.Move([before[0].Id, before[3].Id], 2);
    var expected = new[] { before[0], before[1], before[3], before[2] };
    Check(engine.GetPlaylistItemsAsync().GetAwaiter().GetResult()!.SequenceEqual(expected),
        "a mixed selection moves only its unplayed rows");
    engine.AddFiles([songs[3]], before: before[0].Id, upcomingOnly: true);
    var after = engine.GetPlaylistItemsAsync().GetAwaiter().GetResult()!;
    Check(after.Take(2).SequenceEqual(before.Take(2)) && after[2].Path == songs[3] && after[2].Id != before[3].Id,
        "a file drop with a stale anchor cannot enter playlist history");
}
{
    using var engine = NewEngine();
    engine.Mode = AutomationMode.Assisted;
    string bed = Audio.Make(Path.Combine(work, "repeat-bed"), 1)[0];
    engine.SetCues(bed, new CuePoints(CueIn: 0.25, Mix: 1.5, CueOut: 2.5));
    engine.AddFiles([bed]);
    engine.AddPause("Presenter's break", 1);
    engine.Play();
    bool pastCueOut = Wait(() => engine.GetStatus() is
        { Current.Path: var path, Position: > 3, MixAt: null, EffectiveEnd: > 3.9 } && path == bed, 4);
    Check(pastCueOut && Wait(() => engine.GetStatus().Current?.IsPause == true, 4),
        "a file plays past Cue Out to its end before handing over to the pause");
    Wait(() => engine.State == PlayerState.Stopped, 3);
    engine.Clear();
    engine.AddFiles([bed]);
    engine.Play();
    Check(Wait(() => engine.GetStatus() is { Current.Path: var path, Position: > 3, MixAt: null, EffectiveEnd: > 3.9 } && path == bed, 4),
        "the last file plays past Cue Out to its end");
    Wait(() => engine.State == PlayerState.Stopped, 3);
    engine.Clear();
    engine.AddFiles([bed]);
    engine.Play();
    Wait(() => OnAir(engine) == bed, 3);
    var before = engine.GetStatus();
    if (before.Current != null) engine.ToggleRepeat(before.Current.Id);
    Check(Wait(() => engine.GetStatus() is
        { RepeatCurrent: true, Current.Id: var id, PlaybackId: var pass, MixAt: null, EffectiveEnd: 2.5 }
        && id == before.Current?.Id && pass > before.PlaybackId, 4),
        "Repeat starts another pass of the same playlist item at Cue Out without a Mix transition");
    if (before.Current != null) engine.ToggleRepeat(before.Current.Id);
    Check(Wait(() => engine.State == PlayerState.Stopped, 6), "turning Repeat off lets the final pass finish");
}
{
    using var engine = NewEngine();
    engine.Mode = AutomationMode.Assisted;
    engine.SetCues(songs[0], new CuePoints(Mix: 1.5, CueOut: 2.5));
    engine.AddFiles([songs[0]]);
    engine.Play();
    Wait(() => OnAir(engine) == songs[0], 3);
    engine.AddFiles([songs[1]]);
    Check(Wait(() => engine.GetStatus() is { Current.Path: var path, MixAt: 1.5, EffectiveEnd: 2.5 }
        && path == songs[0], 2) && Wait(() => OnAir(engine) == songs[1], 3),
        "queueing audio before the Mix point restores Mix and Cue Out on the file already playing");
}
{
    var e = NewEngine();
    e.ConfigureFill(() => null); // fill music away (a share that doesn't answer)
    e.AddFiles([songs[0]]);
    Thread.Sleep(300);
    e.Play();
    Check(Wait(() => OnAir(e) == songs[0], 3), "Play puts the first item on air");
    Check(Wait(() => e.GetStatus().Current == null, 10), "it ends; there is no fill music to add");
    e.AddItems([new ScheduledItem(songs[1])]);
    Check(Wait(() => OnAir(e) == songs[1], 3), "what is added while waiting for fill music goes on air at once");
    e.Dispose();
}
{
    var e = NewEngine();
    e.ConfigureFill(() => songs[2]);
    Thread.Sleep(200);
    e.Play();
    Check(Wait(() => OnAir(e) == songs[2], 3), "Play with an empty playlist in AUTO starts fill music");
    e.Dispose();
}
{
    var e = NewEngine();
    e.AddFiles([songs[0], songs[1]]);
    Thread.Sleep(200);
    e.Play();
    Wait(() => OnAir(e) == songs[0], 3);
    e.Standby = true;
    Check(Wait(() => e.State == PlayerState.Stopped && e.GetStatus().Current == null, 3), "standby stops what is on air");
    e.Play();
    Thread.Sleep(800);
    Check(e.GetStatus().Current == null, "standby: Play puts nothing on air");
    e.Standby = false;
    e.Play();
    Check(Wait(() => e.GetStatus().Current != null, 3), "on air again, Play plays");
    e.Dispose();
}
{
    using var engine = NewEngine();
    engine.Mode = AutomationMode.Manual;
    string file = Audio.SilentEdges(Path.Combine(work, "studio-mode-continuity.wav"), seconds: 26);
    engine.AddFiles([file]);
    engine.Play();
    bool started = Wait(() => engine.GetStatus().Position > 0.3, 5);
    var before = engine.GetStatus();
    engine.ConfigureProductionMode(true, AudioRouting.Default, keepPlayback: true).GetAwaiter().GetResult();
    engine.ConfigureProductionMode(false, AudioRouting.Default, keepPlayback: true).GetAwaiter().GetResult();
    var after = engine.GetStatus();
    Check(started && after.State == PlayerState.Playing && after.PlaybackId == before.PlaybackId &&
        after.Current?.Path == file && after.Position > 0.15 && engine.Mode == AutomationMode.Manual,
        "opt-in studio mode switching keeps the same playback and automation mode");
    engine.ConfigureProductionMode(true, AudioRouting.Default).GetAwaiter().GetResult();
    Check(engine.State == PlayerState.Stopped && engine.GetStatus().Current == null,
        "studio mode switching stops playback by default");
}
{
    using var engine = NewEngine();
    engine.Mode = AutomationMode.Manual;
    engine.ConfigureSilence(new SilenceSettings(Seconds: 15));
    string file = Audio.SilentEdges(Path.Combine(work, "terminal-quiet-tail.wav"), seconds: 12, silenceStart: 0, silenceEnd: 10);
    engine.SetCues(file, new CuePoints(CueOut: 9));
    bool waveformReady = engine.LoadWaveformAsync(file).GetAwaiter().GetResult() != null;
    engine.AddFiles([file]);
    engine.Play();
    bool reachedQuietTail = Wait(() => engine.GetStatus().Position >= 8, 11);
    var status = engine.GetStatus();
    Check(waveformReady && reachedQuietTail && status.Position < 9 && status.Silence < SilenceSettings.BadgeSeconds,
        "the quiet terminal tail does not show the five-second silence badge before Cue Out");
    Check(Wait(() => engine.State == PlayerState.Stopped, 6), "the quiet tail plays to the end of the file");
}
{
    using var engine = NewEngine();
    engine.Mode = AutomationMode.Manual;
    engine.AddFiles([songs[0], songs[1]]);
    var tracks = engine.GetPlaylistItemsAsync().GetAwaiter().GetResult()!;
    engine.InsertVoiceTrack(tracks[0].Id, tracks[1].Id, songs[2]);
    var inserted = engine.GetPlaylistItemsAsync().GetAwaiter().GetResult()!;
    Check(inserted is [var before, { Kind: TrackKind.Voice, FollowsPrevious: true, UsesLibraryType: false } voice, var after] &&
        before.Id == tracks[0].Id && voice.Path == songs[2] && after.Id == tracks[1].Id &&
        PlaylistEntry.From(voice).ToScheduled() is { Kind: TrackKind.Voice, FollowsPrevious: true },
        "a file inserted between two upcoming songs stays a linked voice track when the playlist is saved");
    engine.InsertVoiceTrack(tracks[0].Id, tracks[1].Id, songs[3]);
    Check(engine.GetPlaylistItemsAsync().GetAwaiter().GetResult()!.SequenceEqual(inserted),
        "inserting a voice track rejects a join that changed while the file picker was open");
    if (inserted.Count == 3)
    {
        var link = inserted[1];
        engine.InsertVoiceTrack(tracks[0].Id, tracks[1].Id, songs[3], overlap: 1.25, nextAt: 2, replace: link.Id);
        var replacement = engine.GetPlaylistItemsAsync().GetAwaiter().GetResult()!;
        Check(replacement[1] is { Cues.Mix: 2, Overlap: 1.25 } && replacement[1].Id == link.Id &&
            replacement[1].Path == songs[3] && replacement.Count == 3,
            "replacing a voice take preserves the join and uses the new take's timing");
        engine.SetVoiceTrackOverlapAsync(tracks[0].Id, link.Id, 0).GetAwaiter().GetResult();
        var join = engine.GetPlaylistItemsAsync().GetAwaiter().GetResult()!;
        var outgoing = join[0] with { Cues = new CuePoints(Mix: 1, CueOut: 3) };
        Check(join[1].Overlap == 0 && engine.PlannedMixPoint(outgoing, join[1], 3) == 3,
            "a linked voice track set to Cue Out starts there even if the song has an earlier Mix marker");
    }
}
{
    // A pause: no sound for its time (not taken for dead air), then the next item; kept with the saved playlist.
    var e = NewEngine();
    e.ConfigureSilence(new SilenceSettings(Enabled: true, Seconds: 1));
    e.AddPause("Weather and traffic", 3);
    e.AddFiles([songs[1]]);
    Thread.Sleep(300);
    e.Play();
    Check(Wait(() => e.GetStatus().Current is { IsPause: true, Title: "Weather and traffic" }, 3), "a pause goes on air, with what to talk about as its title");
    Thread.Sleep(2000);
    Check(e.GetStatus().Current?.IsPause == true, "…silent, and not skipped as dead air");
    Check(Wait(() => OnAir(e) == songs[1], 4), "…the next item when its time is up");
    var saved = PlaylistEntry.From(new Track(Guid.NewGuid(), Pause.Path, "", "Weather and traffic", 90, TrackKind.Pause));
    Check(saved.IsStream && saved.StreamSeconds == 90 && saved.StreamName == "Weather and traffic", "a pause is saved with the playlist (its time and what about)");
    e.Dispose();
}
{
    // The operator stops the player; an ad break comes due: a warning, then it plays all the same, then stopped again.
    var e = NewEngine();
    e.ConfigureFill(() => songs[2]);
    e.AddFiles([songs[0], songs[1]]);
    Thread.Sleep(200);
    e.Play();
    Wait(() => OnAir(e) == songs[0], 3);
    e.Stop();
    Wait(() => e.State == PlayerState.Stopped, 3);
    e.InsertEvent("Ad break 12:00", [new ScheduledItem(songs[3], TrackKind.Commercial, InBreak: true), new ScheduledItem(songs[2], TrackKind.Jingle, InBreak: true)], EventTiming.Soft);
    Check(Wait(() => e.StoppedBreak != null, 2) && e.GetStatus().Current == null, "an ad break due while stopped: warned, not on air yet");
    Check(Wait(() => OnAir(e) == songs[3], 13), "…on air a few seconds later all the same");
    Check(Wait(() => OnAir(e) == songs[2], 8), "…all of it");
    Check(Wait(() => e.State == PlayerState.Stopped && e.GetStatus().Current == null, 8), "…then the player stops again, as the operator left it");
    e.Dispose();
}
{
    var e = NewEngine();
    PlaylistSnapshot? last = null;
    e.PlaylistChanged += snap => last = snap;
    e.ConfigureFill(null);
    e.AddFiles([songs[0]]);
    e.AddStream("http://10.255.255.1:8000/never", "Relay", 0); // a route that never answers: it stays connecting
    e.AddFiles([songs[3]]);
    Thread.Sleep(300);
    e.Play();
    Wait(() => OnAir(e) == songs[0], 3);
    Wait(() => OnAir(e) != songs[0], 10);
    if (last?.Items.FirstOrDefault(t => t.IsStream) is { } relay) e.Remove(relay.Id);
    Check(Wait(() => OnAir(e) == songs[3], 4), "a relay taken out while it connects: the next item plays, not the top of the list");
    e.Dispose();
}
{
    var e = NewEngine();
    e.AddFiles([songs[0]]);
    Thread.Sleep(200);
    e.Play();
    Wait(() => OnAir(e) == songs[0], 3);
    e.Dispose();
    Thread.Sleep(5000); // its end comes after Dispose
    Check(true, "no crash when an item ends after the engine was closed");
}

{
    // The time signal (Stop mode) taking the air 1 s into an item (the next hour's opening jingle, crossfaded in as a
    // break ending on the hour ended): it plays again after the signal, from the start, rather than being lost.
    var any = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
    var e = NewEngine();
    e.AddFiles([songs[0], songs[1]]);
    Thread.Sleep(300);
    e.Play();
    Wait(() => OnAir(e) == songs[0], 3);
    Thread.Sleep(1000);
    var post = typeof(PlayoutEngine).GetMethod("Post", any)!;
    void Run(string method) => post.Invoke(e, [new Action(() => typeof(PlayoutEngine).GetMethod(method, any)!.Invoke(e, null))]);
    Run("TakeOffAirForSignal");
    Thread.Sleep(1000);
    Run("ResumeAfterSignal");
    Wait(() => e.GetStatus().Current != null, 3);
    Check(OnAir(e) == songs[0] && e.GetStatus().Position < 2, "the time signal: an item that had only just started plays again after it");
    e.Dispose();
}

{
    // The stream's own clock: the music card stops being fed for 4 s (its output paused, as when a file read hangs):
    // the stream server still gets data all along, the status says so, the fallback file goes on after 1 s, and the
    // stream follows the card again after.
    var any = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
    var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    server.Start();
    int port = ((System.Net.IPEndPoint)server.LocalEndpoint).Port;
    long received = 0;
    var serving = Task.Run(() =>
    {
        try
        {
            using var client = server.AcceptTcpClient();
            var net = client.GetStream();
            var buffer = new byte[8192];
            var head = new List<byte>();
            while (!System.Text.Encoding.ASCII.GetString(head.ToArray()).Contains("\r\n\r\n") && net.Read(buffer, 0, 1) is 1) head.Add(buffer[0]);
            net.Write("HTTP/1.0 200 OK\r\n\r\n"u8);
            while (net.Read(buffer, 0, buffer.Length) is var n and > 0) Interlocked.Add(ref received, n);
        }
        catch (Exception) { /* the stream stopped */ }
    });
    string fallback = Audio.Make(Path.Combine(work, "fallback"), 1, seconds: 2, rate: 22050, channels: 1)[0];
    var e = NewEngine();
    var said = new List<string>();
    e.Log += m => { lock (said) said.Add(m); };
    e.AddFiles([songs[0], songs[1], songs[2], songs[3]]);
    Thread.Sleep(300);
    e.Play();
    e.StartStreaming(new StreamSettings("127.0.0.1", port, "/check", "secret", Fallback: fallback, FallbackSeconds: 1));
    bool onAir = Wait(() => e.GetStatus().Stream == StreamState.OnAir, 5);
    Thread.Sleep(1500);
    var graph = typeof(PlayoutEngine).GetField("_graph", any)!.GetValue(e)!;
    int program = (int)graph.GetType().GetProperty("Program")!.GetValue(graph)!;
    int card = ManagedBass.Mix.BassMix.ChannelGetMixer(program);
    long normalFrom = Interlocked.Read(ref received);
    Thread.Sleep(2000);
    double normalRate = (Interlocked.Read(ref received) - normalFrom) / 2.0;
    long before = Interlocked.Read(ref received);
    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
    ManagedBass.Bass.ChannelPause(card);
    bool stalled = Wait(() => e.GetStatus().StreamStalled > 0, 3);
    bool fell = Wait(() => e.GetStatus().StreamOnFallback, 3);
    Thread.Sleep(1000);
    long during = Interlocked.Read(ref received) - before;
    double duringRate = during / stopwatch.Elapsed.TotalSeconds;
    ManagedBass.Bass.ChannelPlay(card);
    bool back = Wait(() => e.GetStatus().StreamStalled == 0 && !e.GetStatus().StreamOnFallback, 3);
    Thread.Sleep(300);
    string log;
    lock (said) log = string.Join(" | ", said.Where(m => m.Contains("Stream:")));
    Check(onAir && stalled && fell && back, $"the music card stopped: the stream goes on without it, the fallback file after 1 s, then it follows the card again (on air {onAir}, stalled {stalled}, fallback {fell}, back {back})");
    Check(normalRate > 10_000 && duringRate > normalRate * 0.8,
        $"the stream server got the stream as fast while the card was stopped ({duringRate:0} bytes a second, {normalRate:0} before)");
    Check(log.Contains("it stopped for 3 s") || log.Contains("it stopped for 4 s"), "the log says for how long the card had stopped (from its last sound)");
    Check(log.Contains("no sound from the sound card") && log.Contains("fallback file is on the stream") && log.Contains("plays again"),
        $"the log says the card stopped, the fallback and the card back ({log})");
    e.StopStreaming();
    int saidBefore;
    lock (said) saidBefore = said.Count(m => m.Contains("no sound from the sound card"));
    ManagedBass.Bass.ChannelPause(card);
    Thread.Sleep(2500);
    ManagedBass.Bass.ChannelPlay(card);
    Thread.Sleep(300);
    int saidAfter;
    lock (said) saidAfter = said.Count(m => m.Contains("no sound from the sound card"));
    Check(saidAfter == saidBefore && e.GetStatus().StreamStalled == 0, "with the stream off, the card stopping isn't said as a stream problem");
    e.Dispose();
    server.Stop();
    serving.Wait(2000);
}

{
    // Auto cue: a song with 2 s of silence, 28 s of tone, a 6 s fade-out and 3 s of silence gets Cue In, Cue Out and
    // Mix from its sound, marked as auto cue's; one with cue points set by hand keeps them; off, auto cue's are left out.
    string folder = Path.Combine(work, "autocue");
    Directory.CreateDirectory(folder);
    string Song(string name, int tone = 28, string? to = null)
    {
        string file = to ?? Path.Combine(folder, name + ".wav");
        const int rate = 22050;
        var samples = new List<short>();
        for (int i = 0; i < rate * 2; i++) samples.Add(0);
        for (int i = 0; i < rate * (tone + 6); i++)
        {
            double t = i / (double)rate, gain = t < tone ? 1 : Math.Max(0, 1 - (t - tone) / 6);
            samples.Add((short)(Math.Sin(2 * Math.PI * 440 * t) * 8000 * gain));
        }
        for (int i = 0; i < rate * 3; i++) samples.Add(0);
        using var w = new BinaryWriter(File.Create(file));
        w.Write("RIFF"u8); w.Write(36 + samples.Count * 2); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(samples.Count * 2);
        foreach (var v in samples) w.Write(v);
        return file;
    }
    string auto = Song("Auto - Fades"), hand = Song("Hand - Set");
    var station = new StationSettings { CueThresholds = new CueThresholds { DetectIntro = false } };
    var thresholds = StationSettings.FromJson(station.ToJson())!.CueThresholds;
    Check(!thresholds.DetectIntro && StationSettings.FromJson("{}")!.CueThresholds.DetectIntro,
        "station settings preserve the Intro 1 detection switch and default it on for existing stations");
    var oldThresholds = StationSettings.FromJson("""{"CueThresholds":{"CueOutDbfs":-36,"MixPercent":22}}""")!.CueThresholds;
    var customThresholds = oldThresholds with
    {
        UseExplicitDbfs = true, ExplicitCueInDbfs = -22, ExplicitMixDbfs = -17, ExplicitCueOutDbfs = -31,
    };
    var explicitStation = new StationSettings { CueThresholds = customThresholds };
    Check(oldThresholds is
        { UseExplicitDbfs: false, CueOutDbfs: -36, MixPercent: 22, ExplicitCueInDbfs: -25, ExplicitMixDbfs: -15, ExplicitCueOutDbfs: -28 } &&
        StationSettings.FromJson(explicitStation.ToJson())!.CueThresholds == customThresholds,
        "station settings retain legacy values and store explicit levels independently");
    Check(AudioProbe.AnalyzeCuePoints(auto, thresholds: thresholds) is
        { Intro: null, CueIn: > 1.9 and < 2.1, Mix: > 34 and < 35.6, CueOut: > 35 and < 36.5 },
        "disabling Intro 1 detection leaves automatic Cue In, Mix and Cue Out active");
    var e = NewEngine();
    e.SetCues(hand, new CuePoints(CueIn: 0.5));
    PlaylistSnapshot? snap = null;
    e.PlaylistChanged += x => snap = x;
    e.ConfigureAutoCue(true);
    e.AddFiles([auto, hand]);
    bool made = Wait(() => e.GetCues(auto).Auto, 15);
    var c = e.GetCues(auto);
    Check(made && c.CueIn is > 1.9 and < 2.1 && c.CueOut is > 35 and < 36.5 && c.Mix is > 34 and < 35.6,
        $"auto cue: Cue In past the silence, Cue Out before it, Mix on the fade-out ({c})");
    Check(Wait(() => snap?.Items.FirstOrDefault(t => t.Path == auto)?.Cues?.Auto == true, 3), "the playlist item plays with them");
    Thread.Sleep(500);
    Check(e.GetCues(hand) == new CuePoints(CueIn: 0.5), "cue points set by hand are left as they are");
    Check(snap?.Items.FirstOrDefault(t => t.Path == hand)?.Cues?.Auto == false, "…and play with them");
    // The file fetched again, longer, under the same name: auto cue's made again for it.
    string longer = Song("longer", tone: 48, to: Path.Combine(work, "longer.wav"));
    e.ReplaceFileAsync(auto, () => File.Copy(longer, auto, overwrite: true)).Wait(5000);
    Check(Wait(() => e.GetCues(auto) is { Auto: true, CueOut: > 55 }, 15), $"a file replaced by another under its name (a longer one): auto cue's made again for it ({e.GetCues(auto)})");
    e.SetCues(auto, e.GetCues(auto) with { CueIn = 1.5 });
    Check(e.GetCues(auto) is { Auto: false, CueIn: 1.5 }, "editing auto cue's cue points makes them set by hand");
    e.SetCues(auto, CuePoints.None);
    Wait(() => e.GetCues(auto).Auto, 15);
    e.ConfigureAutoCue(false);
    Check(Wait(() => e.GetCues(auto) == CuePoints.None && snap?.Items.FirstOrDefault(t => t.Path == auto)?.Cues == null, 3),
        "auto cue off: its cue points are left out, also in the playlist");
    e.Dispose();

    string bed = Song("Explicit cue bed", tone: 8, to: Path.Combine(work, "explicit-cue-bed.wav"));
    using (var explicitEngine = NewEngine())
    {
        explicitEngine.ConfigureAutoCue(true, new CueThresholds { UseExplicitDbfs = true, DetectIntro = false });
        explicitEngine.AddItems([new ScheduledItem(bed, TrackKind.Bed)]);
        Check(Wait(() => explicitEngine.GetCues(bed) is
            { Auto: true, CueIn: > 1.9 and < 2.1, Mix: > 11.5 and < 11.8, CueOut: > 14.9 and < 15.2 }, 15),
            "explicit Auto-Cue looks ahead at a short bed and measures all three thresholds through BASS");
    }

    // The library: auto cue's never go over cue points set by hand; a station with auto cue off doesn't see them.
    var adb = LibraryDb.Open(new LibrarySettings { File = Path.Combine(work, "autocue.db") });
    LibraryScanner.Scan(adb, [folder]);
    adb.SetCues(hand, new CuePoints(CueIn: 0.5));
    adb.SetCues(hand, new CuePoints(CueIn: 2, Auto: true));
    adb.SetCues(auto, new CuePoints(CueIn: 2, CueOut: 35.7, Auto: true, FileSize: new FileInfo(auto).Length));
    LibraryDb.UseAutoCues = false;
    var offHand = adb.GetCues(hand);
    var off = adb.GetCues(auto);
    long musicRoot = adb.Categories().First(x => x.ParentId == null && x.Kind == "music").Id;
    adb.SetCategory(adb.Search(null, CategoryFilter.All).Tracks.Select(t => t.Id), musicRoot);
    var rotationOff = adb.RotationTracks([musicRoot]).First(t => t.Path == auto);
    LibraryDb.UseAutoCues = true;
    var on = adb.GetCues(auto);
    var rotationOn = adb.RotationTracks([musicRoot]).First(t => t.Path == auto);
    var synced = adb.CueChanges(null).First(x => x.Path == auto).Cues;
    adb.SetCues(auto, new CuePoints(CueIn: 2, CueOut: 35.7, Auto: true, FileSize: 12345)); // made for another file of that name
    var another = adb.GetCues(auto);
    var rotationAnother = adb.RotationTracks([musicRoot]).First(t => t.Path == auto);
    LibraryDb.UseAutoCues = false;
    Check(another == CuePoints.None && rotationAnother.CueOut == null, "the library: auto cue's made for another file of that name (another size) are left out");
    Check(offHand == new CuePoints(CueIn: 0.5), "the library: auto cue's cue points never go over ones set by hand");
    Check(off == CuePoints.None && rotationOff.CueIn == null && on is { Auto: true, CueIn: 2 } && rotationOn.CueOut == 35.7 && synced.Auto,
        $"the library: auto cue's only for a station with auto cue on, marked as such for the studios ({off}, {on})");
}

Console.WriteLine("Downloads (the news)");
{
    // A page with the link to the bulletin (as a news agency's website has it), the bulletin, and a page with no link.
    var port = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    port.Start();
    int free = ((System.Net.IPEndPoint)port.LocalEndpoint).Port;
    port.Stop();
    string bulletin = Audio.Make(Path.Combine(work, "bulletin"), 1, seconds: 3, rate: 8000, channels: 1)[0];
    int version = 1;
    using var site = new System.Net.HttpListener();
    site.Prefixes.Add($"http://127.0.0.1:{free}/");
    site.Start();
    _ = Task.Run(async () =>
    {
        while (site.IsListening)
        {
            System.Net.HttpListenerContext ctx;
            try { ctx = await site.GetContextAsync(); } catch { break; }
            string path = ctx.Request.Url!.AbsolutePath;
            byte[] body = path == "/news"
                ? System.Text.Encoding.UTF8.GetBytes($"<html><a href=\"/other.txt\">x</a><script>var f=\"http:\\/\\/127.0.0.1:{free}\\/audio\\/news-{version}.mp3\";</script></html>")
                : path == "/empty" ? "<html>nothing</html>"u8.ToArray()
                : path.StartsWith("/audio/") ? File.ReadAllBytes(bulletin) : [];
            ctx.Response.StatusCode = body.Length > 0 ? 200 : 404;
            ctx.Response.OutputStream.Write(body);
            ctx.Response.Close();
        }
    });
    string dest = Path.Combine(work, "news", "news.mp3");
    var d = new DownloadSettings { Name = "News", Source = DownloadSource.Page, Address = $"http://127.0.0.1:{free}/news", SaveAs = dest, ShortestSeconds = 1, TooOldMinutes = 60 };
    string temp = Path.Combine(work, "news-test.mp3");
    var got = Task.Run(() => Download.FetchAsync(d, temp)).GetAwaiter().GetResult();
    Check(got.Url == $"http://127.0.0.1:{free}/audio/news-1.mp3" && got.Seconds is > 2.9 and < 3.1,
        $"a page: the first link that matches (written as a page's script has it), fetched and checked ({got.Url}, {got.Seconds:0.0} s)");
    string Fails(DownloadSettings x)
    {
        try { Task.Run(() => Download.FetchAsync(x, temp)).GetAwaiter().GetResult(); return ""; }
        catch (Exception ex) { return ex.Message; }
    }
    string tooShort = Fails(new DownloadSettings { Source = DownloadSource.Link, Address = got.Url, ShortestSeconds = 10 });
    string noLink = Fails(new DownloadSettings { Source = DownloadSource.Page, Address = $"http://127.0.0.1:{free}/empty" });
    string notThere = Fails(new DownloadSettings { Source = DownloadSource.Link, Address = $"http://127.0.0.1:{free}/gone.mp3" });
    Check(tooShort.Contains("3 s") && noLink.Length > 0 && notThere.Contains("404"), $"…too short, no link on the page, not there: not taken, and why ({tooShort} | {noLink} | {notThere})");

    var at = new DownloadSettings { EveryMinutes = 0, AtMinutes = "2, 32" };
    DateTime U(int h, int m) => StationTime.ToUtc(new DateTime(2026, 11, 5, h, m, 0)); // the station's time, in UTC
    var ten40 = U(10, 40);
    Check(new DownloadSettings { EveryMinutes = 15 }.DueAfter(ten40.AddMinutes(-20), ten40) == ten40.AddMinutes(-5)
          && at.DueAfter(U(10, 31), ten40) == U(10, 32)
          && at.DueAfter(U(10, 33), ten40) == DateTime.MaxValue
          && at.DueAfter(U(9, 50), U(10, 1)) == DateTime.MaxValue
          && at.DueAfter(U(9, 30), U(10, 1)) == U(9, 32)
          && at.IntervalMinutes() == 30 && new DownloadSettings { EveryMinutes = 0, AtMinutes = "5" }.IntervalMinutes() == 60,
        "when it is due: every so many minutes, or at the minutes past the hour (the latest one gone by, if not fetched since)");

    // The computer on air fetches it into its place; the same again only counts as fresh; too old: passed over on air.
    var e = NewEngine();
    var said = new List<string>();
    e.Log += m => { lock (said) said.Add(m); };
    bool onAir = true;
    var settings = new AppSettings { Downloads = [d] };
    var alerts = new List<string>();
    var downloader = new Downloader(() => settings, () => onAir, e, (kind, text) => { lock (alerts) alerts.Add(kind + ": " + text); });
    var tick = typeof(Downloader).GetMethod("Tick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    tick.Invoke(downloader, null);
    Check(File.Exists(dest) && Download.SameFile(dest, bulletin) && !File.Exists(dest + ".download"), "the computer on air fetches it into its place");
    File.SetLastWriteTimeUtc(dest, DateTime.UtcNow.AddHours(-3));
    var standby = new Downloader(() => settings, () => false, e, (_, _) => { });
    tick.Invoke(standby, null);
    string? stale = standby.Stale(dest);
    Check(stale != null && File.GetLastWriteTimeUtc(dest) < DateTime.UtcNow.AddHours(-2),
        $"a standby computer fetches nothing, and sees by the file's time that it is too old ({stale})");
    e.Veto = standby.Stale;
    e.AddFiles([dest, songs[0]]);
    Thread.Sleep(300);
    e.Play();
    Check(Wait(() => e.GetStatus().Current?.Path == songs[0], 5), "too old: passed over on air, the next item plays");
    lock (said) Check(said.Any(m => m.Contains("Cannot play") && m.Contains("News is out of date")), "…and the log says why");
    e.Stop();
    standby.Dispose();
    // Fetched again (the computer on air, once it is due): the same file, so only its time; fresh again.
    var states = (System.Collections.IDictionary)typeof(Downloader).GetField("_states", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(downloader)!;
    states.Clear(); // as after a restart: what it knows is the file's time (too old: due)
    tick.Invoke(downloader, null);
    Check(downloader.Stale(dest) == null && File.GetLastWriteTimeUtc(dest) > DateTime.UtcNow.AddMinutes(-1), "the same file fetched again: fresh again (its time)");
    // A new bulletin while the old one is on air: not put in place under the player.
    e.Veto = downloader.Stale;
    version = 2;
    e.AddFiles([dest]);
    Thread.Sleep(300);
    e.Play();
    bool onAirNow = Wait(() => e.GetStatus().Current?.Path == dest, 5);
    bool refused = false;
    try { Task.Run(() => e.ReplaceFileAsync(dest, () => { })).GetAwaiter().GetResult(); }
    catch (FilePlayingException) { refused = true; }
    Check(onAirNow && refused, $"a file on air isn't replaced (the download waits until it isn't) (on air {onAirNow})");
    downloader.Dispose();
    e.Dispose();
    site.Stop();
    lock (alerts) Check(alerts.Count == 0, "no alert while it was fetched in time");
}

// ───────────────────────── Fillers: one, for a small gap ─────────────────────────

Console.WriteLine("Fillers (one, only for a small gap)");
{
    string Tone(string name, double seconds) => Audio.Make(Path.Combine(work, "filler-" + name), 1, seconds: seconds, rate: 8000, channels: 1)[0];
    string f2 = Tone("2s", 2), f4 = Tone("4s", 4), f10 = Tone("10s", 10);
    PlayoutEngine GapEngine(out List<PlaylistSnapshot> snaps)
    {
        var e = NewEngine();
        var list = new List<PlaylistSnapshot>();
        e.PlaylistChanged += s => { lock (list) list.Add(s); };
        snaps = list;
        e.CrossfadeSeconds = 0;
        e.OtherCrossfadeSeconds = 0;
        string[] all = [f2, f4, f10];
        int n = 0;
        e.FillerFill = () => all[n++ % all.Length];
        e.FillerGapSeconds = 60;
        return e;
    }
    int Fillers(List<PlaylistSnapshot> snaps) { lock (snaps) return snaps.Count == 0 ? 0 : snaps[^1].Items.Count(t => t.Tag == PlayoutEngine.FillerTag); }

    // An event 6 s after the song on air ends: one filler that reaches it (10 s; 2 s and 4 s don't), faded when it starts.
    {
        var e = GapEngine(out var snaps);
        e.AddFiles([songs[0], songs[1]]);
        Thread.Sleep(300);
        var due = DateTime.UtcNow.AddSeconds(4 + 6 + 0.3);
        e.ExpectedEvents = [due];
        e.Play();
        Wait(() => e.GetStatus().Current?.Tag == PlayoutEngine.FillerTag, 8);
        Check(OnAir(e) == f10, $"6 s before an event: one filler that reaches it ({Path.GetFileName(Path.GetDirectoryName(OnAir(e) ?? "") ?? "")})");
        Check(Fillers(snaps) == 1, "…only one");
        while (DateTime.UtcNow < due) Thread.Sleep(50);
        e.InsertEvent("News", [new ScheduledItem(songs[2])], EventTiming.Soft); // the schedule puts it in at its time
        Check(Wait(() => OnAir(e) == songs[2], 2), "the event starts on time: the filler fades");
        e.Dispose();
    }
    // A gap of 30 s: no filler reaches it, the next song plays.
    {
        var e = GapEngine(out var snaps);
        e.AddFiles([songs[0], songs[1]]);
        Thread.Sleep(300);
        e.ExpectedEvents = [DateTime.UtcNow.AddSeconds(4 + 30)];
        e.Play();
        Wait(() => OnAir(e) != null && OnAir(e) != songs[0], 8);
        Check(OnAir(e) == songs[1] && Fillers(snaps) == 0, "30 s before an event, no filler that long: the next song");
        e.Dispose();
    }
    // A break that ends at its time, 6 s of gap: one filler, not one after another.
    {
        var e = GapEngine(out var snaps);
        e.AddFiles([songs[0]]);
        Thread.Sleep(300);
        e.Play();
        Wait(() => OnAir(e) == songs[0], 3);
        e.InsertEvent("Ads", [new ScheduledItem(songs[3], TrackKind.Commercial)], new EventTiming(EventStart.EndAt, EndsAt: DateTime.UtcNow.AddSeconds(3.5 + 6 + 4)));
        Thread.Sleep(3000);
        Check(Fillers(snaps) == 1, $"before a break that ends at its time: one filler ({Fillers(snaps)})");
        Thread.Sleep(3000);
        Check(Fillers(snaps) <= 1, "…never a second");
        e.Dispose();
    }
}

// ───────────────────────── Settings shared by the programs ─────────────────────────

Console.WriteLine("Settings");
{
    AudioDevice[] devices = [new("Old name", "replacement"), new("Renamed device", "original")];
    Check(AudioDevice.Find(devices, "Old name", "ORIGINAL") == devices[1]
        && AudioDevice.Find(devices, "Old name", "missing-id") == devices[0]
        && AudioDevice.Find(devices, "Disconnected", "missing-id") == null,
        "audio device lookup prefers the endpoint ID, then the saved name, and leaves unresolved choices intact");
}
{
    string root = Path.Combine(work, "data-migration");
    string old = Path.Combine(root, "RadioPlayout");
    Directory.CreateDirectory(Path.Combine(old, "backups"));
    string originalDb = Path.Combine(old, "library.db");
    var users = new UserStore(LibraryDb.Open(originalDb));
    using var sqlite = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={originalDb};Pooling=False");
    sqlite.Open();
    users.Save(new SintonizaUser { Name = "Legacy operator" }, "password");
    File.WriteAllText(Path.Combine(old, "settings.json"), "{}");
    File.WriteAllText(Path.Combine(old, "backups", "saved.txt"), "backup");
    File.WriteAllText(Path.Combine(old, "playout.lock"), "");
    string Migrate() => (string)typeof(AertonnData).GetMethod("Migrate",
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [root])!;
    string data = Migrate();
    Check(data == Path.Combine(root, "Aertonn") && File.Exists(Path.Combine(data, "settings.json")) &&
        File.Exists(Path.Combine(data, "backups", "saved.txt")) && !File.Exists(Path.Combine(data, "playout.lock")),
        "Aertonn copies legacy settings and backups into its own data folder without inheriting locks");
    var copied = new UserStore(LibraryDb.Open(Path.Combine(data, "library.db")));
    Check(File.Exists(originalDb) && copied.LogIn("Legacy operator", "password") != null,
        "the library migration keeps a consistent snapshot while the original SQLite database is open");
    File.WriteAllText(Path.Combine(data, "settings.json"), "updated");
    Check(Migrate() == data && File.ReadAllText(Path.Combine(data, "settings.json")) == "updated" &&
        new BackupSettings().FolderOrDefault == Path.Combine(AppSettings.DataFolder, "backups"),
        "later starts keep the new settings and default database backups to the data folder's backups subfolder");
}
{
    var library = new LibrarySettings { File = Path.Combine(work, "broadcast-sign-in.db") };
    var users = new UserStore(LibraryDb.Open(library));
    var dj = new SintonizaUser { Name = "Second DJ", Stations = [1], Permissions = [Permission.OnAir] };
    dj.Id = users.Save(dj, "presenter password");
    var otherStation = new SintonizaUser { Name = "Other studio", Stations = [2], Permissions = [Permission.OnAir] };
    otherStation.Id = users.Save(otherStation, "password");
    users.Save(new SintonizaUser { Name = "Library operator", Permissions = [Permission.Library] }, "password");
    string folder = Path.Combine(work, "local-broadcast-sign-in");
    var signIn = new SignInPreferences(library, users, folder);
    Check(signIn.Accounts(1).Any(u => u.Id == dj.Id) && signIn.Accounts(1).All(u => u.Id != otherStation.Id && u.Can(Permission.OnAir)),
        "Broadcast settings list eligible DJs for the station");
    Check(signIn.Save(dj, false, null, 1) && signIn.Read()?.Name == dj.Name && signIn.TrySignIn(signIn.Read(), 1) == null,
        "Broadcast can prefill an account without automatic sign-in");
    Check(!signIn.Save(dj, true, "wrong password", 1) && signIn.Read()?.Token == null,
        "the selected DJ's password is required to enable automatic sign-in");
    Check(signIn.Save(dj, true, "presenter password", 1) &&
        new SignInPreferences(library, users, folder).TrySignIn(signIn.Read(), 1)?.Id == dj.Id,
        "Broadcast automatic sign-in survives a fresh session");
    string? token = signIn.Read()?.Token;
    Check(token is { Length: 64 } && users.LogInToBroadcast(dj.Id, token, 99) == null &&
        users.LogInToBroadcast(dj.Id, new string('A', 64), 1) == null,
        "Broadcast tokens require the correct credential and station access");
    signIn.Save(dj, false, null, 1);
    Check(token != null && users.LogInToBroadcast(dj.Id, token, 1) == null && signIn.Read() is { Name: "Second DJ", Token: null },
        "turning off automatic sign-in revokes the token and keeps the default account");
    signIn.Save(dj, true, "presenter password", 1);
    var changingPassword = signIn.Read();
    users.Save(dj, "new password");
    Check(changingPassword?.Token != null && signIn.TrySignIn(changingPassword, 1) == null && signIn.Read()?.Token == null,
        "a new password invalidates the old sign-in credential");
    signIn.Save(dj, true, "new password", 1);
    var saved = signIn.Read();
    dj.Permissions.Clear();
    users.Save(dj, null);
    Check(saved?.Token != null && signIn.TrySignIn(saved, 1) == null && signIn.Read()?.Token == null,
        "Broadcast checks the On air permission each time it uses the saved credential");
    Check(signIn.Save(null, false, null, 1) && signIn.Read() == null, "Broadcast can clear the default account");
}
{
    var library = new LibrarySettings { File = Path.Combine(work, "single-operator.db") };
    var users = new UserStore(LibraryDb.Open(library));
    var admin = users.LogIn("admin", "admin")!;
    var limited = new SintonizaUser { Name = "One station admin", Permissions = [Permission.Users], Stations = [1] };
    limited.Id = users.Save(limited, "test password");
    Check(users.RequiresSignIn() && !users.SetSignInRequired(false, null) && !users.SetSignInRequired(false, limited.Id),
        "database-wide sign-in defaults on and can only be disabled by an all-stations Users administrator");
    Check(users.SetSignInRequired(false, admin.Id) && !new UserStore(LibraryDb.Open(library)).RequiresSignIn(),
        "single-operator mode is saved in the library and survives reopening it");
    Check(users.SetSignInRequired(true, null) && users.RequiresSignIn() && users.LogIn(limited.Name, "test password")?.Id == limited.Id,
        "sign-in can be restored and existing accounts still work");
    users.Delete(limited.Id);
}
{
    var pro = AppSettings.Load();
    var emi = AppSettings.Load();
    emi.PlaylistItems = [new PlaylistEntry { Path = songs[0] }, new PlaylistEntry { Path = songs[1] }];
    emi.OnAirIndex = 1;
    emi.Save();
    pro.LastUser = "ana";
    AppSettings.Change(s => s.LastUser = "ana");
    var after = AppSettings.Load();
    Check(after.PlaylistItems.Count == 2 && after.OnAirIndex == 1 && after.LastUser == "ana",
        "Aertonn Production saving its settings keeps the on-air program's playlist");
    after.PlaylistItems = [];
    after.OnAirIndex = -1;
    after.Save();
}

Console.WriteLine("Translations");
{
    // A language added as a file in the settings folder's translations folder, with no new version.
    string folder = Localization.Folders[^1];
    Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, "de.json"), "{ \"Add pause\": \"Pause hinzufügen\", \"Remove\": \"\" }");
    File.WriteAllText(Path.Combine(folder, "pt.json"), "{ \"Add pause\": \"Pôr pausa\" }");
    Localization.Rescan();
    Check(Localization.Languages.Any(l => l.Code == "de" && l.Name == "Deutsch"), "a translation file in the translations folder adds its language (Deutsch)");
    Check(Localization.Languages.Count(l => l.Code == "pt") == 1, "…a built-in language is listed once");
    Localization.Load("de");
    Check(L.T("Add pause") == "Pause hinzufügen" && L.T("Remove") == "Remove", "…its texts are used; one left empty stays in English");
    Localization.Load("pt");
    Check(L.T("Add pause") == "Pôr pausa" && L.T("Edit pause") == "Editar pausa", "a file for a built-in language corrects its texts, the rest stay built in");
    var sample = new DateTime(2026, 12, 9, 17, 7, 3);
    var formats = new ClockFormats();
    Check(formats.Time(sample) == sample.ToString("T", Localization.SystemCulture)
        && formats.LongDate(sample) == sample.ToString("D", Localization.SystemCulture)
        && formats.ShortDate(sample) == sample.ToString("d", Localization.SystemCulture)
        && formats.DateForClock(sample) == formats.LongDate(sample),
        "System clock formats use the computer's regional preferences with a different interface language");
    formats.TimeFormat = ClockTimeFormat.TwelveHour;
    formats.ShortDateFormat = ClockDateFormat.Iso;
    Check(formats.Time(sample).StartsWith("5" + Localization.SystemCulture.DateTimeFormat.TimeSeparator + "07") &&
        formats.ShortDate(sample) == "2026-12-09", "12-hour and ISO date formats can be selected independently");
    formats.TimeFormat = ClockTimeFormat.Custom;
    formats.CustomTime = "HH'.'mm";
    formats.LongDateFormat = ClockDateFormat.Custom;
    formats.CustomLongDate = "MM'_'dd";
    Check(formats.Time(sample) == "17.07" && formats.DateForClock(sample) == "12_09" && formats.ShortDate(sample) == "2026-12-09",
        "a custom long date leaves the short date preference independent");
    formats.CustomTime = "%";
    Check(formats.Time(sample) == sample.ToString("T", Localization.SystemCulture), "an invalid saved custom pattern falls back to System");
    ClockFormats Migrate(string json)
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<ClockFormats>(json)!;
        old.MigrateDateFormats();
        return old;
    }
    Check(Migrate("""{"DateFormat":6}""").DateForClock(sample) == sample.ToString("d", Localization.SystemCulture)
        && Migrate("""{"DateFormat":3}""").DateForClock(sample) == "2026-12-09"
        && Migrate("""{"DateFormat":5,"CustomDate":"MM'_'dd"}""").DateForClock(sample) == "12_09",
        "the old system-short, ISO and custom selections keep their Broadcast clock appearances after upgrade");
    File.WriteAllText(Path.Combine(folder, "pt-BR.json"), "{ \"Edit pause\": \"Editar a pausa\" }");
    Localization.Rescan();
    Localization.Load("pt-BR");
    Check(L.T("Edit pause") == "Editar a pausa" && L.T("Remove") == "Remover", "a country's variant (pt-BR) takes what it doesn't have from its language (pt), not English");
    File.Delete(Path.Combine(folder, "pt-BR.json"));
    File.Delete(Path.Combine(folder, "de.json"));
    File.Delete(Path.Combine(folder, "pt.json"));
    Localization.Rescan();
    Localization.Load("en");
}

Console.WriteLine("Date pickers");
{
    var picker = new CalendarDatePicker();
    var window = new Window { Content = picker };
    var formats = new ClockFormats { ShortDateFormat = ClockDateFormat.DayFirst };
    Playout.App.Controls.ShortDatePickerConverter.Apply(formats, picker);
    picker.SelectedDate = new DateTime(2026, 12, 9);
    window.Show();
    Check(WaitUi(() => picker.Text == "09/12/2026", 2), "date pickers display the configured short date");
    picker.Text = "04/05/2026";
    Check(picker.SelectedDate == new DateTime(2026, 5, 4), "typed numeric dates use the chosen day/month order");
    picker.Text = "4/6/26";
    Check(picker.SelectedDate == new DateTime(2026, 6, 4), "abbreviated numeric dates also use the chosen day/month order");
    Playout.App.Controls.ShortDatePickerConverter.Apply(new ClockFormats
    {
        ShortDateFormat = ClockDateFormat.Custom,
        CustomShortDate = "yyyy'.'MM'.'dd",
    }, picker);
    Check(picker.Text == "2026.06.04" && picker.SelectedDate == new DateTime(2026, 6, 4),
        "changing the short format refreshes an open picker with its selected date intact");
    picker.Text = "2026.07.16";
    Check(picker.SelectedDate == new DateTime(2026, 7, 16), "the picker accepts typed custom dates");
    window.Close();
}

// ───────────────────────── The on-air program ─────────────────────────

Console.WriteLine("The station's time zone");
{
    var sample = new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);
    Check(StationTime.Use("") && StationTime.IsComputers && Math.Abs((StationTime.Now - DateTime.Now).TotalSeconds) < 2
          && StationTime.FromUtc(sample) == sample.ToLocalTime() && StationTime.ToUtc(sample.ToLocalTime()) == sample,
        "no time zone of its own: the computer's clock, exactly");
    // A zone that isn't this computer's: Kiritimati (UTC+14) is nobody's computer.
    bool known = StationTime.Use("Pacific/Kiritimati");
    var expected = DateTime.UtcNow.AddHours(14);
    Check(known && !StationTime.IsComputers && Math.Abs((StationTime.Now - expected).TotalSeconds) < 2 && StationTime.Today == expected.Date,
        $"a station on another time zone: its time and date ({StationTime.Now:yyyy-MM-dd HH:mm}, UTC {DateTime.UtcNow:HH:mm})");
    var noon = StationTime.Today.AddHours(12);
    Check(StationTime.ToUtc(noon) == DateTime.SpecifyKind(noon.AddHours(-14), DateTimeKind.Utc) && StationTime.FromUtc(StationTime.ToUtc(noon)) == noon,
        "…its times to UTC and back");
    // Sydney in spring: 02:30 on 4 October 2026 doesn't happen (the clocks go 02:00 → 03:00): 03:30 AEDT, 16:30 UTC the day before.
    StationTime.Use("Australia/Sydney");
    var spring = new DateTime(2026, 10, 4, 2, 30, 0);
    Check(StationTime.IsComputers || StationTime.ToUtc(spring) == new DateTime(2026, 10, 3, 16, 30, 0, DateTimeKind.Utc),
        $"a time the clocks skip counts as the one after the jump ({StationTime.ToUtc(spring):yyyy-MM-dd HH:mm}Z)");
    Check(!StationTime.Use("Nowhere/Atlantis") && StationTime.IsComputers && StationTime.Name == "", "a time zone this computer doesn't know: the computer's clock");
    var copy = new AppSettings();
    new StationSettings { TimeZone = "Atlantic/Azores" }.ApplyTo(copy);
    Check(copy.TimeZone == "Atlantic/Azores" && StationSettings.From(copy).TimeZone == "Atlantic/Azores", "the time zone goes with the station's settings to every studio");
    StationTime.Use("");
}

Console.WriteLine("Shows: one after the other, at the same time, live without a presenter");
{
    // Every half hour from 11:00 to 12:30, an hour each (as made by hand): one show from 11:00 to 13:30.
    var monday = DateTime.Today.AddDays(((int)DayOfWeek.Monday - (int)DateTime.Today.DayOfWeek + 7) % 7);
    var brunch = new LiveShow { Name = "Brunch", Minutes = 60,
        Slots = new[] { "11:00:00", "11:30:00", "12:00:00", "12:30:00" }.Select(t => new WeekTime { Day = DayOfWeek.Monday, Time = t }).ToList() };
    var soneca = new LiveShow { Name = "Soneca", Presenter = "Ana", Minutes = 60, Slots = [new WeekTime { Day = DayOfWeek.Monday, Time = "13:00:00" }] };
    var data = new ScheduleData { Shows = { brunch, soneca } };
    data.Normalize();
    var on = LiveShow.At(data, monday.AddHours(11).AddMinutes(45));
    Check(on is { } o && o.Show == brunch && o.End == monday.AddHours(13).AddMinutes(30), $"times one after the other are one show, until the last ends ({on?.End:HH:mm})");
    var problems = ShowCheck.Problems(data, monday, 7);
    Check(problems.Any(p => p.Contains("Brunch") && p.Contains("starts again")), "a show that starts again before it ends is said");
    Check(problems.Any(p => p.Contains("Brunch") && p.Contains("Soneca")), "two shows on at the same time are said");
    Check(problems.Any(p => p.Contains("Brunch") && p.Contains("no presenter")) && !problems.Any(p => p.Contains("Soneca") && p.Contains("no presenter")),
        "a live show without a presenter is said");
    brunch.Live = false;
    Check(!ShowCheck.Problems(data, monday, 7).Any(p => p.Contains("no presenter")) && Math.Abs(ShowCheck.LiveHours(data, monday, 7) - 1) < 0.01,
        $"an automated show needs no presenter, and isn't counted as live ({ShowCheck.LiveHours(data, monday, 7):0.#} h live)");
}

Console.WriteLine("The on-air program (a library of its own)");
{
    var settings = AppSettings.Load();
    settings.Library = new LibrarySettings { File = Path.Combine(work, "library.db") };
    settings.FillEnabled = false;
    settings.WasStandby = true; // even so: a library of its own is never standby
    settings.Mode = AutomationMode.Auto;
    settings.Crossfade = 5;
    settings.PlaylistItems = [];
    settings.OnAirIndex = -1;
    settings.WasPlaying = false;
    settings.RetainedPlayedTracks = null; // previous hour, including the recent history used by the export check
    settings.Save();
    {
        var onlineLibrary = settings.Library;
        var location = Path.Combine(work, "retry-library");
        File.WriteAllText(location, "The database folder is unavailable at startup.");
        settings.Library = new LibrarySettings { File = Path.Combine(location, "library.db") };
        const string clockPattern = "'Studio' HH:mm:ss";
        const string datePattern = "yyyy'/'MM'/'dd";
        const string shortPattern = "yyyy'.'MM'.'dd";
        var savedRoute = settings.MusicOutput;
        var disconnectedRoute = new OutputRoute("Disconnected test audio device", 4);
        settings.MusicOutput = disconnectedRoute;
        var savedAirlite = settings.Gpio.Airlite;
        var sdkPath = Path.Combine(work, "SDK with spaces", "airlite.dll");
        var editedSdkPath = Path.Combine(work, "Updated SDK", "airlite.dll");
        settings.Gpio.Airlite = new AirliteSettings
        {
            Enabled = true, SdkPath = sdkPath, Host = "192.0.2.10", ReceivePort = 19650, SendPort = 19651,
            Inputs = [new() { Kind = AirliteInputKind.Cue, Number = 5, PreviewDeck = 2 }],
            Lights = [new() { Button = 9, Cart = 5, LoadedColor = AirliteLightColor.Red }],
        };
        var screenSettings = new SettingsWindow(settings, null);
        screenSettings.Show();
        if (OperatingSystem.IsWindows())
        {
            var gpio = screenSettings.FindControl<StackPanel>("GpioPanel")!;
            var dll = gpio.GetLogicalDescendants().OfType<TextBox>().Single(box => box.PlaceholderText == "airlite.dll");
            dll.Text = editedSdkPath;
            var lightColors = gpio.GetLogicalDescendants().OfType<ComboBox>().Where(box =>
                box.ItemsSource is List<string> items && items.SequenceEqual([L.T("Off"), L.T("Red"), L.T("Green")])).ToArray();
            Check(lightColors.Length == 2, "Airlite cart mappings show separate loaded and playing color selectors");
            if (lightColors.Length == 2) lightColors[1].SelectedIndex = (int)AirliteLightColor.Green;
        }
        var formatPicker = screenSettings.FindControl<ComboBox>("ClockTimeFormatBox")!;
        var longPicker = screenSettings.FindControl<ComboBox>("LongDateFormatBox")!;
        var shortPicker = screenSettings.FindControl<ComboBox>("ShortDateFormatBox")!;
        var clockStyle = screenSettings.FindControl<ComboBox>("ClockDateStyleBox")!;
        var customTime = screenSettings.FindControl<TextBox>("CustomClockTimeBox")!;
        var timePreview = screenSettings.FindControl<TextBlock>("ClockTimePreview")!;
        var longPreview = screenSettings.FindControl<TextBlock>("LongDatePreview")!;
        var shortPreview = screenSettings.FindControl<TextBlock>("ShortDatePreview")!;
        var clockPreview = screenSettings.FindControl<TextBlock>("ClockDatePreview")!;
        var save = screenSettings.FindControl<Button>("SaveButton")!;
        void SelectDateFormat(ComboBox datePicker, ClockDateFormat format) =>
            datePicker.SelectedItem = datePicker.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, format));
        bool PreviewsDate(ComboBox picker, TextBlock preview, ClockDateFormat format, string pattern, IFormatProvider culture)
        {
            SelectDateFormat(picker, format);
            return preview.Text == StationTime.Now.ToString(pattern, culture);
        }
        var system = Localization.SystemCulture;
        Check(PreviewsDate(longPicker, longPreview, ClockDateFormat.System, "D", system)
            && PreviewsDate(shortPicker, shortPreview, ClockDateFormat.System, "d", system)
            && PreviewsDate(shortPicker, shortPreview, ClockDateFormat.DayFirst, "dd'/'MM'/'yyyy", system)
            && PreviewsDate(shortPicker, shortPreview, ClockDateFormat.MonthFirst, "MM'/'dd'/'yyyy", system)
            && PreviewsDate(shortPicker, shortPreview, ClockDateFormat.Iso, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            && PreviewsDate(longPicker, longPreview, ClockDateFormat.Long, "dddd, d MMMM yyyy", system)
            && PreviewsDate(longPicker, longPreview, ClockDateFormat.LongMonthFirst, "dddd, MMMM d, yyyy", system),
            "Screen settings updates the preview when switching between short and long date presets");
        formatPicker.SelectedIndex = (int)ClockTimeFormat.Custom;
        customTime.Text = "%";
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(screenSettings.IsVisible && timePreview.Text == "Enter a valid custom time format.",
            "Screen settings rejects a malformed custom pattern");
        customTime.Text = clockPattern;
        SelectDateFormat(longPicker, ClockDateFormat.Custom);
        SelectDateFormat(shortPicker, ClockDateFormat.Custom);
        screenSettings.FindControl<TextBox>("CustomLongDateBox")!.Text = datePattern;
        screenSettings.FindControl<TextBox>("CustomShortDateBox")!.Text = shortPattern;
        clockStyle.SelectedIndex = 1;
        Check(WaitUi(() => timePreview.Text?.StartsWith("Studio ") == true
            && longPreview.Text == StationTime.Now.ToString(datePattern, system)
            && shortPreview.Text == StationTime.Now.ToString(shortPattern, system)
            && clockPreview.Text == shortPreview.Text, 2),
            "Screen settings previews independent custom dates and the chosen Broadcast clock style");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!screenSettings.IsVisible && AppSettings.Load().Screen.ClockFormats is
            { LongDateFormat: ClockDateFormat.Custom, ShortDateFormat: ClockDateFormat.Custom, CustomTime: clockPattern,
                CustomLongDate: datePattern, CustomShortDate: shortPattern, UseShortDateOnClock: true },
            "Screen settings saves the custom formats for Broadcast");
        Check(AppSettings.Load().MusicOutput == disconnectedRoute,
            "saving unrelated settings keeps the configured device and channel pair when the device is unavailable");
        var airlite = AppSettings.Load().Gpio.Airlite;
        Check(airlite is { Enabled: true, Host: "192.0.2.10", ReceivePort: 19650, SendPort: 19651 } &&
            airlite.SdkPath == (OperatingSystem.IsWindows() ? editedSdkPath : sdkPath) &&
            airlite.Inputs is [{ Kind: AirliteInputKind.Cue, Number: 5, PreviewDeck: 2 }] &&
            airlite.Lights is [{ Button: 9, Cart: 5, LoadedColor: AirliteLightColor.Red } light] &&
            light.ColorFor(AirliteCartState.Playing) == (OperatingSystem.IsWindows() ? AirliteLightColor.Green : AirliteLightColor.Red),
            "Broadcast Settings saves Airlite's SDK path, connection and mappings across reload");
        settings.Gpio.Airlite = savedAirlite;
        settings.MusicOutput = savedRoute;
        settings.Save();
        string heartbeat = Path.Combine(Path.GetTempPath(), $"RadioPlayout-{Environment.ProcessId}.alive");
        Watchdog.StartHeartbeat();
        var noAudio = new MainWindow(int.MaxValue);
        noAudio.Show();
        Check(noAudio.FindControl<Border>("AudioUnavailableBanner")!.IsVisible
            && noAudio.FindControl<TextBlock>("AudioUnavailableText")!.Text?.Contains("Cannot open audio device") == true
            && noAudio.FindControl<Button>("AudioRecoverySettingsButton")!.IsVisible,
            "a failed audio startup keeps Broadcast open with a persistent error and Audio settings");
        DateTime before = File.GetLastWriteTimeUtc(heartbeat);
        Check(WaitUi(() => File.GetLastWriteTimeUtc(heartbeat) > before, 7),
            "an audio startup failure keeps the watchdog heartbeat alive");
        Check(noAudio.FindControl<TextBlock>("Clock")!.Text?.StartsWith("Studio ") == true &&
            noAudio.FindControl<TextBlock>("DateText")!.Text?.StartsWith(StationTime.Now.ToString(shortPattern, system)) == true,
            "Broadcast loads and shows the saved clock and date formats even without audio");

        var cueTime = noAudio.FindControl<TextBlock>("CueTime")!;
        var updateCueBadge = typeof(MainWindow).GetMethod("UpdateCueBadge",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var outroTrack = new Track(Guid.NewGuid(), songs[0], "", "Outro check", 40, Cues: new CuePoints(Outro: 30, Mix: 35, CueOut: 38));
        var status = new PlayerStatus(PlayerState.Playing, outroTrack, 32, 40, 0, 0, StreamState.Off, null, 0, MixAt: 35, PlaybackEnd: 38);
        updateCueBadge.Invoke(noAudio, [status, status.EffectiveEnd]);
        bool countsToMix = cueTime.Text == "-3";
        updateCueBadge.Invoke(noAudio, [status with { Position = 34.97 }, status.EffectiveEnd]);
        Check(countsToMix && cueTime.Text == "-0", "the Outro badge counts down to the armed Mix point");
        var terminal = status with { MixAt = null, PlaybackEnd = 40, Position = 36 };
        updateCueBadge.Invoke(noAudio, [terminal, terminal.EffectiveEnd]);
        bool countsToEnd = cueTime.Text == "-4";
        updateCueBadge.Invoke(noAudio, [terminal with { Position = 39.97 }, terminal.EffectiveEnd]);
        Check(countsToEnd && cueTime.Text == "-0", "without a segue the Outro badge counts down to the actual stop");
        var updateCueTimes = typeof(MainWindow).GetMethod("UpdateCueTimes",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var ramps = outroTrack with { Cues = new CuePoints(Intro: 5) { Intro2 = 8, Intro3 = 11 } };
        updateCueTimes.Invoke(noAudio, [status with { Current = ramps, Position = 2 }]);
        Check(noAudio.FindControl<TextBlock>("IntroTime")!.Text == "-00:03" &&
            noAudio.FindControl<TextBlock>("Intro2Time")!.Text == "-00:06" &&
            noAudio.FindControl<TextBlock>("Intro3Time")!.Text == "-00:09",
            "Broadcast shows three independent ramp countdowns when the cues are set");
        updateCueTimes.Invoke(noAudio, [status with { Current = outroTrack }]);
        var endingTime = noAudio.FindControl<TextBlock>("Remaining")!;
        var mixInfo = noAudio.FindControl<StackPanel>("MixInfo")!;
        var mixTime = noAudio.FindControl<TextBlock>("MixTime")!;
        Check(endingTime.Text == "-00:03" && !mixInfo.IsVisible &&
            noAudio.FindControl<TextBlock>("OutroTime")!.Text == "-00:00",
            "by default Remaining counts to the armed Mix without a separate Mix timer");
        updateCueTimes.Invoke(noAudio, [status with { Position = 25.5 }]);
        Check(endingTime.Text == "-00:10" && Equals(endingTime.Foreground, noAudio.FindResource("OnAir")),
            "Remaining warns in the final ten seconds before Mix");
        updateCueTimes.Invoke(noAudio, [status with { Position = 25.5, MixAt = null }]);
        Check(endingTime.Text == "-00:13" && Equals(endingTime.Foreground, noAudio.FindResource("TextMain")),
            "Remaining returns to the playback end when Mix is no longer armed");
        var noAudioSettings = (AppSettings)typeof(MainWindow).GetField("_settings",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(noAudio)!;
        noAudioSettings.Screen.SeparateMixCountdown = true;
        updateCueTimes.Invoke(noAudio, [status with { Position = 25.5 }]);
        Check(mixInfo.IsVisible && mixTime.Text == "-00:10" && endingTime.Text == "-00:13" &&
            mixTime.FontSize > endingTime.FontSize && Equals(mixTime.Foreground, noAudio.FindResource("OnAir")) &&
            Equals(endingTime.Foreground, noAudio.FindResource("TextMain")),
            "with separate timers the armed Mix is larger and takes the red warning");
        updateCueTimes.Invoke(noAudio, [status with { MixAt = null }]);
        Check(!mixInfo.IsVisible && endingTime.Text == "-00:06" && endingTime.FontSize > mixTime.FontSize &&
            Equals(endingTime.Foreground, noAudio.FindResource("OnAir")), "without an armed Mix the full-size Remaining timer warns again");
        noAudioSettings.Screen.SeparateMixCountdown = false;
        Check(!noAudio.FindControl<StackPanel>("Intro2Info")!.IsVisible && !noAudio.FindControl<StackPanel>("Intro3Info")!.IsVisible,
            "unset ramp countdowns stay hidden");

        var library = noAudio.FindControl<TrackLibraryView>("Tracks")!;
        noAudio.FindControl<ToggleButton>("LibraryTab")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var retry = library.FindControl<Button>("RetryLibraryButton")!;
        var empty = library.FindControl<TextBlock>("EmptyText")!;
        Check(WaitUi(() => retry.IsVisible && empty.Text?.Contains("Library unavailable") == true, 5),
            "Broadcast offers Retry connection after the library fails to open");
        retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!retry.IsVisible && WaitUi(() => retry.IsVisible && empty.Text?.Contains("Library unavailable") == true, 5),
            "a failed manual retry shows the error and lets the operator retry again");
        File.Delete(location);
        var recoveredDb = LibraryDb.Open(settings.Library);
        LibraryScanner.Scan(recoveredDb, [media]);
        retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(WaitUi(() => library.FindControl<ListBox>("TrackList")!.ItemCount > 0 && !retry.IsVisible && !empty.IsVisible, 5),
            "one click loads the recovered library and removes the error without restarting Broadcast");
        noAudio.Close();
        settings.Library = onlineLibrary;
        settings.Screen.ClockFormats = new();
        settings.Save();
    }
    // A live show on air now: it started 10 minutes ago, for an hour.
    var showStart = DateTime.Now.AddMinutes(-10);
    showStart = showStart.AddTicks(-(showStart.Ticks % TimeSpan.TicksPerSecond));
    var later = showStart.AddHours(-6); // an automated show then
    {
        var showDb = LibraryDb.Open(settings.Library);
        LibraryScanner.Scan(showDb, [media]); // songs in the library tab
        var stationStore = new StationStore(showDb);
        var (station, stationVersion) = stationStore.Load();
        if (station is { Crossfade: not 5 })
        {
            station.Crossfade = 5;
            stationStore.Save(station, stationVersion, "checks");
        }
        var showData = new ScheduleData { Shows = { new LiveShow { Name = "Manhãs", Presenter = "Rita", Minutes = 60, Notes = "Guest at 10:30",
            Slots = [new WeekTime { Day = showStart.DayOfWeek, Time = showStart.ToString("HH:mm:ss") }] } } };
        // An automated one some other time (it only names that part of the day).
        showData.Shows.Add(new LiveShow { Name = "Noites", Minutes = 30, Live = false, Slots = [new WeekTime { Day = later.DayOfWeek, Time = later.ToString("HH:mm:ss") }] });
        showData.Normalize();
        new ScheduleStore(showDb).Save(showData, null, "checks");
        var back = new ScheduleStore(showDb).Load().Data.Shows.FirstOrDefault();
        var backAll = new ScheduleStore(showDb).Load().Data.Shows;
        Check(back is { Presenter: "Rita", Minutes: 60, Notes: "Guest at 10:30", Live: true } && back.OnAirAt(DateTime.Now) != null
              && backAll.Any(x => x is { Name: "Noites", Live: false }),
            "a live show is kept when the schedule is saved, and is on air at its time; an automated one stays automated");
    }
    var startupUsers = new UserStore(LibraryDb.Open(settings.Library));
    var startupDj = new SintonizaUser { Name = "Startup DJ", Permissions = [Permission.OnAir] };
    startupDj.Id = startupUsers.Save(startupDj, "presenter password");
    var startupSignIn = new SignInPreferences(settings.Library, startupUsers);
    startupSignIn.Save(startupDj, true, "presenter password", CurrentStation.Id);
    {
        var firstRun = new MainWindow { Width = 1400, Height = 860 };
        var form = firstRun.FindControl<Border>("LockForm")!;
        bool showedForm = form.IsVisible;
        form.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty && form.IsVisible) showedForm = true;
        };
        firstRun.Show();
        bool signedIn = WaitUi(() => firstRun.FindControl<TextBlock>("LogoutText")?.Text?.Contains(startupDj.Name) == true, 5);
        Check(signedIn && !showedForm, "Broadcast keeps the password form hidden throughout successful automatic sign-in");
        firstRun.Close();
        Check(signedIn && startupSignIn.Read()?.Token != null,
            "closing Broadcast keeps the configured automatic sign-in credential");
    }
    if (startupSignIn.Read()?.Token is { } savedToken)
    {
        startupUsers.RevokeBroadcastLogin(startupDj.Id, savedToken);
        var expiredRun = new MainWindow { Width = 1400, Height = 860 };
        var form = expiredRun.FindControl<Border>("LockForm")!;
        bool hiddenAtStartup = !form.IsVisible;
        expiredRun.Show();
        Check(hiddenAtStartup && WaitUi(() => form.IsVisible, 5) && !expiredRun.FindControl<Button>("LogoutButton")!.IsVisible,
            "an expired automatic sign-in credential reveals the password form and leaves Broadcast locked");
        expiredRun.Close();
        startupSignIn.Save(startupDj, true, "presenter password", CurrentStation.Id);
    }
    var win = new MainWindow { Width = 1400, Height = 860 };
    win.Show();
    var engine = (PlayoutEngine)typeof(MainWindow).GetField("_engine", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(win)!;
    WaitUi(() => !engine.Standby, 10);
    Pump(40);
    Check(!win.FindControl<Border>("StandbyBanner")!.IsVisible && !engine.Standby, "it is on air (never standby with a library of its own)");
    var logout = win.FindControl<Button>("LogoutButton")!;
    Check(WaitUi(() => logout.IsVisible && win.FindControl<TextBlock>("LogoutText")?.Text?.Contains(startupDj.Name) == true, 5),
        "reopening Broadcast automatically unlocks as the selected DJ");
    logout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(WaitUi(() => !logout.IsVisible && startupSignIn.Read() is { Token: null, Name: "Startup DJ" }, 5),
        "Broadcast Log out locks the session and disables its own auto-login");
    startupSignIn.Save(null, false, null, CurrentStation.Id);
    {
        var liveSettings = (AppSettings)typeof(MainWindow).GetField("_settings",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(win)!;
        var wave = win.FindControl<Playout.App.Controls.WaveformView>("WaveMain")!;
        var rows = win.FindControl<ListBox>("Playlist")!;
        string[] previewTracks = Audio.Make(Path.Combine(work, "waveform-preview"), 3, seconds: 24);
        string longTrack = previewTracks[0];
        engine.Stop();
        engine.Clear();
        engine.AddFiles(previewTracks);
        WaitUi(() => rows.Items.OfType<PlaylistRow>().Any(r => r.Track.Path == longTrack), 5);
        var current = rows.Items.OfType<PlaylistRow>().First(r => r.Track.Path == longTrack);
        var estimateStarts = typeof(MainWindow).GetMethod("UpdateStartTimes",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        string[] actualEta = [];
        bool etaReady = WaitUi(() =>
        {
            var status = engine.GetStatus();
            estimateStarts.Invoke(win, [status]);
            var queue = rows.Items.OfType<PlaylistRow>().Where(r => !r.IsPreview).ToArray();
            actualEta = queue.Select(r => r.Eta).ToArray();
            return status.State == PlayerState.Stopped && queue.Select(r => r.Track.Path).SequenceEqual(previewTracks)
                && actualEta.SequenceEqual(["+00:00", "+00:19", "+00:38"]);
        }, 3);
        Check(etaReady, "while stopped the ETA starts from the next row and subtracts each configured crossfade"
            + $" (state {engine.State}, crossfade {engine.CrossfadeSeconds:0.##} s, ETA [{string.Join(", ", actualEta)}])");
        liveSettings.Screen.BlendWaveforms = true;
        rows.SelectedItem = rows.Items.OfType<PlaylistRow>().Last(r => r.Track.Path == previewTracks[2]);
        win.FindControl<Button>("PlayButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(WaitUi(() => engine.GetStatus().Current?.Id == current.Id, 5),
            "Play starts at the head of a fresh queue even when the last added row is selected");
        var firstWave = engine.LoadWaveformAsync(previewTracks[1]).GetAwaiter().GetResult();
        var secondWave = engine.LoadWaveformAsync(previewTracks[2]).GetAwaiter().GetResult();
        // The headless display can stop granting timer frames. Tick the waveform update while checking the live engine.
        var updateWaveforms = typeof(MainWindow).GetMethod("UpdateWaveforms",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        bool previewBeforeMix = WaitUi(() =>
        {
            var status = engine.GetStatus();
            updateWaveforms.Invoke(win, [status]);
            return status is { Current.Id: var id, MixAt: { } mix, Position: var position }
                && id == current.Id && mix > position && wave.Upcoming is { } preview && preview.Wave == firstWave;
        }, 5);
        var beforeMix = engine.GetStatus();
        Check(previewBeforeMix, $"the deck loads the upcoming waveform before crossing the Mix point " +
            $"(on air {beforeMix.Current?.Id == current.Id}, position {beforeMix.Position:0.00}, Mix {beforeMix.MixAt:0.00}, preview {wave.Upcoming != null})");
        bool PausedPreviewShows(Waveform? expected)
        {
            var status = engine.GetStatus();
            updateWaveforms.Invoke(win, [status]);
            return status.State == PlayerState.Paused && wave.Upcoming?.Wave == expected;
        }
        engine.TogglePause();
        Check(firstWave != null && WaitUi(() => PausedPreviewShows(firstWave), 5),
            "pausing keeps the upcoming waveform visible");
        var first = rows.Items.OfType<PlaylistRow>().First(r => r.Track.Path == previewTracks[1]);
        var second = rows.Items.OfType<PlaylistRow>().First(r => r.Track.Path == previewTracks[2]);
        double otherFade = engine.OtherCrossfadeSeconds;
        engine.OtherCrossfadeSeconds = 0;
        engine.SetFileTypes(new Dictionary<string, TrackKind> { [previewTracks[1]] = TrackKind.Jingle });
        engine.SetCues(previewTracks[1], new CuePoints(CueOut: 1));
        engine.Seek(current.Id, 21.5);
        Check(WaitUi(() => PausedPreviewShows(firstWave) && wave.Upcoming is { } jingle &&
            wave.LaterUpcoming.Any(w => w.Wave == secondWave && Math.Abs(w.MixAt - jingle.MixAt - 1) < 0.1), 5),
            "waveform shows the song after a short jingle before the jingle starts");
        engine.SetCues(previewTracks[1], CuePoints.None);
        engine.SetFileTypes(new Dictionary<string, TrackKind>());
        engine.OtherCrossfadeSeconds = otherFade;
        engine.Seek(current.Id, 1);
        engine.Move([second.Id], 1);
        Check(secondWave != null && WaitUi(() => PausedPreviewShows(secondWave), 5),
            "moving a different song into the next slot while paused updates the waveform preview");
        engine.Remove(second.Id);
        Check(firstWave != null && WaitUi(() => PausedPreviewShows(firstWave), 5),
            "removing the next song while paused shows its replacement");
        engine.Remove(first.Id);
        Check(WaitUi(() => PausedPreviewShows(null), 5), "the preview clears when nothing follows while paused");
        var applyScreen = typeof(MainWindow).GetMethod("ApplyScreen",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        liveSettings.Screen.HidePlaylistBitrate = true;
        applyScreen.Invoke(win, null);
        Check(win.FindControl<Grid>("PlaylistHeader")!.ColumnDefinitions[8].Width.Value == 0,
            "hiding bitrate collapses its playlist header column");
        liveSettings.Screen.HidePlaylistBitrate = false;
        liveSettings.Screen.ReduceWaveformMotion = true;
        applyScreen.Invoke(win, null);
        Check(wave.Mode == Playout.App.Controls.WaveformMode.Overview && !wave.AnimatePlayhead
            && !win.FindControl<Playout.App.Controls.WaveformView>("WaveOverview")!.IsVisible
            && wave.Upcoming == null && !wave.HasPreviousWave,
            "reduced motion gives the solo player a fixed track overview and discards the merged waveform");
        liveSettings.DeckMode = true;
        liveSettings.Screen.DeckWaveformWindowSeconds = 24;
        engine.ApplyRouting(liveSettings.Routing);
        applyScreen.Invoke(win, null);
        var deckA = win.FindControl<Playout.App.Controls.DeckPlayerView>("DeckA")!;
        var deckWave = deckA.FindControl<Playout.App.Controls.WaveformView>("ScrollingWave")!;
        Check(deckWave.WindowSeconds == 24 && wave.WindowSeconds == 10,
            "Deck and Solo use separate scrolling waveform windows");
        Check(deckWave.Mode == Playout.App.Controls.WaveformMode.Overview && !deckWave.AnimatePlayhead,
            "reduced motion also gives Deck mode a fixed waveform");
        Check(WaitUi(() =>
        {
            updateWaveforms.Invoke(win, [engine.GetStatus()]);
            return win.FindControl<Grid>("DeckPlayers")!.IsVisible && !win.FindControl<Grid>("DeckWithCover")!.IsVisible
                && deckA.FindControl<TextBlock>("TrackTitle")!.Text == current.Title
                && deckWave.SeekOnDoubleClick && deckWave.Upcoming == null;
        }, 3), "Deck mode replaces the merged solo player and keeps the current track on a seekable deck waveform");
        engine.AddFiles([previewTracks[1], previewTracks[2]]);
        var deckB = win.FindControl<Playout.App.Controls.DeckPlayerView>("DeckB")!;
        var deckC = win.FindControl<Playout.App.Controls.DeckPlayerView>("DeckC")!;
        Check(WaitUi(() =>
        {
            updateWaveforms.Invoke(win, [engine.GetStatus()]);
            var displayed = rows.Items.OfType<PlaylistRow>().Where(row => row.HasDeck).ToArray();
            return deckB.FindControl<TextBlock>("StateLabel")!.Text == "NEXT"
                && deckC.FindControl<TextBlock>("StateLabel")!.Text == "QUEUED"
                && displayed.Length == 3 && current.DeckLetter == "A"
                && displayed.Any(row => row.DeckLetter == "B" && row.IsNext && row.Track.Path == previewTracks[1])
                && displayed.Any(row => row.DeckLetter == "C" && row.Track.Path == previewTracks[2]);
        }, 3), "current, next and queued tracks all show their deck letters without manual assignments");
        var privateInstance = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var streamDeckCommand = typeof(MainWindow).GetMethod("StreamDeckCommand", privateInstance)!;
        var lockedField = typeof(MainWindow).GetField("_locked", privateInstance)!;
        bool wasLocked = (bool)lockedField.GetValue(win)!;
        bool wasEnabled = liveSettings.StreamDeckEnabled;
        System.Text.Json.Nodes.JsonNode? StreamDeck(string json) => System.Text.Json.JsonSerializer.SerializeToNode(
            streamDeckCommand.Invoke(win, [System.Text.Json.Nodes.JsonNode.Parse(json)]));
        const string playDeckB = """{"cmd":"deck","action":"play","deck":2}""";
        try
        {
            liveSettings.StreamDeckEnabled = true;
            lockedField.SetValue(win, true);
            Check(StreamDeck(playDeckB)?["ok"]?.GetValue<bool>() == false, "Stream Deck cannot start a deck while Broadcast is locked");
            lockedField.SetValue(win, false);
            Check(StreamDeck("""{"cmd":"deck","action":"play","deck":4}""")?["ok"]?.GetValue<bool>() == false &&
                StreamDeck(playDeckB)?["ok"]?.GetValue<bool>() == true &&
                WaitUi(() => engine.GetDeckStatus(1) is { IsCurrent: true } playing && playing.Track.Path == previewTracks[1], 3) &&
                StreamDeck("""{"cmd":"state"}""")?["decks"]?[1]?.GetValue<string>() == "playing",
                "Stream Deck Play starts the selected Deck B, reports its state, and rejects an invalid deck");
            liveSettings.DeckMode = false;
            Check(StreamDeck(playDeckB)?["ok"]?.GetValue<bool>() == false,
                "a Stream Deck deck-specific key cannot switch to main transport in Solo");
        }
        finally
        {
            liveSettings.StreamDeckEnabled = wasEnabled;
            lockedField.SetValue(win, wasLocked);
        }
        liveSettings.DeckMode = false;
        liveSettings.Screen.ReduceWaveformMotion = false;
        engine.ApplyRouting(liveSettings.Routing);
        applyScreen.Invoke(win, null);
        liveSettings.Screen.BlendWaveforms = false;
        engine.Stop();
        engine.Clear();
        WaitUi(() => rows.ItemCount == 0, 5);

        string external = Audio.SilentEdges(Path.Combine(work, "file-from-playlist.wav"), seconds: 26);
        var db = LibraryDb.Open(settings.Library);
        var addEntries = typeof(MainWindow).GetMethod("AddEntries",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        addEntries.Invoke(win, [new[] { new PlaylistEntry { Path = external } }, true]);
        Check(WaitUi(() => db.CueChanges(null).Any(c => c.Path == SharedPaths.ToLibrary(external) && c.Cues is { Auto: true, CueIn: > 0.9 and < 1.1 }), 5),
            "loading a playlist analyzes a file that was absent from the library");
        engine.Clear();
        WaitUi(() => rows.ItemCount == 0, 5);
    }
    {
        var list = win.FindControl<ListBox>("Playlist")!;
        var onAir = win.FindControl<Button>("OnAirButton")!;
        win.LogIn(new SintonizaUser { Name = "Playlist check", Permissions = [Permission.OnAir] });
        var viewport = new Size(800, 400);
        double slow = MainWindow.PlaylistDropStep(new Point(100, 342), viewport);
        double fast = MainWindow.PlaylistDropStep(new Point(100, 399), viewport);
        Check(slow is > 0 and < 12 && fast > 36 && MainWindow.PlaylistDropStep(new Point(100, 1), viewport) == -fast &&
            MainWindow.PlaylistDropStep(new Point(100, 200), viewport) == 0 &&
            MainWindow.PlaylistDropStep(new Point(100, 400), viewport) == 0,
            "playlist edge scrolling moves faster near the edge and stops away from it");
        engine.AddFiles(Enumerable.Range(0, 24).Select(i => songs[i % songs.Length]));
        bool loaded = WaitUi(() => list.Items.OfType<PlaylistRow>().Count(row => !row.IsPreview) == 24, 5);
        var playing = list.Items.OfType<PlaylistRow>().Where(row => !row.IsPreview).ElementAtOrDefault(7);
        if (loaded && playing != null) engine.Play(playing.Id);
        bool ready = loaded && playing != null && WaitUi(() => playing.IsPlaying, 5);
        if (ready && list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll &&
            list.Items.OfType<PlaylistRow>().FirstOrDefault(row => !row.IsPlaying && !row.IsPlayed && !row.IsPreview) is { } queued)
        {
            var format = (DataFormat<Guid[]>)typeof(MainWindow).GetField("RowDragFormat",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
            var transfer = DragHelper.Data(format, new[] { queued.Id }, queued.Title);
            void Hover(double y) => list.RaiseEvent(new DragEventArgs(DragDrop.DragOverEvent, transfer, scroll,
                new Point(scroll.Viewport.Width / 2, y), KeyModifiers.None));
            bool RowOnTop(PlaylistRow? row) => row != null && list.ContainerFromItem(row) is { } item &&
                item.TranslatePoint(default, scroll) is { } top && Math.Abs(top.Y) < 1;
            bool PlayingOnTop() => RowOnTop(playing);

            onAir.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(WaitUi(PlayingOnTop, 2), "On air aligns the actual playing row");
            double atTop = scroll.Offset.Y;
            Hover(scroll.Viewport.Height / 2);
            Check(!onAir.Classes.Contains("attention") && scroll.Offset.Y == atTop,
                "dragging a playlist row within the view preserves On air snap");
            for (int i = 0; i < 30; i++) Hover(scroll.Viewport.Height - 2);
            Check(scroll.Offset.Y == atTop, "repeated drag events do not accelerate the scroll");
            Check(WaitUi(() => onAir.Classes.Contains("attention") && scroll.Offset.Y > atTop, 2),
                "dragging at the bottom releases the snap when it scrolls farther down the playlist");
            Hover(scroll.Viewport.Height / 2);
            double offEdge = scroll.Offset.Y;
            Pump(4);
            Check(onAir.Classes.Contains("attention") && Math.Abs(scroll.Offset.Y - offEdge) < 1,
                "leaving the edge stops auto-scroll and keeps an unsnapped view");
            Hover(2);
            Check(WaitUi(() => PlayingOnTop() && !onAir.Classes.Contains("attention"), 2),
                "drag-scrolling back to the playing row restores On air snap");
            list.RaiseEvent(new DragEventArgs(DragDrop.DragLeaveEvent, transfer, scroll, default, KeyModifiers.None));
            scroll.Offset = scroll.Offset.WithY(offEdge);
            Check(WaitUi(() => onAir.Classes.Contains("attention"), 2), "scrolling away lights On air");
            scroll.Offset = scroll.Offset.WithY(atTop);
            Check(WaitUi(() => PlayingOnTop() && !onAir.Classes.Contains("attention"), 2),
                "scrolling to the same position as On air clears its highlight");
            scroll.Offset = scroll.Offset.WithY(scroll.Extent.Height - scroll.Viewport.Height);
            Pump(4);
            onAir.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(WaitUi(PlayingOnTop, 2), "On air returns to the playing row after a long scroll");
            if (list.ContainerFromItem(queued) is { } queuedItem &&
                queuedItem.TranslatePoint(new Point(150, queuedItem.Bounds.Height / 2), win) is { } pressAt &&
                scroll.TranslatePoint(new Point(170, scroll.Viewport.Height / 2), win) is { } dragAt)
            {
                int rowNumber = queued.Number;
                win.MouseDown(pressAt, MouseButton.Left);
                win.MouseMove(dragAt, RawInputModifiers.LeftMouseButton);
                double beforeWheel = scroll.Offset.Y;
                win.MouseWheel(dragAt, new Vector(0, -1), RawInputModifiers.LeftMouseButton);
                Check(WaitUi(() => scroll.Offset.Y > beforeWheel && onAir.Classes.Contains("attention"), 2),
                    "the mouse wheel scrolls the playlist with the left button held during a row drag");
                win.MouseUp(dragAt, MouseButton.Left);
                Check(WaitUi(() => queued.Number > rowNumber, 2), "the row drops into its new position after wheel scrolling");
            }
            else Check(false, "wheel drag check has a visible queued row");
            engine.TogglePause();
            bool paused = WaitUi(() => engine.State == PlayerState.Paused, 2);
            onAir.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(paused && WaitUi(() => RowOnTop(list.Items.OfType<PlaylistRow>().FirstOrDefault(row => row.IsNext)), 2),
                "On air goes to the next active row while paused");
            engine.Stop();
            bool stopped = WaitUi(() => engine.State == PlayerState.Stopped && !list.Items.OfType<PlaylistRow>().Any(row => row.IsPlaying), 2);
            onAir.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(stopped && WaitUi(() => RowOnTop(list.Items.OfType<PlaylistRow>().FirstOrDefault(row => row.IsNext)), 2),
                "On air goes to the next active row while stopped");
        }
        else Check(false, "playlist drag checks have a playing and scrollable queue");
        engine.Stop();
        engine.Clear();
        WaitUi(() => list.ItemCount == 0, 5);
    }
    {
        var pro = new StationStore(LibraryDb.Open(settings.Library));
        var (station, version) = pro.Load();
        var cartTile = (Panel)win.FindControl<Avalonia.Controls.Primitives.UniformGrid>("Cartwall")!.Children[0];
        var tile = cartTile.Children.OfType<Button>().Single();
        bool HasLabel(Button button, string name) =>
            button.GetLogicalDescendants().OfType<TextBlock>().Any(label => label.Text == name);
        string title = Path.GetFileNameWithoutExtension(songs[1]);
        station ??= StationSettings.From(settings);
        AppSettings carts = new();
        station.ApplyTo(carts);
        station.Cartwalls = carts.Cartwalls;
        station.Cartwalls[0].Carts[0].Path = songs[1];
        version = pro.Save(station, version, "Pro checks");
        Check(WaitUi(() => HasLabel(tile, title), 4), "a cart saved by Pro appears in Broadcast before its next recovery check");
        station.Cartwalls[0].Carts[0].Path = null;
        pro.Save(station, version, "Pro checks");
        Check(WaitUi(() => tile.Classes.Contains("empty"), 4), "a cart cleared by Pro disappears in Broadcast before its next recovery check");
        var db = pro.Db;
        var schedule = new ScheduleStore(db);
        var (data, scheduleVersion) = schedule.Load();
        var proWindow = new ScheduleWindow(data, media, schedule, scheduleVersion, null, settings: settings);
        proWindow.Show();
        proWindow.FindControl<TabControl>("Tabs")!.SelectedItem = proWindow.FindControl<TabItem>("CartwallsTab");
        var proTab = proWindow.FindControl<TabItem>("CartwallsTab")!;
        Button? ProTile() => (proTab.Content as Control)?.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("cart"));
        WaitUi(() => ProTile() != null, 4);
        win.LogIn(new SintonizaUser { Name = "Cart check", Permissions = [Permission.OnAir] });
        var pageField = typeof(MainWindow).GetField("_page", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var dropped = win.SetCartFile((CartwallPage)pageField.GetValue(win)!, 0, songs[1]);
        Check(WaitUi(() => dropped.IsCompletedSuccessfully && HasLabel(tile, title) &&
            ProTile() is { } proTile && HasLabel(proTile, title), 5),
            "a Broadcast cart assignment updates the open Pro editor before its recovery check");
        Check(ToolTip.GetTip(tile) == null && ProTile() is { } assignedTile && ToolTip.GetTip(assignedTile) == null,
            "assigned carts do not open a file path tooltip in Broadcast or Production");
        var wall = (CartwallPage)pageField.GetValue(win)!;
        var marker = win.SetCartMarker(wall, 0, songs[1], null, "Caller Sam");
        Check(WaitUi(() => marker.IsCompletedSuccessfully && HasLabel(tile, "Caller Sam") &&
            pro.Load().Settings?.Cartwalls.FirstOrDefault(p => p.Name == wall.Name)?.Carts[0].Marker == "Caller Sam" &&
            ProTile()?.GetLogicalDescendants().OfType<TextBlock>().Any(label => label.Text == "Caller Sam") == true, 5),
            "a Broadcast cart marker persists and appears in the open Production cartwall editor");
        var cue = cartTile.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => Equals(b.Content, "PFL"));
        Check(WaitUi(() => cue.IsEnabled, 4), "the assigned cart finishes preparing its trim before playback");
        cue.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(engine.PreviewIsOnAir && !cue.Classes.Contains("active") &&
            win.FindControl<TextBlock>("LastLog")!.Text!.Contains("Choose a separate Preview output"),
            "cart PFL also blocks the shared on-air output");
        tile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var playing = (Dictionary<(string, int, string), int>)typeof(MainWindow)
            .GetField("_playingCarts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(win)!;
        bool started = playing.TryGetValue((wall.Name, 0, songs[1]), out int cart) && engine.CartProgress(cart) != null;
        Check(started && !cue.IsEnabled, "cart PFL is disabled while that cart is on air");
        var fill = tile.GetLogicalDescendants().OfType<Playout.App.Controls.ProgressFill>().Single();
        Check(WaitUi(() => engine.State == PlayerState.Stopped && fill.Value is > 0 and < 1, 2),
            "cart-only playback advances the render-only fill while the playlist is stopped");
        var menu = new ContextMenu();
        typeof(MainWindow).GetMethod("FillCartMenu", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(win, [menu, 0]);
        menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Clear")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(started && WaitUi(() => tile.Classes.Contains("empty") &&
            !playing.ContainsKey((wall.Name, 0, songs[1])) && engine.CartProgress(cart) == null, 3) &&
            pro.Load().Settings?.Cartwalls.FirstOrDefault(p => p.Name == wall.Name)?.Carts[0].Marker == null,
            "clearing an on-air cart in Broadcast stops that cart");
        var (trimStation, trimVersion) = pro.Load();
        string softEdges = Audio.SilentEdges(Path.Combine(work, "cart-thresholds.wav"), silenceEnd: 1, edgeAmplitude: 1000);
        trimStation!.Cartwalls[0].Carts[0].Path = softEdges;
        var savedThresholds = trimStation.CueThresholds;
        trimStation.CueThresholds = new();
        trimVersion = pro.Save(trimStation, trimVersion, "Pro cart trim check");
        Check(WaitUi(() => HasLabel(tile, "cart-thresholds") && HasLabel(tile, Format.Duration(4)), 5),
            "legacy cart trim retains edges above the silence threshold");
        trimStation.CueThresholds = new() { UseExplicitDbfs = true };
        trimVersion = pro.Save(trimStation, trimVersion, "Pro cart trim check");
        Check(WaitUi(() => HasLabel(tile, Format.Duration(3)) && cue.IsEnabled, 5),
            "Broadcast refreshes the assigned cart's trim and PFL readiness after a live station threshold change");
        trimStation.Cartwalls[0].Carts[0].Path = null;
        trimStation.CueThresholds = savedThresholds;
        pro.Save(trimStation, trimVersion, "Pro cart trim check");
        proWindow.Close();
    }
    {
        var rows = win.FindControl<ListBox>("Playlist")!;
        engine.Stop();
        engine.Clear();
        // Resume marks the saved position as played. The original play time is carried in the saved item.
        engine.AddItems([new ScheduledItem(songs[0], PlayedAt: DateTime.UtcNow.AddSeconds(-5)),
            new ScheduledItem(songs[1]), new ScheduledItem(songs[2])]);
        var marked = engine.Resume(0, play: false);
        if (WaitUi(() =>
        {
            var queue = rows.Items.OfType<PlaylistRow>().Where(r => !r.IsPreview).ToArray();
            return marked.IsCompletedSuccessfully && queue.Select(r => r.Track.Path).SequenceEqual(songs.Take(3))
                && queue[0] is { IsPlayed: true, Track.PlayedAt: not null } && queue.Skip(1).All(r => !r.IsPlayed);
        }, 5))
        {
            Check(win.FindControl<TextBlock>("PlaylistInfo")!.Text?.StartsWith("2 items · Total ", StringComparison.Ordinal) == true,
                "playlist totals omit played history");
            string path = Path.Combine(work, "after-removal.m3u8");
            File.WriteAllLines(path, ["#EXTM3U", songs[0], songs[1]]);
            var removed = rows.Items.OfType<PlaylistRow>().Single(r => r.Track.Path == songs[1]);
            engine.Remove(removed.Id);
            var saved = win.SavePlaylistToFile(path);
            Check(WaitUi(() => saved.IsCompletedSuccessfully, 5) &&
                File.ReadLines(path).Where(line => !line.StartsWith('#')).SequenceEqual([songs[2]]),
                "saving immediately after Remove excludes the removed item and played history");
            engine.Clear();
            var emptied = win.SavePlaylistToFile(path);
            Check(WaitUi(() => emptied.IsCompletedSuccessfully, 5) && File.ReadLines(path).SequenceEqual(["#EXTM3U"]),
                "overwriting a playlist after Clear leaves an empty M3U8");
        }
        else Check(false, "saving after Remove: playlist files are ready");
        engine.Clear();
        WaitUi(() => rows.ItemCount == 0, 5);
    }
    {
        var db = LibraryDb.Open(settings.Library);
        const string categoryName = "File drop check";
        long category = db.AddCategory(categoryName, "Music", null);
        var tracks = win.FindControl<TrackLibraryView>("Tracks")!;
        win.FindControl<ToggleButton>("LibraryTab")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        win.LogIn(new SintonizaUser { Name = "Import check", Permissions = [Permission.OnAir, Permission.Library] });
        string CopySong(string name)
        {
            string path = Path.Combine(work, name + ".wav");
            File.Copy(songs[0], path, overwrite: true);
            return path;
        }

        bool ImportWithChoice()
        {
            FileImportWindow? dialog = null;
            if (!WaitUi(() => (dialog = win.OwnedWindows.OfType<FileImportWindow>().FirstOrDefault())?
                .FindControl<Button>("ImportButton")?.IsEnabled == true, 5) || dialog == null) return false;
            var picker = dialog.FindControl<Playout.App.Controls.CategoryPicker>("CategoryBox")!;
            bool noCategoryChosen = Equals(picker.SelectedItem, picker.Items.First());
            picker.SelectedItem = picker.Items.FirstOrDefault(x => x.ToString() == categoryName);
            dialog.FindControl<Button>("ImportButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return noCategoryChosen;
        }

        string file = CopySong("Dropped library file");
        var drop = tracks.DropIntoLibrary([file], null);
        Check(ImportWithChoice() && WaitUi(() => drop.IsCompletedSuccessfully, 5) && db.GetByPath(file)?.CategoryId == category,
            "a library drop with no category opens import choices");

        string targeted = CopySong("Dropped into category");
        var targetedDrop = tracks.DropIntoLibrary([targeted], category);
        Window? prompt = null;
        bool asks = WaitUi(() => (prompt = win.OwnedWindows.FirstOrDefault(w => w.Title == L.T("Import into category"))) != null, 5);
        prompt?.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => Equals(b.Content, L.T("Import")))?
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(asks && WaitUi(() => targetedDrop.IsCompletedSuccessfully, 5) && db.GetByPath(targeted)?.CategoryId == category,
            "a library drop targeting a category confirms before importing straight into that category");

        var rows = win.FindControl<ListBox>("Playlist")!;
        var playlistFile = CopySong("Dropped on playlist");
        var direct = win.DropIntoPlaylist([playlistFile], -1, null, null);
        Check(WaitUi(() => direct.IsCompletedSuccessfully && rows.Items.OfType<PlaylistRow>().Any(r => r.Track.Path == playlistFile)
            && db.GetByPath(playlistFile) is { CategoryId: null }, 5) && !win.OwnedWindows.OfType<FileImportWindow>().Any(),
            "by default a playlist drop queues the file and adds it to the library without a category prompt");
        engine.Clear();
        WaitUi(() => rows.ItemCount == 0, 5);

        var liveSettings = (AppSettings)typeof(MainWindow).GetField("_settings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(win)!;
        liveSettings.ImportPlaylistDrops = true;

        engine.AddFiles([songs[0], songs[1]]);
        WaitUi(() => rows.ItemCount == 2, 5);
        var anchor = rows.Items.OfType<PlaylistRow>().LastOrDefault()?.Id;
        var known = win.DropIntoPlaylist([file], 1, anchor, null);
        Check(WaitUi(() => known.IsCompletedSuccessfully && rows.Items.OfType<PlaylistRow>().ElementAtOrDefault(1)?.Track.Path == file, 5)
            && !win.OwnedWindows.OfType<FileImportWindow>().Any(), "a known file drops straight into the targeted playlist position");
        string toCategorize = CopySong("Dropped on playlist for categorizing");
        var unknown = win.DropIntoPlaylist([toCategorize], 2, anchor, null);
        Check(ImportWithChoice() && WaitUi(() => unknown.IsCompletedSuccessfully &&
            rows.Items.OfType<PlaylistRow>().ElementAtOrDefault(2)?.Track.Path == toCategorize, 5) && db.GetByPath(toCategorize)?.CategoryId == category,
            "the playlist category prompt imports a new file into the chosen category at the drop point");
        liveSettings.ImportPlaylistDrops = false;
        engine.Clear();
        WaitUi(() => rows.ItemCount == 0, 5);
    }
    engine.AddFiles([songs[0]]);
    Pump(10);
    engine.Play();
    Check(WaitUi(() => engine.State == PlayerState.Playing, 5), "it plays");
    {
        win.LogIn(new SintonizaUser { Name = "Waveform check", Permissions = [Permission.OnAir] });
        engine.TogglePause();
        WaitUi(() => engine.State == PlayerState.Paused, 2);
        var waveform = win.FindControl<Playout.App.Controls.WaveformView>("WaveOverview")!;
        var decoded = typeof(MainWindow).GetField("_remoteWave",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        bool ready = WaitUi(() => decoded.GetValue(win) != null, 3);
        double initial = engine.GetStatus().Position;

        var scrolling = win.FindControl<Playout.App.Controls.WaveformView>("WaveMain")!;
        double beforeZoom = scrolling.WindowSeconds;
        var wavePoint = scrolling.TranslatePoint(new Point(scrolling.Bounds.Width / 2, scrolling.Bounds.Height / 2), win)!.Value;
        win.MouseWheel(wavePoint, new Vector(0, -1), RawInputModifiers.None);
        Check(beforeZoom == 10 && scrolling.WindowSeconds == 12 && Math.Abs(engine.GetStatus().Position - initial) < 0.1,
            "scrolling down zooms out on the Solo waveform without moving playback");
        win.MouseWheel(wavePoint, new Vector(0, 1), RawInputModifiers.None);
        Check(scrolling.WindowSeconds == 10, "scrolling up returns to the default Solo window");

        void ClickWave(double fraction)
        {
            var point = waveform.TranslatePoint(new Point(waveform.Bounds.Width * fraction, waveform.Bounds.Height / 2), win)!.Value;
            win.MouseDown(point, MouseButton.Left);
            win.MouseUp(point, MouseButton.Left);
        }

        ClickWave(0.65);
        Pump(2);
        Check(ready && Math.Abs(engine.GetStatus().Position - initial) < 0.1, "one click on the waveform leaves playback in place");
        ClickWave(0.65);
        Check(WaitUi(() => engine.GetStatus() is { State: PlayerState.Paused, Position: > 2.45 and < 2.7 }, 2),
            "double-clicking the overview seeks forward and keeps the track paused");
        ClickWave(0.2);
        ClickWave(0.2);
        Check(WaitUi(() => engine.GetStatus() is { State: PlayerState.Paused, Position: > 0.65 and < 0.9 }, 2),
            "double-clicking to the left seeks backwards");
        engine.TogglePause();
        win.FindControl<Button>("LogoutButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    var cueMarkerField = typeof(Playout.App.Controls.WaveformView).GetField("_markers",
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    string hardStop = Audio.SilentEdges(Path.Combine(work, "hard-stop-id.wav"), silenceStart: 0, silenceEnd: 0.3);
    double savedCrossfade = engine.CrossfadeSeconds;
    engine.CrossfadeSeconds = 1;
    var hardEditor = new CueEditorWindow(SegueHost.For(engine), hardStop, "Hard-stop ID",
        new() { UseExplicitDbfs = true, JinglesKeepFadeTail = true, DetectIntro = false }, kind: TrackKind.StationId);
    _ = hardEditor.ShowFor(win);
    var hardWaveView = hardEditor.FindControl<Playout.App.Controls.WaveformView>("WaveFull")!;
    bool NoMix() => cueMarkerField.GetValue(hardWaveView) is Playout.App.Controls.CueMarkers m && !m.MixIsMarker && m.Mix == m.CueOut;
    var detect = hardEditor.FindControl<Button>("AutoButton")!;
    Check(WaitUi(() => detect.IsEnabled, 4) && NoMix(), "the cue editor draws no Mix line when only the fallback crossfade exists");
    detect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(NoMix() && cueMarkerField.GetValue(hardWaveView) is Playout.App.Controls.CueMarkers { CueOut: > 3.65 and < 3.75 },
        "cue editor Auto-detect uses the batch rules for a short hard-stop ID");
    hardEditor.Close();
    engine.CrossfadeSeconds = savedCrossfade;
    var editor = new CueEditorWindow(engine, songs[0], "check");
    _ = editor.ShowFor(win);
    Pump(20);
    var box = editor.GetLogicalDescendants().OfType<TextBox>().First(b => b.Classes.Contains("time"));
    var zoomedWave = editor.FindControl<Playout.App.Controls.WaveformView>("WaveZoom")!;
    for (int i = 0; i < 5; i++) editor.FindControl<Button>("ZoomInButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(zoomedWave.WindowSeconds == 0.5, "the cue editor can zoom in to a half-second view");
    editor.FindControl<Button>("ZoomResetButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    editor.FindControl<Button>("FwdFineButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    editor.FindControl<StackPanel>("MarkerRows")!.Children.OfType<Grid>().First().Children.OfType<Button>().First()
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(zoomedWave.WindowSeconds == 10 && box.Text == "0:00.01", "the cue editor captures a 10 ms nudge at the playhead");
    var overview = editor.FindControl<Playout.App.Controls.WaveformView>("WaveFull")!;
    var markers = typeof(Playout.App.Controls.WaveformView).GetField("_markers",
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    double? ShownCueIn(Playout.App.Controls.WaveformView waveform) =>
        (markers.GetValue(waveform) as Playout.App.Controls.CueMarkers?)?.CueIn;
    box.Focus();
    box.Text = "0:01.0";
    Check(box.IsFocused && box.Text == "0:01.0" && ShownCueIn(zoomedWave) == 1 && ShownCueIn(overview) == 1,
        "typing a valid cue moves both markers before the field loses focus or reformats");
    box.Text = "0:";
    Check(box.IsFocused && box.Text == "0:" && ShownCueIn(zoomedWave) == 1 && ShownCueIn(overview) == 1,
        "an incomplete cue timestamp leaves the last previewed position in place");
    box.Text = "0:01.0";
    Pump(5);
    double trackLength = AudioProbe.Duration(songs[0])!.Value;
    var cueStart = overview.TranslatePoint(new Point(overview.Bounds.Width / trackLength, overview.Bounds.Height - 8), editor)!.Value;
    var cueEnd = new Point(cueStart.X + overview.Bounds.Width * 0.2 / trackLength, cueStart.Y);
    editor.MouseDown(cueStart, MouseButton.Left);
    editor.MouseMove(cueEnd, RawInputModifiers.LeftMouseButton);
    editor.MouseUp(cueEnd, MouseButton.Left);
    Check(box.Text == "0:01.20", "dragging the Cue In line updates the exact time without seeking");
    var cueOutRow = editor.FindControl<StackPanel>("MarkerRows")!.Children.OfType<Grid>().Last();
    var outButtons = cueOutRow.Children.OfType<Button>().ToArray();
    cueOutRow.Children.OfType<TextBox>().Single().Text = "0:03.65";
    var previewPlayer = (PreviewPlayer)typeof(CueEditorWindow).GetField("_preview",
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(editor)!;
    outButtons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(WaitUi(() => previewPlayer.IsPlaying && previewPlayer.Position >= 3.64, 1),
        "the row play button auditions from Cue Out itself");
    Check(WaitUi(() => !previewPlayer.IsPlaying, 2), "cue audition plays through the end of the file");
    editor.FindControl<Button>("RewindButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Pump(3);
    Check(!previewPlayer.IsPlaying && previewPlayer.Position < 0.02, "rewind returns to zero and stays paused after EOF");
    void ClickPreviewWave(Playout.App.Controls.WaveformView wave, double fraction)
    {
        var point = wave.TranslatePoint(new Point(wave.Bounds.Width * fraction, wave.Bounds.Height / 2), editor)!.Value;
        editor.MouseDown(point, MouseButton.Left);
        editor.MouseUp(point, MouseButton.Left);
    }
    void PressSpace(InputElement focused)
    {
        focused.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
        focused.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space });
    }
    ClickPreviewWave(zoomedWave, 0.85);
    Check(WaitUi(() => previewPlayer.IsPlaying && previewPlayer.Position is >= 1.19 and < 1.7, 1),
        "clicking the large waveform starts the preview at Cue In after a rewind");
    box.Focus();
    PressSpace(box);
    Check(!previewPlayer.IsPlaying && box.Text == "0:01.20", "Space pauses even when a cue time field has focus");
    ClickPreviewWave(overview, 0.60);
    Check(!previewPlayer.IsPlaying && Math.Abs(previewPlayer.Position - trackLength * 0.60) < 0.05,
        "clicking the overview seeks without toggling playback");
    outButtons[2].Focus();
    PressSpace(outButtons[2]);
    Check(WaitUi(() => previewPlayer.IsPlaying, 1) && cueOutRow.Children.OfType<TextBox>().Single().Text == "0:03.65",
        "Space starts playback without activating the focused Clear button");
    Check(WaitUi(() => !previewPlayer.IsPlaying && Math.Abs(previewPlayer.Position - 3.65) < 0.01, 3),
        "the regular preview stops at Cue Out");
    editor.FindControl<Button>("PlayButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(WaitUi(() => previewPlayer.IsPlaying && previewPlayer.Position is >= 1.19 and < 1.7, 1),
        "replaying after Cue Out restarts at Cue In");
    outButtons[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    editor.FindControl<Button>("SaveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Pump(20);
    Check(editor.Saved && engine.GetCues(songs[0]).CueIn is { } cueIn && Math.Abs(cueIn - 1.2) < 0.01,
        "Edit cue points saves the dragged position");
    {
        var list = win.FindControl<ListBox>("Playlist")!;
        Check(WaitUi(() => list.ContainerFromIndex(0)?.GetVisualDescendants().OfType<Playout.App.Controls.BitrateText>()
            .Any(c => c.Text == "WAV 1411 kbps") == true, 5), "the playlist displays an existing file's format and encoded bitrate");
        Button? cue = null;
        bool found = WaitUi(() =>
        {
            cue = list.ContainerFromIndex(0)?.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => b.Classes.Contains("cue-tag") && b.IsVisible);
            return cue != null;
        }, 5);
        cue?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CueEditorWindow? fromCue = null;
        Check(found && WaitUi(() => (fromCue = win.OwnedWindows.OfType<CueEditorWindow>().FirstOrDefault(w => w.IsVisible)) != null, 5),
            "the playlist CUE button opens that row's cue editor");
        fromCue?.Close();
        Pump(5);
    }
    // From the library tab's menu, as the presenter does it (right-click a song → Edit cue points…).
    {
        win.FindControl<ToggleButton>("LibraryTab")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(10);
        var tracks = win.FindControl<TrackLibraryView>("Tracks")!;
        var trackList = tracks.GetLogicalDescendants().OfType<ListBox>().First(l => l.Name == "TrackList");
        WaitUi(() => trackList.ItemCount > 0, 20);
        Check(WaitUi(() => trackList.GetVisualDescendants().OfType<Playout.App.Controls.BitrateText>()
            .Any(c => c.Text == "WAV 1411 kbps"), 5), "the library displays encoded bitrate for existing files without a rescan");
        trackList.SelectedIndex = 0;
        Pump(5);
        var listen = win.FindControl<ListenBar>("LibraryListenBar")!;
        var pfl = listen.FindControl<Button>("ListenButton")!;
        Guid? onAir = engine.GetStatus().Current?.Id;
        pfl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(pfl.IsEnabled && engine.PreviewIsOnAir && listen.Path == null && engine.GetStatus().Current?.Id == onAir
            && win.FindControl<TextBlock>("LastLog")!.Text!.Contains("Choose a separate Preview output"),
            "Library PFL blocks the shared on-air output and leaves the transport alone");
        var libraryMenu = new ContextMenu();
        typeof(TrackLibraryView).GetMethod("BuildMenu", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(tracks, [libraryMenu]);
        var cueItem = libraryMenu.Items.OfType<MenuItem>().FirstOrDefault(m => (m.Header as string) == "Edit cue points…");
        cueItem?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        WaitUi(() => win.OwnedWindows.OfType<CueEditorWindow>().Any(w => w != editor && w.IsVisible), 5);
        var fromLibrary = win.OwnedWindows.OfType<CueEditorWindow>().FirstOrDefault(w => w != editor && w.IsVisible);
        Check(trackList.ItemCount > 0 && cueItem != null && fromLibrary != null,
            $"the library tab: Edit cue points… opens the editor ({trackList.ItemCount} songs, item {(cueItem != null ? "there" : "missing")}, last message: {win.FindControl<TextBlock>("LastLog")?.Text})");
        fromLibrary?.Close();
        Pump(5);
    }

    // The show on air: ASSISTED, and the presenter view open.
    var autoSwitch = win.FindControl<Button>("AutoSwitch")!;
    var scheduler = (Scheduler)typeof(MainWindow).GetField("_scheduler", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(win)!;
    var follow = typeof(MainWindow).GetMethod("FollowShow", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    WaitUi(() => scheduler.Loaded && scheduler.ShowAt(DateTime.Now) != null, 15);
    object? Field(string name) => typeof(MainWindow).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(win);
    var lockScreen = typeof(MainWindow).GetMethod("Lock", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    var logInOnAir = typeof(MainWindow).GetMethod("LogIn", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    var rita = new SintonizaUser { Name = "Rita", Permissions = Permission.Presenter.ToHashSet() };
    var showBar = win.FindControl<Border>("ShowBar")!;
    lockScreen.Invoke(win, null); // nobody logged in on air
    follow.Invoke(win, [DateTime.Now]); // as the screen does once a second (headless, its timer comes round rarely)
    Pump(5);
    Check(engine.Mode == AutomationMode.Auto && engine.AutoAdvance && !showBar.IsVisible, "a live show with nobody logged in on air: AUTO goes on");
    logInOnAir.Invoke(win, [rita]);
    follow.Invoke(win, [DateTime.Now]);
    Pump(5);
    Check(engine.Mode == AutomationMode.Auto && showBar.IsVisible, "…someone logs in: it asks whether they are presenting it, AUTO meanwhile");
    Check(WaitUi(() => Field("_presenter") is PresenterWindow { IsVisible: true } p && p.FindControl<Border>("HereBox")!.IsVisible, 3),
        "…and the presenter view opens, asking too");
    win.FindControl<Button>("ShowHereButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Pump(5);
    Check(engine.Mode == AutomationMode.Assisted && engine.AutoAdvance && !showBar.IsVisible, "…I'm here: ASSISTED");

    // A request taken, then put on next by the presenter, with who it is for as its note.
    Check(win.AddRequest(songs[2], "Song", "Band", "Ana", "Happy birthday", "staff") == null && win.Requests.Count == 1, "a request is taken");
    var request = win.Requests[0];
    win.AcceptRequest(request.Id);
    Check(win.Requests.Count == 0 && WaitUi(() => Field("_snapshot") is PlaylistSnapshot snap && snap.Items.Any(t => t.Path == songs[2] && t.Note == "Request from Ana: Happy birthday"), 3),
        "…the presenter puts it on next, with who it is for and the message as its note");

    // The on-air screen: the status lamps, the ON AIR sign, the desk's mic fader, big counters.
    var tick = typeof(MainWindow).GetMethod("Tick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    void Ticks() { for (int i = 0; i < 3; i++) tick.Invoke(win, null); Pump(3); }
    Ticks();
    var sign = win.FindControl<Border>("OnAirSign")!;
    var signText = win.FindControl<TextBlock>("OnAirSignText")!;
    Check(sign.IsVisible && signText.Text?.Contains("Manhãs") == true, $"the ON AIR sign is lit during the live show ({signText.Text})");
    var lamps = win.FindControl<WrapPanel>("LampPanel")!;
    var strip = win.FindControl<Grid>("ScreenStrip")!;
    var lights = win.FindControl<StackPanel>("Lights")!;
    Check(!strip.IsVisible && lights.Children.Count >= 9, $"the status lamps are in the status bar, as they were ({lights.Children.Count} lamps)");
    var onGpio = typeof(MainWindow).GetMethod("OnGpio", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    onGpio.Invoke(win, [GpioAction.MicLive, 0]);
    Ticks();
    Check(signText.Text == "MIC LIVE" && Field("_signLit") is true, "the desk's mic fader up (GPIO): MIC LIVE, and the sign's GPIO output on");
    var settings2 = (AppSettings)Field("_settings")!;
    settings2.Screen = new ScreenSettings { LampsAsPanel = true, BigCounters = true, OnAirSign = false, HiddenLamps = ["rec"] };
    typeof(MainWindow).GetMethod("ApplyScreen", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(win, null);
    Ticks();
    Check(!sign.IsVisible && Field("_signLit") is true, "the sign switched off in Settings: not shown, its GPIO output still on");
    Check(strip.IsVisible && lamps.Children.Count >= 9 && lights.Children.Count == 0, $"…or, chosen in Settings, a panel under the deck ({lamps.Children.Count} lamps)");
    Check(win.FindControl<TextBlock>("Remaining")!.FontSize >= 60, "big counters");
    // GPIO turned off with the fader up: nobody will say it came down, so it isn't MIC LIVE for ever.
    typeof(MainWindow).GetMethod("StopGpio", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(win, null);
    Check(Field("_deskMic") is false, "GPIO stopped: the desk's mic fader no longer counts as up");
    settings2.Screen = new ScreenSettings();

    // A serial port's output set to the ON AIR sign: on with the sign, off without it (not held on).
    var pins = new TestPins();
    var serial = new GpioService(pins, new GpioSettings { Enabled = true, Dtr = GpioSignal.MicLive, Rts = GpioSignal.OnAir }, poll: false);
    bool offAtStart = !pins.DtrOn;
    serial.Show(new GpioState(true, false, false, false, MicLive: true));
    bool onWithSign = pins.DtrOn && pins.RtsOn;
    serial.Show(new GpioState(true, false, false, false, MicLive: false));
    Check(offAtStart && onWithSign && !pins.DtrOn, "a serial GPIO output for the ON AIR sign follows the sign");
    serial.Dispose();

    // The presenter logs out during the show: AUTO again; back in, asked again.
    lockScreen.Invoke(win, null);
    follow.Invoke(win, [DateTime.Now]);
    Pump(3);
    Check(engine.Mode == AutomationMode.Auto && engine.AutoAdvance, "logged out during the live show: AUTO again");
    logInOnAir.Invoke(win, [rita]);
    follow.Invoke(win, [DateTime.Now]);
    Pump(3);
    bool askedAgain = showBar.IsVisible;
    // Keep AUTO, with the switch on ASSISTED by hand: AUTO really (not just said).
    autoSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Pump(2);
    win.FindControl<Button>("ShowKeepAutoButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Pump(3);
    Check(askedAgain && engine.Mode == AutomationMode.Auto && engine.AutoAdvance && !showBar.IsVisible, "…logged in again: asked again; Keep AUTO switches AUTO on, even from ASSISTED");
    // Later, from the presenter view: I'm here.
    (Field("_presenter") as PresenterWindow)?.FindControl<Button>("HereButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Pump(3);
    Check(engine.Mode == AutomationMode.Assisted, "…and I'm here from the presenter view, later: ASSISTED");

    // The show ends: AUTO again (as the screen sees it a second after the end).
    // The screen's own once-a-second update follows the show by the real clock, where it is still on: so the end is
    // shown again each time it is looked at, and the sign updated on its own.
    var signUpdate = typeof(MainWindow).GetMethod("UpdateOnAirSign", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    bool Ended()
    {
        follow.Invoke(win, [showStart.AddMinutes(60).AddSeconds(1)]);
        signUpdate.Invoke(win, [null]);
        return engine.Mode == AutomationMode.Auto && engine.AutoAdvance;
    }
    Check(WaitUi(Ended, 3), "the show is over: AUTO again");
    Check(Ended() && !sign.IsVisible, "…and the ON AIR sign goes out");
    // An ASSISTED show straight into another (the automated one), the player waiting for the presenter: AUTO, and
    // the playlist goes on (never silence nobody chose).
    follow.Invoke(win, [DateTime.Now]);
    Pump(3);
    win.FindControl<Button>("ShowHereButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    engine.AddFiles([songs[1]]);
    engine.Stop();
    WaitUi(() => engine.State == PlayerState.Stopped, 5);
    bool wasAssisted = engine.Mode == AutomationMode.Assisted;
    follow.Invoke(win, [later.AddMinutes(1)]);
    Check(wasAssisted && engine.Mode == AutomationMode.Auto && WaitUi(() => engine.State == PlayerState.Playing, 5),
        "a live show straight into another, the player stopped: AUTO, and the playlist goes on");
    engine.Stop();
    WaitUi(() => engine.State == PlayerState.Stopped, 5);
    // MANUAL: a song's ▶ puts it on air now; the song on air fades out with its button.
    autoSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    autoSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Pump(3);
    engine.AddFiles([songs[1], songs[2]]);
    var rowsById = (Dictionary<Guid, PlaylistRow>)Field("_rowsById")!;
    PlaylistRow? target = null;
    // The one just added (not one that played earlier).
    WaitUi(() => (target = rowsById.Values.FirstOrDefault(r => r.IsMusic && !r.IsPlaying && !r.IsPlayed && !r.IsPreview && r.Track.Path == songs[2])) != null, 5);
    Check(target is { ShowPlayButton: true, ShowFadeButton: false }, $"MANUAL: a song in the playlist has a ▶ ({(target == null ? "no row" : $"mode {engine.Mode}, playing {target.IsPlaying}, rows {rowsById.Count}")}; {win.FindControl<TextBlock>("LastLog")?.Text})");
    var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
    typeof(MainWindow).GetMethod("RowPlay_Click", flags)!.Invoke(win, [new Button { DataContext = target }, new RoutedEventArgs()]);
    Check(WaitUi(() => engine.GetStatus().Current?.Path == songs[2], 5), "…which puts it on air now");
    Check(WaitUi(() => target!.ShowFadeButton && !target.ShowPlayButton, 3), "…and on air it has the fade-out instead");
    typeof(MainWindow).GetMethod("RowFade_Click", flags)!.Invoke(win, [new Button { DataContext = target }, new RoutedEventArgs()]);
    Pump(5);
    Check(engine.State == PlayerState.Playing, "a double-click on ▶ doesn't fade out the song it just started (the second click is ignored)");
    Thread.Sleep(700); // not the second click of a double-click on ▶ (that is ignored: ▶ turns into fade-out there)
    typeof(MainWindow).GetMethod("RowFade_Click", flags)!.Invoke(win, [new Button { DataContext = target }, new RoutedEventArgs()]);
    Check(WaitUi(() => engine.State == PlayerState.Stopped, 8), "…which fades it out, and the player waits");
    var remoteStatus = System.Text.Json.JsonSerializer.SerializeToNode(typeof(MainWindow).GetMethod("StatusNow", flags)!.Invoke(win, null))!;
    Check(remoteStatus["waiting"]?.GetValue<bool>() == true, "the web remote says MANUAL is waiting with nothing on air");
    autoSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Pump(3);
    Check(!target!.ShowPlayButton && !target.ShowFadeButton, "AUTO: no buttons on the rows");

    // The stream by hand only with the Stream permission (a presenter without it: STREAM does nothing, and says why).
    var logIn = typeof(MainWindow).GetMethod("LogIn", flags)!;
    var mayStream = typeof(MainWindow).GetMethod("MayToggleStream", flags)!;
    logIn.Invoke(win, [new SintonizaUser { Name = "dj", Permissions = Permission.Presenter.ToHashSet() }]);
    bool djMay = (bool)mayStream.Invoke(win, null)!;
    string said = win.FindControl<TextBlock>("LastLog")?.Text ?? "";
    logIn.Invoke(win, [new SintonizaUser { Name = "tech", Permissions = [Permission.OnAir, Permission.Stream] }]);
    Check(!djMay && said.Contains("dj") && (bool)mayStream.Invoke(win, null)! && !Permission.Presenter.Contains(Permission.Stream) && Permission.All.Contains(Permission.Stream),
        $"STREAM by hand: not for a presenter without the Stream permission ({said}); yes with it; admins have it");
    // What plays next is read into memory ahead (a share that stops answering while it plays is never heard).
    {
        autoSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (engine.State != PlayerState.Playing) engine.Play();
        engine.AddFiles([songs[3]]);
        var cache = typeof(PlayoutEngine).GetField("_cache", flags)!.GetValue(engine)!;
        var ready = cache.GetType().GetMethod("Ready")!;
        // The item after the one on air, as the screen last had it from the engine.
        string? NextPath() => Field("_snapshot") is PlaylistSnapshot snap && snap.NextId is { } id ? snap.Items.FirstOrDefault(t => t.Id == id)?.Path : null;
        bool read = WaitUi(() => NextPath() is { } path && ready.Invoke(cache, [SharedPaths.ToLocal(path)]) != null, 10);
        bool inMemory = WaitUi(() => typeof(PlayoutEngine).GetField("_preload", flags)!.GetValue(engine) != null
                                      && typeof(PlayoutEngine).GetField("_preloadInMemory", flags)!.GetValue(engine) is true, 5);
        Check(read && inMemory, $"the next item is read into memory ahead, and opened from it (read {read}, from memory {inMemory}, next {Path.GetFileName(NextPath() ?? "")})");
        // The share stops answering (the file isn't there now): the next item plays all the same, from memory.
        if (NextPath() is { } nextPath)
        {
            string away = nextPath + ".away";
            Pump(20); // the waveform read (started with it) done
            try { File.Move(nextPath, away); }
            catch (IOException ex) { Check(false, $"…its file couldn't be moved away for the check: {ex.Message}"); away = ""; }
            if (away.Length > 0)
            try
            {
                engine.Next();
                bool plays = WaitUi(() => engine.GetStatus() is { State: PlayerState.Playing, Current: { } on } && on.Path == nextPath, 8);
                WaitUi(() => engine.GetStatus().Position > 0, 3); // the sound card's delay before it is heard
                var st = engine.GetStatus();
                Check(plays && st.State == PlayerState.Playing && st.Current?.Path == nextPath && st.Position > 0,
                    $"…and plays from it with its file gone (a share that stopped answering): {st.State}, {Path.GetFileName(st.Current?.Path ?? "")} at {st.Position:0.0} s");
            }
            finally { File.Move(away, nextPath); }
        }
    }
    var updateClock = typeof(MainWindow).GetMethod("UpdateClock", flags)!;
    var hourStart = new DateTime(2026, 12, 7, 9, 0, 0);
    var clockFormats = ((AppSettings)typeof(MainWindow).GetField("_settings", flags)!.GetValue(win)!).Screen.ClockFormats;
    var clock = win.FindControl<TextBlock>("Clock")!;
    var toHour = win.FindControl<TextBlock>("TopOfHourText")!;
    updateClock.Invoke(win, [hourStart.AddMilliseconds(-50), true]);
    Check(toHour.Text == "-00:01" && clock.Text == clockFormats.Time(hourStart.AddMilliseconds(-50)),
        "the station clock and top-of-hour countdown show the same last second of the hour");
    updateClock.Invoke(win, [hourStart, false]);
    Check(toHour.Text == "-60:00" && clock.Text == clockFormats.Time(hourStart),
        "the station clock and top-of-hour countdown roll over together");

    var showRows = typeof(MainWindow).GetMethod("ShowRows", flags)!;
    var now = StationTime.Now;
    var upcomingHour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0).AddHours(1);
    var tag = PlanPlayer.Tag(upcomingHour, false);
    var firstOfHour = new PlaylistRow(new Track(Guid.NewGuid(), songs[0], "", "one", 4, TrackKind.Music) { Tag = tag });
    var after = new PlaylistRow(new Track(Guid.NewGuid(), songs[1], "", "two", 4, TrackKind.Music) { Tag = tag });
    showRows.Invoke(win, [new List<PlaylistRow> { firstOfHour, after }]);
    bool markedWithoutEstimates = firstOfHour.HasHourMark && !after.HasHourMark;
    string[] RemoteHourMarks()
    {
        var status = win.Status();
        if (!WaitUi(() => status.IsCompletedSuccessfully, 2)) return [];
        using var json = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(status.Result));
        return json.RootElement.GetProperty("next").EnumerateArray().Select(row => row.GetProperty("hourMark").GetString() ?? "").ToArray();
    }
    Check(RemoteHourMarks().SequenceEqual([firstOfHour.HourMark, ""]),
        "the web remote puts the planned hour divider on the same initial row as Broadcast");
    showRows.Invoke(win, [new List<PlaylistRow> { after }]);
    Check(markedWithoutEstimates && after.HasHourMark && firstOfHour.HourMark == after.HourMark,
        "planned hour dividers survive without ETAs and move to the next row if the first row is removed");
    after.Track = after.Track with { Tag = PlanPlayer.Tag(upcomingHour.AddHours(-2), false) };
    showRows.Invoke(win, [new List<PlaylistRow> { after }]);
    Check(!after.HasHourMark && RemoteHourMarks().SequenceEqual([""]),
        "an expired hour divider disappears from Broadcast and the web remote without changing the system clock");
    var priorHour = upcomingHour.AddHours(-2);
    firstOfHour.IsPlayed = after.IsPlayed = true;
    firstOfHour.StartAt = priorHour;
    after.StartAt = priorHour.AddSeconds(25);
    showRows.Invoke(win, [new List<PlaylistRow> { firstOfHour, after }]);
    bool inHistory = firstOfHour.HasHourMark && !after.HasHourMark && RemoteHourMarks().Length == 0;
    showRows.Invoke(win, [new List<PlaylistRow> { after }]);
    Check(inHistory && !after.HasHourMark, "the expired hour divider remains with its played row until that row leaves history");

    var handleClosing = typeof(Window).GetMethod("HandleClosing", flags)!;
    bool CloseFromTitleBar() => (bool)handleClosing.Invoke(win, [WindowCloseReason.WindowClosing])!;
    Check(CloseFromTitleBar() && WaitUi(() => win.OwnedWindows.Any(w => w.Title == "Close Broadcast?"), 2),
        "the Broadcast title-bar close asks for confirmation");
    var closePrompt = win.OwnedWindows.FirstOrDefault(w => w.Title == "Close Broadcast?");
    closePrompt?.GetLogicalDescendants().OfType<Button>().First(b => b.IsCancel).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(WaitUi(() => win.IsVisible && Field("_exitPromptOpen") is false, 2),
        "cancelling the close leaves Broadcast running");
    CloseFromTitleBar();
    var confirmClose = win.OwnedWindows.FirstOrDefault(w => w.Title == "Close Broadcast?");
    confirmClose?.GetLogicalDescendants().OfType<Button>().First(b => Equals(b.Content, "Close Broadcast"))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(WaitUi(() => !win.IsVisible, 2), "explicitly confirming closes Broadcast");
    if (win.IsVisible) win.Close();
    Pump(10);
}

// ───────────────────────── A restart ─────────────────────────

Console.WriteLine("A restart (yesterday's playlist saved, a daily playlist for every hour)");
{
    // Songs long enough for an hour of them, in their own folder and library.
    string restartMedia = Path.Combine(work, "restart");
    var tracks = Audio.Make(restartMedia, 12, seconds: 150, rate: 8000, channels: 1);
    var settings = AppSettings.Load();
    settings.Library = new LibrarySettings { File = Path.Combine(work, "restart.db") };
    var db = LibraryDb.Open(settings.Library);
    LibraryScanner.Scan(db, [restartMedia]);
    long music = db.Categories().First(c => c.Role == "music").Id;
    db.SetFolderCategory(restartMedia, music);
    var store = new ScheduleStore(db);
    var everyHour = Enum.GetValues<DayOfWeek>().SelectMany(d => Enumerable.Range(0, 24).Select(h => new WeekTime { Day = d, Time = $"{h:00}:00:00" })).ToList();
    var data = new ScheduleData
    {
        Templates = { new PlaylistTemplate { Name = "Hits", Slots = everyHour,
            Lines = Enumerable.Range(0, 12).Select(_ => new TemplateLine { Source = LineSource.Category, CategoryId = music, CategoryName = "Music", Kind = "music" }).ToList() } },
    };
    data.Normalize();
    store.Save(data, null, "checks");
    // Closed yesterday: 50 played, 3 jingles still to play.
    settings.PlaylistItems = Enumerable.Range(0, 50).Select(i => new PlaylistEntry { Path = tracks[i % tracks.Length], PlayedAt = DateTime.UtcNow.AddDays(-1).AddMinutes(i * 3) })
        .Concat(Enumerable.Range(0, 3).Select(i => new PlaylistEntry { Path = tracks[i], Kind = TrackKind.Jingle })).ToList();
    settings.OnAirIndex = 49;
    settings.WasPlaying = true;
    settings.Mode = AutomationMode.Auto;
    settings.ResumeOnStart = true;
    settings.FillEnabled = false;
    settings.WasStandby = false;
    settings.Save();
    foreach (var file in new[] { "settings.json", "running" }.Select(f => Path.Combine(AppSettings.DataFolder, f)).Where(File.Exists))
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-1));
    // The copy of the schedule the last check's window kept is another library's (with a show on air now): not this one's.
    foreach (var copy in new[] { "schedule-cache.json", "schedule-cache.json.bak" }.Select(f => Path.Combine(AppSettings.DataFolder, f)).Where(File.Exists))
        File.Delete(copy);

    var started = DateTime.Now;
    var win = new MainWindow { Width = 1400, Height = 860 };
    win.Show();
    var engine = (PlayoutEngine)typeof(MainWindow).GetField("_engine", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(win)!;
    var tick = typeof(MainWindow).GetMethod("Tick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    var now = DateTime.Now;
    string thisHour = PlanPlayer.Tag(new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0), false)[..18];
    bool OnAirFromPlan() => engine.GetStatus().Current?.Tag?.StartsWith(thisHour) == true;
    while (!OnAirFromPlan() && (DateTime.Now - started).TotalSeconds < 30)
    {
        Dispatcher.UIThread.RunJobs();
        tick.Invoke(win, null); // the screen's update (the headless timer seldom fires)
        Thread.Sleep(200);
    }
    double seconds = (DateTime.Now - started).TotalSeconds;
    Check(OnAirFromPlan() && seconds < 15, $"the hour now, from the daily playlist, is on air by itself ({seconds:0.0} s after the start)");
    Pump(20);
    var rows = (List<PlaylistRow>)typeof(MainWindow).GetField("_order", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(win)!;
    Check(rows.Count(r => r.IsPlayed) <= 10, $"yesterday's history isn't all put back ({rows.Count(r => r.IsPlayed)} played rows)");
    Check(rows.Any(r => r.IsPlaying && r.Track.Tag?.StartsWith(thisHour) == true), "the screen shows it on air");
    win.Close();
    Pump(10);
}

// ───────────────────────── The library's list: every song ─────────────────────────

Console.WriteLine("The library's list shows every song of a category, not the first 1000");
{
    string file = Path.Combine(work, "big.db");
    var bdb = LibraryDb.Open(new LibrarySettings { File = file });
    long music = bdb.Categories().First(c => c.ParentId == null && c.Kind == "music").Id;
    long pop = bdb.AddCategory("Pop", "music", null, music), extra = bdb.AddCategory("Extra", "music", null, music);
    using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={file}"))
    {
        c.Open();
        using var tx = c.BeginTransaction();
        var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO tracks (path, file_size, file_modified, title, artist, album, genre, duration, category_id, added_at, updated_at, search) "
                          + "VALUES ($p, 1, '2026-01-01', $t, $a, '', '', 200, $c, '2026-01-01', '2026-01-01', $s)";
        var p = cmd.Parameters.Add("$p", Microsoft.Data.Sqlite.SqliteType.Text);
        var t = cmd.Parameters.Add("$t", Microsoft.Data.Sqlite.SqliteType.Text);
        var a = cmd.Parameters.Add("$a", Microsoft.Data.Sqlite.SqliteType.Text);
        var cat = cmd.Parameters.Add("$c", Microsoft.Data.Sqlite.SqliteType.Integer);
        var se = cmd.Parameters.Add("$s", Microsoft.Data.Sqlite.SqliteType.Text);
        for (int i = 0; i < 40000; i++)
        {
            p.Value = $"/music/{i:00000}.mp3"; t.Value = $"Song {i:00000}"; a.Value = $"Artist {i / 10:0000}";
            cat.Value = i < 35000 ? pop : music; se.Value = $"artist {i / 10:0000} song {i:00000}";
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
    var popIds = bdb.Search(null, new CategoryFilter(pop), null).Tracks.Select(x => x.Id).ToList();
    bdb.SetAlsoIn(popIds.Where((_, i) => i % 7 == 0), extra, true);
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var page = bdb.Search(null, new CategoryFilter(pop), null);
    watch.Stop();
    Check(page.Tracks.Count == 35000 && page.Total == 35000, $"a category of 35000 songs shows them all ({page.Tracks.Count} of {page.Total})");
    Check(page.Tracks.Count(x => x.AlsoIn.Contains(extra)) == 5000, $"the other categories they are in are read for all of them ({page.Tracks.Count(x => x.AlsoIn.Contains(extra))} in Extra too)");
    Check(watch.Elapsed < TimeSpan.FromSeconds(5), $"in a moment ({watch.ElapsedMilliseconds} ms)");
    var all = bdb.Search(null, CategoryFilter.All, null);
    Check(all.Tracks.Count == 40000, $"the whole library shows every song ({all.Tracks.Count})");
    var few = bdb.Search("song 00126", CategoryFilter.All, null);
    Check(few.Tracks.Count == 1 && few.Tracks[0].Title == "Song 00126" && few.Tracks[0].AlsoIn.Contains(extra),
        $"a search shows only what matches, with its other categories ({few.Tracks.Count} found)");
    var limited = bdb.Search(null, new CategoryFilter(pop), 30);
    Check(limited.Tracks.Count == 30 && limited.Total == 35000, $"with a limit (the web remote's search): that many, and how many match ({limited.Tracks.Count} of {limited.Total})");

    // The list itself: every song there, Ctrl+A selects them all, and the library read again (an edit, a scan, another
    // studio's change) keeps them selected without holding up the program.
    var service = new LibraryService();
    _ = service.OpenAsync(new LibrarySettings { File = file });
    var view = new TrackLibraryView();
    var window = new Window { Content = view, Width = 900, Height = 600 };
    window.Show();
    view.Attach(service);
    var listBox = view.GetLogicalDescendants().OfType<ListBox>().First(l => l.Name == "TrackList");
    Check(WaitUi(() => listBox.ItemCount == 40000, 30), $"the list shows the whole library ({listBox.ItemCount})");
    listBox.SelectAll();
    Pump(2);
    Check(listBox.SelectedItems?.Count == 40000, $"Ctrl+A selects every song ({listBox.SelectedItems?.Count})");
    var before = listBox.ItemsSource;
    var reload = System.Diagnostics.Stopwatch.StartNew();
    service.NotifyChanged();
    bool reloaded = WaitUi(() => !ReferenceEquals(listBox.ItemsSource, before) && listBox.ItemCount == 40000 && listBox.SelectedItems?.Count == 40000, 60);
    reload.Stop();
    Check(reloaded && reload.Elapsed < TimeSpan.FromSeconds(5), $"read again with all of them selected: still selected, in a moment ({reload.ElapsedMilliseconds} ms)");
    window.Close();
    Pump(5);
}

// ───────────────────────── The hour's targets ─────────────────────────

Console.WriteLine("Hour templates' targets (at least, at most, in a row)");
{
    var tdb = LibraryDb.Open(new LibrarySettings { File = Path.Combine(work, "targets.db") });
    string folder = Path.Combine(work, "targets");
    // These long test tones supply durations for the schedule. Cue analysis is covered by the import checks.
    foreach (string song in Audio.Make(folder, 24, seconds: 200, rate: 8000, channels: 1)) tdb.Refresh(song);
    long music = tdb.Categories().First(c => c.ParentId == null && c.Kind == "music").Id;
    long pop = tdb.AddCategory("Pop", "music", null, music), portugal = tdb.AddCategory("Portugal", "music", null, music);
    var all = tdb.Search(null, CategoryFilter.All).Tracks.OrderBy(t => t.Id).ToList();
    tdb.SetCategory(all.Take(6).Select(t => t.Id), portugal); // 6 of 24: about one in four by chance
    tdb.SetCategory(all.Skip(6).Select(t => t.Id), pop);
    var portugueseIds = all.Take(6).Select(t => t.Id).ToHashSet();
    var hour = DateTime.Today.AddDays(2).AddHours(10);
    var options = new PlaylistGenerator.Options(0, 0, TimeSpan.FromHours(3), TimeSpan.FromMinutes(30));
    (List<PlanItem> Items, List<string> Problems) Make(params HourTarget[] targets)
    {
        var template = new PlaylistTemplate { Name = "Hits", Lines = [new TemplateLine { CategoryId = music, CategoryName = "Music", Kind = "music" }],
            Slots = [new WeekTime { Day = hour.DayOfWeek, Time = "10:00:00" }], Targets = targets.ToList() };
        var data = new ScheduleData { Templates = { template } };
        data.Normalize();
        var generator = new PlaylistGenerator(tdb, data, options);
        var (_, items, problems) = generator.Generate(hour);
        return (items.Where(i => !i.Optional).ToList(), problems.Concat(generator.Missed).ToList());
    }
    int Portuguese(List<PlanItem> items) => items.Count(i => i.TrackId is { } id && portugueseIds.Contains(id));
    int Run(List<PlanItem> items) => items.Aggregate((Best: 0, Now: 0), (r, i) => i.TrackId is { } id && portugueseIds.Contains(id) ? (Math.Max(r.Best, r.Now + 1), r.Now + 1) : (r.Best, 0)).Best;
    var least = Make(new HourTarget { Kind = TargetKind.AtLeast, Count = 5, CategoryId = portugal, CategoryName = "Portugal" });
    Check(Portuguese(least.Items) >= 5 && least.Problems.Count == 0, $"at least 5 Portuguese songs in the hour: {Portuguese(least.Items)} of {least.Items.Count}");
    var most = Make(new HourTarget { Kind = TargetKind.AtMost, Count = 1, CategoryId = portugal, CategoryName = "Portugal" });
    Check(Portuguese(most.Items) <= 1 && most.Items.Count >= 12, $"at most 1: {Portuguese(most.Items)} of {most.Items.Count}");
    var row = Make(new HourTarget { Kind = TargetKind.AtLeast, Count = 6, CategoryId = portugal, CategoryName = "Portugal" },
        new HourTarget { Kind = TargetKind.InRow, Count = 1, CategoryId = portugal, CategoryName = "Portugal" });
    Check(Portuguese(row.Items) >= 6 && Run(row.Items) <= 1, $"at least 6 and never two in a row: {Portuguese(row.Items)}, at most {Run(row.Items)} in a row");
    // One more song (Fill on air, Replace in Daily playlists): the hour isn't being made, so an at-least doesn't take over.
    {
        var template = new PlaylistTemplate { Name = "Hits", Lines = [new TemplateLine { CategoryId = music, CategoryName = "Music", Kind = "music" }],
            Slots = [new WeekTime { Day = hour.DayOfWeek, Time = "10:00:00" }],
            Targets = [new HourTarget { Kind = TargetKind.AtLeast, Count = 6, CategoryId = portugal, CategoryName = "Portugal" }] };
        var data = new ScheduleData { Templates = { template } };
        data.Normalize();
        var generator = new PlaylistGenerator(tdb, data, options);
        var picks = Enumerable.Range(0, 6).Select(i => generator.Another(template.Lines[0], template.Lines[0], hour.AddMinutes(4 * i), [], template)).OfType<PlanItem>().ToList();
        Check(picks.Count == 6 && Portuguese(picks) < 6, $"one more song (Fill, Replace): not only from the at-least category ({Portuguese(picks)} of {picks.Count})");
    }
    var tooMany = Make(new HourTarget { Kind = TargetKind.AtLeast, Count = 12, CategoryId = portugal, CategoryName = "Portugal" });
    Check(tooMany.Problems.Any(p => p.Contains("Portugal") && p.Contains("at least 12")), $"a target the library can't meet is said ({string.Join("; ", tooMany.Problems)})");

    // The music report (Aertonn Production → Library → Music report): an hour made to its target, counted; what played most;
    // the songs not played for a while.
    {
        // Yesterday at 10: an hour gone by, with five Portuguese songs in it (its target: at least 5).
        var past = DateTime.Today.AddDays(-1).AddHours(10);
        var target = new HourTarget { Kind = TargetKind.AtLeast, Count = 5, CategoryId = portugal, CategoryName = "Portugal" };
        var template = new PlaylistTemplate { Name = "Hits", Lines = [new TemplateLine { CategoryId = music, CategoryName = "Music", Kind = "music" }],
            Slots = [new WeekTime { Day = past.DayOfWeek, Time = "10:00:00" }], Targets = [target] };
        var data = new ScheduleData { Templates = { template } };
        data.Normalize();
        var played = all.Take(3).Select(t => t.Path).Concat([all[0].Path, all[0].Path]).Select((path, n) =>
            new AsRunEntry(past.AddMinutes(4 * n), past.AddMinutes(4 * n + 3), "Music", "playlist", "", "", "Check", Path.GetFileNameWithoutExtension(path), "", "", "", "", "", path)).ToList();
        AsRunDb.Add(tdb, played);
        var report = MusicReport.Make(tdb, data, past.Date, past.Date);
        Check(report.Plays == 5 && report.Songs.FirstOrDefault()?.Count == "3" && report.Categories.Any(c => c.Text.Contains("Portugal")),
            $"the music report: the songs played most, from the as-run log, and each category's share ({report.Plays} plays; {string.Join(", ", report.Categories.Select(c => c.Text))})");
        Check(report.Targets.Count == 1 && report.Targets[0].Text.Contains("1 of 1"), $"…how many hours kept each target ({string.Join("; ", report.Targets.Select(t => $"{t.Count} {t.Text}"))})");
        var (songCount, playCount, playLines) = MusicReport.SongPlays(tdb, Path.GetFileNameWithoutExtension(all[0].Path).ToUpperInvariant(), past.Date, past.Date);
        Check(songCount == 1 && playCount == 3 && playLines.Count == 4 && playLines[0].IsSong && playLines[1].When.Contains(past.AddMinutes(16).ToString("HH:mm")),
            $"…when a song played, found by its name, the latest first ({songCount} songs, {playCount} plays: {string.Join(" | ", playLines.Select(l => $"{l.When} {l.Text}"))})");
        var (rested, lines) = MusicReport.NotPlayed(tdb, pop, 30, StationTime.Now);
        Check(rested == 18 && lines.All(l => l.Count == L.T("never")), $"…and the songs of a category not played for a while ({rested})");
    }
}

// ───────────────────────── The ERC quotas and an even rotation ─────────────────────────

Console.WriteLine("The ERC quotas don't wear out the few songs of a category that help them");
{
    // A Portuguese category of old songs and 3 foreign ones: the hour has its Portuguese music, the recent share is
    // short, so a Portuguese song would bring it down. The foreign songs were picked each time they had rested
    // (6 times as often as the others on a station); now only when their turn comes.
    var tdb = LibraryDb.Open(new LibrarySettings { File = Path.Combine(work, "quotas.db") });
    string folder = Path.Combine(work, "quotas");
    foreach (string song in Audio.Make(folder, 60, seconds: 200, rate: 8000, channels: 1)) tdb.Refresh(song);
    long music = tdb.Categories().First(c => c.ParentId == null && c.Kind == "music").Id;
    long bailarico = tdb.AddCategory("Bailarico", "music", null, music);
    var all = tdb.Search(null, CategoryFilter.All).Tracks.OrderBy(t => t.Id).ToList();
    tdb.SetCategory(all.Select(t => t.Id), bailarico);
    var foreign = all.Take(3).Select(t => t.Id).ToList();
    tdb.SetAttributes(all.Skip(3).Select(t => t.Id).ToList(),
        new TrackAttributes(ErcPortuguese: true, Language: "pt-PT", ErcNationality: "045", ErcRelease: "2000"));
    tdb.SetAttributes(foreign, new TrackAttributes(ErcPortuguese: false, Language: "en", ErcNationality: "001", ErcRelease: "2000"));
    var start = DateTime.Today.AddDays(2);
    var template = new PlaylistTemplate { Name = "Bailarico", Lines = [new TemplateLine { CategoryId = bailarico, CategoryName = "Bailarico", Kind = "music" }],
        Slots = Enumerable.Range(0, 24).SelectMany(h => new[] { start.DayOfWeek, start.AddDays(1).DayOfWeek }.Select(d => new WeekTime { Day = d, Time = $"{h:00}:00:00" })).ToList() };
    var data = new ScheduleData { Templates = { template } };
    data.Normalize();
    var generator = new PlaylistGenerator(tdb, data, new PlaylistGenerator.Options(0, 0, TimeSpan.FromHours(1), TimeSpan.FromMinutes(30)));
    var plays = Enumerable.Range(0, 36).SelectMany(h => generator.Generate(start.AddHours(h)).Items).Where(i => i.TrackId != null && !i.Optional).ToList();
    double average = (double)plays.Count / all.Count;
    int most = foreign.Max(id => plays.Count(p => p.TrackId == id));
    Check(plays.Count > 400 && most <= 2 * average, $"a foreign song in a Portuguese category: at most {most} plays, the average {average:0.0} ({plays.Count} songs in 36 hours)");

    // The other way round: one category, a tenth of it Portuguese (recent): the quota still gets help from them, each
    // played about twice as often as the others, not every time it has rested.
    var portuguese = all.Take(6).Select(t => t.Id).ToHashSet();
    tdb.SetAttributes(all.Skip(6).Select(t => t.Id).ToList(), new TrackAttributes(ErcPortuguese: false, Language: "en", ErcNationality: "001", ErcRelease: "2000"));
    tdb.SetAttributes(portuguese.ToList(), new TrackAttributes(ErcPortuguese: true, Language: "pt-PT", ErcNationality: "045", ErcRelease: DateTime.Today.ToString("yyyy-MM-dd")));
    generator = new PlaylistGenerator(tdb, data, new PlaylistGenerator.Options(0, 0, TimeSpan.FromHours(1), TimeSpan.FromMinutes(30)));
    plays = Enumerable.Range(0, 36).SelectMany(h => generator.Generate(start.AddHours(h)).Items).Where(i => i.TrackId != null && !i.Optional).ToList();
    double share = (double)plays.Count(p => portuguese.Contains(p.TrackId!.Value)) / plays.Count;
    most = portuguese.Max(id => plays.Count(p => p.TrackId == id));
    Check(share >= 0.16 && most <= 3 * plays.Count / all.Count,
        $"a few Portuguese songs in a foreign category: {share:P0} of the music, each at most {most} plays (the average {(double)plays.Count / all.Count:0.0})");
}

// ───────────────────────── Tomorrow's daily playlists ─────────────────────────

Console.WriteLine("Tomorrow's daily playlists looked over (Pro's Home, the alerts)");
{
    var db = LibraryDb.Open(new LibrarySettings { File = Path.Combine(work, "tomorrow.db") });
    var tomorrow = DateTime.Today.AddDays(1);
    var slots = new[] { 7, 8, 9, 10 }.Select(h => new WeekTime { Day = tomorrow.DayOfWeek, Time = $"{h:00}:00:00" }).ToList();
    var data = new ScheduleData { Templates = { new PlaylistTemplate { Name = "Hits", Slots = slots, Lines = [new TemplateLine { Kind = "music" }] } } };
    string gone = Path.Combine(work, "gone", "Gone - Away.mp3");
    data.Events.Add(new ScheduledEvent { Name = "News", Path = Path.Combine(work, "gone", "news.mp3"), Slots = [new WeekTime { Day = tomorrow.DayOfWeek, Time = "07:15:00" }] });
    // Not wrong ahead of time: a folder whose newest file must be fresh (it will be by then), and a series with nothing that day on purpose.
    string newsFolder = Path.Combine(work, "news-folder");
    Directory.CreateDirectory(newsFolder);
    data.Events.Add(new ScheduledEvent { Name = "Fresh news", Path = newsFolder, MaxAgeMinutes = 30, Slots = [new WeekTime { Day = tomorrow.DayOfWeek, Time = "08:00:00" }] });
    data.Events.Add(new ScheduledEvent { Name = "Horoscope", Path = "", Series = [new SeriesFile { Day = tomorrow.AddDays(1).DayOfWeek, Path = songs[0] }],
        Slots = [new WeekTime { Day = tomorrow.DayOfWeek, Time = "08:30:00" }] });
    data.Normalize();
    var plan = new PlanStore(db);
    PlanItem Song(string path, double seconds) => new() { Path = path, Artist = "Check", Title = Path.GetFileNameWithoutExtension(path), Seconds = seconds };
    PlanHour Hour(int h) => new() { Start = tomorrow.AddHours(h), TemplateId = data.Templates[0].Id, Signature = PlaylistGenerator.Signature(data.Templates[0]) };
    plan.Save(Hour(7), Enumerable.Range(0, 15).Select(i => Song(songs[i % songs.Length], 240)).ToList()); // the full hour
    // 08:00 not made; 09:00 made empty (no music for its lines); 10:00 forty minutes, one file gone.
    plan.Save(Hour(9), []);
    plan.Save(Hour(10), Enumerable.Range(0, 9).Select(i => Song(songs[i % songs.Length], 240)).Append(Song(gone, 240)).ToList());
    var options = new PlaylistGenerator.Options(0, 0, TimeSpan.FromHours(3), TimeSpan.FromHours(1));
    var check = PlanCheck.Day(db, data, tomorrow, options);
    Check(check.Planned == 4 && check.Missing.SequenceEqual([tomorrow.AddHours(8)]), $"an hour with a template and no daily playlist ({string.Join(", ", check.Missing.Select(h => h.ToString("HH:mm")))})");
    Check(check.Empty.SequenceEqual([tomorrow.AddHours(9)]), "…an hour made with nothing in it");
    Check(check.Short.Count == 1 && check.Short[0].Hour == tomorrow.AddHours(10) && Math.Round(check.Short[0].By.TotalMinutes) == 20,
        $"…an hour 20 minutes short (the full one isn't) ({string.Join(", ", check.Short.Select(x => $"{x.Hour:HH:mm} {x.By.TotalMinutes:0}"))})");
    Check(check.NotFound.Count == 1 && check.NotFound[0].What.Contains("Gone - Away") && check.NotFound[0].At == tomorrow.AddHours(10).AddMinutes(36),
        $"…a file of the daily playlists not found, with when it plays ({string.Join("; ", check.NotFound.Select(n => $"{n.At:HH:mm} {n.What}"))})");
    Check(check.Entries.Count == 1 && check.Entries[0].At == tomorrow.AddHours(7).AddMinutes(15) && check.Entries[0].What.Contains("news.mp3"),
        $"…an event the playout would leave out (its file isn't there), as it would say it ({string.Join("; ", check.Entries.Select(n => $"{n.At:HH:mm} {n.What}"))})");
    var lines = check.Lines("Tomorrow");
    Check(lines.Count == 5 && lines[0].Contains("08:00") && lines[3].Contains("a file") && lines[4].Contains("news.mp3"), $"…told in a line for each ({string.Join(" | ", lines)})");
    var unseen = PlanCheck.Day(db, data, tomorrow, options, _ => false);
    Check(unseen.FilesUnseen && unseen.NotFound.Count == 0 && !unseen.AllGood && unseen.Lines("Tomorrow").Any(l => l.Contains("can be reached")),
        "a computer that reaches none of the files (a share down, paths not set): not a day of missing files, but said (the alert never says \"ready\")");
    // An hour made for another template (the playout makes it again soon): not made yet, not "empty"; one edited by hand is kept as it is.
    plan.Save(new PlanHour { Start = tomorrow.AddHours(9), TemplateId = null, Signature = "" }, []);
    var remade = PlanCheck.Day(db, data, tomorrow, options);
    Check(remade.Missing.Contains(tomorrow.AddHours(9)) && !remade.Empty.Contains(tomorrow.AddHours(9)), "an hour made before its template was placed: still to be made, not empty");
    plan.Save(new PlanHour { Start = tomorrow.AddHours(9), TemplateId = null, Signature = "", Edited = true }, []);
    Check(PlanCheck.Day(db, data, tomorrow, options).Empty.Contains(tomorrow.AddHours(9)), "…edited by hand: it stays, and an empty one is said");
    for (int h = 8; h <= 10; h++) plan.Save(Hour(h), Enumerable.Range(0, 15).Select(i => Song(songs[i % songs.Length], 240)).ToList());
    data.Events.Clear();
    Check(PlanCheck.Day(db, data, tomorrow, options) is { AllGood: true } fine && fine.Lines("Tomorrow").Count == 0, "…all made and there: nothing to tell");
}

// ───────────────────────── Aertonn Production ─────────────────────────

Console.WriteLine("Aertonn Production");
{
    var settings = AppSettings.Load();
    settings.Screen.ClockFormats = new ClockFormats
    {
        TimeFormat = ClockTimeFormat.Custom,
        CustomTime = "'Studio' HH:mm:ss",
        LongDateFormat = ClockDateFormat.LongMonthFirst,
        ShortDateFormat = ClockDateFormat.Iso,
        UseShortDateOnClock = true,
    };
    var db = LibraryDb.Open(settings.Library);
    LibraryScanner.Scan(db, [media]);
    var store = new ScheduleStore(db);
    var (data, version) = store.Load();
    var library = new LibraryService();
    _ = library.OpenAsync(settings.Library);
    var win = new ScheduleWindow(data, "", store, version, null, library, settings) { Width = 1440, Height = 880 };
    win.Show();
    Pump(60);
    Check(win.FindControl<TextBlock>("HomeDate")!.Text?.StartsWith(settings.Screen.ClockFormats.ShortDate(StationTime.Now)) == true
        && win.FindControl<TextBlock>("HomeClock")!.Text?.StartsWith("Studio ") == true
        && win.FindControl<TextBlock>("StatusClock")!.Text?.StartsWith(settings.Screen.ClockFormats.ShortDate(StationTime.Now) + "  Studio ") == true,
        "Production applies the workstation's clock time and date preferences");
    var seriesDate = win.FindControl<CalendarDatePicker>("EventSeriesDateBox")!;
    Check(seriesDate.TextConverter?.Convert(new DateTime(2026, 12, 9), typeof(string), null, Localization.SystemCulture) as string == "2026-12-09",
        "Production scheduling uses the workstation's short date preference");
    win.FindControl<Button>("NavSongs")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    var songsView = win.FindControl<TrackLibraryView>("SongsView")!;
    var list = songsView.GetLogicalDescendants().OfType<ListBox>().First(l => l.Name == "TrackList");
    Check(WaitUi(() => list.ItemCount >= songs.Length, 20), $"Songs lists the library ({list.ItemCount})");
    list.SelectedIndex = 0;
    Pump(5);
    string path = songsView.SelectedSong!.Value.Path;
    var bar = win.FindControl<ListenBar>("SongsListening")!;
    bar.ListenOrPause();
    Pump(10);
    Check(bar.Path == path, "Songs: ▶ listens to the selected song");
    bar.ListenOrPause();
    Pump(5);
    Check(bar.GetLogicalDescendants().OfType<Button>().First(b => b.Name == "ListenButton").Content as string == "▶", "…▶ again pauses");
    bar.Stop();
    var menu = new ContextMenu();
    typeof(TrackLibraryView).GetMethod("BuildMenu", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(songsView, [menu]);
    var labels = menu.Items.OfType<MenuItem>().Select(m => m.Header as string).ToList();
    Check(labels.Contains("Listen") && labels.Contains("Edit cue points…") && labels.Contains("Edit tags…") && !labels.Contains("Add to playlist"),
        "Songs' menu: Listen, Edit cue points…, Edit tags…, no Add to playlist");
    Check(labels.Contains("Copy the file's path") && labels.Contains("Take out of the library…"), "…Copy the file's path, Take out of the library…");
    {
        // A song whose file is gone: taken out of the library (and its categories); a file still there isn't touched.
        string gone = Path.Combine(work, "gone.wav");
        File.Copy(songs[3], gone, true);
        LibraryScanner.ScanFile(db, gone);
        var track = db.GetByPath(gone)!;
        db.SetAlsoIn([track.Id], db.Categories().First(c => c.Role == "jingles").Id, true);
        File.Delete(gone);
        Check(db.RemoveTracks([track.Id]) == 1 && db.GetByPath(gone) == null, "Take out of the library: the song is gone from it");
        Check(File.Exists(songs[3]), "…and no file is deleted");
    }
    menu.Items.OfType<MenuItem>().First(m => (m.Header as string) == "Edit cue points…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    WaitUi(() => win.OwnedWindows.OfType<CueEditorWindow>().Any(), 5);
    var editor = win.OwnedWindows.OfType<CueEditorWindow>().FirstOrDefault();
    Check(editor != null, "Songs: Edit cue points… opens the editor");
    if (editor != null)
    {
        var box = editor.GetLogicalDescendants().OfType<TextBox>().First(b => b.Classes.Contains("time"));
        box.Text = "0:02.0";
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Pump(5);
        editor.FindControl<Button>("SaveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitUi(() => !editor.IsVisible, 5);
        Check(db.GetCues(path).CueIn is { } c && Math.Abs(c - 2) < 0.01, "…and saves them in the library");
    }
    menu.Items.OfType<MenuItem>().First(m => Equals(m.Header, "Auto cue points…"))
        .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    WaitUi(() => win.OwnedWindows.OfType<AutoCueWindow>().Any(), 5);
    var batch = win.OwnedWindows.OfType<AutoCueWindow>().SingleOrDefault();
    Check(batch is { IsVisible: true } && win.IsEnabled, "Production opens selected-song Auto-Cue in its own modeless window");
    if (batch != null)
    {
        var choices = batch.GetLogicalDescendants().OfType<CheckBox>().ToList();
        var group = choices.Single(box => Equals(box.Content, "Overwrite Cue In, Mix and Cue Out"));
        var mixOnly = choices.Single(box => Equals(box.Content, "Mix"));
        group.IsChecked = true;
        bool individualDisabled = !mixOnly.IsEnabled;
        group.IsChecked = false;
        mixOnly.IsChecked = true;
        Check(individualDisabled && !group.IsEnabled, "the individual markers and group overwrite are mutually exclusive");
        mixOnly.IsChecked = false;
        batch.GetLogicalDescendants().OfType<Button>().Single(b => b.IsDefault)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        win.FindControl<Button>("AutoCueLibraryButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        win.FindControl<Button>("NavHome")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(WaitUi(() => !batch.IsRunning, 5) && batch.IsVisible && win.IsEnabled &&
            win.OwnedWindows.OfType<AutoCueWindow>().Count() == 1 &&
            win.FindControl<TabItem>("HomeTab")!.IsSelected,
            "Production can change pages during Auto-Cue and reuses the same batch window");
        batch.Close();
        win.FindControl<Button>("NavSongs")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    {
        long first = db.AddCategory("Picker Eighties", "music", null);
        long second = db.AddCategory("Picker Nineties", "music", null);
        long primary = db.AddCategory("Canção", "music", null, first);
        long additional = db.AddCategory("Canção", "music", null, second);
        library.NotifyChanged();
        var filter = songsView.FindControl<Playout.App.Controls.CategoryPicker>("CategoryBox")!;
        WaitUi(() => filter.Items.Any(item => item.ToString() == "Picker Nineties › Canção"), 5);
        list.SelectedItems!.Clear();
        var selected = list.Items.OfType<LibraryRow>().Take(2).ToArray();
        foreach (var row in selected) list.SelectedItems.Add(row);

        var picker = songsView.FindControl<Playout.App.Controls.CategoryPicker>("MenuCategoryPicker")!;
        var popup = picker.FindControl<Avalonia.Controls.Primitives.Popup>("OptionsPopup")!;
        var search = picker.FindControl<TextBox>("CategorySearch")!;
        bool Pick(string action, string parent)
        {
            typeof(TrackLibraryView).GetMethod("BuildMenu", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(songsView, [menu]);
            var item = menu.Items.OfType<MenuItem>()
                .FirstOrDefault(item => (item.Header as string)?.StartsWith(action + " (", StringComparison.Ordinal) == true);
            if (item == null) return false;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (!WaitUi(() => popup.IsOpen, 3)) return false;
            search.Text = $"CANCAO {parent}";
            if (!WaitUi(() => picker.DropList.ItemCount == 1, 3)) return false;
            search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            return !popup.IsOpen && picker.FindControl<Border>("OptionsPanel")!.Width <= 420;
        }

        Check(selected.Length == 2 && Pick("Category", "Eighties") &&
            WaitUi(() => list.SelectedItems!.OfType<LibraryRow>().Count(row => row.CategoryId == primary) == 2, 5),
            "a searchable category popup assigns the matching parent path to every selected song");
        Check(selected.Length == 2 && Pick("Also in", "Nineties") && WaitUi(() =>
            list.SelectedItems!.OfType<LibraryRow>().Count(row => row.CategoryId == primary && row.Track.AlsoIn.Contains(additional)) == 2, 5),
            "the searchable Also in popup adds membership without changing the primary category");
        picker.Close();
        foreach (var row in selected) db.SetCategory([row.Id], row.CategoryId);
        foreach (long category in new[] { additional, primary, second, first }) db.DeleteCategory(category);
        library.NotifyChanged();
    }
    // Something that goes wrong after a click is said in the status bar (not lost: it used to show nothing at all).
    Task.FromException(new InvalidOperationException("check boom")).Report();
    Check(WaitUi(() => win.FindControl<TextBlock>("ErrorText")?.Text?.Contains("check boom") == true, 5),
        $"a click that fails says so in Pro's status bar ({win.FindControl<TextBlock>("ErrorText")?.Text})");
    win.FindControl<TextBlock>("SavedText")!.Text = "Saved.";
    Check(win.FindControl<TextBlock>("ErrorText")!.Text == "", "…and a newer message takes its place (an old error never hides it)");
    win.FindControl<Button>("NavDaily")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Pump(40);
    Check(win.GetLogicalDescendants().OfType<DailyPlaylistsView>().Any(d => d.GetLogicalDescendants().OfType<ListenBar>().Any()),
        "Daily playlists opens, with its listen bar");
    win.Close();
    Pump(10);
}

// ───────────────────────── Folders inside a category's folder ─────────────────────────

Console.WriteLine("A folder with its own category inside another category's folder");
{
    var settings = AppSettings.Load();
    var db = LibraryDb.Open(settings.Library);
    var categories = db.Categories();
    long outer = categories.First(c => c.Role == "promos").Id, inner = categories.First(c => c.Role == "fillers").Id;
    string top = Path.Combine(work, "nested"), sub = Path.Combine(top, "Inner");
    Directory.CreateDirectory(sub);
    var tones = Audio.Make(Path.Combine(work, "tones-nested"), 3);
    File.Copy(tones[0], Path.Combine(top, "outer 1.wav"), true);
    File.Copy(tones[1], Path.Combine(sub, "inner 1.wav"), true);
    LibraryScanner.Scan(db, [top]);
    long? Of(string folder, string name) => db.GetByPath(Path.Combine(folder, name))?.CategoryId;
    // The outer folder given its category while the inner one had none (or a scan that found the inner songs first).
    db.SetFolderRule(top, outer);
    db.SetFolderCategory(top, outer);
    db.SetFolderRule(sub, inner);
    File.Copy(tones[2], Path.Combine(sub, "inner 2.wav"), true);
    LibraryScanner.Scan(db, [top]);
    db.SetFolderCategory(top, outer, onlyWithout: true); // after a scan, whichever rule comes first
    Check(Of(sub, "inner 2.wav") == null, "a new song in a folder with its own category isn't given the outer folder's");
    db.SetFolderCategory(sub, inner, onlyWithout: true);
    db.SetAlsoIn([db.GetByPath(Path.Combine(sub, "inner 1.wav"))!.Id], inner, true);
    Check(Of(sub, "inner 1.wav") == outer, "before: the inner folder's songs in the outer folder's category");
    int moved = db.FolderCategoriesOverParents();
    Check(moved == 1 && Of(sub, "inner 1.wav") == inner && Of(sub, "inner 2.wav") == inner && Of(top, "outer 1.wav") == outer,
        "songs of a folder with its own category, in the one of the folder above: moved to their folder's");
    Check(db.FolderCategoriesOverParents() == 0, "and nothing to move a second time");
    db.SetFolderCategory(top, outer);
    Check(Of(sub, "inner 1.wav") == inner && Of(top, "outer 1.wav") == outer,
        "giving the outer folder its category again leaves the inner folder's songs in theirs");
    db.SetFolderRule(top, null);
    db.SetFolderRule(sub, null);
    db.SetFolderCategory(top, null); // the categories borrowed are left as they were for the checks after
}

// ───────────────────────── Ad breaks ─────────────────────────

Console.WriteLine("Ad breaks (parts taken from a category)");
{
    var settings = AppSettings.Load();
    var db = LibraryDb.Open(settings.Library);
    string Folder(string name, int count, int from)
    {
        string folder = Path.Combine(work, "breaks", name);
        Directory.CreateDirectory(folder);
        foreach (var (tone, n) in Audio.Make(Path.Combine(work, "tones-" + name), count).Select((t, n) => (t, n)))
            File.Copy(tone, Path.Combine(folder, $"{name} {n + from}.wav"), true);
        return folder;
    }
    string promos = Folder("Promo", 2, 1), fillers = Folder("Filler", 1, 1), adverts = Folder("Advert", 1, 1);
    LibraryScanner.Scan(db, [Path.Combine(work, "breaks")]);
    var categories = db.Categories();
    long promosId = categories.First(c => c.Role == "promos").Id, fillersId = categories.First(c => c.Role == "fillers").Id;
    db.SetFolderCategory(promos, promosId);
    db.SetFolderCategory(fillers, fillersId);
    var now = DateTime.Now;
    var at = new DateTime(now.Year, now.Month, now.Day, now.Hour, 50, 0);
    var adBreak = new AdBreak
    {
        Name = "Ads", Times = [$"{at:HH:mm}"], Start = EventStart.EndAt,
        Parts = [BreakPart.FromCategory(promosId, "Promos"), new BreakPart { Kind = PartKind.Section, Section = "Ads" }, BreakPart.FromCategory(fillersId, "Fillers")],
    };
    var data = new ScheduleData
    {
        Breaks = { adBreak },
        Clients = { new AdClient { Name = "Shop", Campaigns = { new AdCampaign { Name = "Autumn", Section = "Ads", Files = [Directory.GetFiles(adverts)[0]],
            Placements = [new AdPlacement { Day = at.DayOfWeek, Time = $"{at:HH:mm}:00" }] } } } },
    };
    data.Normalize();
    var picker = ScheduleItems.CategoryPicker(db);
    var items = ScheduleItems.For(data, adBreak, at, null, picker);
    Check(items.Count == 3 && items[0].Path.Contains("Promo") && items[1].Kind == TrackKind.Commercial && items[2].Path.Contains("Filler")
          && items.All(i => i.InBreak), "a break: a promo (from Promos), the advert, a filler (from Fillers)");
    {
        var twice = new AdBreak { Name = "Twice", Times = [$"{at:HH:mm}"],
            Parts = [BreakPart.FromCategory(promosId, "Promos"), new BreakPart { Kind = PartKind.Section, Section = "Ads" }, BreakPart.FromCategory(promosId, "Promos")] };
        var both = ScheduleItems.For(data, twice, at, null, picker);
        Check(both.Count == 3 && both[0].Path != both[2].Path, "from Promos before and after the adverts: two different promos");
    }
    db.RecordPlay(items[0].Path, "", "promo", DateTime.UtcNow, "playlist");
    var again = ScheduleItems.For(data, adBreak, at, null, picker);
    Check(again[0].Path != items[0].Path && again[0].Path.Contains("Promo"), "the promo rested longest is taken: the other one next time");
    var store = new ScheduleStore(db);
    store.Save(data, null, "checks");
    var loaded = store.Load().Data.Breaks.First(b => b.Name == "Ads");
    Check(loaded.Parts[0].CategoryId == promosId && loaded.Parts[0].Section == "Promos" && loaded.Parts[2].CategoryId == fillersId,
        "a part from a category is kept when the schedule is saved and read again");

    // Ends at its time: it starts its whole length (promo, advert, filler) before.
    var e = NewEngine();
    var log = new List<string>();
    e.Log += m => { lock (log) log.Add(m); };
    e.AddFiles([songs[0], songs[1], songs[2]]);
    Thread.Sleep(300);
    e.Play();
    Wait(() => OnAir(e) == songs[0], 3);
    var endsAt = DateTime.UtcNow.AddSeconds(60);
    e.InsertEvent("Ads", again, new EventTiming(EventStart.EndAt, EndsAt: endsAt));
    Wait(() => { lock (log) return log.Any(l => l.Contains("to end at")); }, 3);
    string line; lock (log) line = log.FirstOrDefault(l => l.Contains("to end at")) ?? "";
    var times = System.Text.RegularExpressions.Regex.Matches(line, @"\d\d:\d\d:\d\d").Select(m => TimeSpan.Parse(m.Value)).ToList();
    double planned = times.Count >= 2 ? (times[^1] - times[^2]).TotalSeconds : -1; // "starts at … to end at …" (after the log's own time)
    Check(planned is >= 9 and <= 13, $"ends at its time: it starts the length of all three before ({planned:0} s for 3 × 4 s, crossfades in){(planned < 0 ? " — " + string.Join(" | ", log) : "")}");
    e.Dispose();
}

// ───────────────────────── Categories ─────────────────────────

Console.WriteLine("Advertising (sectors, longest break, billing)");
{
    var at = DateTime.Today.AddHours(10);
    var ads = Audio.Make(Path.Combine(work, "sector-ads"), 5);
    AdClient Client(string name, string sector, int file) => new()
    {
        Name = name, Sector = sector,
        Campaigns = { new AdCampaign { Name = name + " spring", Section = "Ads", Files = [ads[file]], Placements = [new AdPlacement { Day = at.DayOfWeek, Time = "10:00:00" }] } },
    };
    var adBreak = new AdBreak { Name = "Ads", Times = ["10:00"], Parts = [new BreakPart { Kind = PartKind.Section, Section = "Ads" }] };
    // Booked one car dealer after the other: the bank and the shop go between them.
    var data = new ScheduleData { Breaks = { adBreak }, Clients = { Client("Autos Silva", "Cars", 0), Client("Motor Sul", "cars", 1), Client("Banco Norte", "Banks", 2), Client("Loja", "", 3) } };
    data.Normalize();
    var order = data.InBreak(adBreak, at);
    bool apart = order.Zip(order.Skip(1)).All(p => !p.First.Client.Clashes(p.Second.Client));
    Check(order.Count == 4 && apart, $"two clients of the same sector are kept apart in the break ({string.Join(", ", order.Select(o => o.Client.Name))})");
    // Only two car dealers: both still play (back to back, nothing to put between them).
    var two = new ScheduleData { Breaks = { adBreak }, Clients = { Client("Autos Silva", "Cars", 0), Client("Motor Sul", "Cars", 1) } };
    two.Normalize();
    Check(two.InBreak(adBreak, at).Count == 2, "…when nothing can go between them, neither is left out");
    // Booked with nothing back to back already: kept as booked.
    var asBooked = new ScheduleData { Breaks = { adBreak }, Clients = { Client("Banco Norte", "Banks", 2), Client("Autos Silva", "Cars", 0), Client("Loja", "", 3), Client("Motor Sul", "Cars", 1) } };
    asBooked.Normalize();
    Check(string.Join(",", asBooked.InBreak(adBreak, at).Select(o => o.Client.Name)) == "Banco Norte,Autos Silva,Loja,Motor Sul", "…and an order with no clash stays as booked");
    // The bank's file is missing: the break is ordered without it, the car dealers still apart.
    var missingFile = Path.Combine(work, "gone.wav");
    var gone = new ScheduleData { Breaks = { adBreak }, Clients = { Client("Autos Silva", "Cars", 0), Client("Banco Norte", "Banks", 2), Client("Motor Sul", "Cars", 1), Client("Loja", "", 3) } };
    gone.Clients[1].Campaigns[0].Files = [missingFile];
    gone.Normalize();
    var played = ScheduleItems.For(gone, adBreak, at, null).Select(i => i.Advertiser).ToList();
    Check(played.Count == 3 && played.IndexOf("Loja") == 1, $"…an advert whose file is missing is left out before the order is made ({string.Join(", ", played)})");

    // Kept when saved and read again (schema 18).
    var settings = AppSettings.Load();
    var db = LibraryDb.Open(settings.Library);
    adBreak.MaxSeconds = 90;
    var store = new ScheduleStore(db);
    store.Save(data, null, "checks");
    var loaded = store.Load().Data;
    Check(loaded.Clients.First(c => c.Name == "Motor Sul").Sector == "cars" && loaded.Breaks.First(b => b.Name == "Ads").MaxSeconds == 90,
        "a client's sector and a break's longest length are kept when the schedule is saved");

    // Billing: booked against the as-run log, as the certificates count it.
    AsRunEntry Aired(string file, DateTime start, string client) =>
        new(start, start.AddSeconds(30), "Advert", "Ads 10:00", "Ads 10:00", client, "", Path.GetFileNameWithoutExtension(file), "", "", "", "", "", file);
    var day = DateTime.Today.AddDays(-1);
    var yesterday = new DateTime(day.Year, day.Month, day.Day, 10, 0, 0);
    foreach (var c in data.Clients) c.Campaigns[0].Placements = [new AdPlacement { Date = day, Time = "10:00:00" }];
    var asRun = new List<AsRunEntry> { Aired(ads[0], yesterday.AddSeconds(5), "Autos Silva"), Aired(ads[2], yesterday.AddSeconds(40), "Banco Norte"),
        Aired(ads[4], yesterday.AddHours(3), "Autos Silva") };
    var bill = Billing.Build(data, asRun, day, day, DateTime.Now);
    var silva = bill.Where(b => b.Client == "Autos Silva").ToList();
    Check(silva.Sum(b => b.Aired) == 1 && silva.Sum(b => b.NotBooked) == 1 && silva.Sum(b => b.Seconds) == 60,
        "billing: a client's spot on air, one more on air without being booked, and their time on air");
    Check(bill.First(b => b.Client == "Motor Sul").Missed == 1 && bill.First(b => b.Client == "Banco Norte").Aired == 1,
        "…a booked spot that didn't air is counted as not on air");
    var csv = Billing.ToReport(bill, "Radio", day, day).ToCsv(';');
    Check(csv.Contains("Autos Silva;Cars;") && csv.Contains("Motor Sul;cars;"), "…and goes to the CSV with the client's sector");
}

Console.WriteLine("Categories (the eight fixed ones, and the station's own at the top)");
{
    var settings = AppSettings.Load();
    var db = LibraryDb.Open(settings.Library);
    long own = db.AddCategory("Archive", "other", null, null);
    db = LibraryDb.Open(settings.Library); // opened again: nothing moves it
    var archive = db.Categories().First(c => c.Id == own);
    Check(archive.ParentId == null && !archive.IsFixed, "a top-level category of the station's own stays at the top");
    long promos = db.Categories().First(c => c.Role == "promos").Id;
    Check(db.AddCategory("promos", "jingle", null, null) == promos, "a top-level one named as one of the eight is that one");
    bool refused = false;
    try { archive.Name = "Jingles"; db.UpdateCategory(archive); } catch (InvalidOperationException) { refused = true; }
    Check(refused, "…and an own one can't take one of their names");
    refused = false;
    try { db.DeleteCategory(promos); } catch (InvalidOperationException) { refused = true; }
    db.DeleteCategory(own);
    Check(refused && db.Categories().All(c => c.Id != own), "the eight can't be deleted; the station's own can");
    {
        // Delete a category: what is only in it leaves the library, what is also elsewhere stays there; no file goes.
        long musicId = db.Categories().First(c => c.Role == "music").Id, jingles = db.Categories().First(c => c.Role == "jingles").Id;
        long sweeper = db.AddCategory("Sweeper", "music", null, musicId);
        string a = Path.Combine(work, "sweeper-a.wav"), b = Path.Combine(work, "sweeper-b.wav");
        File.Copy(songs[0], a, true);
        File.Copy(songs[1], b, true);
        LibraryScanner.ScanFile(db, a);
        LibraryScanner.ScanFile(db, b);
        long ta = db.GetByPath(a)!.Id, tb = db.GetByPath(b)!.Id;
        db.SetCategory([ta, tb], sweeper);
        db.SetAlsoIn([tb], jingles, true);
        Check(db.SongsOnlyIn(sweeper).Select(s => s.Id).SequenceEqual([ta]), "a category: the songs only in it are known");
        int removed = db.DeleteCategoryAndSongs(sweeper);
        Check(removed == 1 && db.GetByPath(a) == null && db.Categories().All(c => c.Id != sweeper), "Delete: the category goes, with the song only in it");
        var kept = db.GetByPath(b);
        Check(kept != null && (kept.CategoryId == jingles || kept.AlsoIn.Contains(jingles)), "…the song also in Jingles stays there");
        Check(File.Exists(a) && File.Exists(b), "…and no file is deleted");
    }
    var all = db.Categories();
    var music = (List<long>)typeof(LibraryFill).GetMethod("MusicCategories", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [all])!;
    Check(music.Contains(all.First(c => c.Role == "music").Id) && !music.Contains(all.First(c => c.Role == "fillers").Id), "fill music: songs, never the Fillers");
}

// ───────────────────────── A time window for soft events ─────────────────────────

Console.WriteLine("A window: a soft event or break may start early, and at most so late");
{
    var traffic = new ScheduledEvent { Name = "Traffic", Start = EventStart.Soft, MaxEarlyMinutes = 5, MaxDelayMinutes = 10 };
    var at = DateTime.Today.AddHours(8).AddMinutes(10);
    Check(traffic.Opens(at) == at.AddMinutes(-5) && traffic.Timing(at, at.AddMinutes(-5)).MaxDelay == TimeSpan.FromMinutes(15),
        "it goes in 5 min before its time, and its latest start is still 10 min after its time");
    Check(new ScheduledEvent { Start = EventStart.Hard, MaxEarlyMinutes = 5 }.Opens(at) == at, "…only a soft one: a hard one is on the second");
    var topOfHour = DateTime.Today.AddHours(10);
    Check(new AdBreak { Start = EventStart.Soft, MaxEarlyMinutes = 5 }.Opens(topOfHour) == topOfHour
          && new AdBreak { Start = EventStart.Soft, MaxEarlyMinutes = 10 }.Opens(topOfHour.AddMinutes(5)) == topOfHour,
        "…never before its own hour starts (a 10:00 break stays in the 10 o'clock hour)");
    // The player stopped: a break that went in early waits for its time instead of going on air after the warning.
    var e = NewEngine();
    e.AddFiles([songs[0]]);
    Thread.Sleep(200);
    e.InsertEvent("Ad break early", [new ScheduledItem(songs[3], TrackKind.Commercial, InBreak: true)],
        new EventTiming(EventStart.Soft, NotBefore: DateTime.UtcNow.AddSeconds(25)));
    Thread.Sleep(14000);
    Check(e.GetStatus().Current == null, "the player stopped: a break that went in early doesn't go on air before its time");
    e.Dispose();
    var upcoming = new UpcomingEvent(traffic.Id, "Traffic 08:10", "", at, at, EventStart.Soft, 60, false, 10, MaxEarlyMinutes: 5);
    Check(upcoming.How == L.F("between {0:HH:mm} and {1:HH:mm}", at.AddMinutes(-5), at.AddMinutes(10)), $"the playlist shows the window ({upcoming.How})");

    var db = LibraryDb.Open(AppSettings.Load().Library);
    var store = new ScheduleStore(db);
    var (data, version) = store.Load();
    traffic.Slots = [new WeekTime { Day = DayOfWeek.Monday, Time = "08:10:00" }];
    data.Events.Add(traffic);
    store.Save(data, version, "checks");
    var (back, v2) = store.Load();
    Check(back.Events.First(e => e.Id == traffic.Id).MaxEarlyMinutes == 5, "kept in the library");
    back.Events.RemoveAll(e => e.Id == traffic.Id);
    store.Save(back, v2, "checks");
}

// ───────────────────────── Seasons ─────────────────────────

Console.WriteLine("Seasons (summer, Christmas: their hour templates instead of the all-year ones)");
{
    var settings = AppSettings.Load();
    var db = LibraryDb.Open(settings.Library);
    var summer = new Season { Name = "Summer", From = "07-01", To = "08-31" };
    var christmas = new Season { Name = "Christmas", From = "12-15", To = "01-06" };
    TemplateLine Line() => new() { Source = LineSource.Folder, Folder = media };
    WeekTime Nine(DayOfWeek d) => new() { Day = d, Time = "09:00:00" };
    var allDays = Enum.GetValues<DayOfWeek>();
    var regular = new PlaylistTemplate { Name = "Mornings", Lines = [Line()], Slots = allDays.Select(Nine).ToList() };
    var sun = new PlaylistTemplate { Name = "Summer mornings", Lines = [Line()], Slots = allDays.Select(Nine).ToList(), SeasonId = summer.Id };
    var xmas = new PlaylistTemplate { Name = "Christmas mornings", Lines = [Line()], Slots = allDays.Select(Nine).ToList(), SeasonId = christmas.Id };
    var data = new ScheduleData { Templates = [regular, sun, xmas], Seasons = [summer, christmas] };
    DateTime At(int month, int day) => new DateTime(2026, month, day, 9, 0, 0);
    Check(data.TemplateAt(At(7, 1)) == sun && data.TemplateAt(At(8, 31)) == sun && data.TemplateAt(At(9, 1)) == regular && data.TemplateAt(At(6, 30)) == regular,
        "the summer template from its first day to its last, the all-year one before and after");
    Check(data.TemplateAt(At(12, 31)) == xmas && data.TemplateAt(At(1, 6)) == xmas && data.TemplateAt(At(1, 7)) == regular && data.TemplateAt(At(12, 14)) == regular,
        "a season over the new year (15 Dec to 6 Jan)");
    Check(data.TemplateAt(At(7, 15).AddHours(1)) == null, "an hour with no template at all: still none");
    var winter = new Season { Name = "Winter", From = "12-01", To = "02-28" };
    var cold = new PlaylistTemplate { Name = "Winter mornings", Lines = [Line()], Slots = allDays.Select(Nine).ToList(), SeasonId = winter.Id };
    var both = new ScheduleData { Templates = [regular, cold, xmas], Seasons = [winter, christmas] };
    Check(both.TemplateAt(At(12, 25)) == xmas && both.TemplateAt(At(2, 1)) == cold, "two seasons on at once: the shorter one (Christmas in winter)");

    var store = new ScheduleStore(db);
    var (before, version) = store.Load();
    var copy = before.Clone();
    copy.Seasons.AddRange(data.Seasons);
    copy.Templates.AddRange(data.Templates);
    store.Save(copy, version, "checks");
    var back = store.Load().Data;
    Check(back.Seasons.Count == before.Seasons.Count + 2 && back.TemplateAt(At(12, 25))?.Id == xmas.Id && back.TemplateAt(At(10, 1))?.Id == regular.Id,
        "seasons and the templates' seasons are kept in the library");
    var (now, v2) = store.Load();
    now.Seasons.RemoveAll(x => x.Id == summer.Id || x.Id == christmas.Id);
    now.Templates.RemoveAll(t => t.Id == regular.Id || t.Id == sun.Id || t.Id == xmas.Id);
    store.Save(now, v2, "checks");
}

// ───────────────────────── The hour mix editor ─────────────────────────

Console.WriteLine("The hour mix editor (an item starting over the end of the one before, this hour only)");
{
    // Three 4-second tones, a 1-second crossfade: each plays 3 s before the next starts.
    MixBlock Block(int n, double start) => new()
    {
        Item = new PlanItem { Path = songs[n], Title = $"Tone {n + 1}", Seconds = 3 }, Path = songs[n], Title = $"Tone {n + 1}",
        Start = start, Seconds = 3, FileLength = 4,
    };
    var blocks = new List<MixBlock> { Block(0, 0), Block(1, 3), Block(2, 6) };
    var mix = new HourMix(blocks, (_, _) => 1);
    Check(mix.Movable(1) && !mix.Movable(0) && Math.Abs(mix.Automatic(1) - 3) < 0.01, "the automatic join: the crossfade before the end");
    mix.Move(1, -1.5);
    Check(Math.Abs(blocks[1].Start - 1.5) < 0.01 && Math.Abs(blocks[2].Start - 4.5) < 0.01, "an item moved earlier, and everything after it with it");
    Check(Math.Abs(blocks[0].Item!.Seconds - 1.5) < 0.01 && Math.Abs(blocks[1].Item!.Overlap - 2.5) < 0.01 && mix.ByHand(1),
        $"…saved as the hour's overlap: the one before plays 1.5 s, the next starts 2.5 s before its end ({blocks[1].Item!.Overlap})");
    mix.Move(1, 10);
    Check(Math.Abs(blocks[1].Start - 3) < 0.01 && blocks[1].Item!.Overlap == 0 && !mix.ByHand(1), "…never later than the automatic join (and then nothing is saved for it)");
    mix.Move(1, -100);
    Check(blocks[0].Item!.Seconds >= 1, "…nor before the start of the one before");
    blocks.Insert(2, new MixBlock { Path = songs[3], Title = "Ad break", Kind = TrackKind.Commercial, Start = 6, Seconds = 3, FileLength = 4 });
    Check(!mix.Movable(2) && !mix.Movable(3), "what the schedule puts in the hour (an ad break) doesn't move, nor what follows it");

    // Opening: lengths written before (out of date) give way to where the playout really starts each item.
    var stale = new List<MixBlock> { Block(0, 0), Block(1, 2.5), Block(2, 5.5) };
    stale[0].Seconds = stale[0].Item!.Seconds = 2.5;
    var staleMix = new HourMix(stale, (_, _) => 1);
    staleMix.Normalize();
    Check(Math.Abs(stale[1].Start - 3) < 0.01 && Math.Abs(stale[2].Start - 6) < 0.01 && !staleMix.ByHand(1), "opened: each item where the playout starts it (an old length put right)");
    // An overlap past the limit (set before it) doesn't jump when nudged; a voice track isn't moved here.
    var far = new List<MixBlock> { new() { Item = new PlanItem { Seconds = 155 }, Path = songs[0], Title = "Song", Seconds = 155, FileLength = 200 },
        new() { Item = new PlanItem { Overlap = 45 }, Path = songs[1], Title = "Next", Start = 155, Seconds = 3, FileLength = 4 } };
    var farMix = new HourMix(far, (_, _) => 1);
    double later = farMix.Move(1, 0.1), back = farMix.Move(1, -0.1), further = farMix.Move(1, -0.1);
    Check(Math.Abs(later - 0.1) < 0.01 && Math.Abs(back + 0.1) < 0.01 && further == 0 && Math.Abs(far[1].Item!.Overlap - 45) < 0.01,
        $"an overlap already past the limit nudges by 0.1 s, back to where it was, not further (no jump: {later:0.00}, {back:0.00}, {further:0.00})");
    far[1].Item!.FollowsPrevious = true;
    Check(!farMix.Movable(1), "a voice track isn't moved in the mix editor (Voice track… does it)");
    // The hour's end leaves out what is optional; listening from inside an overlap starts the earlier item.
    var overAdvert = new List<MixBlock> { Block(0, 0), Block(1, 3) };
    overAdvert[0] = new MixBlock { Item = new PlanItem { Kind = TrackKind.Commercial, Seconds = 3 }, Path = songs[0], Title = "Advert", Kind = TrackKind.Commercial, Seconds = 3, FileLength = 4 };
    Check(!new HourMix(overAdvert, (_, _) => 1).Movable(1), "nothing is moved over a planned advert (on air it never starts over one)");
    var ends = new List<MixBlock> { Block(0, 0), Block(1, 3) };
    ends[1].Item!.Optional = true;
    var endsMix = new HourMix(ends, (_, _) => 1);
    Check(Math.Abs(endsMix.Ends - 3) < 0.01 && endsMix.At(3.5) == 0 && endsMix.At(4.5) == 1, "the hour's end without its optional items; listening in an overlap starts the earlier item");

    // On air: an overlap set in the mix editor only over the item before it in the same hour, never over an advert.
    var song = new Track(Guid.NewGuid(), songs[0], "", "Song", 4) { Tag = "plan:2026-11-02T10" };
    var after = new Track(Guid.NewGuid(), songs[1], "", "Next", 4) { Tag = "plan:2026-11-02T10:opt", Overlap = 2 };
    var advert = new Track(Guid.NewGuid(), songs[2], "", "Advert", 4, TrackKind.Commercial) { InBreak = true };
    var voice = new Track(Guid.NewGuid(), songs[3], "", "Talk", 4, TrackKind.Voice) { Overlap = 2, FollowsPrevious = true };
    Check(after.OverlapOver(song) == 2 && after.OverlapOver(advert) == 0 && after.OverlapOver(song with { Tag = "plan:2026-11-02T11" }) == 0
          && voice.OverlapOver(song) == 2, "on air an hour's overlap counts only over the item before it in that hour (a voice track's always)");

    // The window, with the no-sound engine: it reads the files, an item is moved and played through, and saved.
    var engine = NewEngine();
    engine.CrossfadeSeconds = engine.OtherCrossfadeSeconds = 1;
    var items = new List<MixBlock> { Block(0, 0), Block(1, 3), Block(2, 6) };
    IReadOnlyList<PlanItem>? saved = null;
    var window = new HourMixWindow(SegueHost.For(engine), DateTime.Today.AddHours(9), items, _ => 4, edited => { saved = edited; return Task.FromResult(true); });
    window.Show();
    var timeline = window.FindControl<Playout.App.Controls.HourMixView>("Timeline")!;
    Check(WaitUi(() => timeline.SelectedIndex == 1 && window.FindControl<StackPanel>("MovePanel")!.IsEnabled, 10), "the mix editor opens with the hour on its time line");
    window.FindControl<Button>("Earlier1")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Pump(3);
    Check(Math.Abs(items[1].Start - 2) < 0.01 && Math.Abs(items[1].Item!.Overlap - 2) < 0.01,
        $"−1 s starts it a second earlier ({window.FindControl<TextBlock>("SelectedText")!.Text})");
    window.FindControl<Button>("PlayButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    // Its timer, by hand (headless, a window's timer comes round rarely).
    var mixTick = typeof(HourMixWindow).GetMethod("Tick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    bool Heard(double at) { mixTick.Invoke(window, null); return timeline.PlayheadAt > at; }
    Check(WaitUi(() => Heard(0.3), 5), "Play from the cursor: heard through the joins (the playhead moves)");
    Check(WaitUi(() => Heard(2.5), 6), $"…into the next item ({timeline.PlayheadAt:0.0} s)");
    window.FindControl<Button>("SaveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(WaitUi(() => saved != null, 5) && saved!.Count == 3 && Math.Abs(saved[1].Overlap - 2) < 0.01 && Math.Abs(saved[0].Seconds - 2) < 0.01,
        "Save gives the hour's items with the new overlap");
    Pump(5);
    engine.Dispose();
}

// ───────────────────────── Series ─────────────────────────

Console.WriteLine("Series (a file for each weekday and for a date)");
{
    var settings = AppSettings.Load();
    var db = LibraryDb.Open(settings.Library);
    var monday = DateTime.Today.AddDays(((int)DayOfWeek.Monday - (int)DateTime.Today.DayOfWeek + 7) % 7).AddHours(9);
    var horoscope = new ScheduledEvent
    {
        Name = "Horoscope", Path = songs[3],
        Series =
        [
            new SeriesFile { Day = DayOfWeek.Monday, Path = songs[0] },
            new SeriesFile { Day = DayOfWeek.Tuesday, Path = songs[1] },
            new SeriesFile { Date = monday.Date.AddDays(7), Path = songs[2] },
        ],
    };
    var data = new ScheduleData();
    data.Events.Add(horoscope);
    string? Plays(DateTime at) => ScheduleItems.For(data, horoscope, at, null).FirstOrDefault()?.Path;
    Check(Plays(monday) == songs[0] && Plays(monday.AddDays(1)) == songs[1], "Monday's file on a Monday, Tuesday's on a Tuesday");
    Check(Plays(monday.AddDays(7)) == songs[2], "…the file for a date before its weekday's");
    Check(Plays(monday.AddDays(3)) == songs[3], "…a day with none: the event's own file");
    horoscope.Series.Add(new SeriesFile { Date = monday.Date.AddDays(14) });
    Check(Plays(monday.AddDays(14)) == null, "…a date left empty: nothing that day, not Monday's file");
    horoscope.Series.RemoveAt(3);
    horoscope.Path = "";
    var said = new List<string>();
    Check(ScheduleItems.For(data, horoscope, monday.AddDays(3), said.Add).Count == 0 && said.Any(m => m.Contains("series")), $"…or nothing, and why ({said.FirstOrDefault()})");

    var store = new ScheduleStore(db);
    var (before, version) = store.Load();
    var copy = before.Clone();
    copy.Events.Add(horoscope);
    store.Save(copy, version, "checks");
    var back = store.Load().Data.Events.First(e => e.Id == horoscope.Id);
    Check(back.Series.Count == 3 && back.PathOn(monday.AddDays(7)) == songs[2] && back.PathOn(monday.AddDays(1)) == songs[1],
        "a series is kept in the library (weekdays and dates)");
    var (now, v2) = store.Load();
    now.Events.RemoveAll(e => e.Id == horoscope.Id);
    store.Save(now, v2, "checks");
}

// ───────────────────────── Now playing for the website ─────────────────────────

Console.WriteLine("Now playing for the website (templates, files, the delay, songs kept off it)");
{
    var settings = AppSettings.Load();
    var db = LibraryDb.Open(settings.Library);
    db.Refresh(songs[0]);
    db.Refresh(songs[1]);
    var hidden = db.GetByPath(songs[1])!;
    db.SetAttributes([hidden.Id], new TrackAttributes(NotForWeb: true));
    Check(db.IsNotForWeb(songs[1]) && !db.IsNotForWeb(songs[0]) && db.GetByIds([hidden.Id])[0].NotForWeb, "a song is marked Not on the website in the library");

    var info = new NowPlayingInfo("Rádio Check", "", new NowPlayingItem("", "Só título", "music", 185, null), null, new ShowInfo("Manhãs", "Rita", ""));
    var albums = info with
    {
        Now = info.Now! with { Artist = "Luna Vale", Title = "Gravity", Album = "Lift & Land" },
        Next = new NowPlayingItem("Check 2", "Tone 2", "music", 4, null, "Next record"),
    };
    Check(MetadataTemplate.Fill("{artist} - {album} - {title}", albums) == "Luna Vale - Lift & Land - Gravity" &&
        MetadataTemplate.Fill("{artist} - {album} - {title}", albums with { Now = albums.Now! with { Album = "" } }) == "Luna Vale - Gravity" &&
        MetadataTemplate.Fill("<album>{album}</album><next>{next_album}</next>", albums, "albums.xml") ==
            "<album>Lift &amp; Land</album><next>Next record</next>", "a template inserts the albums, omits missing albums and escapes XML");
    using (var json = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(albums)))
        Check(json.RootElement.GetProperty("now").GetProperty("album").GetString() == "Lift & Land" &&
            json.RootElement.GetProperty("next").GetProperty("album").GetString() == "Next record", "the Website JSON includes both albums");
    Check(MetadataTemplate.FillUrl("https://example.test/?artist={artist}&album={album}&next={next_album}", albums) ==
        "https://example.test/?artist=Luna%20Vale&album=Lift%20%26%20Land&next=Next%20record",
        "Metadata GET escapes the values and preserves the query separators");
    Check(MetadataTemplate.Fill("{artist} - {title} | {presenter}", info) == "Só título | Rita", "a template: an empty artist leaves no separator");
    Check(MetadataTemplate.Fill("<now>{title} &amp; {duration}</now>", info with { Now = info.Now! with { Title = "Rock & Roll" } }, "now.xml") == "<now>Rock &amp; Roll &amp; 3:05</now>",
        "…escaped in an XML file");
    Check(MetadataTemplate.Fill("{artist} - {title}", info with { Now = null }) == "Rádio Check", "…nothing on air: the station's name");
    Check(MetadataTemplate.Fill("♪ {artist} - {title}", info) == "♪ Só título" && MetadataTemplate.Fill("{station} - {artist} - {title}", info) == "Rádio Check - Só título",
        "…an empty field in the middle takes one separator with it");
    var odd = info with { Now = new NowPlayingItem("{title}", "Re:  Two  Spaces -", "music", 0, null) };
    Check(MetadataTemplate.Fill("{artist} / {title}", odd) == "{title} / Re:  Two  Spaces -", "…the song's own text is never changed (braces, spaces, a dash at the end)");
    var mode = info with { Now = new NowPlayingItem("", "Mode:", "music", 0, null), Show = null };
    Check(MetadataTemplate.Fill("{title} - {artist}", mode) == "Mode:" && MetadataTemplate.Fill("Now: {show} | {title}", mode) == "Now: Mode:",
        "…a separator stuck to a word stays (\"Mode:\", \"Now:\")");
    Check(MetadataTemplate.Fill("<a title='{title}'>", info with { Now = info.Now! with { Title = "O'Neil" } }, "a.html") == "<a title='O&#39;Neil'>", "…quotes escaped in HTML");

    string text = Path.Combine(work, "web", "nowplaying.txt");
    string xml = Path.Combine(work, "web", "nowplaying.xml");
    if (Directory.Exists(Path.GetDirectoryName(text))) Directory.Delete(Path.GetDirectoryName(text)!, true);
    var web = new WebNowPlayingSettings
    {
        Enabled = true, DelaySeconds = 2,
        Outputs =
        [
            new MetadataOutput { Template = "{artist} - {title}", Target = text },
            new MetadataOutput { Template = "<song><artist>{artist}</artist><next>{next_title}</next></song>", Target = xml },
        ],
    };
    using var sender = new WebNowPlaying(web, "Rádio Check", db.IsNotForWeb);
    var one = new Track(Guid.NewGuid(), songs[0], "Check 1", "Tone 1", 4);
    var two = new Track(Guid.NewGuid(), songs[1], "Check 2", "Tone 2", 4);
    sender.Update(one, two);
    Thread.Sleep(1000);
    Check(!File.Exists(text), "held back by the delay");
    Check(Wait(() => File.Exists(text) && File.ReadAllText(text) == "Check 1 - Tone 1", 4), "…then written to the file from its template");
    Check(File.Exists(xml) && File.ReadAllText(xml) == "<song><artist>Check 1</artist><next></next></song>", "…a song kept off the website isn't shown as next either");
    sender.Update(two, null);
    Thread.Sleep(3000);
    Check(File.ReadAllText(text) == "Check 1 - Tone 1", "a song kept off the website: the file keeps the last song");
    sender.Update(new Track(Guid.NewGuid(), songs[2], "Check 3", "Tone 3", 4, TrackKind.Jingle), null);
    Thread.Sleep(3000);
    Check(File.ReadAllText(text) == "Check 1 - Tone 1", "Songs only: a jingle leaves it too");
    sender.Update(new Track(Guid.NewGuid(), songs[3], "Check 4", "Tone 4", 4), null);
    Check(Wait(() => File.ReadAllText(text) == "Check 4 - Tone 4", 4), "the next song is written");
    db.SetAttributes([hidden.Id], new TrackAttributes(NotForWeb: false));

    // An FTP server that takes the connection and never answers, and a fallback picture that isn't there: the
    // file beside them is written at once, and the others fail with a reason instead of hanging.
    var silent = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    silent.Start();
    var held = new List<System.Net.Sockets.TcpClient>();
    _ = Task.Run(async () => { try { while (true) held.Add(await silent.AcceptTcpClientAsync()); } catch { } });
    MetadataOutput.FtpTimeout = TimeSpan.FromSeconds(2);
    string beside = Path.Combine(work, "web", "beside.txt");
    var stalled = new WebNowPlayingSettings
    {
        Enabled = true,
        Outputs =
        [
            new MetadataOutput { Target = $"ftp://127.0.0.1:{((System.Net.IPEndPoint)silent.LocalEndpoint).Port}/np.txt" },
            new MetadataOutput { Kind = MetadataOutputKind.Cover, Target = Path.Combine(work, "web", "cover.jpg"), Fallback = Path.Combine(work, "no-logo.png") },
            new MetadataOutput { Template = "{title}", Target = beside },
        ],
    };
    using var stuck = new WebNowPlaying(stalled, "Rádio Check");
    var started = DateTime.UtcNow;
    stuck.Update(new Track(Guid.NewGuid(), songs[2], "Check 3", "Tone 3", 4), null);
    Check(Wait(() => File.Exists(beside), 1.5), "a stalled FTP server holds up no other output");
    var sendNow = stuck.SendNowAsync();
    // Waited for with the UI thread running: the send finishes on it, as when the Send now button awaits it.
    Check(WaitUi(() => sendNow.IsCompleted, 8) && sendNow.Result is { Length: > 0 }, $"…it gives up with a reason ({(sendNow.IsCompleted ? sendNow.Result : "still waiting")})");
    Check(stuck.Error != null, "…and the picture that isn't there is reported, not skipped");
    silent.Stop();
    held.ForEach(c => c.Dispose());
}

// ───────────────────────── The website's Test buttons ─────────────────────────

Console.WriteLine("Station settings → Website: Test buttons (the page, each text and the cover), also in Aertonn Production");
{
    string logo = Path.Combine(work, "web-test", "station-logo.png");
    Directory.CreateDirectory(Path.GetDirectoryName(logo)!);
    File.WriteAllBytes(logo, [0x89, 0x50, 0x4E, 0x47, 9, 9]);
    var edited = new AppSettings { StationName = "Rádio Check", LogoPath = logo };
    var sw = new SettingsWindow(edited, null, null, SettingsScope.Station, _ => null);
    var onAir = new Track(Guid.NewGuid(), songs[0], "Check 1", "Tone 1", 4);
    sw.OnAirForTest = () => new WebTestNow(onAir, DateTime.UtcNow.AddSeconds(-30), null, null, Partial: true);
    var testOutput = typeof(SettingsWindow).GetMethod("TestOutput", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    var testPost = typeof(SettingsWindow).GetMethod("TestPost", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    string RunOutput(MetadataOutput o)
    {
        var result = new TextBlock();
        var task = (Task)testOutput.Invoke(sw, [o, result, new Button()])!;
        WaitUi(() => task.IsCompleted, 20);
        return result.Text ?? "";
    }
    string textFile = Path.Combine(work, "web-test", "now.txt");
    string said = RunOutput(new MetadataOutput { Kind = MetadataOutputKind.Text, Template = "{artist} - {title}", Target = textFile });
    Check(File.Exists(textFile) && File.ReadAllText(textFile) == "Check 1 - Tone 1" && said.StartsWith("✓"), $"Test on a text: written once with what is on air ({said})");
    said = RunOutput(new MetadataOutput { Kind = MetadataOutputKind.Text, Template = "{started}", Target = textFile, Enabled = false });
    Check(File.ReadAllText(textFile) == DateTime.Now.AddSeconds(-30).ToString("HH:mm") && said.Contains(L.T("(this one is switched off: on air it isn't written)")),
        $"…when it started, not when Test was clicked; a row switched off is written, and it says so ({said})");
    var jingle = new Track(Guid.NewGuid(), songs[1], "", "Jingle Manhãs", 4, TrackKind.Jingle);
    sw.OnAirForTest = () => new WebTestNow(jingle, DateTime.UtcNow, null, null);
    File.WriteAllText(textFile, "before");
    said = RunOutput(new MetadataOutput { Kind = MetadataOutputKind.Text, Template = "{title}", Target = textFile });
    Check(File.ReadAllText(textFile) == "before" && said.StartsWith("Nothing sent"), $"…the rules of the air: with Songs only, a jingle on air isn't written ({said})");
    sw.OnAirForTest = () => new WebTestNow(onAir, DateTime.UtcNow, null, null);
    sw.NotForWebForTest = path => path == songs[0];
    said = RunOutput(new MetadataOutput { Kind = MetadataOutputKind.Text, Template = "{title}", Target = textFile });
    Check(File.ReadAllText(textFile) == "before", $"…nor a song kept off the website ({said})");
    sw.NotForWebForTest = null;
    sw.OnAirForTest = () => null;
    RunOutput(new MetadataOutput { Kind = MetadataOutputKind.Text, Template = "{artist} - {title}", Target = textFile });
    Check(File.ReadAllText(textFile) == "Rádio Check", "…nothing on air: the station's name, never made-up test words on the live website");

    string picture = Path.Combine(work, "web-test", "logo.png");
    byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    File.WriteAllBytes(picture, png);
    string coverFile = Path.Combine(work, "web-test", "cover.png");
    said = RunOutput(new MetadataOutput { Kind = MetadataOutputKind.Cover, Target = coverFile, Fallback = picture });
    Check(File.Exists(coverFile) && File.ReadAllBytes(coverFile).SequenceEqual(png) && said.StartsWith("✓"), $"Test on the cover: a song without a cover sends the picture for those ({said})");
    File.Delete(coverFile);
    said = RunOutput(new MetadataOutput { Kind = MetadataOutputKind.Cover, Target = coverFile });
    Check(!File.Exists(coverFile) && !said.StartsWith("✓"), $"…no cover and no picture: nothing written (not even the logo: on air it isn't), and it says why ({said})");
    Check(RunOutput(new MetadataOutput { Kind = MetadataOutputKind.Text, Target = "" }).Length > 0 && !RunOutput(new MetadataOutput { Kind = MetadataOutputKind.Cover, Target = "" }).StartsWith("✓"),
        "…with no address: asks for one");

    // The page (the PHP): what it got, and when it refuses.
    var port = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    port.Start();
    int free = ((System.Net.IPEndPoint)port.LocalEndpoint).Port;
    port.Stop();
    using var page = new System.Net.HttpListener();
    page.Prefixes.Add($"http://127.0.0.1:{free}/");
    page.Start();
    var got = new List<(string Method, string Path, string Key, string Body)>();
    _ = Task.Run(async () =>
    {
        while (page.IsListening)
        {
            System.Net.HttpListenerContext ctx;
            try { ctx = await page.GetContextAsync(); } catch { break; }
            string body = new StreamReader(ctx.Request.InputStream).ReadToEnd();
            string key = ctx.Request.Headers["X-Api-Key"] ?? "";
            lock (got) got.Add((ctx.Request.HttpMethod, ctx.Request.Url!.PathAndQuery, key, body));
            ctx.Response.StatusCode = key == "secret" ? 200 : 403;
            ctx.Response.Close();
        }
    });
    sw.OnAirForTest = () => new WebTestNow(onAir, DateTime.UtcNow, null, null);
    sw.WebUrlBox.Text = $"http://127.0.0.1:{free}/nowplaying.php";
    sw.WebKeyBox.Text = "secret";
    var post = (Task)testPost.Invoke(sw, [])!;
    WaitUi(() => post.IsCompleted, 20);
    lock (got) Check(got.Count == 1 && got[0].Method == "POST" && got[0].Body.Contains("\"title\":\"Tone 1\"") && sw.WebPostTestText.Text!.StartsWith("✓"),
        $"Test on the page's address: the JSON posted once, with the key ({sw.WebPostTestText.Text})");
    sw.WebKeyBox.Text = "wrong";
    post = (Task)testPost.Invoke(sw, [])!;
    WaitUi(() => post.IsCompleted, 20);
    Check(sw.WebPostTestText.Text!.StartsWith("✗") && sw.WebPostTestText.Text.Contains("403"), $"…a page that refuses it: what it answered ({sw.WebPostTestText.Text})");
    said = RunOutput(new MetadataOutput { Kind = MetadataOutputKind.Cover, Target = $"http://127.0.0.1:{free}/nowplaying.php?file=cover.png", Password = "secret", Fallback = picture });
    lock (got) Check(said.StartsWith("✓") && got[^1].Method == "PUT" && got[^1].Path.EndsWith("file=cover.png") && got[^1].Body.Length > 0, $"…the cover to the PHP page, in a PUT with its key ({said})");
    said = RunOutput(new MetadataOutput
    {
        Kind = MetadataOutputKind.HttpGet, Target = $"http://127.0.0.1:{free}/nowplaying.php?title={{title}}", Password = "secret",
    });
    lock (got) Check(said.StartsWith("✓") && got[^1] is ("GET", "/nowplaying.php?title=Tone%201", "secret", ""),
        $"…a GET uses the URL template and sends the key ({said})");
    page.Stop();
    Directory.Delete(Path.Combine(work, "web-test"), true);
}

// ───────────────────────── RDS: RT+ over UECP ─────────────────────────

Console.WriteLine("RDS: RT+ over UECP (as an encoder reads the frames)");
{
    var rds = new RdsSettings { Protocol = RdsProtocol.Uecp, RtPlus = true, RtPlusGroup = 11, SiteAddress = 1, EncoderAddress = 2 };
    var song = new Track(Guid.NewGuid(), songs[0], "Dulce Pontes", "Canção do Mar", 200);
    var (ps, rt) = RdsText.Compose(rds, song, "Rádio Check");
    var tags = RdsText.RtPlusTags(rds, song, rt);
    byte[] bytes = RdsText.Uecp(rds, ps, rt, true, tags, toggle: true);

    // The frames: FE … FF, with FD 00/01/02 standing for FD/FE/FF; address, sequence, length, message, CRC.
    var messages = new List<byte[]>();
    bool crcOk = true;
    for (int i = 0; i < bytes.Length; i++)
    {
        if (bytes[i] != 0xFE) continue;
        var body = new List<byte>();
        for (i++; bytes[i] != 0xFF; i++) body.Add(bytes[i] == 0xFD ? (byte)(0xFD + bytes[++i]) : bytes[i]);
        ushort crc = (ushort)(body[^2] << 8 | body[^1]);
        crcOk &= RdsText.Crc(body.Take(body.Count - 2)) == crc && body[0] == 0x00 && body[1] == 0x42 && body[3] == body.Count - 6;
        messages.Add(body.Skip(4).Take(body[3]).ToArray());
    }
    Check(crcOk && messages.Count == 6, $"PS, RT and four RT+ messages, each in a frame with its address and a good CRC ({messages.Count})");
    var config = messages.Where(m => m[0] == 0x40).ToList();
    Check(config.Count == 2 && config[0].SequenceEqual(new byte[] { 0x40, 0x16, 0x4B, 0xD7, 0x03, 0, 0, 0 }) && config[1].SequenceEqual(new byte[] { 0x40, 0x16, 0x4B, 0xD7, 0x02, 0, 0, 3 }),
        "the RT+ application (AID 4BD7) announced in group 11A, replacing what the encoder had (silent for 3 minutes: the encoder says so)");
    Check(RdsText.RtPlusUecp(rds, tags, false, announce: false).All(m => m[0] == 0x42), "…announced once per connection: after that, only the tags");
    var group = messages.Last(m => m[0] == 0x42);
    ulong bits = (ulong)(group[3] & 0x1F) << 32 | (ulong)group[4] << 24 | (ulong)group[5] << 16 | (ulong)group[6] << 8 | group[7];
    int Field(int from, int width) => (int)(bits >> (37 - from - width) & ((1UL << width) - 1));
    string Tagged(int start, int len) => rt.Substring(start, len + 1);
    Check(group[1] == 0x16 && group[2] == 0x02 && Field(0, 1) == 1 && Field(1, 1) == 1, "the tags in a free-format group 11A, item toggle and item running set");
    Check(Field(2, 6) == RdsText.RtPlusTitle && Tagged(Field(8, 6), Field(14, 6)) == "Canção do Mar"
          && Field(20, 6) == RdsText.RtPlusArtist && Tagged(Field(26, 6), Field(32, 5)) == "Dulce Pontes",
        $"…which mark the title and the artist in the radio text ({rt})");

    // The item toggle changes with each new song, even when its tags fall in the same places as the last one's.
    using var output = new RdsOutput(rds.Clone(), "Rádio Check");
    bool Toggle() => (bool)typeof(RdsOutput).GetField("_toggle", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(output)!;
    output.Update(song);
    bool first = Toggle();
    var next = new Track(Guid.NewGuid(), songs[1], "Dulce Pontez", "Canção do Mal", 200); // the same lengths
    output.Update(next);
    bool second = Toggle();
    output.Update(next, new ShowInfo("Manhãs", "Rita", "")); // the same song, the show's name changed
    Check(second != first && Toggle() == second, $"RT+ item toggle: changed for a new song with equally long names, not for the same song ({first}, {second}, {Toggle()})");
}

// ───────────────────────── Release notes ─────────────────────────

Console.WriteLine("Aertonn Tempo (the studio clock)");
{
    var tempo = new TempoWindow { Width = 700, Height = 760 };
    var face = tempo.FindControl<StudioClock>("Clock")!;
    face.Fixed = DateTime.Today.AddHours(10).AddMinutes(41).AddSeconds(37);
    StudioSign.Show("MIC LIVE");
    tempo.Show();
    Pump(10);
    var signBox = tempo.FindControl<Border>("SignBox")!;
    var topText = tempo.FindControl<TextBlock>("TopText")!;
    Check(signBox.IsVisible && tempo.FindControl<TextBlock>("SignText")!.Text == "MIC LIVE", "the on-air program's sign (MIC LIVE) over the clock");
    Check(topText.Text?.Contains("-18:23") == true && tempo.FindControl<TextBlock>("DateText")!.Text?.Length > 0,
        $"the date, and the time to the top of the hour ({topText.Text})");
    // The right-click menu's option, clicked: unticked, no sign, kept; clicked again: back.
    var signItem = tempo.MenuForChecks.Items.OfType<MenuItem>().First(m => m.Name == "SignItem");
    bool wasOn = (signItem.Header as string)?.StartsWith("✓") == true;
    signItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    Pump(3);
    Check(wasOn && (signItem.Header as string)?.StartsWith("✓") == false && !signBox.IsVisible && !TempoSettings.Load().ShowSign,
        $"Show the ON AIR sign, unticked on the right-click menu: no sign, and kept ({signItem.Header})");
    signItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    Pump(3);
    StudioSign.Clear(); // the on-air program closing
    typeof(TempoWindow).GetMethod("Refresh", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(tempo, null);
    Check((signItem.Header as string)?.StartsWith("✓") == true && TempoSettings.Load().ShowSign && !signBox.IsVisible,
        "…ticked again; and the sign goes out at once when the on-air program closes");
    face.Fixed = null;
    Check(Math.Abs((face.Time - StationTime.Now).TotalSeconds) < 2, "the station's time (its time zone)");
    tempo.Close();
    Pump(5);
}

Console.WriteLine("The studios' logs in Aertonn Production, and what is risky in a setup");
{
    using var engine = NewEngine();
    var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
    using var keeper = new StreamKeeper(0, lines.Enqueue, () => true);
    // Five seconds into a four-second buffer, then stop supplying audio and let the buffer drain.
    byte[] samples = new byte[44100 * 2 * sizeof(float) * 5];
    var buffer = System.Runtime.InteropServices.GCHandle.Alloc(samples, System.Runtime.InteropServices.GCHandleType.Pinned);
    try { keeper.Feed(buffer.AddrOfPinnedObject(), samples.Length); }
    finally { buffer.Free(); }
    Check(Wait(() => lines.Any(line => line == "Audio buffer overrun feeding the stream: 1000 ms dropped" &&
        LogShipper.IsProblem(line)), 5), "the stream reports how much audio an overrun dropped as a Studio problem");
    Check(Wait(() => lines.Any(line => line.StartsWith("Audio buffer underrun feeding the stream") &&
        LogShipper.IsProblem(line)), 7), "a running stream reports a drained buffer as a Studio problem");
    Check(LogShipper.IsProblem("Audio buffer underrun on source: Test") &&
        LogShipper.IsProblem("Audio buffer underrun on output: Test") &&
        LogShipper.IsProblem("Audio output device stopped unexpectedly: Test") &&
        !LogShipper.IsProblem("Audio output resumed: Test"), "Studio problem filtering distinguishes native audio faults from recovery");
}
{
    var ldb = LibraryDb.Open(new LibrarySettings { File = Path.Combine(work, "studio-log.db") });
    Directory.CreateDirectory(AppLog.Folder);
    var today = StationTime.Today;
    string logFile = Path.Combine(AppLog.Folder, $"{today:yyyy-MM-dd}.log");
    File.WriteAllLines(logFile, [
        "09:54:41  No ar: Laginha - No Escurinho do Cinema",
        "09:57:18  Display: the position isn't moving: state Playing, card queue 0 bytes",
        "09:57:20  Error: System.IO.IOException: the network name is no longer available",
        "   at Playout.Engine.Something()",
        "09:58:34  No ar: Comercial",
    ]);
    var shipper = new LogShipper(() => ldb, "checks|studio-log");
    foreach (var old in Directory.GetFiles(AppLog.Folder, "sent-*.json")) File.Delete(old); // from the beginning of the file written here
    var ship = typeof(LogShipper).GetMethod("Ship", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    ship.Invoke(shipper, null);
    // Other checks may write to the same log meanwhile: these lines are looked for, not counted with the rest.
    List<StudioLogLine> Mine() => ldb.StudioLog(StationStore.Station, AppInfo.ComputerName, today)
        .Where(l => l.Line.Contains("Laginha") || l.Line.Contains("position isn't moving") || l.Line.Contains("network name") || l.Line.Contains("Comercial") || l.Line.Contains("Sweeper")).ToList();
    var sentLines = Mine();
    Check(sentLines.Count == 4 && sentLines.Count(l => l.Problem) == 2 && sentLines.Any(l => l.Problem && l.Line.Contains("Something()")),
        $"a computer's log is sent to the library, the problems marked, an error with its details as one ({sentLines.Count} lines, {sentLines.Count(l => l.Problem)} problems)");
    File.AppendAllText(logFile, "10:00:01  No ar: Sweeper" + Environment.NewLine + "10:00:0");
    ship.Invoke(shipper, null);
    var again = Mine();
    Check(again.Count == 5 && again.Count(l => l.Line == "No ar: Sweeper") == 1, $"…then only the new whole lines, none twice (a line being written waits) ({again.Count})");
    shipper.Dispose();
    var problems = ldb.StudioProblems(StationStore.Station, today).Where(l => l.Line.Contains("position isn't moving") || l.Line.Contains("network name")).ToList();
    Check(problems.Count == 2 && LogShipper.IsProblem("Watchdog: the app stopped unexpectedly (exit code 3)") && !LogShipper.IsProblem("No ar: HRS14"),
        "…the station's problems read back (Home: Needs attention)");
    var view = new StudiosLogView(ldb);
    var host = new Window { Content = view, Width = 900, Height = 600 };
    host.Show();
    Pump(10);
    var reading = view.Reload(computers: true);
    WaitUi(() => reading.IsCompleted, 10);
    var list = view.FindControl<ListBox>("LineList")!;
    int all = list.ItemCount;
    view.FindControl<CheckBox>("ProblemsBox")!.IsChecked = true;
    Pump(3);
    Check(all >= 5 && list.ItemCount >= 2 && list.ItemCount < all, $"Aertonn Production → Station → Studios shows them, only the problems when asked ({list.ItemCount} of {all})");
    host.Close();
    var setup = SetupCheck.Now();
    Check(setup.All(w => w.Short.Length > 0 && w.Text.Length > 0), $"what is risky in this computer's setup is looked at ({(setup.Count == 0 ? "nothing" : string.Join("; ", setup.Select(w => w.Short)))})");
}

Console.WriteLine("Shows as podcasts (Aertonn Rec)");
{
    string recFolder = Path.Combine(work, "rec-podcast"), podFolder = Path.Combine(work, "podcasts");
    if (Directory.Exists(podFolder)) Directory.Delete(podFolder, true);
    var clock = StationTime.Now;
    // A five-minute show that ended a quarter of an hour ago, and ten minutes of recording around it.
    var showStart = new DateTime(clock.Year, clock.Month, clock.Day, clock.Hour, clock.Minute, 0).AddMinutes(-20);
    string recFile = RecService.FileFor(recFolder, "RE_", showStart.AddMinutes(-2), ".wav");
    Directory.CreateDirectory(Path.GetDirectoryName(recFile)!);
    File.Copy(Audio.Make(Path.Combine(work, "podcast-tone"), 1, seconds: 600, rate: 8000, channels: 1)[0], recFile, overwrite: true);
    string cache = AppSettings.StationFile("schedule-cache.json");
    string? cacheBefore = File.Exists(cache) ? File.ReadAllText(cache) : null;
    var podData = new ScheduleData { Shows = { new LiveShow { Name = "Brunch", Minutes = 5, Slots = [new WeekTime { Day = showStart.DayOfWeek, Time = showStart.ToString("HH:mm:ss") }] } } };
    podData.Normalize();
    podData.WriteFile(cache); // as the on-air program on this computer keeps it
    try
    {
        string stateFile = Path.Combine(AppSettings.DataFolder, "podcasts.json");
        if (File.Exists(stateFile)) File.Delete(stateFile);
        // A new file every minute here: the one holding the show's end is closed by now (an episode waits for that).
        var recSettings = new RecSettings { Folder = recFolder, Prefix = "RE_", StationName = "Rádio Exemplo", FileMinutes = 1,
            Podcasts = new PodcastSettings { Enabled = true, Folder = podFolder, Address = "https://example.com/pod/", Keep = 5 } };
        var said = new List<string>();
        // The recording file holding the show's end still open (an hour-long file started a minute before it ended):
        // not made yet, and Make the last one now says when.
        var open = recSettings.Clone();
        open.FileMinutes = 60;
        open.StartMinute = (showStart.AddMinutes(5).Minute + 59) % 60;
        var waiting = new PodcastMaker(() => open, m => { lock (said) said.Add(m); });
        var answer = waiting.MakeLatestAsync(open);
        WaitUi(() => answer.IsCompleted, 30);
        Check(answer.IsCompleted && answer.Result.Contains("once its recording file has closed") && !Directory.Exists(podFolder),
            $"a show whose last recording file is still being written isn't made yet ({(answer.IsCompleted ? answer.Result : "…")})");
        var maker = new PodcastMaker(() => recSettings, m => { lock (said) said.Add(m); });
        maker.Check(clock);
        bool made = WaitUi(() => File.Exists(Path.Combine(podFolder, "podcast.xml")), 60);
        var episodes = Directory.Exists(podFolder) ? Directory.GetFiles(podFolder, "Brunch *.mp3") : [];
        double length = episodes.Length == 1 ? AudioProbe.Duration(episodes[0]) ?? 0 : 0;
        Check(made && episodes.Length == 1 && Math.Abs(length - 300) < 3,
            $"a show that ended is made into an episode, its stretch of the recordings ({episodes.Length} file, {length:0} s; {string.Join(" | ", said)})");
        string feed = made ? File.ReadAllText(Path.Combine(podFolder, "podcast.xml")) : "";
        Check(feed.Contains("<enclosure url=\"https://example.com/pod/Brunch%20") && feed.Contains("<itunes:duration>00:05:00") && feed.Contains("Rádio Exemplo"),
            "…and the feed links it where the folder is published");
        maker.Check(clock);
        Thread.Sleep(1500);
        Pump(5);
        Check(Directory.GetFiles(podFolder, "*.mp3").Length == 1 && PodcastMaker.Made().Count(e => e.File.Length > 0) == 1, "…and never made twice");
    }
    finally
    {
        if (cacheBefore != null) File.WriteAllText(cache, cacheBefore); else File.Delete(cache);
    }
}

Console.WriteLine("Release notes in the update window");
{
    const string body = "## What's new\n- **Website**: files by FTP\n- See [the manual](https://example.org)\n\n**Full Changelog**: https://github.com/x/y/compare/v1...v2\n\n"
        + "<!-- downloads -->\n## Downloads\n\n<table>\n<tr><td>Windows</td><td><a href=\"https://x\">setup.exe</a></td></tr>\n</table>\n<!-- /downloads -->";
    string plain = Updates.PlainNotes(body);
    Check(plain == "What's new\n• Website: files by FTP\n• See the manual", $"plain text: no downloads table, links or Markdown ({plain.Replace("\n", " | ")})");
    Check(Updates.PlainNotes("**Full Changelog**: https://x\n\n<!-- downloads -->\n<table></table>\n<!-- /downloads -->") == "", "…nothing else: empty (\"No release notes.\")");
    string text = Updates.PlainNotes("- Mixer: level < 0 dB now warns\n- Website: \\\"Send now\\\" fixed\n- Cart -> next; List<string> kept");
    Check(text == "• Mixer: level < 0 dB now warns\n• Website: \"Send now\" fixed\n• Cart -> next; List<string> kept", $"…a < or > in a note is text, not a tag ({text.Replace("\n", " | ")})");
}

// ───────────────────────── Listener counts ─────────────────────────

Console.WriteLine("Listener counts (Icecast and Shoutcast statistics, every minute, hour by hour)");
{
    const string one = """{"icestats":{"admin":"x","source":{"listenurl":"http://s.example:8000/live","listeners":12,"title":"A \"B\""}}}""";
    const string two = """{"icestats":{"source":[{"listenurl":"http://s.example:8000/live","listeners":12},{"listenurl":"http://s.example:8000/live.aac","listeners":"5"},{"listenurl":"http://s.example:8000/other","listeners":40}]}}""";
    Check(ListenerStats.Parse(one, ListenerStats.MountList("", "/live"))?.Count == 12, "Icecast: the stream's mount point (one source: an object, not a list)");
    Check(ListenerStats.Parse(two, ListenerStats.MountList("/live, live.aac", "/live"))?.Count == 17 && ListenerStats.Parse(two, ListenerStats.MountList("*", "/live"))?.Count == 57,
        "…several mount points added up (\"live.aac\" without the slash too), * counts them all, another station's mount isn't counted");
    var gone = ListenerStats.Parse(two, ListenerStats.MountList("", "/gone"));
    Check(gone is { Count: null } && gone.Problem!.Contains("/live.aac") && ListenerStats.Parse("""{"icestats":{"admin":"x"}}""", ["/live"])?.Count == 0,
        $"…a mount point the server doesn't have: no count, and what it has (not 0 for ever: {gone?.Problem}); nothing on air: 0");
    Check(ListenerStats.Parse("""{"icestats":{"source":{"listenurl":"http://h:8000/r%C3%A1dio","listeners":3}}}""", ListenerStats.MountList("/Rádio", ""))?.Count == 3,
        "…a mount point with an accent, or in other capitals");
    const string several = """{"currentlisteners":30,"streams":[{"id":1,"streampath":"/stream","currentlisteners":10},{"id":2,"streampath":"/two","currentlisteners":20}]}""";
    Check(ListenerStats.Parse(several, ListenerStats.MountList("/two", ""))?.Count == 20 && ListenerStats.Parse(several, ListenerStats.MountList("*", ""))?.Count == 30,
        "Shoutcast 2 with several stations on the server: only this one's stream");
    Check(ListenerStats.Parse("""{"totalstreams":1,"currentlisteners":33,"peaklisteners":50}""", [])?.Count == 33
          && ListenerStats.Parse("<HTML><meta http-equiv=\"Pragma\"><body>21,1,44,500,19,128,Song</body></html>", [])?.Count == 21,
        "Shoutcast 2 (statistics?json=1) and Shoutcast 1 (7.html)");
    Check(ListenerStats.Parse("<html>404</html>", []) == null && ListenerStats.Parse("{broken", []) == null, "…a page that isn't statistics: no count (not 0)");
    var pages = ListenerStats.Pages("stream.example:8000", shoutcast: false);
    Check(pages.Count == 3 && pages[0].ToString() == "http://stream.example:8000/status-json.xsl" && ListenerStats.Pages("stream.example:8000", true)[0].AbsolutePath == "/statistics",
        "the server's address: Icecast's page first (Shoutcast's first for a Shoutcast stream), the others if it doesn't answer");
    Check(ListenerStats.Pages("https://host/stats?sid=1&json=1", false) is [var only] && only.Query == "?sid=1&json=1" && ListenerStats.Pages("", false).Count == 0,
        "…a statistics page of its own: only that one");
    var pasted = ListenerStats.Pages("http://stream.example:8000/stream", false);
    Check(pasted.Count == 6 && pasted[0].AbsolutePath == "/stream/status-json.xsl" && pasted[3].AbsolutePath == "/status-json.xsl" && ListenerStats.MountIn("http://stream.example:8000/stream") == "/stream"
          && ListenerStats.MountIn("stream.example:8000") == null,
        "…the stream's address pasted (…:8000/stream): the server's pages (under it, then at the root), counting that mount point");

    // A server that answers, and the counts kept in the library.
    var port = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    port.Start();
    int free = ((System.Net.IPEndPoint)port.LocalEndpoint).Port;
    port.Stop();
    using var server = new System.Net.HttpListener();
    server.Prefixes.Add($"http://127.0.0.1:{free}/");
    server.Start();
    var asked = new List<string>();
    _ = Task.Run(async () =>
    {
        while (server.IsListening)
        {
            System.Net.HttpListenerContext ctx;
            try { ctx = await server.GetContextAsync(); } catch { break; }
            lock (asked) asked.Add(ctx.Request.Url!.PathAndQuery);
            // An Icecast server: no Shoutcast statistics.
            string path = ctx.Request.Url!.AbsolutePath;
            byte[] body = System.Text.Encoding.UTF8.GetBytes(path == "/status-json.xsl" ? two : path == "/audio/7.html" ? "ID3 not statistics" : "not here");
            ctx.Response.StatusCode = path is "/status-json.xsl" or "/audio/7.html" ? 200 : 404;
            if (path == "/audio/7.html") ctx.Response.ContentType = "audio/mpeg";
            ctx.Response.OutputStream.Write(body);
            ctx.Response.Close();
        }
    });
    var settings = AppSettings.Load();
    var db = LibraryDb.Open(settings.Library);
    long station = CurrentStation.Id;
    using (var counter = new ListenerCounter(new ListenerSettings { Enabled = true, Mounts = "/live,/live.aac" }, "127.0.0.1", free, "/live", shoutcast: true, () => db))
    {
        Check(Wait(() => counter.Count != null, 10) && counter.Count == 17 && counter.Error == null,
            $"the computer on air reads the listeners from the stream server ({counter.Count}, {counter.Error ?? "ok"})");
        lock (asked) Check(asked.Count == 3 && asked[0].StartsWith("/statistics") && asked[1] == "/7.html" && asked[2] == "/status-json.xsl", $"…a Shoutcast stream on an Icecast server: Shoutcast's pages, then Icecast's ({string.Join(", ", asked)})");
    }
    var now = ListenersDb.Now(db, DateTime.Now);
    Check(now is { Listeners: 17 } && ListenersDb.Read(db, DateTime.Today, DateTime.Today).Any(l => l.Listeners == 17), "…and keeps the count in the library, for Aertonn Production");
    Check(ListenersDb.Now(db, DateTime.Now, station + 1) == null, "…for its own station only");
    using (var down = new ListenerCounter(new ListenerSettings { Enabled = true, Server = $"http://127.0.0.1:{free}/nothing" }, "", 0, "/live", false, () => db))
        Check(Wait(() => down.Error != null, 10) && down.Count == null, $"a server that doesn't give statistics: an error, no count ({down.Error})");
    using (var pastedMount = new ListenerCounter(new ListenerSettings { Enabled = true, Server = $"127.0.0.1:{free}/live.aac" }, "", 0, "/live", false, () => null))
        Check(Wait(() => pastedMount.Count != null, 10) && pastedMount.Count == 5, $"the stream's address in Statistics from: that mount point counted ({pastedMount.Count}, {pastedMount.Error ?? "ok"})");
    using (var audio = new ListenerCounter(new ListenerSettings { Enabled = true, Server = $"http://127.0.0.1:{free}/audio/7.html" }, "", 0, "/live", false, () => null))
        Check(Wait(() => audio.Error != null, 10) && audio.Count == null && audio.Error!.Contains("http://host:port"), $"…audio where statistics should be: not read, and said so ({audio.Error})");
    server.Stop();

    // A day of counts: hour by hour, and the listeners when something started.
    var day = DateTime.Today.AddDays(-3);
    foreach (var (m, n) in new[] { (8 * 60 + 0, 10), (8 * 60 + 1, 20), (8 * 60 + 59, 30), (9 * 60 + 30, 5) }) ListenersDb.Add(db, station, day.AddMinutes(m), n);
    ListenersDb.Add(db, station, day.AddMinutes(8 * 60 + 1), 24); // the same minute again: replaced
    var samples = ListenersDb.Read(db, day, day);
    var hours = ListenersDb.Hours(samples);
    Check(samples.Count == 4 && hours.Count == 2 && hours[0] is { Peak: 30, Low: 10, Counts: 3 } && Math.Abs(hours[0].Average - 64 / 3.0) < 0.01 && hours[1].Peak == 5,
        $"hour by hour: the average, the most and the fewest ({string.Join("; ", hours.Select(h => $"{h.Hour:HH} {h.Average:0.0}/{h.Peak}/{h.Low}"))})");
    Check(ListenersDb.At(samples, day.AddHours(8).AddSeconds(90)) == 24 && ListenersDb.At(samples, day.AddHours(9).AddMinutes(34)) == 5
          && ListenersDb.At(samples, day.AddHours(9).AddMinutes(40)) == null && ListenersDb.At(samples, day.AddHours(7)) == null,
        "the listeners when something started: its minute's count, else the one before (up to 5 minutes)");
    var entries = new List<AsRunEntry> { new(day.AddHours(8).AddMinutes(1).AddSeconds(30), null, "Music", "playlist", "", "", "Check 1", "Tone 1", "", "", "", "", "", songs[0]) };
    var everything = Report.Build(ReportKind.Everything, entries, day, day, "Rádio Check", listeners: samples);
    var perHour = Report.Build(ReportKind.Listeners, entries, day, day, "Rádio Check", listeners: samples);
    Check(everything.Columns[^1] == L.T("Listeners") && everything.Rows[0][^1] == "24" && Report.Build(ReportKind.Everything, entries, day, day, "x").Columns.Count == 16,
        "the as-run report: the listeners beside each item (no column without counts)");
    Check(perHour.Rows.Count == 2 && perHour.Rows[0][1] == "08:00" && perHour.Rows[0][3] == "30", "the listeners report: one row per hour");

    // Aertonn Production: the day's chart and what played in an hour.
    AsRunDb.Add(db, entries);
    var view = new ListenersView(db);
    var holder = new Window { Content = view, Width = 900, Height = 600 };
    holder.Show();
    view.DayBox.SelectedDate = day;
    Check(WaitUi(() => view.Chart.Children.OfType<Panel>().Count(c => c.Children.Count > 0) == 2, 5), "Aertonn Production → Listeners: a bar for each hour counted");
    view.ShowHour(8);
    Check(view.PlayedList.ItemsSource is IEnumerable<object> rows && rows.Cast<string>().Any(r => r.Contains("24") && r.Contains("Check 1 - Tone 1")),
        "…and for an hour, what played with the listeners when it started");
    holder.Close();
}

// ───────────────────────── Several stations in one library ─────────────────────────

Console.WriteLine("Stations");
{
    var settings = AppSettings.Load();
    Check(CurrentStation.Id == settings.Station, "the station is this computer's setting");
    var db = LibraryDb.Open(settings.Library);
    Thread.Sleep(1100); // the plays of the checks above are before this (times are to the second)
    var since = DateTime.UtcNow;
    Thread.Sleep(1100);
    db.RecordPlay(songs[0], "Check 1", "Tone 1", DateTime.UtcNow, "playlist");
    long first = CurrentStation.Id;
    CurrentStation.Id = first + 1;
    Check(db.PlaysSince(since).Count == 0 && db.LastStarted(songs[0]) == null, "another station doesn't count this station's plays");
    db.RecordPlay(songs[1], "Check 2", "Tone 2", DateTime.UtcNow, "playlist");
    CurrentStation.Id = first;
    Check(db.PlaysSince(since).Count == 1 && db.LastStarted(songs[0]) != null, $"…and this station only its own ({db.PlaysSince(since).Count} plays since, last {db.LastStarted(songs[0])})");

    // A second station: made with a copy of the first one's settings under its own name.
    var stationStore = new StationStore(db);
    var mine = stationStore.Load().Settings;
    long second = stationStore.AddStation("Rádio Dois");
    var list = db.Stations();
    Check(list.Count >= 2 && list.Any(st => st.Id == second && st.Name == "Rádio Dois"), "a new station in the library's list");
    CurrentStation.Id = second;
    Check(AppSettings.Load().Station == first && CurrentStation.Id == second,
        "rereading this computer's saved station does not switch the station active in the process");
    var copied = stationStore.Load().Settings;
    Check(mine == null || copied?.StationName == "Rádio Dois" && copied.StreamHost == "" && copied.StreamPassword == "" && !copied.WebNowPlaying.Enabled,
        "…with a copy of the first one's settings, under its own name, and nothing going out (stream, website) until set for it");
    var source = new ScheduleSource(() => db);
    long? emptyVersion = null;
    string? openError = null;
    try { emptyVersion = source.Version(); } catch (Exception ex) { openError = ex.Message; }
    Check(openError == null && emptyVersion == 0 && ScheduleSource.LoadLocal().Events.Count == 0,
        $"…it opens empty: no other station's schedule imported into it ({openError ?? "ok"})");
    Check(db.AddStation("Rádio Dois") is var third && db.Stations().First(st => st.Id == third).Name == "Rádio Dois (2)", "…a name already taken gets a number");
    CurrentStation.Id = first;

    // Rights per station: a user only for the second one may not work on the first.
    var users = new UserStore(db);
    long id = users.Save(new SintonizaUser { Name = "only-two", Permissions = Permission.Presenter.ToHashSet(), Stations = [second] }, "pw");
    var back = users.All().First(u => u.Id == id);
    Check(back.Stations.SetEquals([second]) && back.MayUse(second) && !back.MayUse(first) && users.All().First(u => u.Name == "admin").MayUse(first),
        "a user limited to some stations (the others, everywhere)");
    users.Delete(id);

    // A station's own admin: only the users of their station, and new users for it.
    long stationAdmin = users.Save(new SintonizaUser { Name = "admin-two", Permissions = Permission.All.ToHashSet(), Stations = [second] }, "pw");
    long twoDj = users.Save(new SintonizaUser { Name = "dj-two", Permissions = Permission.Presenter.ToHashSet(), Stations = [second] }, "pw");
    long both = users.Save(new SintonizaUser { Name = "dj-both", Permissions = Permission.Presenter.ToHashSet(), Stations = [first, second] }, "pw");
    var usersView = new UsersView(users, users.All().First(u => u.Id == stationAdmin));
    var usersHolder = new Window { Content = usersView, Width = 900, Height = 600 };
    usersHolder.Show();
    WaitUi(() => usersView.UserList.ItemCount > 0, 5);
    var listed = usersView.UserList.Items.Cast<object>().Select(o => o.ToString()!).ToList();
    Check(listed.Contains("admin-two") && listed.Contains("dj-two") && !listed.Contains("admin") && !listed.Contains("dj-both"),
        $"a station's own admin sees only that station's users (not the admins of all, nor one who also works elsewhere): {string.Join(", ", listed)}");
    usersView.AddButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Pump(4);
    Check(usersView.AllStationsBox.IsChecked == false && !usersView.AllStationsBox.IsEnabled, "…a user they add is for their station, never for all of them");
    // Renaming themselves doesn't make them an admin of every station.
    usersView.UserList.SelectedItem = "admin-two";
    Pump(4);
    usersView.NameBox.Text = "boss-two";
    usersView.SaveUserButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    WaitUi(() => usersView.UserList.Items.Cast<object>().Any(o => o.ToString() == "boss-two"), 5);
    var afterRename = usersView.UserList.Items.Cast<object>().Select(o => o.ToString()!).ToList();
    Check(afterRename.Contains("boss-two") && !afterRename.Contains("admin") && users.All().First(u => u.Id == stationAdmin).Stations.SetEquals([second]),
        $"…renaming themselves gives them nothing more: still their station only ({string.Join(", ", afterRename)})");
    usersHolder.Close();
    var allView = new UsersView(users, users.All().First(u => u.Name == "admin"));
    var allHolder = new Window { Content = allView, Width = 900, Height = 600 };
    allHolder.Show();
    WaitUi(() => allView.UserList.ItemCount > 0, 5);
    Check(allView.UserList.ItemCount == users.All().Count, "…the admin of every station sees everyone");
    allHolder.Close();

    // The log-in of Aertonn Production: with several stations, which one is chosen there, for a user who may work on it.
    var proLogin = new LoginWindow(db, AppInfo.ScheduleName, null, null) { ChooseStation = true };
    proLogin.Show();
    var picker = proLogin.Panel.StationPicker;
    Check(WaitUi(() => proLogin.Panel.StationPanel.IsVisible, 5) && picker.Items.Cast<StationInfo>().Any(st => st.Id == second),
        "Pro's log-in: a list of the stations when there are several");
    SintonizaUser? loggedIn = null;
    proLogin.LoggedIn += u => loggedIn = u;
    picker.SelectedItem = picker.Items.Cast<StationInfo>().First(st => st.Id == first);
    proLogin.Panel.UserBox.Text = "dj-two";
    proLogin.Panel.PasswordBox.Text = "pw";
    proLogin.Panel.LoginButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    WaitUi(() => proLogin.Panel.ErrorText.IsVisible, 5);
    Check(loggedIn == null && proLogin.Panel.ErrorText.IsVisible, $"…a user not allowed on the station chosen doesn't get in ({proLogin.Panel.ErrorText.Text})");
    picker.SelectedItem = picker.Items.Cast<StationInfo>().First(st => st.Id == second);
    proLogin.Panel.PasswordBox.Text = "pw";
    proLogin.Panel.LoginButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    WaitUi(() => loggedIn != null, 5);
    Check(loggedIn?.Name == "dj-two" && proLogin.ChosenStation == second, "…on their own station they do, and that is the station Pro opens on");
    proLogin.Close();

    // Pro's lock screen (after Log out): set up after it is on screen, the list is there too.
    var lockPanel = new LoginPanel();
    var lockHolder = new Window { Content = lockPanel, Width = 500, Height = 500 };
    lockHolder.Show();
    Pump(4);
    lockPanel.ChooseStation = true;
    lockPanel.Setup(db, AppInfo.ScheduleName, null, "", "Close");
    Check(WaitUi(() => lockPanel.StationPanel.IsVisible, 5), "…and on the lock screen after Log out");
    lockHolder.Close();

    // Pro starting again on another station keeps who is logged in: once, with the code it was given.
    var dj = users.All().First(u => u.Id == twoDj);
    string arg = LoginHandoff.Give(dj);
    Check(LoginHandoff.Take(["--restarted", arg], users)?.Id == twoDj, "Pro starting again on another station: still logged in, as the same user");
    Check(LoginHandoff.Take(["--restarted", arg], users) == null, "…once: the same code again logs no one in");
    LoginHandoff.Give(dj);
    Check(LoginHandoff.Take(["--restarted", LoginHandoff.Arg + "00112233445566778899AABBCCDDEEFF0011223344556677"], users) == null,
        "…a code that isn't the one left logs no one in");
    // The stream, from one studio to the other: the computer on air says whether it streams; one going on air in its place does too.
    db.StudioSeen(second, "studio-a", "Check 1 - Tone 1", "check", streaming: true);
    db.StudioSeen(second, "studio-b", "", "check", streaming: false);
    db.StudioSeen(second, "studio-c", "", "check"); // starting, or an older version: it doesn't say
    var seen = db.Studios(second).Studios;
    Check(seen.First(x => x.Computer == "studio-a").Streaming == true && seen.First(x => x.Computer == "studio-b").Streaming == false
          && seen.First(x => x.Computer == "studio-c").Streaming == null,
        "each studio says whether it is streaming, or nothing while it doesn't know (a standby keeps its own then)");
    users.Delete(stationAdmin);
    users.Delete(twoDj);
    users.Delete(both);

    // Aertonn Production on another station than this computer's on-air program: each keeps its own when saving.
    var emiCopy = AppSettings.Load(); // the on-air program's settings, read before Pro chose its station
    AppSettings.ForPro = true;
    AppSettings.Change(x => x.ProStation = second);
    AppSettings.ForPro = false;
    emiCopy.LastUser = "on air " + Guid.NewGuid().ToString("N"); // the on-air program saves (as it does every few seconds)
    emiCopy.Save();
    var computer = AppSettings.Load();
    Check(computer.ProStation == second && CurrentStation.Id == first, $"Aertonn Production's station stays when the on-air program saves; this computer's stays the on-air one's ({computer.ProStation}, {CurrentStation.Id})");
    Check(AppSettings.StationFile("as-run").EndsWith("as-run") && (CurrentStation.Id = second) == second && AppSettings.StationFile("as-run").EndsWith("as-run-" + second),
        "the as-run log and local copies are each station's own (as-run, as-run-2…)");
    CurrentStation.Id = first;
    computer.ProStation = 0;
    computer.Save();
    CurrentStation.Id = first;
}

Console.WriteLine("Aertonn Online (streams to a server and keeps it there)");
{
    // A server that answers as Icecast does to a source: 200 with the right password, 401 with another; it counts what it gets.
    var main = new FakeIcecast("hackme");
    var backup = new FakeIcecast("backup1");
    var tone = Audio.Make(Path.Combine(work, "online-fallback"), 1, seconds: 2, rate: 8000, channels: 1)[0];
    OnlineStreamer Streamer(OnlineServer server, OnlineServer? second = null, string? fallback = null) =>
        new(new OnlineOptions("No such input here", null, server, second, RetrySeconds: 1, BackupAfter: 1, Fallback: fallback, FallbackSeconds: 2, MainCheckSeconds: 2));

    var wrong = Streamer(new OnlineServer("127.0.0.1", main.Port, "/live", "source", "nope"));
    wrong.Start();
    Check(Wait(() => main.Refused >= 2, 6) && wrong.State is OnlineState.Waiting or OnlineState.Connecting && wrong.Error?.Contains("password") == true,
        $"a wrong password is refused, said so, and tried again every second ({main.Refused} tries: {wrong.Error})");
    wrong.Dispose();

    var s = Streamer(new OnlineServer("127.0.0.1", main.Port, "live", "source", "hackme"), fallback: tone);
    s.Start();
    Check(Wait(() => s.State == OnlineState.Online, 5) && main.LastRequest.StartsWith("SOURCE /live ") && main.LastRequest.Contains("audio/mpeg"),
        $"online with the right password, on its mount ({main.LastRequest.Split('\n')[0].Trim()})");
    long before = main.Received;
    Thread.Sleep(2000);
    double kbps = (main.Received - before) * 8 / 2000.0;
    Check(kbps is > 90 and < 170 && s.BytesSent > 0, $"the server gets the stream in real time, with no sound from the input ({kbps:0} kbps at 128)");
    Check(s.SecondsWithoutData > 1 && Wait(() => s.OnFallback, 5), "an input that isn't there isn't swapped for another one: the fallback file goes out instead");

    main.Stop();
    Check(Wait(() => s.State != OnlineState.Online, 8), $"the server going away is seen ({s.State}: {s.Error})");
    main.Start();
    Check(Wait(() => s.State == OnlineState.Online && s.Connections == 2, 8), $"it is online again by itself once the server is back ({s.Connections} connections)");
    s.Dispose();
    Check(Wait(() => main.Connected == 0, 3), "stopping hangs up");

    main.Stop();
    var b = Streamer(new OnlineServer("127.0.0.1", main.Port, "/live", "source", "hackme"), new OnlineServer("127.0.0.1", backup.Port, "/backup", "source", "backup1"));
    b.Start();
    Check(Wait(() => b.State == OnlineState.Online && b.OnBackup, 8) && backup.Connected == 1, $"the main server not answering: online on the backup ({b.Server.Address})");
    main.Start();
    Check(Wait(() => b.State == OnlineState.Online && !b.OnBackup, 8) && Wait(() => backup.Connected == 0 && main.Connected == 1, 3),
        "back on the main server once it answers, and the backup left");
    b.Dispose();

    // A main server that takes the connection and never answers (each try waits for the network's time-out): the
    // backup's listeners must not lose sound while it is tried again every 2 s.
    var mute = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    mute.Start();
    var held = new List<System.Net.Sockets.TcpClient>();
    _ = Task.Run(async () => { try { while (true) { var c = await mute.AcceptTcpClientAsync(); lock (held) held.Add(c); } } catch { /* stopped */ } });
    var gap = Streamer(new OnlineServer("127.0.0.1", ((System.Net.IPEndPoint)mute.LocalEndpoint).Port, "/live", "source", "hackme"),
        new OnlineServer("127.0.0.1", backup.Port, "/backup", "source", "backup1"));
    gap.Start();
    Wait(() => gap.State == OnlineState.Online && gap.OnBackup, 30);
    long gapBefore = backup.Received;
    Thread.Sleep(10000);
    double backupKbps = (backup.Received - gapBefore) * 8 / 10000.0;
    Check(gap.OnBackup && backupKbps is > 100 and < 160, $"on the backup, trying a main server that doesn't answer doesn't hold up the stream ({backupKbps:0} kbps at 128)");
    gap.Dispose();
    mute.Stop();
    lock (held) foreach (var c in held) c.Dispose();

    // The day's figures and alerts, from the service: a connection lost for a few seconds is the longest time off;
    // an input that isn't there says so after 10 s (and doesn't stop saying it while it is reopened).
    var service = new OnlineService(new OnlineSettings { Input = "No such input here", RetrySeconds = 1, Server = { Host = "127.0.0.1", Port = main.Port, Password = "hackme" } });
    service.Start();
    for (int i = 0; i < 30 && service.Streamer?.State != OnlineState.Online; i++) { service.Tick(); Thread.Sleep(200); }
    main.Stop();
    for (int i = 0; i < 8; i++) { service.Tick(); Thread.Sleep(500); }
    main.Start();
    for (int i = 0; i < 40 && service.Streamer?.State != OnlineState.Online; i++) { service.Tick(); Thread.Sleep(200); }
    service.Tick();
    Check(service.Drops == 1 && service.LongestOff >= 3, $"a connection lost counts, and its time off is the longest ({service.Drops} lost, {service.LongestOff:0.0} s)");
    Check(Wait(() => service.Streamer!.SecondsWithoutData > 11, 8), $"no sound from a missing input keeps counting while it is tried again ({service.Streamer!.SecondsWithoutData:0} s)");
    service.Dispose();
    main.Dispose();
    backup.Dispose();

    var server = new OnlineServer("example.com", 8000, "/live", "dj", "secret!");
    Check(!server.ToString().Contains("secret!") && !new OnlineOptions("", null, server, null).ToString().Contains("secret!"), "the server's password never shows in a log line");

    var online = new OnlineSettings { StationName = "Rádio Exemplo", LockHash = UserStore.Hash("1234") };
    online.Server.Host = "example.com";
    online.Server.Password = "secret!";
    online.Save();
    string file = Path.Combine(AppSettings.DataFolder, "online.json");
    Check(OperatingSystem.IsWindows() || File.GetUnixFileMode(file) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "its settings (with the passwords) are readable only by this computer's user");
    Check(OnlineSettings.Load().Server.Password == "secret!" && UserStore.Verify("1234", OnlineSettings.Load().LockHash) && !UserStore.Verify("12345", online.LockHash),
        "the lock keeps only the password's hash, and knows the right one");

    // The windows open (with the server set, it isn't started here: start is false).
    var window = new OnlineWindow(false);
    window.Show();
    Pump(5);
    Check(window.FindControl<TextBlock>("StateText")!.Text == "OFFLINE" && window.FindControl<Button>("LockButton")!.IsVisible,
        "Aertonn Online's window opens, offline, with its lock");
    var settingsWindow = new OnlineSettingsWindow(OnlineSettings.Load());
    settingsWindow.Show();
    Pump(3);
    Check(settingsWindow.FindControl<TextBox>("HostBox")!.Text == "example.com" && settingsWindow.FindControl<CheckBox>("LockBox")!.IsChecked == true,
        "…and its settings");
    settingsWindow.Close();
    window.Close();
    File.Delete(file);
}

Console.WriteLine(fails == 0 ? $"All {passes} checks passed." : $"{fails} of {passes + fails} checks FAILED.");
return fails == 0 ? 0 : 1;

/// <summary>A serial port's lines, for the GPIO checks: the outputs as last set.</summary>
sealed class TestMidiPort : IMidiIn, IMidiOut
{
    public event Action<MidiMessage>? Message;
    public List<MidiMessage> Sent { get; } = new();
    public void Receive(MidiMessage message) => Message?.Invoke(message);
    public void Send(MidiMessage message) => Sent.Add(message);
    public void Dispose() { }
}

sealed class TestPins : IGpioPins
{
    public bool DtrOn, RtsOn;
    public bool Cts => false;
    public bool Dsr => false;
    public bool Dcd => false;
    public bool Dtr { set => DtrOn = value; }
    public bool Rts { set => RtsOn = value; }
    public void Dispose() { }
}

/// <summary>
/// A stand-in for an Icecast server, for Aertonn Online: a source with the right password gets 200 and is read (its
/// bytes counted), with another one 401. Stop drops every source and stops answering, as a server that went away.
/// </summary>
sealed class FakeIcecast : IDisposable
{
    readonly string _password;
    readonly List<System.Net.Sockets.TcpClient> _clients = new();
    System.Net.Sockets.TcpListener? _listener;
    long _received;
    int _refused, _connected;

    public FakeIcecast(string password)
    {
        _password = password;
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        Port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        Start();
    }

    public int Port { get; }
    public long Received => Interlocked.Read(ref _received);
    public int Refused => Volatile.Read(ref _refused);
    public int Connected => Volatile.Read(ref _connected);
    public string LastRequest { get; private set; } = "";

    public void Start()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, Port);
        listener.Server.SetSocketOption(System.Net.Sockets.SocketOptionLevel.Socket, System.Net.Sockets.SocketOptionName.ReuseAddress, true);
        listener.Start();
        _listener = listener;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                System.Net.Sockets.TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(); }
                catch { return; }
                lock (_clients) _clients.Add(client);
                _ = Task.Run(() => Serve(client));
            }
        });
    }

    void Serve(System.Net.Sockets.TcpClient client)
    {
        try
        {
            var stream = client.GetStream();
            var head = new System.Text.StringBuilder();
            var one = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n"))
            {
                if (stream.Read(one, 0, 1) <= 0) return;
                head.Append((char)one[0]);
            }
            LastRequest = head.ToString();
            string auth = "Basic " + Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes("source:" + _password));
            if (!LastRequest.Contains("Authorization: " + auth))
            {
                Interlocked.Increment(ref _refused);
                stream.Write("HTTP/1.0 401 Unauthorized\r\n\r\n"u8);
                return;
            }
            stream.Write("HTTP/1.0 200 OK\r\n\r\n"u8);
            Interlocked.Increment(ref _connected);
            try
            {
                var buffer = new byte[65536];
                int n;
                while ((n = stream.Read(buffer)) > 0) Interlocked.Add(ref _received, n);
            }
            finally { Interlocked.Decrement(ref _connected); }
        }
        catch { /* dropped */ }
        finally { client.Dispose(); }
    }

    public void Stop()
    {
        _listener?.Stop();
        _listener = null;
        lock (_clients)
        {
            foreach (var c in _clients) c.Dispose();
            _clients.Clear();
        }
    }

    public void Dispose() => Stop();
}

/// <summary>Short test tones as WAV files (nothing else needed to make them).</summary>
static class Audio
{
    public static string[] Make(string folder, int count, double seconds = 4, int rate = 44100, int channels = 2)
    {
        Directory.CreateDirectory(folder);
        return Enumerable.Range(1, count).Select(n =>
        {
            string file = Path.Combine(folder, $"Check {n} - Tone {n}.wav");
            if (!File.Exists(file)) Write(file, 300 + 50 * n, seconds, rate, channels);
            return file;
        }).ToArray();
    }

    public static string SilentEdges(string file, double seconds = 4, double silenceStart = 1, double silenceEnd = 2, int edgeAmplitude = 0)
    {
        Write(file, 550, seconds, 44100, 2, silenceStart: silenceStart, silenceEnd: silenceEnd, edgeAmplitude: edgeAmplitude);
        return file;
    }

    static void Write(string file, double hz, double seconds, int rate, int channels, double silenceStart = 0, double silenceEnd = 0,
        int edgeAmplitude = 0)
    {
        int frames = (int)(rate * seconds);
        using var w = new BinaryWriter(File.Create(file));
        int bytes = frames * channels * 2;
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)channels); w.Write(rate); w.Write(rate * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16);
        w.Write("data"u8); w.Write(bytes);
        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / rate;
            int amplitude = t < silenceStart || t >= seconds - silenceEnd ? edgeAmplitude : 8000;
            short v = (short)(Math.Sin(2 * Math.PI * hz * t) * amplitude);
            for (int c = 0; c < channels; c++) w.Write(v);
        }
    }
}
