using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Playout.Engine;
using static Playout.App.Controls.WaveformAppearance;

namespace Playout.App.Controls;

public enum WaveformMode { Scrolling, Overview }

/// <summary>Marker positions to draw, in seconds from the start of the file. <see cref="Mix"/> is where the next item starts.</summary>
public readonly record struct CueMarkers(double CueIn, double? Intro, double? Outro, double Mix, double CueOut, bool MixIsMarker)
{
    public double? Intro2 { get; init; }
    public double? Intro3 { get; init; }
    public double? RampStart1 { get; init; }
    public double? RampStart2 { get; init; }
    public double? RampStart3 { get; init; }
    public static CueMarkers For(Track t, double crossfade) =>
        new CueMarkers(t.Start, t.Cues?.Intro, t.Cues?.Outro, t.MixPoint(crossfade), t.End, t.Cues?.Mix != null)
        {
            Intro2 = t.Cues?.Intro2, Intro3 = t.Cues?.Intro3,
            RampStart1 = t.Cues?.RampStart(1), RampStart2 = t.Cues?.RampStart(2), RampStart3 = t.Cues?.RampStart(3),
        };
}

/// <summary>
/// Waveform of the on-air track.
/// <list type="bullet">
/// <item><see cref="WaveformMode.Scrolling"/>: a zoomed window that scrolls past a fixed playhead, animated every frame.</item>
/// <item><see cref="WaveformMode.Overview"/>: the whole track, played part highlighted, crossfade zone marked.</item>
/// </list>
/// Cue points are drawn on both: the intro and mix zones shaded, the parts outside Cue In / Cue Out dimmed.
/// With <see cref="Interactive"/> set (the cue editor), clicking or dragging asks to seek and the wheel zooms.
/// The engine reports positions in steps; between reports the playhead is extrapolated from the wall clock
/// and gently pulled back toward the reported value, so motion stays smooth without drifting.
/// </summary>
public sealed class WaveformView : Control
{
    static readonly IBrush Background = new ImmutableSolidColorBrush(Color.Parse("#13161C"));
    static readonly IBrush UpcomingBackdrop = new ImmutableSolidColorBrush(Color.Parse("#13161C"), 0.65);
    static readonly IBrush CenterLine = new ImmutableSolidColorBrush(Color.Parse("#262B35"));
    static readonly IBrush UpcomingPeak = new ImmutableSolidColorBrush(Color.Parse("#34507F"));
    static readonly IBrush UpcomingRms = new ImmutableSolidColorBrush(Color.Parse(Unplayed));
    static readonly IBrush PlayedPeak = new ImmutableSolidColorBrush(Color.Parse("#4A2428"));
    static readonly IBrush PlayedRms = new ImmutableSolidColorBrush(Color.Parse(Played));
    static readonly IBrush OverviewRest = new ImmutableSolidColorBrush(Color.Parse(OverviewUnplayed));
    static readonly IBrush OverviewPlayed = new ImmutableSolidColorBrush(Color.Parse(WaveformAppearance.OverviewPlayed));
    static readonly IBrush OverviewRestPeak = new ImmutableSolidColorBrush(Color.Parse(OverviewUnplayed), 0.4);
    static readonly IBrush OverviewPlayedPeak = new ImmutableSolidColorBrush(Color.Parse(WaveformAppearance.OverviewPlayed), 0.4);
    static readonly IBrush MixZone = new ImmutableSolidColorBrush(Color.Parse("#F5A524"), 0.16);
    static readonly IBrush MixLine = new ImmutableSolidColorBrush(Color.Parse("#F5A524"));
    static readonly IBrush Playhead = new ImmutableSolidColorBrush(Colors.White);
    static readonly IBrush IntroZone = new ImmutableSolidColorBrush(Color.Parse("#3ECF8E"), 0.14);
    static readonly ImmutableSolidColorBrush IntroLine = new(Color.Parse("#3ECF8E"));
    static readonly IBrush Intro2Zone = new ImmutableSolidColorBrush(Color.Parse("#64C7F5"), 0.14);
    static readonly ImmutableSolidColorBrush Intro2Line = new(Color.Parse("#64C7F5"));
    static readonly IBrush Intro3Zone = new ImmutableSolidColorBrush(Color.Parse("#E8DA75"), 0.14);
    static readonly ImmutableSolidColorBrush Intro3Line = new(Color.Parse("#E8DA75"));
    internal static ISolidColorBrush IntroBrush(int number) => number switch { 2 => Intro2Line, 3 => Intro3Line, _ => IntroLine };
    internal static string IntroLabel(int number) => number switch { 2 => L.T("Ramp 2"), 3 => L.T("Ramp 3"), _ => L.T("Ramp 1") };
    static readonly IBrush OutroLine = new ImmutableSolidColorBrush(Color.Parse("#B392F0"));
    static readonly IBrush CueLine = new ImmutableSolidColorBrush(Color.Parse("#E7E9EE"));
    static readonly IBrush Trimmed = new ImmutableSolidColorBrush(Color.Parse("#0B0D11"), 0.72);

