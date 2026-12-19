using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Playout.App.Controls;

/// <summary>One editable color with a spectrum picker, a visible hex value, and a factory reset.</summary>
internal sealed class ColorEditor : StackPanel
{
    readonly ColorPicker _picker = new() { MinWidth = 45 };
    readonly TextBox _hex = new() { Width = 110 };
    readonly Func<string> _fallback;
    bool _updating;
    string? _shownText;

    internal string? Value { get; private set; }
    internal bool IsValid => PlaylistLook.Parse(_hex.Text) != null;
    internal event Action<string?>? Changed;

    internal ColorEditor(string label, Func<string> fallback, string? factory = null, bool showLabel = true)
    {
        _fallback = fallback;
        Spacing = 4;
        if (showLabel)
        {
            var title = new Label { Content = label, Target = _hex, Padding = new Avalonia.Thickness(0) };
            title.Classes.Add("label");
            Children.Add(title);
        }
        AutomationProperties.SetName(_picker, label);
        AutomationProperties.SetName(_hex, label);
        var reset = new Button { Content = L.T("Default") };
        ToolTip.SetTip(reset, L.T("Restore factory color"));
        reset.Click += (_, _) => Commit(factory != null && PlaylistLook.Parse(factory) != PlaylistLook.Parse(fallback()) ? factory : null);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _picker, _hex, reset } };
        if (factory != null)
        {
            var inherit = new Button { Content = L.T("Use shared color") };
            inherit.Click += (_, _) => Commit(null);
            line.Children.Add(inherit);
        }
        Children.Add(line);

        _picker.ColorChanged += (_, _) =>
        {
            if (!_updating) Commit(Hex(_picker.Color));
        };
        _hex.TextChanged += (_, _) =>
        {
            if (_updating || _shownText == _hex.Text || PlaylistLook.Parse(_hex.Text) is not { } parsed) return;
            _shownText = _hex.Text;
            Value = _hex.Text!.Trim();
            SetPicker(parsed);
            Changed?.Invoke(Value);
        };
        _hex.LostFocus += (_, _) =>
        {
            if (!IsValid) Show(Value);
        };
    }

    internal void Show(string? value)
    {
        Value = PlaylistLook.Parse(value) == null ? null : value;
        Color color = PlaylistLook.Parse(Value ?? _fallback()) ?? Colors.Transparent;
        _updating = true;
        _picker.Color = color;
        _hex.Text = _shownText = Hex(color);
        _updating = false;
    }

    internal void Commit(string? value)
    {
        Show(value);
        Changed?.Invoke(Value);
    }

    void SetPicker(Color color)
    {
        _updating = true;
        _picker.Color = color;
        _updating = false;
    }

    static string Hex(Color color) => color.A == 255
        ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
        : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
}
