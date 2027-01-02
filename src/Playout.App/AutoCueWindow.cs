using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Playout.Engine;
using Playout.Library;

namespace Playout.App;

/// <summary>
/// Library → Auto cue points…: the selected songs' Cue In, Mix and Cue Out made from their sound (as auto cue does on
/// air), saved as cue points set by hand, so every studio uses them whether the station has auto cue on or not.
/// </summary>
public sealed class AutoCueWindow : Window
{
    readonly IReadOnlyList<string> _paths;
    readonly Func<string, CuePoints> _getCues;
    readonly Func<string, CuePoints, Task> _saveCues;
    readonly Func<string, CuePoints, Task<bool>>? _saveMissingCues;
    readonly Func<string, CuePoints, bool, bool, CuePoints, Task<bool>>? _saveCueGroups;
    readonly Func<AutoCueMarkers, IReadOnlyList<string>>? _selectCandidates;
    readonly Func<string, CuePoints, AutoCueMarkers, Task<bool>>? _fillMissing;
    readonly Func<string, TrackKind>? _getKind;
    readonly CueThresholds? _thresholds;
    readonly CheckBox _replaceOrdinary, _replaceIntro;
    readonly (AutoCueMarkers Marker, CheckBox Box)[] _individual;
    readonly ProgressBar _progress;
    readonly TextBlock _status;
    readonly Button _start, _close;
    bool _running, _stop, _closeWhenDone, _closed;
    Task _run = Task.CompletedTask;
    int _next, _done, _kept, _nothing;
    readonly List<string> _failed = new();

    /// <summary>How many songs got new cue points.</summary>
    public int Saved { get; private set; }
    internal bool IsRunning => _running;
    internal event Action? BatchFinished;

    internal Task StopAndClose()
    {
        if (!_running) { Close(); return Task.CompletedTask; }
        _stop = _closeWhenDone = true;
        _close.IsEnabled = false;
        return _run;
    }