    const double PlayheadFraction = 0.25;
    const double ClockCorrectionSeconds = 0.1;

    Waveform? _wave;
    double _duration;
    CueMarkers? _markers;

    // Smoothed playhead.
    double _anchorPos;
    long _anchorTicks = Stopwatch.GetTimestamp();
    double _playheadRate = 1;
    bool _playing;
    bool _animating;
    bool _aligningHandoff;
    WaveformFill _fill;
    IBrush? _playedColor, _unplayedColor, _playedOuter, _unplayedOuter;

    internal void ApplyAppearance(ScreenSettings settings, bool cueEditor = false)
    {
        _fill = settings.Fill;
        (string? played, string? unplayed) = cueEditor ? (null, null) : settings.WaveformColors(Mode == WaveformMode.Overview);
        (_playedColor, _playedOuter) = (Brush(played), Brush(played, 0.48));
        (_unplayedColor, _unplayedOuter) = (Brush(unplayed), Brush(unplayed, 0.48));
        InvalidateVisual();
    }

    // Overview column cache (rebuilt when the width or waveform changes).
    OverviewColumns? _columns;
    sealed record OverviewColumns(double Width, (float Peak, float Rms)[] Values);

    static double DisplayAmplitude(double mid) => Math.Max(0, mid - 1) * 0.84;

    sealed record PreviousWave(Waveform Wave, double Duration, CueMarkers? Markers, double MixAt, double IncomingStart);
    PreviousWave? _previous;

    internal readonly record struct UpcomingWave(Waveform Wave, CueMarkers Markers, double MixAt)
    {
        public double CueIn => Markers.CueIn;
        public double CueOut => Markers.CueOut;
    }
    internal UpcomingWave? Upcoming { get; set; }
    internal IReadOnlyList<UpcomingWave> LaterUpcoming { get; set; } = [];

    const double PreviewOpacity = 0.5;

    public WaveformMode Mode { get; set; } = WaveformMode.Scrolling;
    internal bool AnimatePlayhead { get; set; } = true;

    /// <summary>Seconds visible in scrolling mode.</summary>
    double _windowSeconds = 12;
    public double WindowSeconds
    {
        get => _windowSeconds;
        set
        {
            _windowSeconds = Math.Clamp(value, 0.5, 120);
            InvalidateVisual();
        }
    }

    public void SetTrack(Waveform? wave, double duration)
    {
        _wave = wave is { Peak.Length: > 0 } ? wave : null;
        _duration = duration;
        _columns = null;
        InvalidateVisual();
    }

    internal bool HasPreviousWave => _previous != null;

    internal void KeepPrevious(UpcomingWave? handoff)
    {
        _previous = Mode == WaveformMode.Scrolling && _wave != null && _playing && handoff is { } next
            ? new(_wave, _duration, _markers, next.MixAt, next.CueIn)
            : null;
        InvalidateVisual();
    }

    internal void ClearPrevious()
    {
        _aligningHandoff = false;
        if (_previous == null) return;
        _previous = null;
        InvalidateVisual();
    }

    /// <summary>Clicks and drags raise <see cref="SeekRequested"/>; the mouse wheel zooms the scrolling view.</summary>
    public bool Interactive { get; set; }

    /// <summary>Double-click seeks on a loaded waveform (the on-air deck).</summary>
    public bool SeekOnDoubleClick { get; set; }

