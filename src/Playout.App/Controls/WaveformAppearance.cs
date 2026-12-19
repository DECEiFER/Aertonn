using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Playout.App.Controls;

public enum WaveformFill { Bars, Layered, Solid }

internal static class WaveformAppearance
{
    internal const string Played = "#B9464B";
    internal const string Unplayed = "#78A2F5";
    internal const string OverviewPlayed = "#E5484D";
    internal const string OverviewUnplayed = "#4A5263";
    internal const string Outgoing = "#3E8EDE";
    internal const string Incoming = "#2FA37A";

    internal static ImmutableSolidColorBrush? Brush(string? color, double opacity = 1) =>
        PlaylistLook.Parse(color) is { } value ? new ImmutableSolidColorBrush(value, opacity) : null;

    internal readonly record struct PointAt(double X, double Peak, double Rms);

    internal static StreamGeometry Envelope(IReadOnlyList<PointAt> points, double middle, bool rms = false)
    {
        var geometry = new StreamGeometry();
        if (points.Count < 2) return geometry;
        using var path = geometry.Open();
        double Height(PointAt point) => rms ? Math.Min(point.Peak, point.Rms) : point.Peak;
        path.BeginFigure(new Point(points[0].X, middle - Height(points[0])), isFilled: true);
        for (int i = 1; i < points.Count; i++)
            path.LineTo(new Point(points[i].X, middle - Height(points[i])));
        for (int i = points.Count - 1; i >= 0; i--)
            path.LineTo(new Point(points[i].X, middle + Height(points[i])));
        path.EndFigure(isClosed: true);
        return geometry;
    }

    internal static void DrawFill(DrawingContext context, IReadOnlyList<PointAt> points, double middle,
        WaveformFill fill, ISolidColorBrush brush)
    {
        if (points.Count < 2) return;
        var peak = Envelope(points, middle);
        if (fill == WaveformFill.Solid) context.DrawGeometry(brush, null, peak);
        else
        {
            context.DrawGeometry(new ImmutableSolidColorBrush(brush.Color, brush.Opacity * 0.48), null, peak);
            context.DrawGeometry(brush, null, Envelope(points, middle, rms: true));
        }
    }
}
