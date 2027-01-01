using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SkiaSharp;

namespace ImageVector;

/// <summary>The layer list: selecting, renaming, and moving layers with the buttons or by dragging.</summary>
public partial class MainWindow
{
    private bool _syncingLayers;
    private ListBoxItem? _pressedLayer;  // the row under the mouse button, until released or dragged
    private Point _pressedAt;
    private bool _draggingLayers;

    // 16 × 16 arrows; the ones with a bar go all the way.
    private static readonly (string Tip, int To, string Data)[] LayerMoves =
    [
        ("Bring to front (Ctrl+Shift+PgUp)", 2, "M2,1H14V3H2z M8,4L14,10H10V15H6V10H2z"),
        ("Bring forward (Ctrl+PgUp)", 1, "M8,2L14,8H10V14H6V8H2z"),
        ("Send backward (Ctrl+PgDn)", -1, "M8,14L2,8H6V2H10V8H14z"),
        ("Send to back (Ctrl+Shift+PgDn)", -2, "M2,13H14V15H2z M8,12L2,6H6V1H10V6H14z"),
    ];

    private void BuildLayers()
    {
        foreach (var (tip, to, data) in LayerMoves)
        {
            var icon = new System.Windows.Shapes.Path { Data = System.Windows.Media.Geometry.Parse(data), Fill = Brushes.DimGray, Width = 16, Height = 16 };
            var b = new Button { Content = icon, ToolTip = tip, Padding = new Thickness(3), Margin = new Thickness(2, 0, 0, 0), Focusable = false };
            System.Windows.Automation.AutomationProperties.SetName(b, tip);
            b.Click += (_, _) => Command(() => _editor.Reorder(to));
            LayerButtons.Children.Add(b);
        }
        Layers.SelectionChanged += LayersSelected;
        Layers.PreviewMouseLeftButtonDown += LayerPressed;
        Layers.PreviewMouseMove += LayerMouseMove;
        Layers.PreviewMouseLeftButtonUp += LayerReleased;
        Layers.DragOver += LayerDragOver;
        Layers.DragLeave += (_, _) => DropLine.Visibility = Visibility.Collapsed;
        Layers.Drop += LayerDrop;
        BuildLayerMenu();
    }