    /// <summary>The position the user asked to seek to, in seconds from the start of the file.</summary>
    public event Action<double>? SeekRequested;

    internal event Action<double>? ZoomRequested;

    public void SetMarkers(CueMarkers? markers)
    {
        if (_markers == markers) return;
        _markers = markers;
        InvalidateVisual();
    }

    public void UpdatePosition(double reported, bool playing, bool trackChanged = false, double? continuousPosition = null)
    {
        long now = Stopwatch.GetTimestamp();
        double elapsed = Stopwatch.GetElapsedTime(_anchorTicks, now).TotalSeconds;
        double predicted = PositionSinceAnchor(elapsed);
        double error = reported - predicted;
        // Jumps (new track, seek, pause/resume) snap; small errors are blended out over a few updates.
        double next;
        double rate = 1;
        if (continuousPosition is { } aligned)
        {
            next = aligned;
            _aligningHandoff = true;
        }
        else if (_aligningHandoff && !trackChanged && playing && _playing && Math.Abs(error) <= 0.6)
        {
            // Correct for the audio device's reported position without moving the waveform backwards.
            next = predicted + Math.Clamp(error * 0.15, -elapsed * 0.08, elapsed * 0.08);
            _aligningHandoff = Math.Abs(reported - next) > 0.02;
        }
        else
        {
            _aligningHandoff = false;
            if (trackChanged || !playing || !_playing || !AnimatePlayhead || Math.Abs(error) > 0.25)
                next = reported;
            else
            {
                // Change speed slightly to meet the audio clock without stepping the drawn waveform every tick.
                next = predicted;
                rate = 1 + Math.Clamp(error * 3, -0.15, 0.15);
            }
        }

        _anchorPos = next;
        _anchorTicks = now;
        _playheadRate = rate;
        _playing = playing;
        if (_previous is { } past &&
            past.MixAt + next - past.IncomingStart - WindowSeconds * PlayheadFraction >= Math.Min(past.Duration, past.Markers?.CueOut ?? past.Duration))
            _previous = null;

        // Drawn on every update too, not only on animation frames: a frame that never comes (the window hidden, a
        // stall) must not leave it standing still.
        InvalidateVisual();
        if (playing && AnimatePlayhead) StartAnimating();
    }

    double PositionSinceAnchor(double elapsed)
    {
        if (!_playing || !AnimatePlayhead) return _anchorPos;
        // A rate correction is meant for the next few ticks. If the window stops getting frames, keep tracking
        // real time without accumulating a position error that snaps back when the window returns to focus.
        return _anchorPos + elapsed + Math.Min(elapsed, ClockCorrectionSeconds) * (_playheadRate - 1);
    }

    double DisplayPosition() => _cueDrag?.DisplayAt ?? PositionSinceAnchor(Stopwatch.GetElapsedTime(_anchorTicks).TotalSeconds);

    internal double? HandoffPosition(UpcomingWave upcoming)
    {
        double sinceMix = DisplayPosition() - upcoming.MixAt;
        return Math.Abs(sinceMix) <= 0.6 ? upcoming.CueIn + sinceMix : null;
    }

    void StartAnimating()
    {
        // A delayed callback can arrive after focus returns. Only its replacement may continue the animation.
        if (_animating && Stopwatch.GetElapsedTime(_lastFrame).TotalMilliseconds < 500) return;
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        _animating = true;
        _lastFrame = Stopwatch.GetTimestamp();
        int generation = ++_frameGeneration;
        top.RequestAnimationFrame(_ => OnFrame(generation));
    }

    long _lastFrame;
    int _frameGeneration;

    void OnFrame(int generation)
    {
        if (generation != _frameGeneration) return;
        _lastFrame = Stopwatch.GetTimestamp();
        InvalidateVisual();
        _animating = false;
        if (_playing && AnimatePlayhead) StartAnimating();
    }

