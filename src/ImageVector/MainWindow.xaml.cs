using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageVector.Core;
using Microsoft.Win32;
using SkiaSharp;

namespace ImageVector;

/// <summary>The main window: menu, tools, property panel, files, clipboard and shortcuts.</summary>
public partial class MainWindow : Window // the layer list is in MainWindow.Layers.cs
{
    private const string ClipboardFormat = "ImageVector.Shapes";
    private readonly Editor _editor = new();
    private readonly Dictionary<Tool, ToggleButton> _tools = new();
    private string? _path;
    private EmojiWindow? _emoji;
    private IconPreviewWindow? _preview;
    private TextBox? _textBox, _nameBox;
    private Control[] _undoControls = [], _redoControls = []; // their buttons and menu items
    // Style given to new shapes; follows the last colours you picked.
    private readonly Shape _style = new();

    public MainWindow()
    {
        InitializeComponent();
        Canvas.Editor = _editor;
        Canvas.NewShape = () => { var s = _style.Clone(); s.Id = Guid.NewGuid().ToString("N"); return s; };
        Canvas.ToolChanged = () => { foreach (var (t, b) in _tools) b.IsChecked = t == Canvas.Tool; UpdateStatus(); };
        Canvas.ViewChanged = UpdateStatus;
        Canvas.Edited = BuildProperties; // refresh position and size after dragging
        Canvas.TextCreated = _ => Dispatcher.BeginInvoke(() => { _textBox?.Focus(); _textBox?.SelectAll(); });
        _editor.Changed += () => { Canvas.InvalidateVisual(); RefreshLayers(); UpdateTitle(); UpdateStatus(); UpdateHistory(); };
        _editor.SelectionChanged += () => { Canvas.SelectionMoved(); BuildProperties(); SyncLayerSelection(); Canvas.InvalidateVisual(); UpdateStatus(); };
        BuildMenu();
        BuildTools();
        BuildLayers();
        Drop += OnDrop;
        PreviewKeyDown += OnKey;
        StateChanged += OnWindowStateChanged;
        SourceInitialized += (_, _) => OnWindowStateChanged(this, EventArgs.Empty);
        Loaded += async (_, _) => await ShowUpdateNotice();
        TitleIcon.Source = AboutWindow.LargestIcon();
        _editor.Load(new Document());
    }

    // ---------- menu, toolbar, tools ----------

