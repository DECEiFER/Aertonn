using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Playout.Engine;
using Playout.Library;

namespace Playout.App.Controls;

public partial class CategoryPicker : UserControl
{
    const double MinimumPopupWidth = 240;
    const double MenuPopupWidth = 420;
    (object Item, string Search)[] _options = [];
    object? _selected;
    string _filteredQuery = "";
    Action<object>? _menuPick;
    Control? _menuFocus;

    public CategoryPicker()
    {
        InitializeComponent();
        OptionsPopup.PlacementTarget = PickerButton;
        OptionsList.ItemTemplate = new FuncDataTemplate<object>((item, _) =>
        {
            string? label = item?.ToString();
            var text = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTip.SetTip(text, label);
            return text;
        });
        PickerButton.Click += (_, _) =>
        {
            if (PickerButton.IsChecked == true) Open();
            else OptionsPopup.IsOpen = false;
        };
        PickerButton.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Down) return;
            Open();
            e.Handled = true;
        };
        OptionsPopup.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (OptionsPopup.IsOpen) CategorySearch.Focus();
        }, DispatcherPriority.Loaded);
        OptionsPopup.Closed += (_, _) =>
        {
            PickerButton.IsChecked = false;
            _menuPick = null;
            _menuFocus = null;
        };
        CategorySearch.TextChanged += (_, _) => Filter();
        CategorySearch.AddHandler(KeyDownEvent, ChooseWithKeyboard, RoutingStrategies.Tunnel);
        OptionsList.AddHandler(KeyDownEvent, ChooseWithKeyboard, RoutingStrategies.Tunnel);
        OptionsList.Tapped += (_, e) =>
        {
            var row = e.Source as ListBoxItem ?? (e.Source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>();
            if (row?.DataContext is { } item) Choose(item);
        };
        LabelSelection();
    }

    public event Action? SelectionChanged;

    public object? SelectedItem
    {
        get => _selected;
        set
        {
            if (Equals(_selected, value)) return;
            _selected = value;
            LabelSelection();
            SelectionChanged?.Invoke();
        }
    }

    public IEnumerable<object> Items => _options.Select(o => o.Item);
    internal ListBox DropList => OptionsList;

    public void SetItems(IEnumerable<object> items, object? selected)
    {
        _options = items.Select(item => (item, LibraryDb.Normalize(item.ToString() ?? ""))).ToArray();
        SelectedItem = selected;
        if (OptionsPopup.IsOpen) Filter();
    }

    internal void Close() => OptionsPopup.IsOpen = false;

    internal void UseAsMenu() => PickerButton.IsVisible = false;

    internal void OpenMenu(Control anchor, Control returnFocus, Action<object> pick)
    {
        Close();
        _menuPick = pick;
        _menuFocus = returnFocus;
        OptionsPopup.PlacementTarget = anchor;
        Open(MenuPopupWidth);
    }

    void LabelSelection()
    {
        SelectedText.Text = SelectedItem?.ToString()?.Trim() ?? L.T("Category");
        ToolTip.SetTip(PickerButton, SelectedText.Text);
        AutomationProperties.SetName(PickerButton, L.T("Category") + " · " + SelectedText.Text);
    }

    void Open(double maxWidth = double.PositiveInfinity)
    {
        if (OptionsPopup.IsOpen) return;
        CategorySearch.PlaceholderText = L.T("Search categories");
        NoMatches.Text = L.T("No matching categories");
        CategorySearch.Text = "";
        double width = double.IsFinite(maxWidth) ? maxWidth : Math.Max(MinimumPopupWidth, PickerButton.Bounds.Width);
        if (!double.IsFinite(maxWidth))
        {
            var typeface = new Typeface(OptionsList.FontFamily, OptionsList.FontStyle, OptionsList.FontWeight);
            foreach (var (item, _) in _options)
            {
                var label = new FormattedText(item.ToString() ?? "", CultureInfo.CurrentUICulture,
                    FlowDirection, typeface, OptionsList.FontSize, Brushes.White);
                width = Math.Max(width, label.Width + 56);
            }
        }
        // Capture the width from the complete list before filtering or realizing rows.
        if (TopLevel.GetTopLevel(this)?.Screens?.ScreenFromVisual(this) is { } screen)
            width = Math.Min(width, Math.Max(1, screen.WorkingArea.Width / screen.Scaling - 24));
        OptionsPanel.Width = Math.Ceiling(width);
        Filter();
        PickerButton.IsChecked = true;
        OptionsPopup.IsOpen = true;
    }

    void Filter()
    {
        _filteredQuery = CategorySearch.Text ?? "";
        string[] words = LibraryDb.Normalize(_filteredQuery)
            .Split([' ', '›', '>'], StringSplitOptions.RemoveEmptyEntries);
        var matches = _options.Where(o => words.All(word => o.Search.Contains(word, StringComparison.Ordinal)))
            .Select(o => o.Item).ToArray();
        OptionsList.ItemsSource = matches;
        OptionsList.SelectedItem = matches.FirstOrDefault(item => Equals(item, SelectedItem));
        NoMatches.IsVisible = OptionsList.ItemCount == 0;
    }

    void ChooseWithKeyboard(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Down or Key.Up && _filteredQuery != (CategorySearch.Text ?? ""))
            Filter();
        if (e.Key == Key.Escape)
        {
            CloseAndFocus();
        }
        else if (e.Key == Key.Enter)
        {
            int count = OptionsList.ItemCount;
            if (count > 0 && (_menuPick == null || OptionsList.SelectedIndex >= 0 || !string.IsNullOrWhiteSpace(_filteredQuery)))
                Choose(OptionsList.Items[Math.Clamp(OptionsList.SelectedIndex, 0, count - 1)]!);
        }
        else if (e.Key is Key.Down or Key.Up && OptionsList.ItemCount > 0 && sender == CategorySearch)
        {
            int index = Math.Clamp(OptionsList.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, OptionsList.ItemCount - 1);
            OptionsList.SelectedIndex = index;
            OptionsList.ScrollIntoView(index);
        }
        else return;
        e.Handled = true;
    }

    void Choose(object item)
    {
        var pick = _menuPick;
        SelectedItem = item;
        CloseAndFocus();
        pick?.Invoke(item);
    }

    void CloseAndFocus()
    {
        var focus = _menuFocus ?? PickerButton;
        Close();
        focus.Focus();
    }
}
