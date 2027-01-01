using System.Reflection;
using SkiaSharp;
using ImageVector.Core;

namespace ImageVector.Tests;

public class PathNodesTests
{
    private static PathNodes Parse(string d) { using var path = SKPath.ParseSvgPathData(d); return new PathNodes(path); }

    private static void Near(SKPoint expected, SKPoint actual, float within = .05f) =>
        Assert.True(SKPoint.Distance(expected, actual) < within, $"Expected {expected}, got {actual}");

    /// <summary>Points along the outline, in document coordinates.</summary>
    private static SKPoint[] Samples(Shape s)
    {
        using var path = Geometry.Outline(s);
        path.Transform(Geometry.Transform(s));
        using var measure = new SKPathMeasure(path);
        return Enumerable.Range(0, 21).Select(i => measure.GetPosition(measure.Length * i / 20)).ToArray();
    }

    private static Shape FromData(string d, float rotation = 0, bool flipX = false, float stretch = 1)
    {
        using var path = SKPath.ParseSvgPathData(d);
        var s = Geometry.FromPath(path, new Shape { Stroke = "#000000" });
        s.Rotation = rotation; s.FlipX = flipX; s.Width *= stretch;
        return s;
    }

    [Theory]
    [InlineData("M0 0L50 0L50 50Z", 1, 3)]
    [InlineData("M0 0L50 0L50 50L0 0Z", 1, 3)]          // draws its last line itself
    [InlineData("M0 0C10 40 40 40 50 0", 1, 2)]
    [InlineData("M0 0Q25 50 50 0", 1, 2)]
    [InlineData("M0 0L50 0L50 50ZM10 5L40 5L40 30Z", 2, 6)]
    [InlineData("M0 25A25 25 0 0 1 50 25A25 25 0 0 1 0 25Z", 1, 8)]
    public void A_path_survives_being_taken_apart(string d, int contours, int points)
    {
        var nodes = Parse(d);
        Assert.Equal((contours, points), (nodes.Contours.Count, nodes.Contours.Sum(c => c.Nodes.Count)));
        using var before = SKPath.ParseSvgPathData(d);
        using var after = nodes.ToPath();
        for (float x = -2.5f; x < 55; x += 5)
            for (float y = -2.5f; y < 55; y += 5) Assert.Equal(before.Contains(x, y), after.Contains(x, y));
    }

    [Theory]
    [InlineData(0, false, 1)]
    [InlineData(35, false, 1)]
    [InlineData(35, true, 1.5f)]
    public void Adding_a_point_changes_nothing_you_can_see(float rotation, bool flip, float stretch)
    {
        var s = FromData("M10 10C40 90 80 -40 120 60L150 20", rotation, flip, stretch);
        var before = Samples(s);
        using var outline = Geometry.Outline(s);
        var nodes = new PathNodes(outline);
        Assert.Equal(1, nodes.Insert(0, 0, .3f));
        using var path = nodes.ToPath();
        Geometry.Reshape(s, s.Clone(), path);
        // Measured to the nearest place on the new outline: distances along a curve are only approximate
        using var changed = Geometry.Outline(s);
        changed.Transform(Geometry.Transform(s));
        var result = new PathNodes(changed);
        foreach (var p in before) Assert.InRange(result.Nearest(p)!.Value.Distance, 0, .05f);
    }

    [Fact]
    public void A_line_bends_through_the_place_it_is_dragged_to()
    {
        foreach (float x in new[] { 30f, 50f, 70f })
        {
            var nodes = Parse("M0 0L100 0");
            var near = nodes.Nearest(new SKPoint(x, 3))!.Value;
            Assert.Equal(3, near.Distance, .01f);
            nodes.Bend(near.Contour, near.Segment, near.T, new SKPoint(5, 40));
            Assert.True(nodes.Nearest(new SKPoint(x + 5, 40))!.Value.Distance < .1f);
            Near(new SKPoint(0, 0), nodes.Contours[0].Nodes[0].P);
            Near(new SKPoint(100, 0), nodes.Contours[0].Nodes[1].P);
        }
    }

