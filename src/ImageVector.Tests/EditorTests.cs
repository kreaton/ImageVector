using System.Reflection;
using SkiaSharp;
using ImageVector.Core;

namespace ImageVector.Tests;

public class EditorTests
{
    private static Editor WithShape(out Shape shape)
    {
        var editor = new Editor();
        shape = new Shape { X = 10, Y = 10, Width = 50, Height = 50 };
        editor.Load(new Document { Shapes = { shape } });
        return editor;
    }

    /// <summary>WPF controls only work on an STA thread.</summary>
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
    public void Pressing_a_shape_keeps_redo_and_dragging_it_is_one_undo_step() => OnUiThread(() =>
    {
        var editor = WithShape(out var shape);
        editor.Apply(() => shape.X = 99);
        editor.Undo();
        editor.Select(editor.Doc.Shapes[0]);
        var canvas = new CanvasView { Editor = editor, Snap = false };
        void Call(string name, params object[] arguments) =>
            typeof(CanvasView).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(canvas, arguments);

        Call("BeginTransform");
        Call("Move", new SKPoint(1, 1), false); // too short to count as a drag
        editor.Redo();
        Assert.Equal(99, editor.Doc.Shapes[0].X);

        editor.Undo();
        Call("BeginTransform");
        Call("Move", new SKPoint(20, 0), false);
        Call("Move", new SKPoint(30, 0), false);
        Assert.Equal(40, editor.Doc.Shapes[0].X);
        editor.Undo();
        Assert.Equal(10, editor.Doc.Shapes[0].X);
    });

    [Fact]
    public void Undo_and_redo_are_offered_only_when_there_is_something_to_do()
    {
        var editor = WithShape(out var shape);
        void Expect(bool undo, bool redo) => Assert.Equal((undo, redo), (editor.CanUndo, editor.CanRedo));
        Expect(false, false);
        editor.Apply(() => shape.X = 99);
        Expect(true, false);
        editor.Undo();
        Expect(false, true);
        editor.Redo();
        Expect(true, false);
        editor.Load(new Document());
        Expect(false, false);
    }

    [Fact]
    public void Dirty_follows_changes_undo_and_saving()
    {
        var editor = WithShape(out var shape);
        Assert.False(editor.Dirty);
        editor.Apply(() => shape.Fill = "#FF0000");
        Assert.True(editor.Dirty);
        editor.Undo();
        Assert.False(editor.Dirty);
        editor.Redo();
        editor.MarkSaved();
        Assert.False(editor.Dirty);
        editor.Apply(() => editor.Doc.Background = "#FFFFFF");
        Assert.True(editor.Dirty);
        editor.Load(new Document(), saved: false);
        Assert.True(editor.Dirty);
    }

    [Fact]
    public void Every_saved_property_counts_as_a_change()
    {
        foreach (var p in typeof(Shape).GetProperties().Where(p => p.CanWrite))
        {
            Shape a = new(), b = a.Clone();
            Assert.True(a.SameAs(b));
            object? value = p.GetValue(b);
            p.SetValue(b, p.PropertyType switch
            {
                var t when t == typeof(string) => value + "x",
                var t when t == typeof(float) => (float)value! + 1,
                var t when t == typeof(int) => (int)value! + 1,
                var t when t == typeof(bool) => !(bool)value!,
                var t when t == typeof(float[]) => new float[] { 1, 2 },
                var t when t.IsEnum => Enum.GetValues(t).Cast<object>().First(x => !x.Equals(value)),
                _ => throw new NotSupportedException(p.Name)
            });
            Assert.False(a.SameAs(b), p.Name);
        }
    }

    [Fact]
    public void Any_text_can_be_drawn_and_saved()
    {
        // Not InlineData: attributes can't hold half an emoji, the compiler replaces it.
        foreach (var text in new[] { "a\uD83D", "\uDE00b", "", "😀 ok" })
        {
            var doc = new Document { Shapes = { new Shape { Kind = ShapeKind.Text, Text = text, Width = 50, Height = 50 } } };
            Assert.NotEmpty(Raster.Png(doc, 32, 32));
            Assert.Single(SvgFile.Read(SvgFile.Write(doc)).Shapes);
        }
    }

    [Fact]
    public void Joining_makes_one_shape_in_the_style_of_the_lowest_and_leaves_lines_alone()
    {
        var editor = new Editor();
        editor.Load(new Document
        {
            Width = 100, Height = 100,
            Shapes =
            {
                new Shape { X = 0, Y = 0, Width = 20, Height = 20, Fill = "#FF0000" },
                new Shape { X = 10, Y = 10, Width = 20, Height = 20, Fill = "#00FF00", Kind = ShapeKind.Ellipse },
                new Shape { Kind = ShapeKind.Line, X = 0, Y = 90, Width = 50, Height = 0, Stroke = "#000000" },
                new Shape { X = 70, Y = 70, Width = 20, Height = 20, Fill = "#0000FF" }, // touches neither
            }
        });
        var before = editor.Doc.Clone();
        editor.Select([.. editor.Doc.Shapes]);

        Assert.True(editor.Combine(SKPathOp.Union));

        Assert.Equal(new[] { ShapeKind.Path, ShapeKind.Line }, editor.Doc.Shapes.Select(s => s.Kind));
        var joined = Assert.Single(editor.Selected);
        Assert.Equal("#FF0000", joined.Fill);
        Assert.Equal((0f, 0f, 90f, 90f), (joined.X, joined.Y, joined.Width, joined.Height));
        using var image = SKBitmap.Decode(Raster.Png(SvgFile.Read(SvgFile.Write(editor.Doc)), 100, 100));
        foreach (var (x, y) in new[] { (5, 5), (25, 20), (80, 80) }) Assert.Equal(new SKColor(255, 0, 0), image.GetPixel(x, y));
        Assert.Equal(0, image.GetPixel(50, 50).Alpha);

        editor.Undo();
        Assert.True(editor.Doc.SameAs(before));
    }

    [Fact]
    public void Joining_needs_two_shapes_with_an_area()
    {
        var editor = WithShape(out var shape);
        editor.Add(new Shape { Kind = ShapeKind.Line, Width = 50 });
        editor.Select([.. editor.Doc.Shapes]);
        Assert.False(editor.Combine(SKPathOp.Union));
        Assert.Equal(2, editor.Doc.Shapes.Count);
    }
}