    /// <summary>The right-click menu. Right-clicking a row that isn't selected selects it first; the list box does that.</summary>
    private void BuildLayerMenu()
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, Action action, string gesture = "")
        {
            var m = new MenuItem { Header = header, InputGestureText = gesture };
            m.Click += (_, _) => Command(action);
            menu.Items.Add(m);
            return m;
        }

        var join = Item("_Join into one shape", () => Combine(SKPathOp.Union));
        join.ToolTip = "Select two or more shapes or texts first (not images or lines). The new shape gets the colours of the lowest one.";
        ToolTipService.SetShowOnDisabled(join, true);
        menu.Items.Add(new Separator());
        var group = Item("_Group", () => _editor.Group(true), "Ctrl+G");
        var ungroup = Item("_Ungroup", () => _editor.Group(false), "Ctrl+Shift+G");
        menu.Items.Add(new Separator());
        // Later: the closing menu gives the focus back to the list, which would end the renaming at once.
        var rename = Item("_Rename", () => Dispatcher.BeginInvoke(RenameLayer, System.Windows.Threading.DispatcherPriority.Background), "F2");
        Item("_Duplicate", Duplicate, "Ctrl+D");
        Item("De_lete", _editor.Delete, "Del");

        Layers.ContextMenu = menu;
        Layers.ContextMenuOpening += (_, e) =>
        {
            var selected = _editor.Selected;
            if (selected.Count == 0) { e.Handled = true; return; }
            join.IsEnabled = selected.Count(Editor.CanCombine) > 1;
            group.IsEnabled = selected.Count > 1;
            ungroup.IsEnabled = selected.Any(s => s.GroupId != null);
            rename.IsEnabled = selected.Count == 1;
        };
    }

    // ---------- contents and selection ----------

    private void RefreshLayers()
    {
        _syncingLayers = true;
        var shapes = Enumerable.Reverse(_editor.Doc.Shapes).ToList();
        // Keep the rows when only their contents changed: a click on one can be what caused the change.
        bool rebuild = !shapes.Select(s => s.Id).SequenceEqual(Layers.Items.Cast<ListBoxItem>().Select(i => (string)i.Tag));
        if (rebuild)
        {
            Layers.Items.Clear();
            foreach (var s in shapes) Layers.Items.Add(new ListBoxItem { Tag = s.Id, IsSelected = _editor.IsSelected(s) });
        }
        for (int i = 0; i < shapes.Count; i++)
        {
            var item = (ListBoxItem)Layers.Items[i];
            item.Content = new TextBlock
            {
                Text = (shapes[i].GroupId != null ? "⧉ " : "") + shapes[i].DisplayName, TextTrimming = TextTrimming.CharacterEllipsis
            };
            System.Windows.Automation.AutomationProperties.SetName(item, shapes[i].DisplayName + (shapes[i].GroupId != null ? ", grouped" : ""));
        }
        _syncingLayers = false;
        if (rebuild && Layers.SelectedItem != null) Layers.ScrollIntoView(Layers.SelectedItem);
    }

    private void SyncLayerSelection()
    {
        _syncingLayers = true;
        var ids = _editor.Selected.Select(s => s.Id).ToHashSet();
        foreach (ListBoxItem item in Layers.Items) item.IsSelected = ids.Contains((string)item.Tag);
        _syncingLayers = false;
        if (Layers.SelectedItem != null) Layers.ScrollIntoView(Layers.SelectedItem);
    }

    private void LayersSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingLayers) return;
        var ids = Layers.SelectedItems.Cast<ListBoxItem>().Select(i => (string)i.Tag).ToHashSet();
        var shapes = _editor.Doc.Shapes.Where(s => ids.Contains(s.Id)).ToArray();
        // Picking a single row selects just that object, even inside a group.
        if (shapes.Length == 1) _editor.SelectOnly(shapes[0]); else _editor.Select(shapes);
    }

    // ---------- renaming ----------

    private void Rename(string id, string name)
    {
        _editor.Rename(id, name);
        var selected = _editor.Selected;
        if (_nameBox != null && selected.Count == 1) _nameBox.Text = selected[0].DisplayName;
    }

    /// <summary>Turns the selected layer's row into a text box.</summary>
    private void RenameLayer()
    {
        var selected = _editor.Selected;
        if (selected.Count != 1) return;
        var shape = selected[0];
        var item = Layers.Items.Cast<ListBoxItem>().First(i => (string)i.Tag == shape.Id);
        var label = item.Content;
        var box = new TextBox { Text = shape.DisplayName, MinWidth = 180, Margin = new Thickness(0) };
        System.Windows.Automation.AutomationProperties.SetName(box, "Layer name");
        bool done = false;
        void Finish(bool keep)
        {
            if (done) return;
            done = true;
            item.Content = label;
            if (keep) Rename(shape.Id, box.Text);
        }
        box.LostKeyboardFocus += (_, _) => Finish(true);
        box.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            Finish(e.Key == Key.Enter);
            item.Focus();
            e.Handled = true;
        };
        Layers.ScrollIntoView(item);
        item.Content = box;
        Layers.UpdateLayout();
        box.Focus();
        box.SelectAll();
    }

    // ---------- dragging ----------

    private static T? Ancestor<T>(object? source) where T : DependencyObject
    {
        var d = source as DependencyObject;
        while (d != null && d is not T) d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    // Plain clicks are handled here, as the list box would deselect the other rows before they could be dragged
    // together, and would select every row the mouse passes. Clicks with Ctrl or Shift are left to the list box.
    private void LayerPressed(object sender, MouseButtonEventArgs e)
    {
        _pressedLayer = null;
        if (Keyboard.Modifiers != ModifierKeys.None || Ancestor<TextBox>(e.OriginalSource) != null) return;
        if (Ancestor<ListBoxItem>(e.OriginalSource) is not { } item) return;
        e.Handled = true;
        item.Focus(); // first, so that a half-edited property is stored on the object it belongs to
        if (!item.IsSelected) Layers.SelectedItem = item;
        if (e.ClickCount == 2) { Layers.SelectedItem = item; RenameLayer(); return; }
        _pressedLayer = item;
        _pressedAt = e.GetPosition(Layers);
    }

    private void LayerReleased(object sender, MouseButtonEventArgs e)
    {
        // A click, not a drag, on one of several selected rows picks just that one.
        if (_pressedLayer != null && Layers.SelectedItems.Count > 1) { Layers.UnselectAll(); Layers.SelectedItem = _pressedLayer; }
        _pressedLayer = null;
    }

    private void LayerMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressedLayer == null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { _pressedLayer = null; return; }
        var moved = e.GetPosition(Layers) - _pressedAt;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _pressedLayer = null;
        _draggingLayers = true;
        try { DragDrop.DoDragDrop(Layers, new DataObject("ImageVector.Layers", ""), DragDropEffects.Move); }
        finally { _draggingLayers = false; DropLine.Visibility = Visibility.Collapsed; }
    }

    /// <summary>The gap between rows nearest the mouse: how many rows are above it, and its height in the list.</summary>
    private (int Above, double Y) Gap(DragEventArgs e)
    {
        var item = Ancestor<ListBoxItem>(e.OriginalSource);
        bool under = item == null || e.GetPosition(item).Y > item.ActualHeight / 2;
        item ??= (ListBoxItem)Layers.Items[^1]; // the empty space below the last row
        return (Layers.Items.IndexOf(item) + (under ? 1 : 0), item.TranslatePoint(new Point(0, under ? item.ActualHeight : 0), Layers).Y);
    }

    private void LayerDragOver(object sender, DragEventArgs e)
    {
        if (!_draggingLayers) return; // files are the window's business
        e.Effects = DragDropEffects.Move;
        e.Handled = true;

        double y = e.GetPosition(Layers).Y;
        if (y < 14) ScrollLayers(-1); else if (y > Layers.ActualHeight - 14) ScrollLayers(1);

        DropLine.Margin = new Thickness(2, Math.Clamp(Gap(e).Y - 1, 0, Math.Max(0, Layers.ActualHeight - 2)), 2, 0);
        DropLine.Visibility = Visibility.Visible;
    }

    private void ScrollLayers(int direction)
    {
        DependencyObject d = Layers;
        while (d is not ScrollViewer && VisualTreeHelper.GetChildrenCount(d) > 0) d = VisualTreeHelper.GetChild(d, 0);
        if (d is not ScrollViewer view) return;
        if (direction < 0) view.LineUp(); else view.LineDown();
    }

    private void LayerDrop(object sender, DragEventArgs e)
    {
        if (!_draggingLayers) return;
        e.Handled = true;
        int below = Layers.Items.Count - Gap(e).Above; // the list has the topmost object first
        _editor.MoveTo(below);
    }
}
