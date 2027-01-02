using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Playout.App.Controls;
using Playout.Engine;
using Playout.Library;

namespace Playout.App;

/// <summary>
/// Sets the cue points of one file: pre-listen on the Preview output, then mark Cue In, Intro, Outro, Mix and
/// Cue Out at the playhead or type the times. Saved per file, so they apply wherever the file is used.
/// </summary>
public partial class CueEditorWindow : Window
{
    enum Marker { CueIn, Intro, Outro, Mix, CueOut, Intro2, Intro3 }
    static readonly Marker[] EditorOrder = [Marker.CueIn, Marker.Intro, Marker.Intro2, Marker.Intro3, Marker.Outro, Marker.Mix, Marker.CueOut];
    static int RampNumber(Marker marker) => marker switch { Marker.Intro => 1, Marker.Intro2 => 2, Marker.Intro3 => 3, _ => 0 };

    static readonly (Marker Marker, string Name, string Color, string Help)[] Rows =
    [
        (Marker.CueIn, L.T("Cue In"), "#E7E9EE", L.T("Playback starts here. Skips silence or a count-in at the start.")),
        (Marker.Intro, WaveformView.IntroLabel(1), "#3ECF8E", L.T("End of the intro (where the vocals start). Talk-over countdown on air.")),
        (Marker.Outro, L.T("Outro"), "#B392F0", L.T("Start of the ending. Countdown to the end from here, to talk over the close.")),
        (Marker.Mix, L.T("Mix"), "#F5A524", L.T("The next item starts here and this one plays on to Cue Out. Empty = normal crossfade.")),
        (Marker.CueOut, L.T("Cue Out"), "#E7E9EE", L.T("Playback stops here. Cuts silence or a long fade at the end.")),
        (Marker.Intro2, WaveformView.IntroLabel(2), "#64C7F5", L.T("Optional end of another talk-over section.")),
        (Marker.Intro3, WaveformView.IntroLabel(3), "#E8DA75", L.T("Optional end of another talk-over section.")),
    ];

    readonly SegueHost _host = null!;
    readonly string _path = "";
    PreviewPlayer? _preview;
    readonly double _length;
    readonly double?[] _values = new double?[Rows.Length];
    readonly double?[] _rampOffsets = new double?[3];
    readonly double?[] _waveDragPoints = new double?[Rows.Length + 3];
    readonly NumericUpDown?[] _offsetBoxes = new NumericUpDown?[3];
    readonly TextBox[] _boxes = new TextBox[Rows.Length];
    readonly List<(Marker Marker, Button Button)> _markerDetectButtons = [];
    readonly DispatcherTimer? _timer;
    bool _formattingTimes;
    bool _saving;
    bool _detectingMarker;
    bool _spaceDown;
    CueThresholds? _thresholds;
    TrackKind? _kind;
    Waveform? _wave;
    double? _pausedPosition;
    (double Start, double End)? _previewBounds;
    double PlayheadPosition => _pausedPosition ?? _preview?.Position ?? 0;

    /// <summary>The cue points were saved.</summary>
    public bool Saved { get; private set; }
    internal bool EndingChanged { get; private set; }

    // Parameterless constructor for the XAML previewer.
    public CueEditorWindow() => InitializeComponent();

    public CueEditorWindow(PlayoutEngine engine, string path, string title, CueThresholds? thresholds = null)
        : this(SegueHost.For(engine), path, title, thresholds, kind: engine.FileType(path)) { }

