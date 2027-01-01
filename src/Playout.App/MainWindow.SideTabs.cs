using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Playout.App;

public partial class MainWindow
{
    static readonly DataFormat<string> SideTabDragFormat = DataFormat.CreateInProcessFormat<string>("Aertonn.SideTab");

    void WireSideTabs()
    {
        var tabs = SideTabButtons.Children.OfType<ToggleButton>().ToDictionary(tab => (string)tab.Tag!);
        var order = (_settings.SideTabOrder ?? []).Where(id => id != null && tabs.ContainsKey(id)).Concat(tabs.Keys).Distinct().ToList();
        ApplyOrder(order);
        foreach (var (id, tab) in tabs) tab.Click += (_, _) => ShowSideTab(id);

        DragHelper.Attach<string>(SideTabStrip, () => [],
            items => DragHelper.Data(SideTabDragFormat, items[0], tabs[items[0]].Content?.ToString() ?? ""),
            DragDropEffects.Move, _ => !_locked, dragging: active =>
            {
                if (!active) SideTabDropMarker.IsVisible = false;
            }, dragItem: control => control.FindAncestorOfType<ToggleButton>(includeSelf: true)?.Tag as string);

        SideTabStrip.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            SideTabDropMarker.IsVisible = false;
            e.Handled = true;
            e.DragEffects = DragDropEffects.None;
            if (_locked || e.DataTransfer.TryGetValue(SideTabDragFormat) is not { } id || !tabs.ContainsKey(id)) return;
            var (_, x) = DropTab(id, e.GetPosition(SideTabButtons).X);
            Canvas.SetLeft(SideTabDropMarker, Math.Clamp(x - 1, 0, Math.Max(0, SideTabButtons.Bounds.Width - 2)));
            SideTabDropMarker.Height = SideTabButtons.Bounds.Height;
            SideTabDropMarker.IsVisible = true;
            e.DragEffects = DragDropEffects.Move;
        });
        SideTabStrip.AddHandler(DragDrop.DragLeaveEvent, (_, _) => SideTabDropMarker.IsVisible = false);
        SideTabStrip.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            SideTabDropMarker.IsVisible = false;
            if (_locked || e.DataTransfer.TryGetValue(SideTabDragFormat) is not { } id || !tabs.ContainsKey(id)) return;
            var (index, _) = DropTab(id, e.GetPosition(SideTabButtons).X);
            if (index != order.IndexOf(id))
            {
                order.Remove(id);
                order.Insert(index, id);
                ApplyOrder(order);
                _settings.SideTabOrder = order.ToList();
            }
            e.DragEffects = DragDropEffects.Move;
            e.Handled = true;
        });

        (int Index, double X) DropTab(string id, double pointerX)
        {
            var others = order.Where(key => key != id).ToList();
            ToggleButton? last = null;
            for (int i = 0; i < others.Count; i++)
            {
                var target = tabs[others[i]];
                if (!target.IsVisible) continue;
                if (pointerX < target.Bounds.Center.X) return (i, target.Bounds.Left);
                last = target;
            }
            return (last?.Tag is string key ? others.IndexOf(key) + 1 : others.Count, last?.Bounds.Right ?? 0);
        }

        void ApplyOrder(List<string> keys)
        {
            for (int i = 0; i < keys.Count; i++)
            {
                int previous = SideTabButtons.Children.IndexOf(tabs[keys[i]]);
                if (previous != i) SideTabButtons.Children.Move(previous, i);
            }
        }
    }
}