    private void BuildMenu()
    {
        MenuItem Menu(string header, params object[] items)
        {
            var m = new MenuItem { Header = header };
            foreach (var i in items) m.Items.Add(i);
            return m;
        }
        MenuItem Item(string header, Action action, string gesture = "")
        {
            var m = new MenuItem { Header = header, InputGestureText = gesture };
            m.Click += (_, _) => Command(action);
            return m;
        }
        Separator Line() => new();

        var grid = new MenuItem { Header = "Show _grid", IsCheckable = true };
        grid.Click += (_, _) => { Canvas.ShowGrid = grid.IsChecked; Canvas.InvalidateVisual(); };
        var snap = new MenuItem { Header = "_Snap to objects and grid", IsCheckable = true, IsChecked = true };
        snap.Click += (_, _) => Canvas.Snap = snap.IsChecked;

        MenuItem undo = Item("_Undo", _editor.Undo, "Ctrl+Z"), redo = Item("_Redo", _editor.Redo, "Ctrl+Y");

        MainMenu.Items.Add(Menu("_File",
            Item("_New…", New, "Ctrl+N"), Item("_Open…", Open, "Ctrl+O"), Item("_Import image / SVG / icon…", Import, "Ctrl+I"), Line(),
            Item("_Save SVG", () => Save(false), "Ctrl+S"), Item("Save SVG _as…", () => Save(true), "Ctrl+Shift+S"), Line(),
            Item("Export _PNG…", ExportPng, "Ctrl+E"), Item("Export _icon (.ico)…", ExportIco), Item("Export PNG _set (app icons)…", ExportSet), Line(),
            Item("E_xit", Close)));
        MainMenu.Items.Add(Menu("_Edit",
            undo, redo, Line(),
            Item("Cu_t", () => { Copy(); _editor.Delete(); }, "Ctrl+X"), Item("_Copy", Copy, "Ctrl+C"), Item("_Paste", Paste, "Ctrl+V"),
            Item("_Duplicate", Duplicate, "Ctrl+D"), Item("De_lete", _editor.Delete, "Del"), Item("Select _all", SelectAll, "Ctrl+A"), Line(),
            Item("Copy canvas as PNG", CopyPng)));
        MainMenu.Items.Add(Menu("_Arrange",
            Item("Bring to front", () => _editor.Reorder(2), "Ctrl+Shift+PgUp"), Item("Bring forward", () => _editor.Reorder(1), "Ctrl+PgUp"),
            Item("Send backward", () => _editor.Reorder(-1), "Ctrl+PgDn"), Item("Send to back", () => _editor.Reorder(-2), "Ctrl+Shift+PgDn"), Line(),
            Item("Rename…", RenameLayer, "F2"), Line(),
            Item("Group", () => _editor.Group(true), "Ctrl+G"), Item("Ungroup", () => _editor.Group(false), "Ctrl+Shift+G"), Line(),
            Item("Flip horizontal", () => Change(s => s.FlipX = !s.FlipX)), Item("Flip vertical", () => Change(s => s.FlipY = !s.FlipY))));
        MainMenu.Items.Add(Menu("_Combine",
            Item("_Join into one shape (union)", () => Combine(SKPathOp.Union)), Item("Subtract upper from lowest", () => Combine(SKPathOp.Difference)),
            Item("Intersect", () => Combine(SKPathOp.Intersect)), Item("Exclude overlap", () => Combine(SKPathOp.Xor))));
        MainMenu.Items.Add(Menu("_View",
            Item("Zoom in", () => Canvas.ZoomBy(1.25f), "Ctrl++"), Item("Zoom out", () => Canvas.ZoomBy(.8f), "Ctrl+-"),
            Item("Fit to window", Canvas.Fit, "Ctrl+0"), Line(), Item("_Icon preview", ShowPreview), Line(), grid, snap));
        MainMenu.Items.Add(Menu("_Help", Item("_About Image Vector", ShowAbout, "F1")));

        // The tools on the title bar: white icons, a word where an icon alone would be unclear.
        Button Bar_(object icon, string? text, string tip, Action action)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(icon as UIElement ?? new TextBlock { Text = (string)icon, Style = (Style)FindResource("ToolIcon") });
            if (text != null) content.Children.Add(new TextBlock { Text = text, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Content = content, ToolTip = tip, Style = (Style)FindResource("TitleButton") };
            System.Windows.Automation.AutomationProperties.SetName(b, tip);
            b.Click += (_, _) => Command(action);
            Bar.Children.Add(b);
            return b;
        }
        void Separator_() => Bar.Children.Add(new System.Windows.Shapes.Rectangle { Style = (Style)FindResource("TitleSeparator") });

        Bar_("\uE8A5", null, "New (Ctrl+N)", New);
        Bar_("\uE8E5", null, "Open (Ctrl+O)", Open);
        Bar_("\uE74E", null, "Save SVG (Ctrl+S)", () => Save(false));
        Bar_("\uE91B", "PNG", "Export PNG (Ctrl+E)", ExportPng);
        Bar_("\uECAA", "ICO", "Export icon (.ico)", ExportIco);
        Bar_("\uE890", "Preview", "Preview the icon at its real sizes", ShowPreview);
        Separator_();
        _undoControls = [undo, Bar_("\uE7A7", null, "Undo (Ctrl+Z)", _editor.Undo)];
        _redoControls = [redo, Bar_("\uE7A6", null, "Redo (Ctrl+Y)", _editor.Redo)];
        foreach (var c in _undoControls.Concat(_redoControls)) ToolTipService.SetShowOnDisabled(c, true);
        Separator_();
        foreach (var (how, icon) in AlignIcons)
            Bar_(AlignIcon(icon), null, "Align " + how.ToLowerInvariant() + " (one object: to the canvas)", () => _editor.Align(how));
        Separator_();
        Bar_("\uE9A6", null, "Fit to window (Ctrl+0)", Canvas.Fit);
    }

    private void UpdateHistory()
    {
        foreach (var c in _undoControls) c.IsEnabled = _editor.CanUndo;
        foreach (var c in _redoControls) c.IsEnabled = _editor.CanRedo;
    }

    // 16 × 16 outlines: the line objects are aligned to, and two bars of different lengths.
    private static readonly (string How, string Data)[] AlignIcons =
    [
        ("Left", "M1,1h1.5v14H1z M4,3h10v3.5H4z M4,9.5h6V13H4z"),
        ("Centre", "M7.25,1h1.5v14h-1.5z M2,3h12v3.5H2z M4,9.5h8V13H4z"),
        ("Right", "M13.5,1H15v14h-1.5z M2,3h10v3.5H2z M6,9.5h6V13H6z"),
        ("Top", "M1,1h14v1.5H1z M3,4h3.5v10H3z M9.5,4H13v6H9.5z"),
        ("Middle", "M1,7.25h14v1.5H1z M3,2h3.5v12H3z M9.5,4H13v8H9.5z"),
        ("Bottom", "M1,13.5h14V15H1z M3,2h3.5v10H3z M9.5,6H13v6H9.5z"),
    ];

    private static System.Windows.Shapes.Path AlignIcon(string data) => new()
    {
        Data = System.Windows.Media.Geometry.Parse(data), Fill = Brushes.White, Width = 16, Height = 16, Stretch = Stretch.None,
    };

    // ---------- title bar ----------

    private void ShowAbout() => new AboutWindow { Owner = this }.ShowDialog();

    private void About_Click(object sender, RoutedEventArgs e) => ShowAbout();

    // ---------- update notice ----------

    /// <summary>Waits for the check that began at startup, and says so if it downloaded a newer version.</summary>
    private async Task ShowUpdateNotice()
    {
        try
        {
            if (await Updater.DownloadLatestAsync() is not { } update) return;
            SetUpdateText($"Version {update.Version} is ready. It installs when you close the app.");
        }
        catch (Exception)
        {
            // Offline, or GitHub can't be reached: nothing to tell, the next start tries again
        }
    }