    public override void Render(DrawingContext ctx)
    {
        var b = new Rect(Bounds.Size);
        ctx.FillRectangle(Background, b, 4);
        double mid = b.Height / 2;

        if (b.Width <= 0 || b.Height <= 0) return;
        using var clip = ctx.PushClip(new RoundedRect(b, 4));
        bool scrolling = Mode == WaveformMode.Scrolling;
        bool hasWave = _wave != null && _duration > 0;
        if (scrolling || !hasWave)
            ctx.FillRectangle(CenterLine, new Rect(0, mid - 0.5, b.Width, 1));

        double pos = DisplayPosition();
        if (scrolling && _previous is { } old)
        {
            using var opacity = ctx.PushOpacity(PreviewOpacity);
            RenderScrolling(ctx, b, mid, old.Wave, old.Duration, old.MixAt + pos - old.IncomingStart, old.Markers,
                playRegionOnly: true);
        }

        if (hasWave && scrolling)
        {
            double currentPos = _aligningHandoff ? pos : Math.Clamp(pos, 0, _duration);
            double left = _previous is { } previous
                ? Math.Clamp(HeadX(b.Width) + (previous.IncomingStart - pos) * b.Width / WindowSeconds, 0, b.Width)
                : 0;
            using (ctx.PushClip(new Rect(left, 0, b.Width - left, b.Height)))
                RenderScrolling(ctx, b, mid, _wave!, _duration, currentPos, _markers, drawMix: Upcoming == null);
            if (Upcoming is { } upcoming)
            {
                RenderUpcoming(ctx, b, mid, upcoming, currentPos);
            }
            foreach (var later in LaterUpcoming) RenderUpcoming(ctx, b, mid, later, currentPos);
            // The Mix marker belongs to the on-air track and sits above the upcoming preview.
            if (Upcoming != null && _markers is { } markers)
                DrawMix(ctx, b, markers, HeadX(b.Width) + (markers.Mix - currentPos) * b.Width / WindowSeconds, labels: true);
        }
        else if (hasWave)
            RenderOverview(ctx, b, mid, _wave!, _duration, pos, _markers, ref _columns);

        if (scrolling && (hasWave || _previous != null))
            ctx.FillRectangle(Playhead, new Rect(HeadX(b.Width) - 1, 0, 2, b.Height));

        if (hasWave && _cuePoints != null)
        {
            for (int i = 0; i < _cuePoints.Length; i++)
            {
                if (_cuePoints[i] is not { } at) continue;
                var grip = CueGrip(i, at);
                if (grip.X < 0 || grip.X > b.Width) continue;
                if (i >= FirstRampStartGrip)
                {
                    var startColor = IntroBrush(i - FirstRampStartGrip + 1);
                    ctx.DrawLine(new Pen(startColor, 1, DashStyle.Dash), new Point(grip.X, grip.Y - 16), grip);
                    ctx.DrawEllipse(Background, new Pen(startColor, 2), grip, 5, 5);
                    continue;
                }
                var color = i switch { 1 => IntroLine, 2 => OutroLine, 3 => MixLine, 5 => Intro2Line, 6 => Intro3Line, _ => CueLine };
                if (at == 0 || at >= _duration) Line(ctx, b, grip.X, color, null);
                ctx.FillRectangle(color, new Rect(grip.X - 3, grip.Y - 4, 6, 8), 2);
            }
        }
    }

    static double HeadX(double width) => Math.Round(width * PlayheadFraction);

    void RenderUpcoming(DrawingContext ctx, Rect b, double mid, UpcomingWave upcoming, double pos)
    {
        double scale = b.Width / WindowSeconds;
        double origin = HeadX(b.Width) + (upcoming.MixAt - pos) * scale;
        double from = Math.Max(0, origin);
        double X(double time) => origin + (time - upcoming.CueIn) * scale;
        double to = Math.Min(b.Width, X(upcoming.CueOut) + 1);
        if (to <= from) return;

        // The current track's tail stays visible beneath the incoming audio.
        ctx.FillRectangle(UpcomingBackdrop, new Rect(from, 0, to - from, b.Height));
        ctx.FillRectangle(CenterLine, new Rect(from, mid - 0.5, to - from, 1));
        using var clip = ctx.PushClip(new Rect(from, 0, to - from, b.Height));
        using var opacity = ctx.PushOpacity(PreviewOpacity);
        DrawZones(ctx, b, X, upcoming.Markers);
        RenderBars(ctx, b, mid, upcoming.Wave, upcoming.CueIn, upcoming.CueOut, origin, scale,
            upcoming.CueIn - 1);
        DrawLines(ctx, b, X, upcoming.Markers, upcoming.Wave.Duration, labels: true);
    }