    [Fact]
    public void Round_points_stay_round_unless_asked()
    {
        var n = new PathNode(new(50, 50), new(40, 50), new(70, 50));
        n.MoveHandle(true, new(50, 80), keepSmooth: true);
        Near(new(50, 40), n.In);
        n.MoveHandle(true, new(90, 50), keepSmooth: false);
        Near(new(50, 40), n.In);
        Assert.False(n.IsSmooth);
    }

    [Fact]
    public void Corners_become_round_and_back_and_points_can_be_removed()
    {
        var nodes = Parse("M0 0L30 30L60 0");
        nodes.ToggleCorner(0, 1);
        var middle = nodes.Contours[0].Nodes[1];
        Assert.True(middle.IsSmooth);
        Assert.Equal(30, middle.In.Y, .01f);
        nodes.ToggleCorner(0, 1);
        Assert.True(middle.IsCorner);
        nodes.Remove(0, 1);
        Assert.Equal(1, nodes.Contours[0].Segments);
        nodes.Remove(0, 0);
        Assert.Empty(nodes.Contours);
    }

    // ---------- with the mouse ----------

    private sealed class Mouse
    {
        public readonly Editor Editor = new();
        public readonly CanvasView Canvas;
        public Mouse(Shape s)
        {
            Editor.Load(new Document { Shapes = { s } });
            Canvas = new CanvasView { Editor = Editor, Snap = false };
            Editor.SelectionChanged += Canvas.SelectionMoved;
            Editor.Select(s);
        }
        public Shape Shape => Assert.Single(Editor.Doc.Shapes);
        private object? Call(string name, params object[] arguments) =>
            typeof(CanvasView).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(Canvas, arguments);
        private void Set(string name, object value) => typeof(CanvasView).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(Canvas, value);
        public bool Press(SKPoint p, int clicks = 1) { Set("_start", p); Set("_changed", false); return (bool)Call("PressNodes", p, clicks)!; }
        public SKPoint? BendHandle => ((IEnumerable<(int, SKPoint)>)Call("Handles")!).Where(h => h.Item1 == 9).Select(h => (SKPoint?)h.Item2).FirstOrDefault();
        public void DragBend(SKPoint from, SKPoint to)
        {   // what a press on the handle sets up
            Set("_start", from); Set("_changed", false); Set("_grabbed", (0, 0)); Set("_bendAt", .5f);
            Set("_drag", Enum.Parse(typeof(CanvasView).GetNestedType("Drag", BindingFlags.NonPublic)!, "Bend"));
            Call("BeginTransform");
            Call("DragNodes", to, false, false);
        }
        public void Drag(SKPoint from, SKPoint to)
        {
            Assert.True(Press(from));
            Call("DragNodes", new SKPoint((from.X + to.X) / 2, (from.Y + to.Y) / 2), false, false);
            Call("DragNodes", to, false, false);
        }
    }

    private static void OnUiThread(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception e) { error = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new Exception("Failed on the UI thread", error);
    }

    [Fact]
    public void A_drawn_line_is_bent_with_the_mouse_in_one_undo_step() => OnUiThread(() =>
    {
        var line = new Shape { Kind = ShapeKind.Line, X = 100, Y = 100, Width = 200, Height = 0, Stroke = "#000000" };
        var mouse = new Mouse(line);
        Assert.False(mouse.Press(new(150, 100)));    // one click is an ordinary press
        Assert.True(mouse.Press(new(150, 100), 2));
        Assert.True(mouse.Canvas.EditingNodes);
        Assert.False(mouse.Editor.CanUndo);

        mouse.Drag(new(200, 100), new(200, 40));
        Assert.Equal(ShapeKind.Path, mouse.Shape.Kind);
        Assert.Null(mouse.Shape.Fill);
        var samples = Samples(mouse.Shape);
        Near(new(100, 100), samples[0]); Near(new(300, 100), samples[^1]); Near(new(200, 40), samples[10], .5f);
        Assert.Equal((40f, 60f), (MathF.Round(mouse.Shape.Y), MathF.Round(mouse.Shape.Height)));

        mouse.Editor.Undo();
        Assert.Equal(ShapeKind.Line, mouse.Shape.Kind);
        Assert.False(mouse.Editor.CanUndo);
        Assert.True(mouse.Canvas.EditingNodes);
        mouse.Editor.Select();
        Assert.False(mouse.Canvas.EditingNodes);
    });

