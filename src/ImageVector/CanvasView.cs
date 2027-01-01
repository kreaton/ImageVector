using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageVector.Core;
using SkiaSharp;

namespace ImageVector;

/// <summary>The tools in the tool panel.</summary>
public enum Tool { Select, Rectangle, Rounded, Ellipse, Line, Triangle, Polygon, Star, Heart, Arrow, Text, Pen }

/// <summary>The drawing surface: renders with Skia and handles selecting, moving, resizing and drawing.</summary>
public sealed class CanvasView : FrameworkElement
{
    private enum Drag { None, Move, Resize, Rotate, Create, Marquee, Pan, PenHandle, Node, NodeHandle, Bend }
    private sealed record PenNode(SKPoint P, SKPoint Handle);

    public Editor Editor { get; set; } = null!;
    public Func<Shape> NewShape { get; set; } = () => new Shape();
    public Action<Shape>? TextCreated;
    public Action? ToolChanged, ViewChanged, Edited;

    private Tool _tool;
    public Tool Tool
    {
        get => _tool;
        set { FinishPen(false); _tool = value; Cursor = value == Tool.Select ? Cursors.Arrow : Cursors.Cross; StopNodes(); ToolChanged?.Invoke(); InvalidateVisual(); }
    }

    public bool ShowGrid { get; set; }
    public bool Snap { get; set; } = true;
    public float Zoom { get; private set; } = 1;
    private SKPoint _origin;          // canvas top-left, in view units
    private bool _fitPending = true;
    private WriteableBitmap? _bitmap;

    private Drag _drag;
    private SKPoint _start, _last;    // document coordinates
    private Point _panStart;
    private int _handle;
    private List<Shape> _before = new();
    private Shape? _creating;
    private readonly List<PenNode> _pen = new();
    private float? _guideX, _guideY;
    private bool _changed;

    // Editing the points of one shape. The numbers are contour and point, or contour and line while bending.
    private string? _nodesOf;
    private (int Contour, int Index)? _node;
    private (int Contour, int Index) _grabbed;
    private bool _outgoing;           // which handle of the point is dragged
    private float _bendAt;

    public CanvasView() { Focusable = true; ClipToBounds = true; }

    private float GridStep => Math.Max(1, (float)Math.Round(Editor.Doc.Width / 32));
    private SKPoint ToDoc(Point p) => new(((float)p.X - _origin.X) / Zoom, ((float)p.Y - _origin.Y) / Zoom);
    private SKPoint ToView(SKPoint d) => new(d.X * Zoom + _origin.X, d.Y * Zoom + _origin.Y);

    public void Fit()
    {
        if (ActualWidth < 10 || ActualHeight < 10) { _fitPending = true; return; }
        var d = Editor.Doc;
        Zoom = Math.Clamp((float)Math.Min((ActualWidth - 60) / d.Width, (ActualHeight - 60) / d.Height), .02f, 40);
        _origin = new SKPoint((float)(ActualWidth - d.Width * Zoom) / 2, (float)(ActualHeight - d.Height * Zoom) / 2);
        _fitPending = false;
        ViewChanged?.Invoke();
        InvalidateVisual();
    }

    public void ZoomBy(float factor, Point? around = null)
    {
        var p = around ?? new Point(ActualWidth / 2, ActualHeight / 2);
        var anchor = ToDoc(p);
        Zoom = Math.Clamp(Zoom * factor, .02f, 40);
        _origin = new SKPoint((float)p.X - anchor.X * Zoom, (float)p.Y - anchor.Y * Zoom);
        ViewChanged?.Invoke();
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        if (_fitPending) Fit();
    }

    // ---------- drawing ----------