    void RenderScrolling(DrawingContext ctx, Rect b, double mid, Waveform wave, double duration, double pos, CueMarkers? markers,
        bool playRegionOnly = false, bool drawMix = true)
    {
        double pxPerSec = b.Width / WindowSeconds;
        double headX = HeadX(b.Width);
        double X(double t) => headX + (t - pos) * pxPerSec;
        DrawZones(ctx, b, X, markers);

        double from = playRegionOnly ? markers?.CueIn ?? 0 : 0;
        double to = playRegionOnly ? Math.Min(duration, markers?.CueOut ?? duration) : duration;
        RenderBars(ctx, b, mid, wave, from, to, X(from), pxPerSec, pos);

        // End of track.
        double endX = X(to);
        if (endX < b.Width) ctx.FillRectangle(OverviewPlayed, new Rect(endX, 0, 2, b.Height));

        DrawLines(ctx, b, X, markers, duration, labels: true, drawMix: drawMix);
    }

    void RenderBars(DrawingContext ctx, Rect b, double mid, Waveform wave, double start, double end,
        double origin, double pxPerSec, double pos)
    {
        const double step = 3, bar = 2;
        double amp = DisplayAmplitude(mid);
        // Align bars to absolute time so they don't shimmer as the view moves.
        double secPerStep = step / pxPerSec;
        double firstT = Math.Max(Math.Floor((start - origin / pxPerSec) / secPerStep) * secPerStep, start - secPerStep);
        List<PointAt>? envelope = _fill == WaveformFill.Bars ? null : new((int)Math.Ceiling(b.Width / step) + 2);
        for (double t = firstT; t < end; t += secPerStep)
        {
            double x = origin + (t - start) * pxPerSec;
            if (x > b.Width) break;
            if (t < start) continue;

            var (peak, rms) = Range(wave, t, Math.Min(end, t + secPerStep));
            bool played = t + secPerStep <= pos;
            double hp = Math.Max(1, peak * amp), hr = Math.Max(0.5, rms * amp);
            if (envelope != null) envelope.Add(new(x, hp, hr));
            else
            {
                ctx.FillRectangle(played ? _playedOuter ?? PlayedPeak : _unplayedOuter ?? UpcomingPeak, new Rect(x, mid - hp, bar, hp * 2));
                ctx.FillRectangle(played ? _playedColor ?? PlayedRms : _unplayedColor ?? UpcomingRms, new Rect(x, mid - hr, bar, hr * 2));
            }
        }
        if (envelope is { Count: > 0 })
        {
            double right = Math.Min(b.Width, origin + (end - start) * pxPerSec);
            if (right > envelope[^1].X) envelope.Add(envelope[^1] with { X = right });
            RenderEnvelope(ctx, b, mid, envelope, origin + (pos - start) * pxPerSec,
                _playedOuter ?? PlayedPeak, _unplayedOuter ?? UpcomingPeak, _playedColor ?? PlayedRms, _unplayedColor ?? UpcomingRms);
        }
    }

