using System.Text.Json;
using Avalonia.Controls;
using Playout.Engine;

namespace Playout.App;

internal sealed record WindowPlacement(double Width, double Height, bool Maximized)
{
    internal static void Remember(Window window, string path)
    {
        var saved = SafeFile.Read(path, json => JsonSerializer.Deserialize<WindowPlacement>(json));
        if (saved != null && double.IsFinite(saved.Width) && double.IsFinite(saved.Height) &&
            saved.Width >= window.MinWidth && saved.Height >= window.MinHeight)
        {
            var screen = window.Screens.Primary;
            double maxWidth = screen == null ? saved.Width : Math.Max(window.MinWidth, screen.WorkingArea.Width / screen.Scaling);
            double maxHeight = screen == null ? saved.Height : Math.Max(window.MinHeight, screen.WorkingArea.Height / screen.Scaling);
            window.Width = Math.Min(saved.Width, maxWidth);
            window.Height = Math.Min(saved.Height, maxHeight);
        }
        if (saved?.Maximized == true) window.WindowState = WindowState.Maximized;

        var current = new WindowPlacement(window.Width, window.Height, window.WindowState == WindowState.Maximized);
        window.Resized += (_, e) =>
        {
            if (window.WindowState == WindowState.Normal && e.ClientSize.Width >= window.MinWidth &&
                e.ClientSize.Height >= window.MinHeight)
                current = current with { Width = e.ClientSize.Width, Height = e.ClientSize.Height };
        };
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty && window.WindowState is WindowState.Normal or WindowState.Maximized)
                current = current with { Maximized = window.WindowState == WindowState.Maximized };
        };
        window.Closed += (_, _) =>
        {
            if (current == saved) return;
            try { SafeFile.WriteAllText(path, JsonSerializer.Serialize(current)); }
            catch (Exception ex) { AppLog.Write($"Window size not saved: {ex.Message}"); }
        };
    }
}
