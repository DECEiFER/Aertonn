using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Playout.App.Controls;

/// <summary>
/// Horizontal peak meter on a dBFS scale with immediate attack, fast release and a separate peak hold.
/// Feed it linear levels (0..1) through <see cref="Push"/>; it smooths and redraws itself.
/// </summary>
public sealed class VuMeter : Control
{
    internal const double MinDb = -60;
    static readonly int[] TickLevels = [-60, -48, -36, -24, -12, -6, 0];
    const double FallPerSecond = 48;
    const double PeakHoldSeconds = 0.8;

    static readonly IBrush Off = new SolidColorBrush(Color.Parse("#262A33"));
    static readonly IBrush Green = new SolidColorBrush(Color.Parse("#3ECF8E"));
    static readonly IBrush Yellow = new SolidColorBrush(Color.Parse("#F5C524"));
    static readonly IBrush Red = new SolidColorBrush(Color.Parse("#E5484D"));
    static readonly IBrush TickLabel = new SolidColorBrush(Color.Parse("#8C99AE"));
    static readonly Pen Tick = new(TickLabel, 1);
    static readonly IBrush PeakLine = Brushes.White;
    static readonly Typeface ScaleFace = new(FontFamily.Default);

    double _db = MinDb;
    double _peakDb = MinDb;
    long _peakAt;
    long _last = Stopwatch.GetTimestamp();

    internal bool HasVisibleLevel => _db > MinDb || _peakDb > MinDb;

    public void Push(float linear)
    {
        long now = Stopwatch.GetTimestamp();
        double dt = Stopwatch.GetElapsedTime(_last, now).TotalSeconds;
        _last = now;
        var previous = (_db, _peakDb);

        double db = float.IsFinite(linear) && linear > 0 ? Math.Clamp(20 * Math.Log10(linear), MinDb, 0) : MinDb;
        _db = db >= _db ? db : Math.Max(db, _db - FallPerSecond * dt);

        if (db >= _peakDb)
        {
            _peakDb = db;
            _peakAt = now;
        }
        else if (Stopwatch.GetElapsedTime(_peakAt, now).TotalSeconds > PeakHoldSeconds)
            _peakDb = Math.Max(_db, _peakDb - FallPerSecond * dt);
        if (previous != (_db, _peakDb)) InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        var b = Bounds.Size;
        if (b.Width <= 1 || b.Height <= 1) return;
        double lit = Position(_db, b.Width);
        ctx.FillRectangle(Off, new Rect(b), 2);
        Fill(MinDb, -12, Green);
        Fill(-12, -3, Yellow);
        Fill(-3, 0, Red);
        if (_peakDb > MinDb)
        {
            double x = Math.Clamp(Position(_peakDb, b.Width), 0, b.Width - 1);
            ctx.FillRectangle(PeakLine, new Rect(x, 0, 1, b.Height));
        }

        void Fill(double from, double to, IBrush brush)
        {
            double left = Position(from, b.Width);
            double right = Math.Min(lit, Position(to, b.Width));
            if (right > left) ctx.FillRectangle(brush, new Rect(left, 1, right - left, b.Height - 2));
        }
    }

    static double Position(double db, double width) => (db - MinDb) / -MinDb * width;

    internal static void DrawScale(DrawingContext ctx, double width)
    {
        if (width < 45) return;
        foreach (int db in TickLevels)
        {
            if (width < 160 && db is -48 or -24 or -6) continue;
            double x = Math.Min(width - 0.5, Position(db, width));
            var label = new FormattedText(db.ToString(System.Globalization.CultureInfo.InvariantCulture),
                System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, ScaleFace, 9, TickLabel);
            ctx.DrawText(label, new Point(Math.Clamp(x - label.Width / 2, 0, width - label.Width), 0));
            ctx.DrawLine(Tick, new Point(x, 11), new Point(x, 14));
        }
    }
}

public sealed class VuScale : Control
{
    public override void Render(DrawingContext ctx) => VuMeter.DrawScale(ctx, Bounds.Width);
}