    /// <param name="getCues">A file's cue points now (empty if none).</param>
    /// <param name="saveCues">Saves a file's cue points as set by hand (from any thread).</param>
    public AutoCueWindow(IReadOnlyList<string> paths, Func<string, CuePoints> getCues, Func<string, CuePoints, Task> saveCues,
        Func<string, CuePoints, Task<bool>>? saveMissingCues = null, CueThresholds? thresholds = null,
        Func<string, CuePoints, bool, bool, CuePoints, Task<bool>>? saveCueGroups = null, Func<string, TrackKind>? getKind = null,
        Func<AutoCueMarkers, IReadOnlyList<string>>? selectCandidates = null,
        Func<string, CuePoints, AutoCueMarkers, Task<bool>>? fillMissing = null)
    {
        _paths = paths;
        _getCues = getCues;
        _saveCues = saveCues;
        _saveMissingCues = saveMissingCues;
        _saveCueGroups = saveCueGroups;
        _selectCandidates = selectCandidates;
        _fillMissing = fillMissing;
        _getKind = getKind;
        _thresholds = thresholds;
        Title = paths.Count == 1 ? L.T("Auto cue points") : L.F("Auto cue points — {0} songs", paths.Count);
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _replaceOrdinary = new CheckBox { Content = L.T("Overwrite Cue In, Mix and Cue Out") };
        _replaceIntro = new CheckBox
        {
            Content = L.T("Overwrite Ramp 1"),
            IsVisible = _thresholds?.DetectIntro != false,
        };
        _individual = fillMissing == null ? [] :
        [
            (AutoCueMarkers.CueIn, new CheckBox { Content = L.T("Cue In") }),
            (AutoCueMarkers.Mix, new CheckBox { Content = L.T("Mix") }),
            (AutoCueMarkers.CueOut, new CheckBox { Content = L.T("Cue Out") }),
            (AutoCueMarkers.Ramp1, new CheckBox { Content = L.T("Ramp 1"), IsVisible = _replaceIntro.IsVisible }),
        ];
        var choices = new WrapPanel { ItemSpacing = 12 };
        foreach (var (_, box) in _individual)
        {
            choices.Children.Add(box);
            box.IsCheckedChanged += (_, _) => UpdateOptions();
        }
        _replaceOrdinary.IsCheckedChanged += (_, _) => UpdateOptions();
        _replaceIntro.IsCheckedChanged += (_, _) => UpdateOptions();
        _progress = new ProgressBar { Minimum = 0, Maximum = paths.Count, Height = 6, IsVisible = false };
        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        _start = new Button { Content = L.T("Make cue points"), IsDefault = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        _start.Classes.Add("accent");
        _close = new Button { Content = L.T("Close"), IsCancel = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        _start.Click += (_, _) => { if (!_running) (_run = Run()).Report(); };
        _close.Click += (_, _) =>
        {
            if (!_running) { Close(); return; }
            _stop = true;
            _close.IsEnabled = false; // until the songs being looked at are done
        };
        Closing += (_, e) =>
        {
            if (!_running || e.CloseReason != WindowCloseReason.WindowClosing) return;
            e.Cancel = true;
            StopAndClose().Report();
        };
        Closed += (_, _) => _stop = _closed = true;

        Content = new Border
        {
            Padding = new Thickness(18),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = paths.Count == 1 ? L.T("Make this song's cue points from its sound?") : L.F("Make the cue points of {0} songs from their sound?", paths.Count),
                        FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
                    },
                    new TextBlock
                    {
                        Text = L.T("By default, only files without cue points are analyzed. Ramp 2, Ramp 3 and Outro are always kept. Results are saved for every studio."),
                        TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Muted(),
                    },
                    new StackPanel { Children = { _replaceOrdinary, _replaceIntro } },
                    new StackPanel
                    {
                        IsVisible = _individual.Length > 0,
                        Spacing = 4,
                        Children = { new TextBlock { Text = L.T("Fill missing cue points") }, choices },
                    },
                    _progress,
                    _status,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { _close, _start } },
                },
            },
        };
    }

    static IBrush? Muted() => Application.Current?.TryGetResource("TextMuted", null, out var brush) == true ? brush as IBrush : null;

    AutoCueMarkers MissingMarkers() => _individual.Where(option => option.Box.IsChecked == true)
        .Aggregate(AutoCueMarkers.None, (markers, option) => markers | option.Marker);

    void UpdateOptions()
    {
        bool overwrite = _replaceOrdinary.IsChecked == true || _replaceIntro.IsChecked == true;
        foreach (var (_, box) in _individual) box.IsEnabled = !_running && !overwrite;
        _replaceOrdinary.IsEnabled = _replaceIntro.IsEnabled = !_running && MissingMarkers() == AutoCueMarkers.None;
    }

    async Task Run()
    {
        _running = true;
        _stop = false;
        _start.IsEnabled = false;
        UpdateOptions();
        _close.Content = L.T("Stop");
        _progress.IsVisible = true;
        _next = _done = _kept = _nothing = Saved = 0;
        _failed.Clear();
        _progress.Value = 0;
        bool replaceOrdinary = _replaceOrdinary.IsChecked == true;
        bool replaceIntro = _replaceIntro.IsVisible && _replaceIntro.IsChecked == true;
        var missing = MissingMarkers();
        IReadOnlyList<string> paths = _paths;
        string? error = null;
        if (!replaceOrdinary && !replaceIntro && _selectCandidates is { } candidates)
        {
            try { paths = await Task.Run(() => candidates(missing)); }
            catch (Exception ex) { error = L.F("Library unavailable: {0}", ex.Message); }
        }
        if (error == null)
        {
            _kept = _paths.Count - paths.Count;
            _progress.Maximum = Math.Max(1, paths.Count);
            // Waveform reads can overlap. Vocal model inference is shared across the workers.
            int workers = Math.Clamp(Environment.ProcessorCount / 4, 1, 3);
            await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => Worker(paths, replaceOrdinary, replaceIntro, missing)));
        }
        _running = false;
        if (_closed) return;
        BatchFinished?.Invoke();
        _close.IsEnabled = true;
        if (_closeWhenDone)
        {
            Close();
            return;
        }
        _close.Content = L.T("Close");
        _start.Content = L.T("Make them again");
        _start.IsEnabled = true;
        UpdateOptions();
        if (error != null) _status.Text = error;
        else ShowSummary(paths.Count);
    }

    /// <summary>Takes the next song until there are none (on the UI thread between songs, so the counters need no lock).</summary>
    async Task Worker(IReadOnlyList<string> paths, bool replaceOrdinary, bool replaceIntro, AutoCueMarkers missing)
    {
        while (!_stop && _next < paths.Count)
        {
            string path = paths[_next++];
            _status.Text = L.F("{0} of {1}: {2}", _next, paths.Count, Path.GetFileName(path));
            try
            {
                switch (await One(path, replaceOrdinary, replaceIntro, missing))
                {
                    case Outcome.Saved: Saved++; break;
                    case Outcome.Kept: _kept++; break;
                    case Outcome.Nothing: _nothing++; break;
                }
            }
            catch (Exception ex)
            {
                _failed.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
            _done++;
            _progress.Value = _done;
        }
    }

    enum Outcome { Saved, Kept, Nothing }

    async Task<Outcome> One(string path, bool replaceOrdinary, bool replaceIntro, AutoCueMarkers missing)
    {
        var (kind, before) = await Task.Run(() =>
        {
            var type = _getKind?.Invoke(path);
            return (type, type == TrackKind.VariableDuration ? CuePoints.None : _getCues(path));
        });
        if (kind == TrackKind.VariableDuration) return Outcome.Kept;
        bool existing = before.HasValues;
        bool individual = missing != AutoCueMarkers.None;
        if (existing && !replaceOrdinary && !replaceIntro && !individual) return Outcome.Kept;
        bool detectRamp = individual ? missing.HasFlag(AutoCueMarkers.Ramp1) && before.Intro == null : !existing || replaceIntro;
        var thresholds = !detectRamp
            ? (_thresholds ?? new CueThresholds()) with { DetectIntro = false }
            : _thresholds;
        var load = Task.Run(() =>
        {
            var version = WaveformLoader.GetFileVersion(path)
                ?? throw new FileNotFoundException(L.T("The file isn't there"));
            var found = AudioProbe.AnalyzeCuePoints(path, thresholds: thresholds,
                kind: kind,
                introBounds: existing && !replaceOrdinary ? before : null);
            return (Found: found, Changed: WaveformLoader.GetFileVersion(path) != version);
        });
        // A file on a share that doesn't answer: passed over after a minute.
        bool read = await Task.WhenAny(load, Task.Delay(TimeSpan.FromMinutes(1))) == load;
        if (!read) throw new TimeoutException(L.T("The file couldn't be read within a minute"));
        var (result, changed) = await load;
        if (changed || _closed) return Outcome.Kept;
        if (result is not { } found) throw new InvalidOperationException(L.T("Its sound couldn't be read"));
        var cues = found with { Auto = false, FileSize = null };
        if (individual && _fillMissing is { } fill)
            return await fill(path, cues, missing) ? Outcome.Saved : Outcome.Nothing;
        var current = before;
        if (existing)
        {
            current = await Task.Run(() => _getCues(path));
            cues = cues with
            {
                Intro2 = current.Intro2, Intro3 = current.Intro3, Outro = current.Outro,
                Ramp1StartOffset = current.Ramp1StartOffset, Ramp2StartOffset = current.Ramp2StartOffset, Ramp3StartOffset = current.Ramp3StartOffset,
            };
            if (!replaceIntro)
                cues = cues with { Intro = current.Intro };
            if (!replaceOrdinary)
                cues = cues with { CueIn = current.CueIn, Mix = current.Mix, CueOut = current.CueOut };
        }
        if (_closed) return Outcome.Kept;
        if (cues == current || (!cues.HasValues && !current.HasValues)) return Outcome.Nothing;
        if (!existing)
        {
            if (_saveMissingCues != null) return await _saveMissingCues(path, cues) ? Outcome.Saved : Outcome.Kept;
            if ((await Task.Run(() => _getCues(path))).HasValues) return Outcome.Kept;
        }
        else if (_saveCueGroups != null)
            return await _saveCueGroups(path, cues, replaceOrdinary, replaceIntro, before) ? Outcome.Saved : Outcome.Kept;
        if (_closed) return Outcome.Kept;
        await _saveCues(path, cues);
        return Outcome.Saved;
    }

    void ShowSummary(int candidates)
    {
        var parts = new List<string> { L.F("New cue points: {0}", Saved) };
        if (_nothing > 0) parts.Add(L.F("nothing to cut: {0}", _nothing));
        if (_kept > 0) parts.Add(L.F("kept their own: {0}", _kept));
        if (_failed.Count > 0) parts.Add(L.F("couldn't be read: {0}", _failed.Count));
        if (_done < candidates) parts.Add(L.F("not looked at (stopped): {0}", candidates - _done));
        string text = string.Join(" · ", parts);
        if (_failed.Count > 0)
            text += "\n" + string.Join("\n", _failed.Take(6)) + (_failed.Count > 6 ? "\n" + L.F("…and {0} more", _failed.Count - 6) : "");
        _status.Text = text;
    }
}
