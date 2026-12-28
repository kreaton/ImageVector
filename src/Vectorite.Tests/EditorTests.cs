using System.Reflection;
using SkiaSharp;
using Vectorite.Core;

namespace Vectorite.Tests;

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
}