    void RenderOverview(DrawingContext ctx, Rect b, double mid, Waveform wave, double duration, double pos,
        CueMarkers? markers, ref OverviewColumns? columns)
    {
        const double step = 2, bar = 1.5;
        int cols = Math.Max(1, (int)(b.Width / step));
        if (columns == null || Math.Abs(columns.Width - b.Width) > 0.5)
        {
            var values = new (float Peak, float Rms)[cols];
            for (int c = 0; c < cols; c++)
                values[c] = Range(wave, duration * c / cols, duration * (c + 1) / cols);
            columns = new(b.Width, values);
        }

        double playX = Math.Clamp(pos / duration, 0, 1) * b.Width;

        double X(double t) => t / duration * b.Width;
        DrawZones(ctx, b, X, markers);

        double amp = DisplayAmplitude(mid);
        List<PointAt>? envelope = _fill == WaveformFill.Bars ? null : new(cols + 1);
        for (int c = 0; c < columns.Values.Length; c++)
        {
            double x = c * step;
            var (peak, rms) = columns.Values[c];
            double outer = Math.Max(0.5, peak * amp), inner = Math.Max(0.5, rms * amp);
            bool played = x + bar <= playX;
            if (envelope != null) envelope.Add(new(x, outer, inner));
            else
            {
                ctx.FillRectangle(played ? _playedOuter ?? OverviewPlayedPeak : _unplayedOuter ?? OverviewRestPeak, new Rect(x, mid - outer, bar, outer * 2));
                ctx.FillRectangle(played ? _playedColor ?? OverviewPlayed : _unplayedColor ?? OverviewRest, new Rect(x, mid - inner, bar, inner * 2));
            }
        }
        if (envelope != null)
        {
            envelope.Add(envelope[^1] with { X = b.Width });
            RenderEnvelope(ctx, b, mid, envelope, playX, _playedOuter ?? OverviewPlayedPeak, _unplayedOuter ?? OverviewRestPeak,
                _playedColor ?? OverviewPlayed, _unplayedColor ?? OverviewRest);
        }

        DrawLines(ctx, b, X, markers, duration, labels: b.Height >= 40);
        ctx.FillRectangle(Playhead, new Rect(Math.Min(b.Width - 2, playX), 0, 2, b.Height));
    }

    void RenderEnvelope(DrawingContext ctx, Rect bounds, double mid, List<PointAt> points, double playX,
        IBrush playedPeak, IBrush unplayedPeak, IBrush playedRms, IBrush unplayedRms)
    {
        if (points.Count < 2) return;
        playX = Math.Clamp(playX, 0, bounds.Width);
        var peak = Envelope(points, mid);
        var rms = _fill == WaveformFill.Layered ? Envelope(points, mid, rms: true) : null;
        if (playX > 0) Draw(0, playX, playedPeak, playedRms);
        if (playX < bounds.Width) Draw(playX, bounds.Width - playX, unplayedPeak, unplayedRms);

        void Draw(double x, double width, IBrush outer, IBrush inner)
        {
            using var clip = ctx.PushClip(new Rect(x, 0, width, bounds.Height));
            ctx.DrawGeometry(rms == null ? inner : outer, null, peak);
            if (rms != null) ctx.DrawGeometry(inner, null, rms);
        }
    }

    /// <summary>Shaded areas behind the waveform: the intro (Cue In → Intro) and the mix zone (Mix → Cue Out).</summary>
    static void DrawZones(DrawingContext ctx, Rect b, Func<double, double> x, CueMarkers? markers)
    {
        if (markers is not { } m) return;
        if (m.Intro is { } intro) Band(ctx, b, x(m.RampStart1 ?? m.CueIn), x(Math.Min(intro, m.CueOut)), IntroZone);
        if (m.Intro2 is { } intro2) Band(ctx, b, x(m.RampStart2 ?? m.Intro ?? m.CueIn), x(Math.Min(intro2, m.CueOut)), Intro2Zone);
        if (m.Intro3 is { } intro3) Band(ctx, b, x(m.RampStart3 ?? m.Intro2 ?? m.Intro ?? m.CueIn), x(Math.Min(intro3, m.CueOut)), Intro3Zone);
        if (m.Mix < m.CueOut) Band(ctx, b, x(m.Mix), x(m.CueOut), MixZone);
    }

    /// <summary>Over the waveform: dimmed parts outside Cue In / Cue Out, then the marker lines and their labels.</summary>
    static void DrawLines(DrawingContext ctx, Rect b, Func<double, double> x, CueMarkers? markers, double duration,
        bool labels, bool drawMix = true)
    {
        if (markers is not { } m) return;
        if (m.CueIn > 0) Band(ctx, b, x(0), x(m.CueIn), Trimmed);
        if (m.CueOut < duration) Band(ctx, b, x(m.CueOut), x(duration), Trimmed);

        // Cue In/Out labels sit at the bottom so they don't collide with Intro/Mix at the same spot.
        if (m.CueIn > 0) Line(ctx, b, x(m.CueIn), CueLine, labels ? "IN" : null, bottom: true);
        if (m.Intro is { } intro) Line(ctx, b, x(intro), IntroLine, labels ? IntroLabel(1) : null);
        if (m.Intro2 is { } intro2) Line(ctx, b, x(intro2), Intro2Line, labels ? IntroLabel(2) : null);
        if (m.Intro3 is { } intro3) Line(ctx, b, x(intro3), Intro3Line, labels ? IntroLabel(3) : null);
        if (m.Outro is { } outro) Line(ctx, b, x(outro), OutroLine, labels ? "OUTRO" : null);
        if (drawMix) DrawMix(ctx, b, m, x(m.Mix), labels);
        if (m.CueOut < duration) Line(ctx, b, x(m.CueOut), CueLine, labels ? "OUT" : null, bottom: true, leftOfLine: true);
    }