    /// <summary>With what opens, reads and saves the file's cue points: the playout's, or Aertonn Production's (the library).</summary>
    public CueEditorWindow(SegueHost host, string path, string title, CueThresholds? thresholds = null,
        bool playOnOpen = false, Action<bool>? savePlayOnOpen = null, double? endingSeconds = null, ScreenSettings? display = null,
        TrackKind? kind = null, LibraryDb? library = null)
    {
        InitializeComponent();
        Localization.Apply(this);
        display ??= AppSettings.Load().Screen;
        WaveZoom.ApplyAppearance(display, cueEditor: true);
        WaveFull.ApplyAppearance(display, cueEditor: true);
        _host = host;
        _path = path;
        _thresholds = thresholds;
        _kind = kind ?? TrackClassifier.Classify(path);
        bool editable = _kind != TrackKind.VariableDuration;
        WriteCueTagsBox.IsVisible = editable && host.SaveCueTags != null && CueTags.Supports(path);
        Title = L.F("Cue points — {0}", title);
        TitleText.Text = title;
        PathText.Text = path;
        OnAirWarning.IsVisible = host.PreviewIsOnAir;

        Load(editable ? host.GetCues(path) : CuePoints.None);
        var savedCues = Current();
        int savedEnding = -1;
        if (!editable)
        {
            MarkerRows.IsVisible = AutoButton.IsVisible = ClearAllButton.IsVisible = SaveButton.IsVisible = false;
            CancelButton.Content = L.T("Close");
        }

        _preview = host.Open(path);
        _length = Math.Max(0, _preview?.Length ?? 0);
        BuildMarkerRows();
        if (_preview == null)
        {
            ErrorText.Text = L.T("This file cannot be opened.");
            SaveButton.IsEnabled = false;
        }
        if (editable && library != null)
        {
            EndingChoiceRow.IsVisible = true;
            Opened += async (_, _) =>
            {
                try
                {
                    var fades = await Task.Run(() => library.GetEndingOverride(path));
                    if (!IsVisible) return;
                    savedEnding = fades switch { true => 1, false => 2, null => 0 };
                    EndingChoice.SelectedIndex = savedEnding;
                    EndingChoice.IsEnabled = true;
                }
                catch (Exception ex)
                {
                    if (IsVisible) ErrorText.Text = L.F("Ending type unavailable: {0}", ex.Message);
                }
            };
        }

        host.LoadWaveform(path).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            _wave = t.IsCompletedSuccessfully ? t.Result : null;
            WaveZoom.SetTrack(_wave, _length);
            WaveFull.SetTrack(_wave, _length);
            AutoButton.IsEnabled = editable && _wave != null;
            foreach (var (marker, button) in _markerDetectButtons)
                button.IsEnabled = _wave != null && (marker != Marker.Intro || _thresholds?.DetectIntro != false);
        }));

        WaveZoom.BackgroundClicked += TogglePlay;
        WaveFull.SeekRequested += Seek;
        if (editable)
        {
            foreach (var waveform in new[] { WaveZoom, WaveFull })
            {
                waveform.EnableCueDragging(ReferenceEquals(waveform, WaveZoom) ? _waveDragPoints : _values);
                waveform.CueDragStarted += CommitFocusedBox;
                waveform.CueMoved += (index, seconds) =>
                {
                    if (index < Rows.Length) _values[index] = Math.Round(Math.Clamp(seconds, 0, _length), 2);
                    else MoveRampStart(index - Rows.Length + 1, seconds);
                    Refresh(force: true);
                };
            }
        }
        PlayButton.Click += (_, _) => TogglePlay();
        RewindButton.Click += (_, _) => Seek(0);
        PreviousMarkerButton.Click += (_, _) => JumpMarker(forward: false);
        NextMarkerButton.Click += (_, _) => JumpMarker(forward: true);
        Back5Button.Click += (_, _) => Nudge(-5);
        Back1Button.Click += (_, _) => Nudge(-1);
        BackFineButton.Click += (_, _) => Nudge(-0.01);
        FwdFineButton.Click += (_, _) => Nudge(0.01);
        Fwd1Button.Click += (_, _) => Nudge(+1);
        Fwd5Button.Click += (_, _) => Nudge(+5);
        ZoomOutButton.Click += (_, _) => WaveZoom.WindowSeconds *= 2;
        ZoomResetButton.Click += (_, _) => WaveZoom.WindowSeconds = 10;
        ZoomInButton.Click += (_, _) => WaveZoom.WindowSeconds /= 2;
        PlayOnOpenBox.IsVisible = savePlayOnOpen != null;
        PlayOnOpenBox.IsChecked = playOnOpen;
        PlayOnOpenBox.IsCheckedChanged += (_, _) => savePlayOnOpen?.Invoke(PlayOnOpenBox.IsChecked == true);
        Opened += (_, _) =>
        {
            if (host.PreviewIsOnAir || !playOnOpen && endingSeconds == null || _preview == null) return;
            PlayPreview(endingSeconds is { } tail ? PlaybackBounds.End - tail : null);
        };

        AutoButton.Click += async (_, _) =>
        {
            if (_detectingMarker || _wave is not { } wave) return;
            CommitFocusedBox();
            var cues = DetectOrdinaryCues(wave);
            if (cues.Intro == null && thresholds?.DetectIntro != false)
            {
                AutoButton.IsEnabled = false;
                try
                {
                    var intro = await Task.Run(() => AudioProbe.FindVocalIntro(path, cues.CueIn ?? 0, cues.CueOut ?? wave.Duration));
                    if (!IsVisible) return;
                    CommitFocusedBox();
                    cues = DetectOrdinaryCues(wave);
                    double firstLimit = cues.Intro2 ?? cues.Intro3 ?? cues.Outro ?? (cues.CueOut ?? wave.Duration);
                    if (cues.Intro == null && intro is { } at && at >= (cues.CueIn ?? 0) && at < firstLimit)
                        cues = cues with { Intro = at };
                }
                finally { AutoButton.IsEnabled = true; }
            }
            Load(cues);
            Refresh();
        };
        ClearAllButton.Click += (_, _) =>
        {
            Array.Clear(_values);
            Array.Clear(_rampOffsets);
            Refresh();
        };
        CancelButton.Click += (_, _) => Close();
        SaveButton.Click += async (_, _) =>
        {
            if (_saving || !editable) return;
            CommitFocusedBox();
            if (Validate() != null) return;
            _saving = true;
            SaveButton.IsEnabled = false;
            var cues = Current();
            var writeTags = WriteCueTagsBox.IsVisible && WriteCueTagsBox.IsChecked == true ? _host.SaveCueTags : null;
            int ending = EndingChoice.SelectedIndex;
            bool saveEnding = library != null && savedEnding >= 0 && ending >= 0 && ending != savedEnding;
            try
            {
                if (writeTags != null)
                {
                    _preview?.Dispose(); // release the file handle before the tagged copy is put in its place
                    _preview = null;
                    await writeTags(_path, cues);
                }
                // Changing just the ending label must leave existing cue values and their Auto-Cue status alone.
                if (!saveEnding || cues != savedCues || writeTags != null)
                    await _host.SaveCues(_path, cues);
                if (saveEnding)
                {
                    bool? fades = ending switch { 1 => true, 2 => false, _ => null };
                    await Task.Run(() => library!.SetEndingOverride(path, fades));
                    EndingChanged = true;
                }
                Saved = true;
                Close();
            }
            catch (Exception ex)
            {
                _saving = false;
                _preview ??= _host.Open(_path);
                ErrorText.Text = ex.Message;
                SaveButton.IsEnabled = Validate() == null;
            }
        };

        // Space belongs to the transport even in a time field. Keep arrow keys available for its caret.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key != Key.Space) return;
            _spaceDown = false;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => _spaceDown = false;

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => Tick());
        _timer.Start();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _preview?.Dispose();
        };

        Refresh();
        Tick();
    }

    internal Task ShowFor(Window owner)
    {
        if ((owner.Screens.ScreenFromVisual(owner) ?? owner.Screens.Primary) is { } screen)
        {
            double available = Math.Max(1, screen.WorkingArea.Height / screen.Scaling - 64);
            MinHeight = Math.Min(MinHeight, available);
            MaxHeight = available;
        }
        return ShowDialog(owner);
    }

    // ───────────────────────── Markers ─────────────────────────

    CuePoints DetectOrdinaryCues(Waveform wave)
    {
        var detected = CueDetector.Auto(wave, thresholds: _thresholds, kind: _kind);
        return Current() with { CueIn = detected.CueIn, Mix = detected.Mix, CueOut = detected.CueOut };
    }

    void Load(CuePoints c)
    {
        _values[(int)Marker.CueIn] = c.CueIn;
        _values[(int)Marker.Intro] = c.Intro;
        _values[(int)Marker.Outro] = c.Outro;
        _values[(int)Marker.Mix] = c.Mix;
        _values[(int)Marker.CueOut] = c.CueOut;
        _values[(int)Marker.Intro2] = c.Intro2;
        _values[(int)Marker.Intro3] = c.Intro3;
        for (int i = 0; i < _rampOffsets.Length; i++) _rampOffsets[i] = c.RampStartOffset(i + 1);
    }

    CuePoints Current() => new CuePoints(
        _values[(int)Marker.CueIn], _values[(int)Marker.Intro], _values[(int)Marker.Outro],
        _values[(int)Marker.Mix], _values[(int)Marker.CueOut])
        {
            Intro2 = _values[(int)Marker.Intro2], Intro3 = _values[(int)Marker.Intro3],
            Ramp1StartOffset = OffsetFor(Marker.Intro), Ramp2StartOffset = OffsetFor(Marker.Intro2), Ramp3StartOffset = OffsetFor(Marker.Intro3),
        };

    double? OffsetFor(Marker marker) => _values[(int)marker] == null ? null : _rampOffsets[RampNumber(marker) - 1];

    void SetRampOffset(int number, double seconds)
    {
        double value = Math.Round(Math.Max(0, seconds), 2);
        _rampOffsets[number - 1] = value == 0 ? null : value;
    }

    void MoveRampStart(int number, double position)
    {
        var cues = Current();
        double anchor = cues.RampAnchor(number);
        if (cues.RampEnd(number) is not { } end || end <= anchor) return;
        double target = Math.Clamp(Math.Round(position, 2), anchor, Math.Max(anchor, end - 0.01));
        SetRampOffset(number, target - anchor);
    }

    void ClearMarker(Marker marker)
    {
        _values[(int)marker] = null;
        int number = RampNumber(marker);
        if (number > 0) _rampOffsets[number - 1] = null;
    }

    void BuildMarkerRows()
    {
        foreach (var marker in EditorOrder)
        {
            int index = (int)marker;
            var (_, name, color, help) = Rows[index];
            var brush = new SolidColorBrush(Color.Parse(color));

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("14,80,100,8,Auto,6,Auto,6,Auto,6,100,10,*") };
            Add(grid, 0, new Ellipse { Width = 9, Height = 9, Fill = brush, VerticalAlignment = VerticalAlignment.Center });
            Add(grid, 1, new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });

            var box = new TextBox { PlaceholderText = L.T("not set"), VerticalAlignment = VerticalAlignment.Center };
            box.Classes.Add("time");
            box.AddHandler(TextInputEvent, (_, e) =>
            {
                if (e.Text?.Any(char.IsWhiteSpace) == true) e.Handled = true;
            }, RoutingStrategies.Tunnel);
            box.TextChanging += (_, _) =>
            {
                if (!_formattingTimes && ApplyTypedTime(index)) RefreshMarkers();
            };
            box.LostFocus += (_, _) => Commit(index);
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                Commit(index);
                e.Handled = true;
            };
            _boxes[index] = box;
            Add(grid, 2, box);

            var set = SmallButton(L.T("Set"), L.F("Put {0} at the playhead", name));
            set.Click += (_, _) =>
            {
                if (_preview == null) return;
                _values[index] = Math.Round(PlayheadPosition, 2);
                Refresh();
            };
            Add(grid, 4, set);

            var play = SmallButton("▶", L.T("Play from here"));
            play.Click += (_, _) =>
            {
                Commit(index);
                if (_preview == null || _values[index] is not { } at) return;
                if (marker != Marker.CueOut)
                    PlayPreview(at);
                else if (at >= _length)
                {
                    _preview.Pause();
                    Seek(_length);
                }
                else if (_preview.PlayFrom(at))
                {
                    // This specific button auditions what will be cut at Cue Out.
                    _previewBounds = null;
                    _pausedPosition = null;
                    ShowSeek(at);
                }
            };
            Add(grid, 6, play);

            var clear = SmallButton("✕", L.T("Clear"));
            clear.Click += (_, _) =>
            {
                ClearMarker(marker);
                Refresh();
            };
            Add(grid, 8, clear);

            if (marker is Marker.CueIn or Marker.Intro or Marker.Mix or Marker.CueOut)
            {
                var detect = SmallButton(L.T("Auto detect"), L.F("Auto detect {0}", name));
                detect.IsEnabled = false;
                detect.Click += (_, _) => DetectMarker(marker).Report();
                _markerDetectButtons.Add((marker, detect));
                Add(grid, 10, detect);
            }
            var explanation = new TextBlock { Text = help, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Classes = { "note" } };
            if (RampNumber(marker) is > 0 and var number)
            {
                var limit = (decimal)Math.Ceiling(_length);
                var offset = new NumericUpDown
                {
                    Width = 76, ShowButtonSpinner = false, Increment = 0.01m, FormatString = "0.00",
                    Minimum = 0, Maximum = limit, ClipValueToMinMax = true,
                };
                offset.AddHandler(TextInputEvent, (_, e) =>
                {
                    if (e.Text is { } text && (text.Contains('-') || text.Contains('−'))) e.Handled = true;
                }, RoutingStrategies.Tunnel);
                _offsetBoxes[number - 1] = offset;
                var label = new Label { Content = L.T("Start offset (s)"), Target = offset, VerticalAlignment = VerticalAlignment.Center };
                ToolTip.SetTip(offset, number switch
                {
                    1 => L.T("Seconds from Cue In. Drag the round Ramp 1 handle on the large waveform."),
                    2 => L.T("Seconds from the end of Ramp 1. Drag the round Ramp 2 handle on the large waveform."),
                    _ => L.T("Seconds from the end of Ramp 2. Drag the round Ramp 3 handle on the large waveform."),
                });
                offset.ValueChanged += (_, _) =>
                {
                    if (_formattingTimes) return;
                    SetRampOffset(number, (double)(offset.Value ?? 0));
                    RefreshMarkers();
                };
                var details = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,76,*"), ColumnSpacing = 8 };
                Add(details, 0, label);
                Add(details, 1, offset);
                Add(details, 2, explanation);
                Add(grid, 12, details);
            }
            else Add(grid, 12, explanation);
            MarkerRows.Children.Add(grid);
        }

        static void Add(Grid grid, int column, Control child)
        {
            Grid.SetColumn(child, column);
            grid.Children.Add(child);
        }

        static Button SmallButton(string text, string tip)
        {
            var b = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center };
            b.Classes.Add("small");
            ToolTip.SetTip(b, tip);
            return b;
        }
    }

    async Task DetectMarker(Marker marker)
    {
        if (_detectingMarker || !AutoButton.IsEnabled || _wave is not { } wave) return;
        CommitFocusedBox();
        int index = (int)marker;
        double? before = _values[index];
        double? at;
        if (marker == Marker.Intro)
        {
            if (_thresholds?.DetectIntro == false) return;
            _detectingMarker = true;
            try
            {
                var cues = Current();
                at = await Task.Run(() => AudioProbe.FindVocalIntro(_path, cues.CueIn ?? 0, cues.CueOut ?? wave.Duration));
            }
            finally { _detectingMarker = false; }
        }
        else
        {
            var cues = DetectOrdinaryCues(wave);
            at = marker switch { Marker.CueIn => cues.CueIn, Marker.Mix => cues.Mix, _ => cues.CueOut };
        }
        if (!IsVisible || _values[index] != before) return;
        if (at == null && (marker != Marker.Mix || before == null))
        {
            ErrorText.Text = L.T("No cue point was detected.");
            return;
        }
        _values[index] = at;
        var error = Validate();
        if (error != null) _values[index] = before;
        Refresh();
        if (error != null) ErrorText.Text = error;
    }

    void JumpMarker(bool forward)
    {
        double position = PlayheadPosition;
        double tolerance = _preview?.IsPlaying == true ? 0.025 : 0;
        var markers = _waveDragPoints.OfType<double>().Where(at => at >= 0 && at <= _length);
        double target = forward
            ? markers.Where(at => at > position + tolerance).DefaultIfEmpty(_length).Min()
            : markers.Where(at => at < position - tolerance).DefaultIfEmpty(0).Max();
        Seek(target);
    }

    /// <summary>Takes a typed time; an empty box clears the marker, anything unreadable puts the old value back.</summary>
    void Commit(int index)
    {
        if (string.IsNullOrWhiteSpace(_boxes[index].Text)) ClearMarker((Marker)index);
        else ApplyTypedTime(index);
        Refresh(force: true);
    }

    bool ApplyTypedTime(int index)
    {
        if (Format.ParseCueTime(_boxes[index].Text) is not { } seconds || !double.IsFinite(seconds)) return false;
        var value = Math.Round(seconds, 2);
        if (_values[index] == value) return false;
        _values[index] = value;
        return true;
    }

    void CommitFocusedBox()
    {
        int i = Array.FindIndex(_boxes, b => b.IsFocused);
        if (i >= 0) Commit(i);
    }

    /// <summary>Redraws the markers, shows the times and checks the order.</summary>
    void Refresh(bool force = false)
    {
        _formattingTimes = true;
        try
        {
            for (int i = 0; i < Rows.Length; i++)
                if (force || !_boxes[i].IsFocused)
                    _boxes[i].Text = _values[i] is { } v ? Format.CueTime(v, hundredths: true) : "";
            for (int i = 0; i < _offsetBoxes.Length; i++)
                if (_offsetBoxes[i] is { } box) box.Value = (decimal)(_rampOffsets[i] ?? 0);
        }
        finally { _formattingTimes = false; }
        RefreshMarkers();
    }

    void RefreshMarkers()
    {
        var cues = Current();
        Array.Copy(_values, _waveDragPoints, _values.Length);
        for (int i = 0; i < _offsetBoxes.Length; i++)
        {
            _waveDragPoints[Rows.Length + i] = cues.RampStart(i + 1);
            if (_offsetBoxes[i] is { } box) box.IsEnabled = cues.RampEnd(i + 1) != null;
        }
        var preview = new Track(Guid.Empty, _path, "", "", _length, Cues: cues);
        var markers = CueMarkers.For(preview, 0);
        WaveZoom.SetMarkers(markers);
        WaveFull.SetMarkers(markers);

        var error = Validate();
        ErrorText.Text = error ?? (_kind == TrackKind.VariableDuration ? L.T("Auto-Cue analyzes this file for each play.") : "");
        SaveButton.IsEnabled = error == null && !_saving;
    }

    string? Validate()
    {
        if (_preview == null) return L.T("This file cannot be opened.");
        for (int i = 0; i < Rows.Length; i++)
            if (_values[i] > _length + 0.05) return L.F("{0} is past the end of the file ({1}).", Rows[i].Name, Format.CueTime(_length));

        double cueIn = _values[(int)Marker.CueIn] ?? 0;
        double cueOut = _values[(int)Marker.CueOut] ?? _length;
        if (cueIn >= cueOut) return L.T("Cue In must be before Cue Out.");
        var outro = _values[(int)Marker.Outro];
        if (outro is { } ending && (ending <= cueIn || ending >= cueOut)) return L.T("Outro must be between Cue In and Cue Out.");
        double? previousIntro = null;
        var cues = Current();
        foreach (var marker in new[] { Marker.Intro, Marker.Intro2, Marker.Intro3 })
        {
            if (_values[(int)marker] is not { } intro) continue;
            if (intro < cueIn || intro >= cueOut) return L.T("Ramp must be between Cue In and Cue Out.");
            if (previousIntro >= intro) return L.T("Ramp markers must be in time order.");
            if (intro >= outro) return L.T("Ramp must be before Outro.");
            int number = RampNumber(marker);
            if (cues.RampStartOffset(number) is { } offset &&
                (cues.RampAnchor(number) + offset < cueIn - 0.000001 || cues.RampAnchor(number) + offset >= intro - 0.000001))
                return L.F("{0} must start at or after Cue In and before its end.", WaveformView.IntroLabel(number));
            previousIntro = intro;
        }
        if (_values[(int)Marker.Mix] is { } mix && (mix < cueIn || mix > cueOut)) return L.T("Mix must be between Cue In and Cue Out.");
        return null;
    }

    // ───────────────────────── Pre-listen ─────────────────────────

    (double Start, double End) PlaybackBounds =>
        (Math.Clamp(_values[(int)Marker.CueIn] ?? 0, 0, _length), Math.Clamp(_values[(int)Marker.CueOut] ?? _length, 0, _length));

    void TogglePlay()
    {
        if (_preview == null) return;
        if (_preview.IsPlaying)
        {
            _pausedPosition = _preview.Position;
            _preview.Pause();
            CommitFocusedBox();
        }
        else
        {
            CommitFocusedBox();
            PlayPreview();
        }
    }

    void PlayPreview(double? position = null)
    {
        if (_preview == null) return;
        if (_length <= 0)
        {
            _pausedPosition = null;
            _preview.Play();
            return;
        }
        var bounds = PlaybackBounds;
        double start = position ?? _pausedPosition ?? (_preview.IsAtEnd ? bounds.Start : _preview.Position);
        start = start >= bounds.End ? bounds.Start : Math.Max(start, bounds.Start);
        if (!_preview.PlayRange(start, bounds.Start, bounds.End)) return;
        _previewBounds = bounds;
        _pausedPosition = null;
        ShowSeek(start);
    }

    void Seek(double seconds)
    {
        if (_preview == null) return;
        seconds = Math.Clamp(seconds, 0, _length);
        if (_preview.IsPlaying && _previewBounds != null)
        {
            if (seconds < PlaybackBounds.End)
            {
                PlayPreview(seconds);
                return;
            }
            _preview.Pause();
        }
        _pausedPosition = _preview.IsPlaying ? null : seconds;
        _preview.Seek(seconds);
        ShowSeek(seconds);
    }

    void ShowSeek(double seconds)
    {
        // Show the jump at once; the device buffer takes a moment to catch up.
        WaveZoom.UpdatePosition(seconds, false);
        WaveFull.UpdatePosition(seconds, false);
    }

    void Nudge(double seconds)
    {
        Seek(PlayheadPosition + seconds);
    }

    void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space)
        {
            e.Handled = true;
            if (_spaceDown) return;
            _spaceDown = true;
            TogglePlay();
            return;
        }
        if (e.Source is TextBox) return;
        double step = e.KeyModifiers.HasFlag(KeyModifiers.Control) ? 0.01 : e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.1 : 1;
        switch (e.Key)
        {
            case Key.Left: Nudge(-step); break;
            case Key.Right: Nudge(step); break;
            default: return;
        }
        e.Handled = true;
    }

    void Tick()
    {
        if (_preview == null) return;
        if (_preview.IsPlaying && _previewBounds is { } armed && !WaveZoom.IsDraggingCue && !WaveFull.IsDraggingCue)
        {
            var bounds = PlaybackBounds;
            if (bounds != armed)
            {
                double position = PlayheadPosition;
                if (position >= bounds.End || bounds.Start >= bounds.End)
                {
                    _preview.Pause();
                    Seek(bounds.End);
                }
                else PlayPreview(position);
            }
        }
        double pos = PlayheadPosition;
        bool playing = _preview.IsPlaying;
        WaveZoom.UpdatePosition(pos, playing);
        WaveFull.UpdatePosition(pos, playing);
        PositionText.Text = $"{Format.CueTime(pos, hundredths: true)} / {Format.CueTime(_length, hundredths: true)}";
        PlayIcon.Data = (Geometry)this.FindResource(playing ? "IconPause" : "IconPlay")!;
    }
}