    protected override void OnRender(DrawingContext dc)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), h = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
        if (w < 1 || h < 1 || Editor == null) return;
        if (_bitmap == null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
            _bitmap = new WriteableBitmap(w, h, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32, null);

        _bitmap.Lock();
        try
        {
            using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul), _bitmap.BackBuffer, _bitmap.BackBufferStride);
            var c = surface.Canvas;
            c.Clear(new SKColor(0xD4, 0xD7, 0xDD));
            c.Scale((float)dpi.DpiScaleX, (float)dpi.DpiScaleY);
            Paint(c);
            _bitmap.AddDirtyRect(new Int32Rect(0, 0, w, h));
        }
        finally { _bitmap.Unlock(); }
        dc.DrawImage(_bitmap, new Rect(0, 0, w / dpi.DpiScaleX, h / dpi.DpiScaleY));
    }

    private void Paint(SKCanvas c)
    {
        var doc = Editor.Doc;
        var page = SKRect.Create(_origin.X, _origin.Y, doc.Width * Zoom, doc.Height * Zoom);
        DrawChecker(c, page);

        c.Save();
        c.Translate(_origin.X, _origin.Y);
        c.Scale(Zoom);
        Renderer.Draw(c, doc);
        if (_creating != null) Renderer.Draw(c, _creating);
        c.Restore();

        using var line = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = 1 };
        if (ShowGrid && GridStep * Zoom >= 4)
        {
            line.Color = new SKColor(0, 0, 0, 40);
            for (float x = GridStep; x < doc.Width; x += GridStep) c.DrawLine(ToView(new(x, 0)), ToView(new(x, doc.Height)), line);
            for (float y = GridStep; y < doc.Height; y += GridStep) c.DrawLine(ToView(new(0, y)), ToView(new(doc.Width, y)), line);
        }
        line.Color = new SKColor(0x80, 0x84, 0x90);
        c.DrawRect(page, line);

        line.Color = new SKColor(0xEC, 0x48, 0x99);
        if (_guideX is { } gx) c.DrawLine(ToView(new(gx, 0)).X, 0, ToView(new(gx, 0)).X, (float)ActualHeight, line);
        if (_guideY is { } gy) c.DrawLine(0, ToView(new(0, gy)).Y, (float)ActualWidth, ToView(new(0, gy)).Y, line);

        line.Color = new SKColor(0x25, 0x63, 0xEB);
        var selected = Editor.Selected;
        foreach (var s in selected)
        {
            var m = Geometry.Transform(s);
            var pts = new[] { new SKPoint(0, 0), new(s.Width, 0), new(s.Width, s.Height), new(0, s.Height) }.Select(p => ToView(m.MapPoint(p))).ToArray();
            for (int i = 0; i < 4; i++) c.DrawLine(pts[i], pts[(i + 1) % 4], line);
        }
        if (EditedShape() is { } edited) PaintNodes(c, edited, line);
        else if (Tool == Tool.Select && selected.Count > 0)
        {
            using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
            foreach (var (index, p) in Handles())
            {
                var v = ToView(p);
                if (index >= 8) { c.DrawCircle(v, index == 8 ? 6 : 5, white); c.DrawCircle(v, index == 8 ? 6 : 5, line); }
                else { c.DrawRect(v.X - 4, v.Y - 4, 8, 8, white); c.DrawRect(v.X - 4, v.Y - 4, 8, 8, line); }
            }
        }
        if (_drag == Drag.Marquee)
        {
            var a = ToView(_start); var b = ToView(_last);
            c.DrawRect(new SKRect(a.X, a.Y, b.X, b.Y).Standardized, line);
        }
        if (_pen.Count > 0)
        {
            using var path = PenPath(false, _last);
            path.Transform(SKMatrix.CreateScaleTranslation(Zoom, Zoom, _origin.X, _origin.Y));
            c.DrawPath(path, line);
            foreach (var n in _pen) c.DrawCircle(ToView(n.P), 3, line);
            if (_pen[^1] is var last && last.Handle != SKPoint.Empty)
            {   // what the drag does to the curve, also before there is a second point
                SKPoint from = ToView(last.P - last.Handle), to = ToView(last.P + last.Handle);
                c.DrawLine(from, to, line);
                c.DrawCircle(from, 4, line); c.DrawCircle(to, 4, line);
            }
        }
    }

    private static void DrawChecker(SKCanvas c, SKRect page)
    {
        using var bitmap = new SKBitmap(16, 16);
        bitmap.Erase(SKColors.White);
        using (var tile = new SKCanvas(bitmap))
        {
            using var grey = new SKPaint { Color = new SKColor(0xE5, 0xE7, 0xEB) };
            tile.DrawRect(0, 0, 8, 8, grey);
            tile.DrawRect(8, 8, 8, 8, grey);
        }
        using var paint = new SKPaint { Shader = SKShader.CreateBitmap(bitmap, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat) };
        c.DrawRect(page, paint);
    }

    // ---------- handles ----------

    private static readonly (float X, float Y)[] Unit = { (0, 0), (.5f, 0), (1, 0), (1, .5f), (1, 1), (.5f, 1), (0, 1), (0, .5f) };

    private SKRect SelectionBounds(IEnumerable<Shape> shapes) =>
        shapes.Select(Geometry.Bounds).Aggregate((a, b) => { a.Union(b); return a; });

    /// <summary>Handle positions in document units. 0-7 resize (clockwise from top-left), 8 rotates, 9 bends a line.</summary>
    private IEnumerable<(int, SKPoint)> Handles()
    {
        var sel = Editor.Selected;
        if (sel.Count == 1)
        {
            var s = sel[0];
            var m = Geometry.Transform(s);
            // First, so that it wins where handles meet; those next to it would only be in the way.
            var bend = BendHandle(s);
            if (bend is { } b) yield return (9, b);
            for (int i = 0; i < 8; i++)
            {
                var p = m.MapPoint(Unit[i].X * s.Width, Unit[i].Y * s.Height);
                if (bend is not { } at || SKPoint.Distance(p, at) * Zoom > 12) yield return (i, p);
            }
            var top = m.MapPoint(s.Width / 2, s.FlipY ? s.Height : 0);
            var dir = top - new SKPoint(s.CenterX, s.CenterY);
            if (dir.Length < .001f) dir = new SKPoint(0, -1);
            float k = 24 / Zoom / dir.Length;
            yield return (8, new SKPoint(top.X + dir.X * k, top.Y + dir.Y * k));
        }
        else if (sel.Count > 1)
        {
            var b = SelectionBounds(sel);
            foreach (var i in new[] { 0, 2, 4, 6 }) yield return (i, new SKPoint(b.Left + Unit[i].X * b.Width, b.Top + Unit[i].Y * b.Height));
        }
    }

    /// <summary>The middle of a line, unless it is so short that nothing would be left to move it by.</summary>
    private SKPoint? BendHandle(Shape s)
    {
        if (!Geometry.HasNodes(s) || Math.Max(s.Width, s.Height) * Zoom < 48) return null;
        return NodesOf(s).Middle is { } middle ? Geometry.Transform(s).MapPoint(middle) : null;
    }

    // ---------- mouse ----------

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        var view = e.GetPosition(this);
        var p = ToDoc(view);
        _start = _last = p;
        _changed = false;

        if (e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space)))
        {
            _drag = Drag.Pan; _panStart = view; CaptureMouse(); return;
        }
        if (e.ChangedButton != MouseButton.Left) { if (_pen.Count > 0) FinishPen(false); return; }

        if (Tool == Tool.Pen) { PenDown(p, e.ClickCount); return; }

        if (Tool == Tool.Text)
        {
            var text = NewShape();
            text.Kind = ShapeKind.Text; text.Text = "Text";
            var layout = TextLayout.Layout(text);
            text.Height = Editor.Doc.Height / 6;
            text.Width = text.Height * layout.Width / layout.Height;
            text.X = p.X - text.Width / 2; text.Y = p.Y - text.Height / 2;
            text.Stroke = null;
            Editor.Add(text);
            Tool = Tool.Select;
            TextCreated?.Invoke(text);
            return;
        }

        if (Tool != Tool.Select)
        {
            _start = SnapPoint(p);
            _creating = NewShape();
            _creating.Kind = Tool switch
            {
                Tool.Rounded => ShapeKind.Rectangle, Tool.Ellipse => ShapeKind.Ellipse, Tool.Line => ShapeKind.Line,
                Tool.Triangle => ShapeKind.Triangle, Tool.Polygon => ShapeKind.Polygon, Tool.Star => ShapeKind.Star,
                Tool.Heart => ShapeKind.Heart, Tool.Arrow => ShapeKind.Arrow, _ => ShapeKind.Rectangle
            };
            if (Tool == Tool.Star) _creating.Sides = 5;
            if (Tool == Tool.Line) { _creating.Fill = null; _creating.Stroke ??= "#111827"; }
            _creating.X = _start.X; _creating.Y = _start.Y;
            _drag = Drag.Create; CaptureMouse(); return;
        }

        if (e.ChangedButton == MouseButton.Left && PressNodes(p, e.ClickCount)) return;

        float tolerance = 7 / Zoom;
        foreach (var (index, hp) in Handles())
            if (SKPoint.Distance(hp, p) <= tolerance)
            {
                _handle = index;
                _drag = index switch { 8 => Drag.Rotate, 9 => Drag.Bend, _ => Drag.Resize };
                if (index == 9) (_grabbed, _bendAt) = ((0, 0), .5f);
                BeginTransform(); CaptureMouse(); return;
            }

        bool add = (Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0;
        var hit = Editor.Doc.Shapes.LastOrDefault(s => Geometry.HitTest(s, p, 4 / Zoom));
        if (hit == null)
        {
            if (!add) Editor.Select();
            _drag = Drag.Marquee; CaptureMouse(); return;
        }
        if (add) Editor.Toggle(hit);
        else if (!Editor.IsSelected(hit)) Editor.Select(hit);
        if (e.ClickCount == 2 && hit.Kind == ShapeKind.Text) { TextCreated?.Invoke(hit); return; }
        if (Editor.IsSelected(hit)) { _drag = Drag.Move; BeginTransform(); CaptureMouse(); }
    }

    private void BeginTransform()
    {
        _before = Editor.Selected.Select(s => s.Clone()).ToList();
    }

    // A drag becomes an undo step when it first changes something: a mere click must not clear the redo steps.
    private void Changing()
    {
        if (_changed) return;
        Editor.Checkpoint();
        _changed = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var view = e.GetPosition(this);
        var p = ToDoc(view);
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        switch (_drag)
        {
            case Drag.None:
                if (_pen.Count > 0) { _last = p; InvalidateVisual(); }
                return;
            case Drag.Pan:
                _origin.X += (float)(view.X - _panStart.X); _origin.Y += (float)(view.Y - _panStart.Y);
                _panStart = view; break;
            case Drag.Create: UpdateCreate(SnapPoint(p), shift); break;
            case Drag.Marquee: _last = p; break;
            case Drag.Move: Move(p, shift); break;
            case Drag.Resize: Resize(p, shift); break;
            case Drag.Rotate: Rotate(p, shift); break;
            case Drag.Node or Drag.NodeHandle or Drag.Bend:
                DragNodes(p, shift, (Keyboard.Modifiers & ModifierKeys.Alt) != 0); break;
            case Drag.PenHandle:
                _pen[^1] = _pen[^1] with { Handle = p - _pen[^1].P }; _last = p; break;
        }
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        var drag = _drag;
        _drag = Drag.None;
        _guideX = _guideY = null;
        ReleaseMouseCapture();
        if (drag == Drag.Create && _creating is { } s)
        {
            _creating = null;
            if (s.Width < 2 / Zoom && s.Height < 2 / Zoom)
            {   // a plain click makes a default-sized shape
                s.Width = Editor.Doc.Width / 4; s.Height = s.Kind switch { ShapeKind.Line => 0, ShapeKind.Arrow => s.Width / 2, _ => Editor.Doc.Height / 4 };
                s.Rotation = 0;
                if (Tool == Tool.Rounded) s.CornerRadius = Math.Min(s.Width, s.Height) * .2f;
                s.X = _start.X - s.Width / 2; s.Y = _start.Y - s.Height / 2;
            }
            Editor.Add(s);
            Tool = Tool.Select;
        }
        else if (drag == Drag.Marquee)
        {
            var r = new SKRect(_start.X, _start.Y, _last.X, _last.Y).Standardized;
            if (r.Width > 1 / Zoom || r.Height > 1 / Zoom)
                Editor.Select(Editor.Doc.Shapes.Where(x => r.IntersectsWith(Geometry.Bounds(x))).ToArray());
        }
        else if (Transforms(drag))
        {
            if (_changed) { Editor.NotifyChanged(); Edited?.Invoke(); }
        }
        InvalidateVisual();
    }

    // Another window can steal the mouse mid-drag; don't leave the drag half-finished.
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_drag == Drag.None) return;
        if (_changed && Transforms(_drag)) { Editor.NotifyChanged(); Edited?.Invoke(); }
        _drag = Drag.None; _creating = null; _guideX = _guideY = null;
        InvalidateVisual();
    }

    private static bool Transforms(Drag drag) => drag is Drag.Move or Drag.Resize or Drag.Rotate or Drag.Node or Drag.NodeHandle or Drag.Bend;

    protected override void OnMouseWheel(MouseWheelEventArgs e) => ZoomBy(e.Delta > 0 ? 1.15f : 1 / 1.15f, e.GetPosition(this));

    private void UpdateCreate(SKPoint p, bool shift)
    {
        var s = _creating!;
        float dx = p.X - _start.X, dy = p.Y - _start.Y;
        if (s.Kind == ShapeKind.Arrow)
        {   // drawn from its tail to its tip, in any direction
            float angle = (float)(Math.Atan2(dy, dx) * 180 / Math.PI);
            if (shift) angle = MathF.Round(angle / 15) * 15;
            s.Width = MathF.Sqrt(dx * dx + dy * dy); s.Height = s.Width / 2;
            s.Rotation = (angle + 360) % 360;
            var middle = SKMatrix.CreateRotationDegrees(angle).MapPoint(s.Width / 2, 0);
            s.X = _start.X + middle.X - s.Width / 2; s.Y = _start.Y + middle.Y - s.Height / 2;
            return;
        }
        if (shift)
        {
            if (s.Kind == ShapeKind.Line) { if (Math.Abs(dx) > Math.Abs(dy) * 2) dy = 0; else if (Math.Abs(dy) > Math.Abs(dx) * 2) dx = 0; else dy = Math.Sign(dy) * Math.Abs(dx); }
            else { float side = Math.Max(Math.Abs(dx), Math.Abs(dy)); dx = side * (dx < 0 ? -1 : 1); dy = side * (dy < 0 ? -1 : 1); }
        }
        s.Width = Math.Abs(dx); s.Height = Math.Abs(dy);
        s.X = Math.Min(_start.X, _start.X + dx); s.Y = Math.Min(_start.Y, _start.Y + dy);
        if (s.Kind == ShapeKind.Line) { s.FlipX = dx < 0; s.FlipY = dy < 0; }
        if (Tool == Tool.Rounded) s.CornerRadius = Math.Min(s.Width, s.Height) * .2f;
    }

    private SKPoint SnapPoint(SKPoint p) => Snap && ShowGrid
        ? new SKPoint(MathF.Round(p.X / GridStep) * GridStep, MathF.Round(p.Y / GridStep) * GridStep) : p;

    private void Move(SKPoint p, bool shift)
    {
        float dx = p.X - _start.X, dy = p.Y - _start.Y;
        if (shift) { if (Math.Abs(dx) > Math.Abs(dy)) dy = 0; else dx = 0; }
        if (!_changed && Math.Abs(dx) * Zoom < 3 && Math.Abs(dy) * Zoom < 3) return;
        _guideX = _guideY = null;
        if (Snap)
        {
            var b = SelectionBounds(_before);
            var others = Editor.Doc.Shapes.Where(s => !Editor.IsSelected(s)).Select(Geometry.Bounds).ToList();
            others.Add(SKRect.Create(Editor.Doc.Width, Editor.Doc.Height));
            (dx, _guideX) = SnapAxis(dx, new[] { b.Left, b.MidX, b.Right }, others.SelectMany(o => new[] { o.Left, o.MidX, o.Right }));
            (dy, _guideY) = SnapAxis(dy, new[] { b.Top, b.MidY, b.Bottom }, others.SelectMany(o => new[] { o.Top, o.MidY, o.Bottom }));
            if (ShowGrid)
            {
                if (_guideX == null) dx = MathF.Round((b.Left + dx) / GridStep) * GridStep - b.Left;
                if (_guideY == null) dy = MathF.Round((b.Top + dy) / GridStep) * GridStep - b.Top;
            }
        }
        Changing();
        var sel = Editor.Selected;
        for (int i = 0; i < sel.Count; i++) { sel[i].X = _before[i].X + dx; sel[i].Y = _before[i].Y + dy; }
    }

    private (float, float?) SnapAxis(float delta, float[] mine, IEnumerable<float> targets)
    {
        float best = 6 / Zoom, result = delta;
        float? guide = null;
        foreach (var t in targets)
            foreach (var m in mine)
                if (Math.Abs(t - (m + delta)) < best) { best = Math.Abs(t - (m + delta)); result = t - m; guide = t; }
        return (result, guide);
    }

    private void Rotate(SKPoint p, bool shift)
    {
        var s = Editor.Selected[0];
        float angle = (float)(Math.Atan2(p.Y - s.CenterY, p.X - s.CenterX) * 180 / Math.PI) + (s.FlipY ? -90 : 90);
        if (shift) angle = MathF.Round(angle / 15) * 15;
        Changing();
        s.Rotation = (angle % 360 + 360) % 360;
    }

    private void Resize(SKPoint p, bool shift)
    {
        Changing();
        p = SnapPoint(p);
        var sel = Editor.Selected;
        var (ux, uy) = Unit[_handle];
        if (sel.Count > 1)
        {   // scale the whole selection evenly about the opposite corner
            var b = SelectionBounds(_before);
            var anchor = new SKPoint(b.Left + (1 - ux) * b.Width, b.Top + (1 - uy) * b.Height);
            var grabbed = new SKPoint(b.Left + ux * b.Width, b.Top + uy * b.Height);
            float k = Math.Max(.02f, SKPoint.Distance(p, anchor) / Math.Max(1, SKPoint.Distance(grabbed, anchor)));
            for (int i = 0; i < sel.Count; i++) Editor.Scale(sel[i], _before[i], anchor, k);
            return;
        }

        var s = sel[0];
        var o = _before[0];
        var local = LocalPoint(o, p);
        // Work in the box's own axes: the anchor (opposite handle) stays put.
        float ax = (1 - ux) * o.Width, ay = (1 - uy) * o.Height;
        float w = ux == .5f ? o.Width : (local.X - ax) * (ux == 1 ? 1 : -1);
        float h = uy == .5f ? o.Height : (local.Y - ay) * (uy == 1 ? 1 : -1);
        w = Math.Max(s.Kind == ShapeKind.Line ? 0 : 1, w);
        h = Math.Max(s.Kind == ShapeKind.Line ? 0 : 1, h);
        bool corner = ux != .5f && uy != .5f;
        bool keepByDefault = s.Kind is ShapeKind.Text or ShapeKind.Image or ShapeKind.Svg;
        if (corner && (shift != keepByDefault) && o.Width > 0 && o.Height > 0)
        {
            float k = Math.Max(w / o.Width, h / o.Height);
            w = o.Width * k; h = o.Height * k;
        }

        // New centre relative to the old one, along the box axes, then rotated into the document.
        float cx = ux == .5f ? 0 : (ux == 1 ? 1 : -1) * (w - o.Width) / 2;
        float cy = uy == .5f ? 0 : (uy == 1 ? 1 : -1) * (h - o.Height) / 2;
        var turn = SKMatrix.CreateRotationDegrees(o.Rotation);
        var shift2 = turn.MapPoint(cx * (o.FlipX ? -1 : 1), cy * (o.FlipY ? -1 : 1));
        s.Width = w; s.Height = h;
        s.X = o.CenterX + shift2.X - w / 2;
        s.Y = o.CenterY + shift2.Y - h / 2;
        if (o.CornerRadius > 0 && o.Width > 0 && o.Height > 0) s.CornerRadius = o.CornerRadius * Math.Min(w / o.Width, h / o.Height);
    }

    // Inverse transform that also works for flat (zero height or width) lines.
    private static SKPoint LocalPoint(Shape o, SKPoint p)
    {
        var v = SKMatrix.CreateRotationDegrees(-o.Rotation).MapPoint(p.X - o.CenterX, p.Y - o.CenterY);
        return new SKPoint(v.X * (o.FlipX ? -1 : 1) + o.Width / 2, v.Y * (o.FlipY ? -1 : 1) + o.Height / 2);
    }

    // ---------- points of a path ----------

    /// <summary>True while the points of a shape are shown and can be changed.</summary>
    public bool EditingNodes => EditedShape() != null;

    /// <summary>Shows the points of the selected path or line, or hides them again.</summary>
    public void ToggleNodes()
    {
        if (EditingNodes) { StopNodes(); return; }
        if (Editor.Selected is not [var s] || !Geometry.HasNodes(s)) return;
        Tool = Tool.Select;
        _nodesOf = s.Id;
        ToolChanged?.Invoke();
        InvalidateVisual();
    }

    public void StopNodes()
    {
        if (_nodesOf == null) return;
        _nodesOf = null; _node = null;
        ToolChanged?.Invoke();
        InvalidateVisual();
    }

    /// <summary>Ends the editing of points when another shape gets selected.</summary>
    public void SelectionMoved() { if (_nodesOf != null && !EditingNodes) StopNodes(); }

    // Looked up each time, because undo replaces the shapes.
    private Shape? EditedShape() =>
        _nodesOf != null && Editor.Selected is [var s] && s.Id == _nodesOf && Geometry.HasNodes(s) ? s : null;

    private static PathNodes NodesOf(Shape s)
    {
        using var path = Geometry.Outline(s);
        return new PathNodes(path);
    }

    private static PathNode? Find(PathNodes nodes, (int Contour, int Index)? at) =>
        at is { } n && n.Contour < nodes.Contours.Count && n.Index < nodes.Contours[n.Contour].Nodes.Count ? nodes.Contours[n.Contour].Nodes[n.Index] : null;

    /// <summary>The handles on show: those of the selected point, and the ones facing it on its neighbours.</summary>
    private List<(int Contour, int Index, bool Outgoing, SKPoint P, SKPoint Node)> NodeHandles(PathNodes nodes)
    {
        var result = new List<(int, int, bool, SKPoint, SKPoint)>();
        if (Find(nodes, _node) == null) return result;
        var (ci, at) = _node!.Value;
        var contour = nodes.Contours[ci];
        void Show(int i, bool outgoing)
        {
            if (contour.Closed) i = (i + contour.Nodes.Count) % contour.Nodes.Count;
            if (i < 0 || i >= contour.Nodes.Count) return;
            var n = contour.Nodes[i];
            var h = outgoing ? n.Out : n.In;
            if (h != n.P) result.Add((ci, i, outgoing, h, n.P));
        }
        Show(at, true); Show(at, false);
        if (contour.Nodes.Count > 2 || !contour.Closed) { Show(at - 1, true); Show(at + 1, false); }
        return result;
    }

    private void PaintNodes(SKCanvas c, Shape s, SKPaint line)
    {
        var nodes = NodesOf(s);
        var m = Geometry.Transform(s);
        SKPoint View(SKPoint p) => ToView(m.MapPoint(p));
        using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var blue = new SKPaint { Color = line.Color, IsAntialias = true };
        using (var path = nodes.ToPath())
        {
            path.Transform(m.PostConcat(SKMatrix.CreateScaleTranslation(Zoom, Zoom, _origin.X, _origin.Y)));
            c.DrawPath(path, line);
        }
        foreach (var h in NodeHandles(nodes))
        {
            c.DrawLine(View(h.Node), View(h.P), line);
            c.DrawCircle(View(h.P), 4, white); c.DrawCircle(View(h.P), 4, line);
        }
        for (int ci = 0; ci < nodes.Contours.Count; ci++)
            for (int i = 0; i < nodes.Contours[ci].Nodes.Count; i++)
            {
                var v = View(nodes.Contours[ci].Nodes[i].P);
                c.DrawRect(v.X - 4, v.Y - 4, 8, 8, _node == (ci, i) ? blue : white);
                c.DrawRect(v.X - 4, v.Y - 4, 8, 8, line);
            }
    }

    /// <summary>A press while points are shown, or a double-click that shows them. Returns false if it is an ordinary press.</summary>
    private bool PressNodes(SKPoint p, int clicks)
    {
        if (EditedShape() is not { } s)
        {
            if (clicks != 2) return false;
            var hit = Editor.Doc.Shapes.LastOrDefault(x => Geometry.HitTest(x, p, 4 / Zoom));
            if (hit == null || !Geometry.HasNodes(hit)) return false;
            Editor.SelectOnly(hit);
            ToggleNodes();
            return true;
        }

        var nodes = NodesOf(s);
        var local = LocalPoint(s, p);
        float reach = 7 / Zoom;
        var handle = NodeHandles(nodes).Where(h => SKPoint.Distance(h.P, local) <= reach).OrderBy(h => SKPoint.Distance(h.P, local)).ToList();
        var point = nodes.Contours.SelectMany((c, ci) => c.Nodes.Select((n, i) => (At: (ci, i), Distance: SKPoint.Distance(n.P, local))))
            .Where(n => n.Distance <= reach).OrderBy(n => n.Distance).ToList();
        if (point.Count > 0 && (handle.Count == 0 || point[0].Distance <= SKPoint.Distance(handle[0].P, local)))
        {
            _node = _grabbed = point[0].At;
            if (clicks == 2) { ChangeNodes(n => n.ToggleCorner(_grabbed.Contour, _grabbed.Index)); return true; }
            _drag = Drag.Node;
        }
        else if (handle.Count > 0)
        {
            (_grabbed, _outgoing) = ((handle[0].Contour, handle[0].Index), handle[0].Outgoing);
            _drag = Drag.NodeHandle;
        }
        else if (nodes.Nearest(local) is { } near && near.Distance <= Math.Max(5 / Zoom, s.Stroke != null ? s.StrokeWidth / 2 : 0))
        {
            if (clicks == 2)
            {
                ChangeNodes(n => _node = (near.Contour, n.Insert(near.Contour, near.Segment, near.T)));
                return true;
            }
            (_grabbed, _bendAt) = ((near.Contour, near.Segment), near.T);
            _drag = Drag.Bend;
        }
        else
        {
            var hit = Editor.Doc.Shapes.LastOrDefault(x => Geometry.HitTest(x, p, 4 / Zoom));
            if (hit == s) { _node = null; _drag = Drag.Move; } // inside it: moves the whole shape
            else
            {
                StopNodes();
                return hit == null;
            }
        }
        BeginTransform();
        CaptureMouse();
        InvalidateVisual();
        return true;
    }

    private void DragNodes(SKPoint p, bool shift, bool alt)
    {
        if (Editor.Selected is not [var s]) return;
        float dx = p.X - _start.X, dy = p.Y - _start.Y;
        if (!_changed && Math.Abs(dx) * Zoom < 3 && Math.Abs(dy) * Zoom < 3) return;
        if (shift) { if (Math.Abs(dx) > Math.Abs(dy)) dy = 0; else dx = 0; }

        // Always from how it was when the button went down, so that nothing adds up along the way
        var o = _before[0];
        var nodes = NodesOf(o);
        var m = Geometry.Transform(o);
        SKPoint Moved(SKPoint from)
        {
            var d = m.MapPoint(from);
            return LocalPoint(o, SnapPoint(new SKPoint(d.X + dx, d.Y + dy)));
        }
        Changing();
        if (_drag == Drag.Bend)
        {
            nodes.Bend(_grabbed.Contour, _grabbed.Index, _bendAt, LocalPoint(o, new SKPoint(_start.X + dx, _start.Y + dy)) - LocalPoint(o, _start));
            nodes.Straighten(4 / Zoom); // close to straight means straight, which is hard to hit by hand
        }
        else
        {
            var n = nodes.Contours[_grabbed.Contour].Nodes[_grabbed.Index];
            if (_drag == Drag.Node) n.MoveTo(Moved(n.P));
            else n.MoveHandle(_outgoing, Moved(_outgoing ? n.Out : n.In), keepSmooth: !alt);
        }
        using var path = nodes.ToPath();
        Geometry.Reshape(s, o, path);
    }

    private void ChangeNodes(Action<PathNodes> change)
    {
        if (EditedShape() is not { } s) return;
        var nodes = NodesOf(s);
        change(nodes);
        if (nodes.Contours.Count == 0) { Editor.Delete(); return; }
        using var path = nodes.ToPath();
        Editor.Apply(() => Geometry.Reshape(s, s.Clone(), path));
        Edited?.Invoke();
    }

    /// <summary>Removes the selected point. Returns false if there is none.</summary>
    public bool DeleteNode()
    {
        if (EditedShape() is not { } s || Find(NodesOf(s), _node) == null) return false;
        var (contour, index) = _node!.Value;
        _node = null;
        ChangeNodes(n => n.Remove(contour, index));
        return true;
    }

    /// <summary>Moves the selected point. Returns false if there is none.</summary>
    public bool NudgeNode(float dx, float dy)
    {
        if (EditedShape() is not { } s || Find(NodesOf(s), _node) == null) return false;
        var m = Geometry.Transform(s);
        ChangeNodes(nodes =>
        {
            var n = Find(nodes, _node)!;
            var p = m.MapPoint(n.P);
            n.MoveTo(LocalPoint(s, new SKPoint(p.X + dx, p.Y + dy)));
        });
        return true;
    }

    // ---------- pen ----------

    private void PenDown(SKPoint p, int clicks)
    {
        p = SnapPoint(p);
        if (clicks == 2) { FinishPen(false); return; }
        if (_pen.Count > 2 && SKPoint.Distance(p, _pen[0].P) < 8 / Zoom) { FinishPen(true); return; }
        _pen.Add(new PenNode(p, SKPoint.Empty));
        _last = p;
        _drag = Drag.PenHandle;
        CaptureMouse();
        InvalidateVisual();
    }

    private SKPath PenPath(bool close, SKPoint? preview)
    {
        var path = new SKPath();
        path.MoveTo(_pen[0].P);
        void Segment(PenNode a, PenNode b) => path.CubicTo(a.P + a.Handle, b.P - b.Handle, b.P);
        for (int i = 1; i < _pen.Count; i++) Segment(_pen[i - 1], _pen[i]);
        if (close) { Segment(_pen[^1], _pen[0]); path.Close(); }
        else if (preview is { } q && _drag != Drag.PenHandle) Segment(_pen[^1], new PenNode(q, SKPoint.Empty));
        return path;
    }

    public void FinishPen(bool close)
    {
        if (_pen.Count >= 2)
        {
            using var path = PenPath(close, null);
            var style = NewShape();
            if (!close) { style.Fill = null; style.Stroke ??= "#111827"; }
            var shape = Geometry.FromPath(path, style);
            _pen.Clear();
            Editor.Add(shape);
            Tool = Tool.Select;
        }
        _pen.Clear();
        InvalidateVisual();
    }

    public void CancelPen() { _pen.Clear(); InvalidateVisual(); }
    public bool Drawing => _pen.Count > 0;
}