    [Theory]
    [InlineData(0)]
    [InlineData(120)]
    public void A_selected_line_has_a_handle_that_bends_it_and_back(float height) => OnUiThread(() =>
    {
        var mouse = new Mouse(new Shape { Kind = ShapeKind.Line, X = 100, Y = 100, Width = 200, Height = height, Stroke = "#000000" });
        var middle = new SKPoint(200, 100 + height / 2);
        Near(middle, mouse.BendHandle!.Value);
        Assert.False(mouse.Canvas.EditingNodes);
        mouse.DragBend(middle, new(230, 40));
        Near(new(230, 40), mouse.BendHandle!.Value);
        mouse.DragBend(new(230, 40), new(middle.X, middle.Y + 1));
        using var path = Geometry.Outline(mouse.Shape);
        Assert.True(new PathNodes(path).Contours[0].Nodes.All(n => n.IsCorner));
        mouse.Editor.Undo(); mouse.Editor.Undo();
        Assert.Equal(ShapeKind.Line, mouse.Shape.Kind);
    });

    [Fact]
    public void Only_a_single_line_that_is_long_enough_has_the_bend_handle() => OnUiThread(() =>
    {
        Assert.Null(new Mouse(new Shape { Kind = ShapeKind.Line, Width = 30, Height = 20 }).BendHandle);
        Assert.Null(new Mouse(new Shape { Kind = ShapeKind.Ellipse, Width = 200, Height = 200 }).BendHandle);
        Assert.Null(new Mouse(FromData("M0 0L100 0L100 100")).BendHandle);
        Assert.NotNull(new Mouse(FromData("M0 0C10 90 90 90 100 0")).BendHandle);
    });

    [Theory]
    [InlineData(0, false)]
    [InlineData(50, false)]
    [InlineData(50, true)]
    public void Dragging_a_point_leaves_the_others_where_they_are(float rotation, bool flip) => OnUiThread(() =>
    {
        var mouse = new Mouse(FromData("M100 100L200 120L300 90L380 200", rotation, flip));
        SKPoint[] Points()
        {
            using var path = Geometry.Outline(mouse.Shape);
            var m = Geometry.Transform(mouse.Shape);
            return new PathNodes(path).Contours[0].Nodes.Select(n => m.MapPoint(n.P)).ToArray();
        }
        var before = Points();
        mouse.Canvas.ToggleNodes();
        var to = new SKPoint(before[3].X + 80, before[3].Y - 150);
        mouse.Drag(before[3], to);
        var after = Points();
        for (int i = 0; i < 3; i++) Near(before[i], after[i]);
        Near(to, after[3]);

        Assert.True(mouse.Canvas.NudgeNode(10, 0));
        Near(new(to.X + 10, to.Y), Points()[3]);
        Assert.True(mouse.Canvas.DeleteNode());
        Assert.Equal(3, Points().Length);
        Assert.False(mouse.Canvas.DeleteNode()); // no point is selected any more
    });

    [Fact]
    public void A_bent_line_is_the_same_after_saving()
    {
        var s = FromData("M0 0C10 40 40 40 50 0");
        var back = Document.FromJson(new Document { Shapes = { s } }.ToJson()).Shapes[0];
        Assert.True(s.SameAs(back));
    }
}
