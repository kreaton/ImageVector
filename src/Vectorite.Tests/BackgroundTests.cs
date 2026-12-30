using System.Text.Json.Nodes;
using SkiaSharp;
using Vectorite.Core;

namespace Vectorite.Tests;

public class BackgroundTests
{
    private static Document Graded(bool radial, float angle = 0, string to = "#0000FF") => new()
    {
        Width = 300, Height = 100, Background = "#FF0000", Background2 = to, BackgroundAngle = angle, BackgroundRadial = radial
    };

    private static SKBitmap Draw(Document doc) => SKBitmap.Decode(Raster.Png(doc, 300, 100));

    private static void Near(SKColor expected, SKColor actual, int tolerance = 4)
    {
        foreach (var (e, a) in new[] { (expected.Red, actual.Red), (expected.Green, actual.Green), (expected.Blue, actual.Blue), (expected.Alpha, actual.Alpha) })
            Assert.True(Math.Abs(e - a) <= tolerance, $"Expected {expected}, got {actual}");
    }

    [Fact]
    public void Linear_runs_along_its_angle()
    {
        using var across = Draw(Graded(false));
        Near(SKColors.Red, across.GetPixel(0, 50));
        Near(new SKColor(128, 0, 128), across.GetPixel(150, 5));
        Near(SKColors.Blue, across.GetPixel(299, 50));
        using var down = Draw(Graded(false, 90));
        Near(SKColors.Red, down.GetPixel(150, 0));
        Near(SKColors.Blue, down.GetPixel(150, 99));
    }

    [Fact]
    public void Radial_runs_from_the_centre_to_the_corners()
    {
        using var drawn = Draw(Graded(true));
        Near(SKColors.Red, drawn.GetPixel(150, 50));
        foreach (var (x, y) in new[] { (0, 0), (299, 0), (0, 99), (299, 99) }) Near(SKColors.Blue, drawn.GetPixel(x, y));
        Near(drawn.GetPixel(0, 50), drawn.GetPixel(150, 0)); // follows the shape of the canvas
    }

    [Theory]
    [InlineData(false, 0, "#0000FF")]
    [InlineData(false, 30, "#0000FF")]
    [InlineData(false, 90, "#0000FF00")]
    [InlineData(true, 0, "#0000FF")]
    [InlineData(true, 0, "#0000FF40")]
    public void Saved_svg_has_a_real_gradient_that_looks_the_same_elsewhere(bool radial, float angle, string to)
    {
        var doc = Graded(radial, angle, to);
        doc.Shapes.Add(new Shape { X = 100, Y = 20, Width = 60, Height = 60, Fill2 = "#FFFFFF" }); // has a gradient of its own
        var svg = SvgFile.Write(doc);
        Assert.Contains(radial ? "<radialGradient" : "<linearGradient id=\"bg\"", svg);
        Assert.Equal(doc.ToJson(), SvgFile.Read(svg).ToJson());

        // Drawn from the SVG itself, not from the editable copy inside it.
        using var ours = Draw(doc);
        using var theirs = Draw(new Document { Width = 300, Height = 100, Shapes = { SvgImport.AsGraphic(svg, 300, 100) } });
        for (int x = 2; x < 300; x += 7)
            for (int y = 2; y < 100; y += 7)
                if (x is < 98 or > 162 || y is < 18 or > 82) Near(ours.GetPixel(x, y), theirs.GetPixel(x, y), 6);
    }

    [Fact]
    public void Icons_have_the_gradient_and_png_can_leave_it_out()
    {
        var doc = Graded(false);
        doc.Width = doc.Height = 64;
        using var icon = SKBitmap.Decode(Raster.Ico(doc, [64]));
        Near(SKColors.Red, icon.GetPixel(0, 32), 6);
        Near(SKColors.Blue, icon.GetPixel(63, 32), 6);
        using var without = SKBitmap.Decode(Raster.Png(doc, 64, 64, background: false));
        Assert.Equal(0, without.GetPixel(32, 32).Alpha);
    }

    [Fact]
    public void Undo_redo_and_unsaved_changes_follow_every_setting()
    {
        foreach (var change in new Action<Document>[] { d => d.Background2 = "#00FF00", d => d.BackgroundAngle = 45, d => d.BackgroundRadial = true })
        {
            var editor = new Editor();
            editor.Load(Graded(false));
            var before = editor.Doc.ToJson();
            editor.Apply(() => change(editor.Doc));
            var after = editor.Doc.ToJson();
            Assert.NotEqual(before, after);
            Assert.True(editor.Dirty);
            editor.Undo();
            Assert.Equal(before, editor.Doc.ToJson());
            Assert.False(editor.Dirty);
            editor.Redo();
            Assert.Equal(after, editor.Doc.ToJson());
        }
    }

    [Fact]
    public void Drawings_from_before_gradients_open_unchanged()
    {
        var json = JsonNode.Parse(new Document { Background = "#FF0000" }.ToJson())!.AsObject();
        foreach (var added in new[] { "Background2", "BackgroundAngle", "BackgroundRadial" }) Assert.True(json.Remove(added));
        var doc = Document.FromJson(json.ToJsonString());
        Assert.True(doc.SameAs(new Document { Background = "#FF0000" }));
        Assert.Contains("fill=\"#FF0000\"", SvgFile.Write(doc));
        Assert.DoesNotContain("Gradient", SvgFile.Write(doc));
    }
}
