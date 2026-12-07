using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Playout.Engine;

namespace Playout.App.Controls;

public enum WaveformMode { Scrolling, Overview }

/// <summary>Marker positions to draw, in seconds from the start of the file. <see cref="Mix"/> is where the next item starts.</summary>
public readonly record struct CueMarkers(double CueIn, double? Intro, double? Outro, double Mix, double CueOut, bool MixIsMarker)
{
    public static CueMarkers For(Track t, double crossfade) =>
        new(t.Start, t.Cues?.Intro, t.Cues?.Outro, t.MixPoint(crossfade), t.End, t.Cues?.Mix != null);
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
    static readonly IBrush UpcomingRms = new ImmutableSolidColorBrush(Color.Parse("#78A2F5"));
    static readonly IBrush PlayedPeak = new ImmutableSolidColorBrush(Color.Parse("#4A2428"));
    static readonly IBrush PlayedRms = new ImmutableSolidColorBrush(Color.Parse("#B9464B"));
    static readonly IBrush OverviewRest = new ImmutableSolidColorBrush(Color.Parse("#4A5263"));
    static readonly IBrush OverviewPlayed = new ImmutableSolidColorBrush(Color.Parse("#E5484D"));
    static readonly IBrush MixZone = new ImmutableSolidColorBrush(Color.Parse("#F5A524"), 0.16);
    static readonly IBrush MixLine = new ImmutableSolidColorBrush(Color.Parse("#F5A524"));
    static readonly IBrush Playhead = new ImmutableSolidColorBrush(Colors.White);
    static readonly IBrush IntroZone = new ImmutableSolidColorBrush(Color.Parse("#3ECF8E"), 0.14);
    static readonly IBrush IntroLine = new ImmutableSolidColorBrush(Color.Parse("#3ECF8E"));
    static readonly IBrush OutroLine = new ImmutableSolidColorBrush(Color.Parse("#B392F0"));
    static readonly IBrush CueLine = new ImmutableSolidColorBrush(Color.Parse("#E7E9EE"));
    static readonly IBrush Trimmed = new ImmutableSolidColorBrush(Color.Parse("#0B0D11"), 0.72);

    const double PlayheadFraction = 0.25;

    Waveform? _wave;
    double _duration;
    CueMarkers? _markers;

    // Smoothed playhead.
    double _anchorPos;
    long _anchorTicks = Stopwatch.GetTimestamp();
    bool _playing;
    bool _animating;
    bool _aligningHandoff;

    // Overview column cache (rebuilt when the width or waveform changes).
    OverviewColumns? _columns;
    sealed record OverviewColumns(double Width, float[] Values);

    sealed record PreviousWave(Waveform Wave, double Duration, CueMarkers? Markers, double MixAt, double IncomingStart);
    PreviousWave? _previous;

    internal readonly record struct UpcomingWave(Waveform Wave, CueMarkers Markers, double MixAt)
    {
        public double CueIn => Markers.CueIn;
        public double CueOut => Markers.CueOut;
    }
    internal UpcomingWave? Upcoming { get; set; }

    const double PreviewOpacity = 0.5;

    public WaveformMode Mode { get; set; } = WaveformMode.Scrolling;

    /// <summary>Seconds visible in scrolling mode.</summary>
    public double WindowSeconds { get; set; } = 12;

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
        double predicted = _playing ? _anchorPos + elapsed : _anchorPos;
        double error = reported - predicted;
        // Jumps (new track, seek, pause/resume) snap; small errors are blended out over a few updates.
        double next;
        if (continuousPosition is { } aligned)
        {
            next = aligned;
            _aligningHandoff = true;
        }
        else if (_aligningHandoff && !trackChanged && playing && _playing && Math.Abs(error) <= 0.6)
        {
            // Correct for the audio device's reported position without moving the waveform backwards.
            next = predicted + Math.Clamp(error * 0.15, -elapsed / 3, elapsed / 3);
            _aligningHandoff = Math.Abs(reported - next) > 0.02;
        }
        else
        {
            _aligningHandoff = false;
            next = trackChanged || !playing || !_playing || Math.Abs(error) > 0.25 ? reported : predicted + error * 0.15;
        }

        _anchorPos = next;
        _anchorTicks = now;
        _playing = playing;
        if (_previous is { } past &&
            past.MixAt + next - past.IncomingStart - WindowSeconds * PlayheadFraction >= Math.Min(past.Duration, past.Markers?.CueOut ?? past.Duration))
            _previous = null;

        // Drawn on every update too, not only on animation frames: a frame that never comes (the window hidden, a
        // stall) must not leave it standing still.
        InvalidateVisual();
        if (playing) StartAnimating();
    }

    double DisplayPosition() =>
        _playing ? _anchorPos + Stopwatch.GetElapsedTime(_anchorTicks).TotalSeconds : _anchorPos;

    internal double? HandoffPosition(UpcomingWave upcoming)
    {
        double sinceMix = DisplayPosition() - upcoming.MixAt;
        return Math.Abs(sinceMix) <= 0.6 ? upcoming.CueIn + sinceMix : null;
    }

    void StartAnimating()
    {
        // Animating, unless its last frame is long gone (a frame asked for and never given): then asked again.
        if (_animating && Stopwatch.GetElapsedTime(_lastFrame).TotalMilliseconds < 500) return;
        _animating = true;
        _lastFrame = Stopwatch.GetTimestamp();
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnFrame);
    }

    long _lastFrame;

    void OnFrame(TimeSpan _)
    {
        _lastFrame = Stopwatch.GetTimestamp();
        InvalidateVisual();
        if (_playing && TopLevel.GetTopLevel(this) is { } top) top.RequestAnimationFrame(OnFrame);
        else _animating = false;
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
                // The Mix marker belongs to the on-air track and sits above the upcoming preview.
                if (_markers is { } markers)
                    DrawMix(ctx, b, markers, HeadX(b.Width) + (markers.Mix - currentPos) * b.Width / WindowSeconds, labels: true);
            }
        }
        else if (hasWave)
            RenderOverview(ctx, b, mid, _wave!, _duration, pos, _markers, ref _columns);

        if (scrolling && (hasWave || _previous != null))
            ctx.FillRectangle(Playhead, new Rect(HeadX(b.Width) - 1, 0, 2, b.Height));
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

    static void RenderBars(DrawingContext ctx, Rect b, double mid, Waveform wave, double start, double end,
        double origin, double pxPerSec, double pos)
    {
        const double step = 3, bar = 2;
        double amp = mid - 3;
        // Align bars to absolute time so they don't shimmer as the view moves.
        double secPerStep = step / pxPerSec;
        double firstT = Math.Max(Math.Floor((start - origin / pxPerSec) / secPerStep) * secPerStep, start - secPerStep);
        for (double t = firstT; t < end; t += secPerStep)
        {
            double x = origin + (t - start) * pxPerSec;
            if (x > b.Width) break;
            if (t < start) continue;

            var (peak, rms) = Range(wave, t, Math.Min(end, t + secPerStep));
            bool played = t + secPerStep <= pos;
            double hp = Math.Max(1, peak * amp), hr = Math.Max(0.5, rms * amp);
            ctx.FillRectangle(played ? PlayedPeak : UpcomingPeak, new Rect(x, mid - hp, bar, hp * 2));
            ctx.FillRectangle(played ? PlayedRms : UpcomingRms, new Rect(x, mid - hr, bar, hr * 2));
        }
    }

    static void RenderOverview(DrawingContext ctx, Rect b, double mid, Waveform wave, double duration, double pos,
        CueMarkers? markers, ref OverviewColumns? columns)
    {
        const double step = 2, bar = 1.5;
        int cols = Math.Max(1, (int)(b.Width / step));
        if (columns == null || Math.Abs(columns.Width - b.Width) > 0.5)
        {
            float[] values = new float[cols];
            for (int c = 0; c < cols; c++)
                values[c] = Range(wave, duration * c / cols, duration * (c + 1) / cols).Peak;
            columns = new(b.Width, values);
        }

        double playX = Math.Clamp(pos / duration, 0, 1) * b.Width;

        double X(double t) => t / duration * b.Width;
        DrawZones(ctx, b, X, markers);

        double amp = mid - 1;
        for (int c = 0; c < columns.Values.Length; c++)
        {
            double x = c * step;
            double h = Math.Max(0.5, columns.Values[c] * amp);
            ctx.FillRectangle(x + bar <= playX ? OverviewPlayed : OverviewRest, new Rect(x, mid - h, bar, h * 2));
        }

        DrawLines(ctx, b, X, markers, duration, labels: b.Height >= 40);
        ctx.FillRectangle(Playhead, new Rect(Math.Min(b.Width - 2, playX), 0, 2, b.Height));
    }

    /// <summary>Shaded areas behind the waveform: the intro (Cue In → Intro) and the mix zone (Mix → Cue Out).</summary>
    static void DrawZones(DrawingContext ctx, Rect b, Func<double, double> x, CueMarkers? markers)
    {
        if (markers is not { } m) return;
        if (m.Intro is { } intro && intro > m.CueIn) Band(ctx, b, x(m.CueIn), x(Math.Min(intro, m.CueOut)), IntroZone);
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
        if (m.Intro is { } intro) Line(ctx, b, x(intro), IntroLine, labels ? "INTRO" : null);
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

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_duration <= 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (Interactive)
        {
            _dragging = true;
            e.Pointer.Capture(this);
        }
        else if (!SeekOnDoubleClick || _wave == null || e.ClickCount != 2) return;

        double time = TimeAt(e.GetPosition(this).X);
        if (Mode == WaveformMode.Scrolling && Upcoming is { } preview && time >= preview.MixAt) return;
        SeekRequested?.Invoke(time);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        // In the scrolling view the waveform moves under the pointer, so only the overview scrubs.
        if (_dragging && Mode == WaveformMode.Overview) SeekRequested?.Invoke(TimeAt(e.GetPosition(this).X));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!Interactive || Mode != WaveformMode.Scrolling) return;
        WindowSeconds = Math.Clamp(WindowSeconds * (e.Delta.Y > 0 ? 0.8 : 1.25), 2, 120);
        InvalidateVisual();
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
        float peak = 0, rms = 0;
        for (int i = i0; i < i1; i++)
        {
            if (w.Peak[i] > peak) peak = w.Peak[i];
            if (w.Rms[i] > rms) rms = w.Rms[i];
        }
        return (peak, rms);
    }

    static readonly Typeface LabelFace = new(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);
}
