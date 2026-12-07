using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Playout.App.Controls;

/// <summary>A compact overview of the part of a cart that plays.</summary>
internal sealed class CartWaveform : Control
{
    static readonly Pen WavePen = new(new SolidColorBrush(Color.FromArgb(72, 255, 255, 255)));
    ReadOnlyMemory<float> _peaks;

    public void SetPeaks(ReadOnlyMemory<float> peaks)
    {
        _peaks = peaks;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var peaks = _peaks.Span;
        int bars = Math.Min(peaks.Length, (int)(Bounds.Width / 2));
        if (bars <= 0) return;

        double center = Bounds.Height / 2;
        double width = Bounds.Width / bars;
        for (int i = 0; i < bars; i++)
        {
            float peak = 0;
            foreach (float sample in peaks[(i * peaks.Length / bars)..((i + 1) * peaks.Length / bars)])
                peak = Math.Max(peak, sample);
            double x = (i + 0.5) * width;
            double amplitude = center * 0.8 * peak;
            context.DrawLine(WavePen, new Point(x, center - amplitude), new Point(x, center + amplitude));
        }
    }
}
