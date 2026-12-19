using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Playout.App.Controls;

/// <summary>A compact overview of the part of a cart that plays.</summary>
internal sealed class CartWaveform : Control
{
    static readonly ImmutableSolidColorBrush WaveColor = new(Color.FromArgb(72, 255, 255, 255));
    static readonly IPen WavePen = new Pen(WaveColor);
    WaveformFill _fill;
    ReadOnlyMemory<float> _peaks, _rms;

    internal void ApplyAppearance(ScreenSettings settings)
    {
        _fill = settings.Fill;
        InvalidateVisual();
    }

    public void SetWave(ReadOnlyMemory<float> peaks, ReadOnlyMemory<float> rms)
    {
        (_peaks, _rms) = (peaks, rms);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var peaks = _peaks.Span;
        int bars = Math.Min(peaks.Length, (int)(Bounds.Width / 2));
        if (bars <= 0) return;

        double center = Bounds.Height / 2;
        double width = Bounds.Width / bars;
        var rms = _rms.Span;
        List<WaveformAppearance.PointAt>? envelope = _fill == WaveformFill.Bars ? null : new(bars + 2);
        for (int i = 0; i < bars; i++)
        {
            int first = i * peaks.Length / bars, last = (i + 1) * peaks.Length / bars;
            float peak = 0, level = 0;
            for (int j = first; j < last; j++)
            {
                peak = Math.Max(peak, peaks[j]);
                if (envelope != null) level = Math.Max(level, rms[j]);
            }
            double x = (i + 0.5) * width;
            double amplitude = center * 0.8 * peak;
            if (envelope == null)
                context.DrawLine(WavePen, new Point(x, center - amplitude), new Point(x, center + amplitude));
            else envelope.Add(new(x, amplitude, center * 0.8 * level));
        }
        if (envelope is { Count: > 0 })
        {
            envelope.Insert(0, envelope[0] with { X = 0 });
            envelope.Add(envelope[^1] with { X = Bounds.Width });
            WaveformAppearance.DrawFill(context, envelope, center, _fill, WaveColor);
        }
    }
}
