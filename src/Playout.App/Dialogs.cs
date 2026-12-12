using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace Playout.App;

/// <summary>Small modal prompts (ask for a name, confirm a deletion).</summary>
static class Dialogs
{
    /// <summary>
    /// Asks for a line of text; null when cancelled. <paramref name="validate"/> returns an error to show
    /// (the dialog stays open) or null to accept the trimmed text.
    /// </summary>
    /// <param name="secret">A password: hidden as it is typed, and taken as typed (not trimmed).</param>
    /// <param name="action">The button's text (null: Save).</param>
    public static Task<string?> AskText(Window owner, string title, string prompt, string initial, Func<string, string?> validate,
        bool secret = false, string? action = null)
    {
        var box = new TextBox { Text = initial };
        if (secret) box.PasswordChar = '•';
        var error = new TextBlock { Foreground = (IBrush)owner.FindResource("OnAir")!, FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var ok = new Button { Content = action ?? L.T("Save"), IsDefault = true };
        ok.Classes.Add("accent");
        var cancel = new Button { Content = L.T("Cancel"), IsCancel = true };

        var window = Create(owner, title, new StackPanel
        {
            Spacing = 8,
            Children = { new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap }, box, error },
        }, Buttons(cancel, ok));
        ok.Click += (_, _) =>
        {
            string text = secret ? box.Text ?? "" : box.Text?.Trim() ?? "";
            if (validate(text) is { } message)
            {
                error.Text = message;
                error.IsVisible = true;
                return;
            }
            window.Close(text);
        };
        cancel.Click += (_, _) => window.Close(null);
        window.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        return window.ShowDialog<string?>(owner);
    }

    /// <param name="enterConfirms">False: Enter doesn't do it (only a click on it), for what must not happen by accident.</param>
    public static async Task<bool> Confirm(Window owner, string title, string message, string action, bool enterConfirms = true)
    {
        var ok = new Button { Content = action, IsDefault = enterConfirms };
        ok.Classes.Add("accent");
        var cancel = new Button { Content = L.T("Cancel"), IsCancel = true };
        var window = Create(owner, title, new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, Buttons(cancel, ok));
        ok.Click += (_, _) => window.Close(true);
        cancel.Click += (_, _) => window.Close(false);
        return await window.ShowDialog<bool?>(owner) == true;
    }

    /// <summary>One of some choices, a button each (one under the other); null when cancelled.</summary>
    public static Task<int?> Choose(Window owner, string title, string message, IReadOnlyList<string> choices)
    {
        var panel = new StackPanel { Spacing = 6, Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) } } };
        var cancel = new Button { Content = L.T("Cancel"), IsCancel = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        var window = Create(owner, title, panel, cancel);
        for (int i = 0; i < choices.Count; i++)
        {
            int choice = i;
            var button = new Button
            {
                Content = new TextBlock { Text = choices[i], TextWrapping = TextWrapping.Wrap },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                IsDefault = i == 0,
            };
            if (i == 0) button.Classes.Add("accent");
            button.Click += (_, _) => window.Close(choice);
            panel.Children.Add(button);
        }
        cancel.Click += (_, _) => window.Close(null);
        cancel.HorizontalAlignment = HorizontalAlignment.Right;
        return window.ShowDialog<int?>(owner);
    }

    internal static Window Create(Window owner, string title, Control body, Control footer, double width = 380)
    {
        var screen = owner.Screens.ScreenFromVisual(owner) ?? owner.Screens.Primary;
        var scroll = new ScrollViewer
        {
            Content = body,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        Grid.SetRow(footer, 1);
        return new Window
        {
            Title = title,
            Width = screen == null ? width : Math.Min(width, Math.Max(1, screen.WorkingArea.Width / screen.Scaling - 32)),
            MaxHeight = screen == null ? double.PositiveInfinity : Math.Max(1, screen.WorkingArea.Height / screen.Scaling - 64),
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Grid { Margin = new Thickness(18), RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 8, Children = { scroll, footer } },
        };
    }

    internal static WrapPanel Buttons(Button cancel, Button ok)
    {
        foreach (var b in new[] { cancel, ok })
        {
            b.MinWidth = 90;
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
        }
        return new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            ItemSpacing = 8,
            LineSpacing = 8,
            Children = { cancel, ok },
        };
    }
}