    static void DrawMix(DrawingContext ctx, Rect b, CueMarkers markers, double x, bool labels)
    {
        if (markers.Mix < markers.CueOut || markers.MixIsMarker)
            Line(ctx, b, x, MixLine, labels ? "MIX" : null);
    }

    static void Band(DrawingContext ctx, Rect b, double x0, double x1, IBrush brush)
    {
        x0 = Math.Max(0, x0);
        x1 = Math.Min(b.Width, x1);
        if (x1 > x0) ctx.FillRectangle(brush, new Rect(x0, 0, x1 - x0, b.Height));
    }

    static void Line(DrawingContext ctx, Rect b, double x, IBrush brush, string? label, bool bottom = false, bool leftOfLine = false)
    {
        if (x < -40 || x > b.Width + 40) return;
        ctx.FillRectangle(brush, new Rect(Math.Round(x), 0, 1, b.Height));
        if (label == null) return;
        var ft = new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, LabelFace, 9, brush);
        double lx = leftOfLine ? x - ft.Width - 4 : x + 4;
        ctx.DrawText(ft, new Point(lx, bottom ? b.Height - ft.Height - 2 : 2));
    }

    // ───────────────────────── Interaction ─────────────────────────

    bool _dragging;
    Point? _clickStart;
    double?[]? _cuePoints;
    internal const int FirstRampStartGrip = 7;
    (int Index, double X, double Seconds, double DisplayAt)? _cueDrag;
    static readonly Cursor SeekCursor = new(StandardCursorType.Hand);
    static readonly Cursor CueCursor = new(StandardCursorType.SizeWestEast);
    internal event Action? CueDragStarted;
    internal event Action<int, double>? CueMoved;
    internal event Action? BackgroundClicked;
    internal bool IsDraggingCue => _cueDrag != null;

    internal void EnableCueDragging(double?[] points) => _cuePoints = points;

    double SecondsPerPixel => (Mode == WaveformMode.Overview ? _duration : WindowSeconds) / Math.Max(1, Bounds.Width);

    Point CueGrip(int index, double time)
    {
        double x = Mode == WaveformMode.Overview ? time / SecondsPerPixel
            : HeadX(Bounds.Width) + (time - Math.Clamp(DisplayPosition(), 0, _duration)) / SecondsPerPixel;
        double y = index switch
        {
            >= FirstRampStartGrip => Bounds.Height * (0.50 + (index - FirstRampStartGrip) * 0.15),
            0 or 4 => Bounds.Height - 8,
            5 => 28, 6 => 34, _ => index * 8,
        };
        return new Point(x, y);
    }

    int? HitCue(Point pointer)
    {
        if (_cuePoints == null || _wave == null || _duration <= 0) return null;
        double nearest = double.PositiveInfinity;
        int? hit = null;
        // A start grip takes priority only on its own row, so a coincident end is still draggable elsewhere.
        for (int i = FirstRampStartGrip; i < _cuePoints.Length; i++)
        {
            if (_cuePoints[i] is not { } at) continue;
            var grip = CueGrip(i, at);
            if (grip.X >= 0 && grip.X <= Bounds.Width && Math.Abs(pointer.X - grip.X) <= 7 && Math.Abs(pointer.Y - grip.Y) <= 7)
                return i;
        }
        for (int i = 0; i < Math.Min(FirstRampStartGrip, _cuePoints.Length); i++)
        {
            if (_cuePoints[i] is not { } at) continue;
            var grip = CueGrip(i, at);
            double dx = Math.Abs(pointer.X - grip.X);
            if (dx > 7 || grip.X < 0 || grip.X > Bounds.Width) continue;
            double distance = dx + Math.Abs(pointer.Y - grip.Y) * 0.02;
            if (distance >= nearest) continue;
            nearest = distance;
            hit = i;
        }
        return hit;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_duration <= 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var point = e.GetPosition(this);
        if (HitCue(point) is { } cue)
        {
            _cueDrag = (cue, point.X, _cuePoints![cue]!.Value, DisplayPosition());
            CueDragStarted?.Invoke();
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        if (BackgroundClicked != null)
        {
            _clickStart = point;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        if (Interactive)
        {
            _dragging = true;
            e.Pointer.Capture(this);
        }
        else if (!SeekOnDoubleClick || _wave == null || e.ClickCount != 2) return;

        double time = TimeAt(point.X);
        if (Mode == WaveformMode.Scrolling && Upcoming is { } preview && time >= preview.MixAt) return;
        SeekRequested?.Invoke(time);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);
        if (_cueDrag is { } drag)
        {
            CueMoved?.Invoke(drag.Index, drag.Seconds + (point.X - drag.X) * SecondsPerPixel);
            e.Handled = true;
            return;
        }
        if (_clickStart is { } start && !IsClick(start, point))
        {
            _clickStart = null;
            e.Pointer.Capture(null);
        }
        if (_cuePoints != null) Cursor = HitCue(point) == null ? SeekCursor : CueCursor;
        // In the scrolling view the waveform moves under the pointer, so only the overview scrubs.
        if (_dragging && Mode == WaveformMode.Overview) SeekRequested?.Invoke(TimeAt(point.X));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_clickStart is { } start)
        {
            var point = e.GetPosition(this);
            _clickStart = null;
            e.Pointer.Capture(null);
            if (IsClick(start, point) && new Rect(Bounds.Size).Contains(point)) BackgroundClicked?.Invoke();
            e.Handled = true;
            return;
        }
        if (!_dragging && _cueDrag == null) return;
        if (_cueDrag is { } drag)
        {
            double distance = e.GetPosition(this).X - drag.X;
            if (distance != 0) CueMoved?.Invoke(drag.Index, drag.Seconds + distance * SecondsPerPixel);
            e.Handled = true;
        }
        _dragging = false;
        _cueDrag = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = false;
        _cueDrag = null;
        _clickStart = null;
    }

    static bool IsClick(Point start, Point end) => Math.Abs(start.X - end.X) <= 4 && Math.Abs(start.Y - end.Y) <= 4;

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Mode != WaveformMode.Scrolling || (!Interactive && ZoomRequested == null) || e.Delta.Y == 0) return;
        if (_cueDrag == null)
        {
            double seconds = WindowSeconds * (e.Delta.Y > 0 ? 0.8 : 1.25);
            if (ZoomRequested is { } zoom) zoom(seconds);
            else WindowSeconds = seconds;
        }
        e.Handled = true;
    }

    double TimeAt(double x)
    {
        double w = Math.Max(1, Bounds.Width);
        double t = Mode == WaveformMode.Overview
            ? x / w * _duration
            : Math.Clamp(DisplayPosition(), 0, _duration) + (x - HeadX(w)) / (w / WindowSeconds);
        return Math.Clamp(t, 0, _duration);
    }

    static (float Peak, float Rms) Range(Waveform w, double t0, double t1)
    {
        int i0 = Math.Clamp((int)(t0 * w.PointsPerSecond), 0, w.Peak.Length - 1);
        int i1 = Math.Clamp((int)Math.Ceiling(t1 * w.PointsPerSecond), i0 + 1, w.Peak.Length);
        float peak = 0;
        double sumSquares = 0;
        for (int i = i0; i < i1; i++)
        {
            if (w.Peak[i] > peak) peak = w.Peak[i];
            sumSquares += w.Rms[i] * w.Rms[i];
        }
        return (peak, (float)Math.Sqrt(sumSquares / (i1 - i0)));
    }

    static readonly Typeface LabelFace = new(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);
}