    private void SetUpdateText(string text)
    {
        UpdateText.Text = text;
        UpdateNotice.Visibility = Visibility.Visible;
        // Has a screen reader read it out
        System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(UpdateText)
            .RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    private void UpdateNow_Click(object sender, RoutedEventArgs e)
    {
        // Installing would close the other copies, so the last one to close does it
        if (Updater.IsAnotherCopyRunning())
            SetUpdateText("Image Vector is open more than once. The new version installs when you close all of them.");
        else
            Command(() => Updater.CloseAndInstall(this)); // asks about unsaved changes first
    }

    private void UpdateLater_Click(object sender, RoutedEventArgs e) => UpdateNotice.Visibility = Visibility.Collapsed;

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>A maximized window reaches past the screen by its resize border; pull the content back inside.</summary>
    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        bool maximized = WindowState == WindowState.Maximized;
        var border = SystemParameters.WindowResizeBorderThickness;
        WindowRoot.Margin = maximized
            ? new Thickness(border.Left + 4, border.Top + 4, border.Right + 4, border.Bottom + 4)
            : new Thickness(0);
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        string name = maximized ? "Restore" : "Maximize";
        MaximizeButton.ToolTip = name;
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, name);
    }

    private void BuildTools()
    {
        foreach (var (tool, label, tip) in new[]
        {
            (Tool.Select, "➤ Select", "V"), (Tool.Rectangle, "▭ Rectangle", "R"), (Tool.Rounded, "▢ Rounded", "U"),
            (Tool.Ellipse, "◯ Ellipse", "E"), (Tool.Line, "╱ Line", "L"), (Tool.Triangle, "△ Triangle", ""),
            (Tool.Polygon, "⬡ Polygon", ""), (Tool.Star, "☆ Star", "S"), (Tool.Heart, "♡ Heart", ""),
            (Tool.Arrow, "⇨ Arrow", "A: drag from the tail to the tip"), (Tool.Text, "T Text", "T"), (Tool.Pen, "✒ Pen", "P: click for corners, drag for curves, Enter to finish")
        })
        {
            var b = ToolButton(new ToggleButton { ToolTip = tip.Length > 0 ? tip : null, IsChecked = tool == Tool.Select }, label);
            b.Click += (_, _) => { Canvas.Tool = tool; Canvas.Focus(); };
            _tools[tool] = b;
        }
        var line = new Border { Height = 1, Margin = new Thickness(8, 6, 8, 5) };
        line.SetResourceReference(Border.BackgroundProperty, "ButtonEdge");
        ToolPanel.Children.Add(line);
        var emoji = ToolButton(new Button(), "😀 Emoji");
        emoji.Click += (_, _) => ShowEmoji();
        var image = ToolButton(new Button(), "🖼 Image");
        image.Click += (_, _) => Run(Import);
    }

    /// <summary>Adds a button to the tool panel. The label is a symbol and a word; the symbols share a column, so the words line up.</summary>
    private T ToolButton<T>(T button, string label) where T : ButtonBase
    {
        var parts = label.Split(' ', 2);
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new TextBlock { Text = parts[0], Width = 17, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
        content.Children.Add(new TextBlock { Text = parts[1] });
        button.Content = content;
        button.SetResourceReference(StyleProperty, "ToolButton");
        System.Windows.Automation.AutomationProperties.SetName(button, parts[1]);
        ToolPanel.Children.Add(button);
        return button;
    }

    private void ShowEmoji()
    {
        if (_emoji != null) { _emoji.Activate(); return; }
        _emoji = new EmojiWindow { Owner = this };
        _emoji.Picked += text => Run(() => InsertEmoji(text));
        _emoji.Closed += (_, _) => _emoji = null;
        _emoji.Show();
    }

    private void ShowPreview()
    {
        if (_preview != null) { _preview.Activate(); return; }
        _preview = new IconPreviewWindow(_editor) { Owner = this };
        _preview.Closed += (_, _) => _preview = null;
        _preview.Show();
    }

    private void InsertEmoji(string text)
    {
        var s = Canvas.NewShape();
        s.Kind = ShapeKind.Text; s.Text = text; s.Stroke = null; s.Fill = "#111827"; s.Fill2 = null;
        var layout = TextLayout.Layout(s);
        float k = Math.Min(_editor.Doc.Width, _editor.Doc.Height) * .5f / Math.Max(layout.Width, layout.Height);
        s.Width = layout.Width * k; s.Height = layout.Height * k;
        s.X = (_editor.Doc.Width - s.Width) / 2; s.Y = (_editor.Doc.Height - s.Height) / 2;
        _editor.Add(s);
        Canvas.Tool = Tool.Select;
    }

    // ---------- properties ----------

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception e) { MessageBox.Show(this, e.Message, "Image Vector", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    // Menu, toolbar and keyboard commands: move focus off any half-edited field, run, then refresh the panel.
    private void Command(Action action)
    {
        if (Keyboard.FocusedElement is TextBoxBase) Canvas.Focus();
        Run(action);
        BuildProperties();
    }

    private void Change(Action<Shape> change)
    {
        var sel = _editor.Selected;
        if (sel.Count > 0) _editor.Apply(() => sel.ForEach(change));
    }

    private void Header(string text) => Props.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 2) });

    private DockPanel Row(string label, FrameworkElement field)
    {
        if (field is ColorPicker picker) picker.Label = label; // also tells its colour
        else System.Windows.Automation.AutomationProperties.SetName(field, label);
        var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
        var text = new TextBlock { Text = label, Width = 80, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(text, Dock.Left);
        row.Children.Add(text);
        row.Children.Add(field);
        Props.Children.Add(row);
        return row;
    }

    private static ColorPicker Picker(DockPanel row) => row.Children.OfType<ColorPicker>().Single();

    private DockPanel Color(string label, string? value, Action<string?> set)
    {
        var picker = new ColorPicker { Value = value };
        // One undo step per time the drop-down is used, not one per slider tick.
        bool first = true;
        picker.Click += (_, _) => first = true;
        picker.Picked += v =>
        {
            if (first) { _editor.Checkpoint(); first = false; }
            set(v);
            _editor.NotifyChanged();
        };
        return Row(label, picker);
    }

    private DockPanel Number(string label, float value, Action<float> set, float min = -100000, float max = 100000)
    {
        var box = new TextBox { Text = Math.Round(value, 2).ToString(CultureInfo.CurrentCulture) };
        var original = box.Text;
        void Commit()
        {
            if (box.Text == original) return;
            if (!float.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) || !float.IsFinite(v)) { box.Text = original; return; }
            original = box.Text;
            _editor.Apply(() => set(Math.Clamp(v, min, max)));
        }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); Canvas.Focus(); e.Handled = true; } };
        return Row(label, box);
    }

    private void Check(string label, bool value, Action<bool> set)
    {
        var box = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(80, 3, 0, 3) };
        // Not Click: screen readers toggle the box without clicking it.
        box.Checked += (_, _) => _editor.Apply(() => set(true));
        box.Unchecked += (_, _) => _editor.Apply(() => set(false));
        Props.Children.Add(box);
    }

    private static Visibility When(bool useful) => useful ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Adds a gradient's Direction list and the angle field that "Custom angle" shows.
    /// Returns what shows or hides them, which must be called once.
    /// </summary>
    private Action<bool> Direction(Func<(float Angle, bool Radial)> get, Action<float, bool> set)
    {
        var list = new ComboBox { ItemsSource = GradientDirection.All, SelectedItem = GradientDirection.Of(get().Angle, get().Radial) };
        var direction = Row("Direction", list);
        DockPanel Angle() => Number("Angle°", get().Angle, v => set(v, false), -360, 360);
        var angle = Angle();
        bool graded = false;
        void Show(bool useful)
        {
            graded = useful;
            direction.Visibility = When(graded);
            angle.Visibility = When(graded && Equals(list.SelectedItem, GradientDirection.Custom));
        }
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not GradientDirection chosen) return;
            // Custom changes nothing by itself, except that a circle becomes straight.
            if (chosen != GradientDirection.Custom || get().Radial) _editor.Apply(() => set(chosen.Angle ?? get().Angle, chosen.Radial));
            // The angle may have changed: a new field, in the same place, shows it.
            int at = Props.Children.IndexOf(angle);
            Props.Children.RemoveAt(at);
            angle = Angle();
            Props.Children.Remove(angle);
            Props.Children.Insert(at, angle);
            Show(graded);
        };
        return Show;
    }

    private void BuildProperties()
    {
        Props.Children.Clear();
        _textBox = _nameBox = null;
        var sel = _editor.Selected;
        var doc = _editor.Doc;
        if (sel.Count == 0)
        {
            Header("Canvas");
            var size = new Button { Content = $"{doc.Width:0} × {doc.Height:0} px  (change…)" };
            size.Click += (_, _) => Run(ResizeCanvas);
            Row("Size", size);
            System.Windows.Automation.AutomationProperties.SetName(size, $"Canvas size, {doc.Width:0} by {doc.Height:0} pixels, change");
            // Both colours always show, so that the gradient is easy to find; a gradient needs both, so each keeps the other in step.
            ColorPicker? first = null, second = null;
            Action<bool>? showDirection = null;
            void ShowUseful()
            {
                var d = _editor.Doc;
                first!.Value = d.Background;
                second!.Value = d.Background == null ? null : d.Background2;
                showDirection!(d.Background != null && d.Background2 != null);
            }
            first = Picker(Color("Background", doc.Background, v =>
            {
                _editor.Doc.Background = v;
                if (v == null) _editor.Doc.Background2 = null;
                ShowUseful();
            }));
            second = Picker(Color("Gradient to", doc.Background2, v =>
            {
                if (v != null) _editor.Doc.Background ??= "#FFFFFF";
                _editor.Doc.Background2 = v;
                ShowUseful();
            }));
            showDirection = Direction(() => (_editor.Doc.BackgroundAngle, _editor.Doc.BackgroundRadial),
                (angle, radial) => (_editor.Doc.BackgroundAngle, _editor.Doc.BackgroundRadial) = (angle, radial));
            ShowUseful();
            Header("New shapes");
            var fill = new ColorPicker { Value = _style.Fill }; fill.Picked += v => _style.Fill = v; Row("Fill", fill);
            var stroke = new ColorPicker { Value = _style.Stroke }; stroke.Picked += v => _style.Stroke = v; Row("Outline", stroke);
            var hint = new TextBlock
            {
                Margin = new Thickness(0, 16, 0, 0), TextWrapping = TextWrapping.Wrap,
                Text = "Pick a tool and drag on the canvas. Scroll to zoom, middle-drag or Space-drag to pan. Drop images, SVGs or .ico files onto the window."
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            Props.Children.Add(hint);
            return;
        }

        var s = sel[0];
        void All(Action<Shape> change) { foreach (var x in _editor.Selected) change(x); }
        Header(sel.Count > 1 ? $"{sel.Count} objects" : s.KindName);
        if (sel.Count == 1)
        {
            var name = _nameBox = new TextBox { Text = s.DisplayName };
            name.LostKeyboardFocus += (_, _) => Rename(s.Id, name.Text);
            name.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Canvas.Focus(); e.Handled = true; } };
            Row("Name", name);
        }

        if (sel.Count == 1 && s.Kind == ShapeKind.Text)
        {
            var text = new TextBox { Text = s.Text, AcceptsReturn = true, MinHeight = 48, MaxHeight = 120, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            bool first = true;
            text.GotKeyboardFocus += (_, _) => first = true;
            text.TextChanged += (_, _) =>
            {
                var current = _editor.Selected.FirstOrDefault();
                if (current == null) return;
                if (first) { _editor.Checkpoint(); first = false; }
                Relayout(current, t => t.Text = text.Text);
                if (_nameBox != null) _nameBox.Text = current.DisplayName; // unnamed text is listed by its text
                _editor.NotifyChanged();
            };
            System.Windows.Automation.AutomationProperties.SetName(text, "Text");
            _textBox = text;
            Props.Children.Add(text);

            var fonts = new ComboBox { ItemsSource = Fonts.SystemFontFamilies.Select(f => f.Source).Order().ToList(), SelectedItem = s.FontFamily, IsEditable = false };
            fonts.SelectionChanged += (_, _) => { if (fonts.SelectedItem is string f) _editor.Apply(() => All(x => Relayout(x, t => t.FontFamily = f))); };
            Row("Font", fonts);
            Number("Size", s.Height / TextLayout.Layout(s).Height * TextLayout.ReferenceSize, v =>
            {
                var x = _editor.Selected[0];
                var layout = TextLayout.Layout(x);
                x.Height = layout.Height * v / TextLayout.ReferenceSize;
                x.Width = layout.Width * v / TextLayout.ReferenceSize;
            }, 1, 10000);
            Number("Spacing %", s.LetterSpacing, v => Relayout(_editor.Selected[0], t => t.LetterSpacing = v), -20, 200);
            Check("Bold", s.Bold, v => All(x => Relayout(x, t => t.Bold = v)));
            Check("Italic", s.Italic, v => All(x => Relayout(x, t => t.Italic = v)));
            Check("Single-colour emoji", s.SingleColor, v => All(x => x.SingleColor = v));
        }

        if (sel.Any(x => x.Kind is not (ShapeKind.Image or ShapeKind.Svg)))
        {
            Header("Colour");
            FrameworkElement? gradient = null, thickness = null;
            Action<bool>? showDirection = null;
            // Settings that would do nothing are hidden. Hidden, not left out: picking a colour can need them while its drop-down is open.
            void ShowUseful()
            {
                var drawn = _editor.Selected.Where(x => x.Kind is not (ShapeKind.Image or ShapeKind.Svg)).ToList();
                var filled = drawn.Where(x => x.Kind != ShapeKind.Line && x.Fill != null).ToList();
                gradient!.Visibility = When(filled.Count > 0);
                showDirection!(filled.Any(x => x.Fill2 != null));
                thickness!.Visibility = When(drawn.Any(x => x.Stroke != null));
            }
            void Set(Action<Shape> change) { All(change); ShowUseful(); }
            if (sel.Any(x => x.Kind is not (ShapeKind.Image or ShapeKind.Svg or ShapeKind.Line))) // a line has no inside
                Color("Fill", s.Fill, v => Set(x => { x.Fill = v; _style.Fill = v ?? _style.Fill; }));
            gradient = Color("Gradient to", s.Fill2, v => Set(x => x.Fill2 = v));
            showDirection = Direction(() => (s.GradientAngle, s.GradientRadial), (angle, radial) => All(x => (x.GradientAngle, x.GradientRadial) = (angle, radial)));
            Color("Outline", s.Stroke, v => Set(x => x.Stroke = v));
            thickness = Number("Thickness", s.StrokeWidth, v => All(x => x.StrokeWidth = v), 0, 1000);
            ShowUseful();
        }
        Number("Opacity %", s.Opacity * 100, v => All(x => x.Opacity = v / 100), 0, 100);

        if (sel.Count == 1)
        {
            if (s.Kind == ShapeKind.Rectangle) Number("Corner", s.CornerRadius, v => _editor.Selected[0].CornerRadius = v, 0, 10000);
            if (s.Kind is ShapeKind.Polygon or ShapeKind.Star) Number(s.Kind == ShapeKind.Star ? "Points" : "Sides", s.Sides, v => _editor.Selected[0].Sides = (int)v, 3, 60);
            if (s.Kind == ShapeKind.Star) Number("Depth %", (1 - s.InnerRatio) * 100, v => _editor.Selected[0].InnerRatio = 1 - v / 100, 0, 95);
            if (s.Kind == ShapeKind.Arrow)
            {
                Number("Head %", s.ArrowHead * 100, v => _editor.Selected[0].ArrowHead = v / 100, 0, 1000);
                Number("Shaft %", s.ArrowShaft * 100, v => _editor.Selected[0].ArrowShaft = v / 100, 1, 100);
            }
            if (Geometry.HasNodes(s))
            {
                var points = new Button { Content = "Edit points", ToolTip = "N, or double-click the line: move its points and bend it" };
                points.Click += (_, _) => { Canvas.ToggleNodes(); Canvas.Focus(); };
                Row("Curve", points);
            }
            Header("Position");
            Number("X", s.X, v => _editor.Selected[0].X = v);
            Number("Y", s.Y, v => _editor.Selected[0].Y = v);
            Number("Width", s.Width, v => _editor.Selected[0].Width = v, 0, 20000);
            Number("Height", s.Height, v => _editor.Selected[0].Height = v, 0, 20000);
            Number("Rotation°", s.Rotation, v => _editor.Selected[0].Rotation = v, -360, 360);
        }
    }

    // Changes text or font while keeping the letters the same size and the left edge in place.
    private static void Relayout(Shape s, Action<Shape> change)
    {
        if (s.Kind != ShapeKind.Text) return;
        var before = TextLayout.Layout(s);
        float kx = s.Width / before.Width, ky = s.Height / before.Height;
        change(s);
        var after = TextLayout.Layout(s);
        s.Width = after.Width * kx; s.Height = after.Height * ky;
    }

    // ---------- status, title ----------

    private void UpdateStatus()
    {
        var d = _editor.Doc;
        var sel = _editor.Selected;
        Status.Text = $"Canvas {d.Width:0} × {d.Height:0}   |   Zoom {Canvas.Zoom * 100:0}%   |   {sel.Count} selected" +
                      (Canvas.Tool == Tool.Pen ? "   |   Click = corner, drag = curve, click first point to close, Enter to finish, Esc to cancel" : "") +
                      (Canvas.EditingNodes ? "   |   Drag points, handles or the line itself. Double-click the line to add a point, a point to round it; Del removes it, Esc when done" : "");
    }

    private void UpdateTitle() => Title = $"{(_path == null ? "Untitled" : Path.GetFileName(_path))}{(_editor.Dirty ? " *" : "")} – Image Vector";

    // ---------- files ----------

    private bool ConfirmDiscard()
    {
        if (!_editor.Dirty) return true;
        var answer = MessageBox.Show(this, "Save changes first?", "Image Vector", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer == MessageBoxResult.No || (answer == MessageBoxResult.Yes && Save(false));
    }

    private void New()
    {
        if (!ConfirmDiscard()) return;
        var size = Dialogs.AskSize(this, "New drawing", 512, 512, "White background", false);
        if (size is not { } v) return;
        _path = null;
        _editor.Load(new Document { Width = v.W, Height = v.H, Background = v.Option ? "#FFFFFF" : null });
        Canvas.Fit(); UpdateTitle();
    }

    private void ResizeCanvas()
    {
        var size = Dialogs.AskSize(this, "Canvas size", _editor.Doc.Width, _editor.Doc.Height, "Scale the artwork too", true);
        if (size is not { } v) return;
        _editor.SetCanvas(v.W, v.H, v.Option);
        BuildProperties(); Canvas.Fit();
    }

    private void Open()
    {
        if (!ConfirmDiscard()) return;
        var dialog = new OpenFileDialog { Filter = "SVG, images and icons|*.svg;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.ico|All files|*.*" };
        if (dialog.ShowDialog(this) == true) OpenFile(dialog.FileName);
    }

    public void OpenFile(string path) => Run(() =>
    {
        bool flattened = false, links = false;
        if (Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            var doc = SvgFile.Read(File.ReadAllText(path));
            _path = doc.GradientsFlattened ? null : path; // saving must not replace the original's gradients
            _editor.Load(doc, saved: !doc.GradientsFlattened);
            flattened = doc.GradientsFlattened;
            links = doc.LinksBlocked;
        }
        else
        {
            var image = Raster.ImportImage(File.ReadAllBytes(path));
            _path = null; // never overwrite the source picture
            _editor.Load(new Document { Width = image.Width, Height = image.Height, Shapes = { image } }, saved: false);
        }
        Canvas.Fit(); UpdateTitle();
        if (flattened)
            TellFlattened(new[] { Path.GetFileName(path) }, "\n\nIt opened as a new drawing, so saving will not overwrite the original file.");
        if (links) TellLinks(new[] { Path.GetFileName(path) });
    });

    private void TellLinks(IReadOnlyCollection<string> files) =>
        MessageBox.Show(this, "These files link to pictures on the internet or in other files. Image Vector doesn't fetch those, so they are missing from the drawing:\n\n" +
            string.Join("\n", files), "Image Vector", MessageBoxButton.OK, MessageBoxImage.Information);

    private void TellFlattened(IReadOnlyCollection<string> files, string more = "") =>
        MessageBox.Show(this, "Gradients were replaced by a single colour, so that the shapes stay editable, in:\n\n" +
            string.Join("\n", files) + more, "Image Vector", MessageBoxButton.OK, MessageBoxImage.Information);

    private bool Save(bool saveAs)
    {
        var path = _path;
        if (saveAs || path == null)
        {
            var dialog = new SaveFileDialog { Filter = "SVG|*.svg", DefaultExt = ".svg", FileName = path == null ? "logo.svg" : Path.GetFileName(path) };
            if (dialog.ShowDialog(this) != true) return false;
            path = dialog.FileName;
        }
        try
        {
            WriteSafely(path, System.Text.Encoding.UTF8.GetBytes(SvgFile.Write(_editor.Doc)));
        }
        catch (Exception e)
        {
            MessageBox.Show(this, "Could not save: " + e.Message, "Image Vector", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        _path = path;
        _editor.MarkSaved();
        UpdateTitle();
        return true;
    }

    // A failed save must not destroy the previous version.
    private static void WriteSafely(string path, byte[] bytes)
    {
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }

    private string BaseName => _path == null ? "logo" : Path.GetFileNameWithoutExtension(_path);

    private void ExportPng()
    {
        var d = _editor.Doc;
        var size = Dialogs.AskSize(this, "Export PNG", d.Width, d.Height, "Include background", d.Background != null);
        if (size is not { } v) return;
        var dialog = new SaveFileDialog { Filter = "PNG|*.png", DefaultExt = ".png", FileName = BaseName + ".png" };
        if (dialog.ShowDialog(this) == true) WriteSafely(dialog.FileName, Raster.Png(d, v.W, v.H, v.Option));
    }

    private void ExportIco()
    {
        var sizes = Dialogs.AskIconSizes(this);
        if (sizes == null) return;
        var dialog = new SaveFileDialog { Filter = "Icon|*.ico", DefaultExt = ".ico", FileName = BaseName + ".ico" };
        if (dialog.ShowDialog(this) == true) WriteSafely(dialog.FileName, Raster.Ico(_editor.Doc, sizes));
    }

    private void ExportSet()
    {
        var dialog = new OpenFolderDialog { Title = "Folder for the PNG set" };
        if (dialog.ShowDialog(this) != true) return;
        var files = new[] { 16, 32, 48, 64, 128, 256, 512, 1024 }.Select(n => (Size: n, Path: Path.Combine(dialog.FolderName, $"{BaseName}-{n}.png"))).ToList();
        if (files.Any(f => File.Exists(f.Path)) &&
            MessageBox.Show(this, "Some of these files already exist. Replace them?", "Image Vector", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        foreach (var f in files) WriteSafely(f.Path, Raster.Png(_editor.Doc, f.Size, f.Size));
        Status.Text = $"Wrote {files.Count} PNG files to {dialog.FolderName}";
    }

    private void Import()
    {
        var dialog = new OpenFileDialog { Filter = "SVG, images and icons|*.svg;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.ico|All files|*.*", Multiselect = true };
        if (dialog.ShowDialog(this) == true) PlaceAll(dialog.FileNames);
    }

    private void PlaceAll(string[] files)
    {
        List<string> flattened = new(), links = new();
        foreach (var file in files)
            Run(() =>
            {
                var source = Place(file);
                if (source?.GradientsFlattened == true) flattened.Add(Path.GetFileName(file));
                if (source?.LinksBlocked == true) links.Add(Path.GetFileName(file));
            });
        if (flattened.Count > 0) TellFlattened(flattened);
        if (links.Count > 0) TellLinks(links);
    }

    /// <summary>Adds a file to the drawing. For an SVG, returns what was read, which tells what the import left out.</summary>
    private Document? Place(string path)
    {
        Document? source = null;
        List<Shape> shapes;
        float w, h;
        if (Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            source = SvgFile.Read(File.ReadAllText(path));
            (shapes, w, h) = (source.Shapes, source.Width, source.Height);
            if (shapes.Count == 0) return source;
            var group = shapes.Count > 1 ? Guid.NewGuid().ToString("N") : null;
            shapes.ForEach(s => { s.Id = Guid.NewGuid().ToString("N"); s.GroupId = group; });
        }
        else
        {
            var image = Raster.ImportImage(File.ReadAllBytes(path));
            (shapes, w, h) = (new List<Shape> { image }, image.Width, image.Height);
        }
        var d = _editor.Doc;
        float k = Math.Min(1, Math.Min(d.Width * .8f / w, d.Height * .8f / h));
        foreach (var s in shapes)
        {
            Editor.Scale(s, s.Clone(), SKPoint.Empty, k);
            s.X += (d.Width - w * k) / 2; s.Y += (d.Height - h * k) / 2;
        }
        _editor.Add(shapes.ToArray());
        return source;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) PlaceAll(files);
    }

    // ---------- clipboard and keys ----------

    private void Copy()
    {
        var sel = _editor.Selected;
        if (sel.Count > 0) Clipboard.SetData(ClipboardFormat, new Document { Shapes = sel }.ToJson());
    }

    private void Paste()
    {
        if (Clipboard.GetData(ClipboardFormat) is string json)
            _editor.Add(Editor.Copies(Document.FromJson(json).Shapes, 10).ToArray());
        else if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } source)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            _editor.Add(Raster.ImportImage(ms.ToArray()));
        }
        else if (Clipboard.ContainsText()) InsertEmoji(Clipboard.GetText().Trim() is { Length: > 0 and < 2000 } t ? t : "Text");
    }

    private void CopyPng()
    {
        var bytes = Raster.Png(_editor.Doc, (int)Math.Ceiling(_editor.Doc.Width), (int)Math.Ceiling(_editor.Doc.Height));
        var data = new DataObject();
        data.SetData("PNG", new MemoryStream(bytes)); // keeps transparency in apps that support it
        var bitmap = new BitmapImage();
        bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = new MemoryStream(bytes); bitmap.EndInit();
        data.SetImage(bitmap);
        Clipboard.SetDataObject(data, true);
    }

    private void Duplicate()
    {
        var sel = _editor.Selected;
        if (sel.Count > 0) _editor.Add(Editor.Copies(sel, _editor.Doc.Width / 40).ToArray());
    }

    private void SelectAll() => _editor.Select(_editor.Doc.Shapes.ToArray());

    private void Combine(SKPathOp op)
    {
        if (!_editor.Combine(op))
            MessageBox.Show(this, "Select two or more overlapping shapes or text (not images or lines). The result must not be empty.", "Image Vector");
    }

    private void Nudge(float dx, float dy)
    {
        if (!Canvas.NudgeNode(dx, dy)) Change(s => { s.X += dx; s.Y += dy; });
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is MenuItem or System.Windows.Controls.ContextMenu) return; // leave Esc and arrows to an open menu
        var mods = Keyboard.Modifiers;
        bool ctrl = (mods & ModifierKeys.Control) != 0, shift = (mods & ModifierKeys.Shift) != 0;
        bool typing = Keyboard.FocusedElement is TextBoxBase or ComboBox or ComboBoxItem;
        Action? action = null;

        if (ctrl)
        {
            // Text boxes keep their own clipboard and undo keys.
            if (typing && e.Key is Key.A or Key.C or Key.V or Key.X or Key.Z or Key.Y) return;
            action = e.Key switch
            {
                Key.N => New, Key.O => Open, Key.I => Import, Key.S => () => Save(shift), Key.E => ExportPng,
                Key.Z => shift ? _editor.Redo : _editor.Undo, Key.Y => _editor.Redo,
                Key.C => Copy, Key.V => Paste, Key.X => () => { Copy(); _editor.Delete(); },
                Key.D => Duplicate, Key.A => SelectAll, Key.G => () => _editor.Group(!shift),
                Key.PageUp or Key.OemCloseBrackets => () => _editor.Reorder(shift ? 2 : 1),
                Key.PageDown or Key.OemOpenBrackets => () => _editor.Reorder(shift ? -2 : -1),
                Key.OemPlus or Key.Add => () => Canvas.ZoomBy(1.25f),
                Key.OemMinus or Key.Subtract => () => Canvas.ZoomBy(.8f),
                Key.D0 or Key.NumPad0 => Canvas.Fit,
                _ => null
            };
        }
        else if (!typing)
        {
            float step = shift ? 10 : 1;
            action = e.Key switch
            {
                Key.F1 => ShowAbout, Key.F2 => RenameLayer,
                Key.Delete or Key.Back => () => { if (!Canvas.DeleteNode()) _editor.Delete(); },
                Key.N => Canvas.ToggleNodes,
                Key.Enter or Key.Escape when Canvas.EditingNodes => Canvas.StopNodes,
                Key.Enter when Canvas.Drawing => () => Canvas.FinishPen(false),
                Key.Escape => () => { if (Canvas.Drawing) Canvas.CancelPen(); else { Canvas.Tool = Tool.Select; _editor.Select(); } },
                Key.Left => () => Nudge(-step, 0), Key.Right => () => Nudge(step, 0),
                Key.Up => () => Nudge(0, -step), Key.Down => () => Nudge(0, step),
                Key.V => () => Canvas.Tool = Tool.Select, Key.R => () => Canvas.Tool = Tool.Rectangle,
                Key.U => () => Canvas.Tool = Tool.Rounded, Key.E => () => Canvas.Tool = Tool.Ellipse,
                Key.L => () => Canvas.Tool = Tool.Line, Key.S => () => Canvas.Tool = Tool.Star,
                Key.A => () => Canvas.Tool = Tool.Arrow,
                Key.T => () => Canvas.Tool = Tool.Text, Key.P => () => Canvas.Tool = Tool.Pen,
                _ => null
            };
        }
        if (action == null) return;
        // Commit a half-typed number or text before acting on the document.
        if (typing) Canvas.Focus();
        e.Handled = true;
        Command(action);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!ConfirmDiscard()) e.Cancel = true;
        base.OnClosing(e);
    }
}
