using System.Text.Json.Nodes;
using SkiaSharp;
using ImageVector.Core;

namespace ImageVector.Tests;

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
    public void Every_direction_is_recognised_again()
    {
        foreach (var direction in GradientDirection.All.Where(d => d != GradientDirection.Custom))
        {
            var doc = Graded(direction.Radial, direction.Angle ?? 0);
            doc.Shapes.Add(new Shape { Fill2 = "#FFFFFF", GradientRadial = direction.Radial, GradientAngle = direction.Angle ?? 0 });
            var read = SvgFile.Read(SvgFile.Write(doc));
            Assert.Equal(direction, GradientDirection.Of(read.BackgroundAngle, read.BackgroundRadial));
            Assert.Equal(direction, GradientDirection.Of(read.Shapes[0].GradientAngle, read.Shapes[0].GradientRadial));
        }
    }

    [Theory]
    [InlineData(0, "Left to right")]
    [InlineData(-90, "Bottom to top")]
    [InlineData(360, "Left to right")]
    [InlineData(-315, "To bottom right")]
    [InlineData(44.5f, "Custom angle")]
    public void Angles_get_their_name(float angle, string name) =>
        Assert.Equal(name, GradientDirection.Of(angle, false).Name);

    [Theory]
    [InlineData("Left to right", 0, 50, 299, 50)]
    [InlineData("Right to left", 299, 50, 0, 50)]
    [InlineData("Top to bottom", 150, 0, 150, 99)]
    [InlineData("Bottom to top", 150, 99, 150, 0)]
    [InlineData("To bottom right", 0, 0, 299, 99)]
    [InlineData("To bottom left", 299, 0, 0, 99)]
    [InlineData("To top right", 0, 99, 299, 0)]
    [InlineData("To top left", 299, 99, 0, 0)]
    [InlineData("Circle", 150, 50, 299, 99)]
    public void Directions_go_where_they_say(string name, int fromX, int fromY, int toX, int toY)
    {
        var direction = GradientDirection.All.Single(d => d.Name == name);
        var background = Graded(direction.Radial, direction.Angle ?? 0);
        // A rectangle over the whole canvas goes the same way.
        var shape = new Document { Width = 300, Height = 100, Shapes = { new Shape
        {
            Width = 300, Height = 100, Fill = "#FF0000", Fill2 = "#0000FF", GradientAngle = direction.Angle ?? 0, GradientRadial = direction.Radial
        } } };
        foreach (var doc in new[] { background, shape })
        {
            using var drawn = Draw(doc);
            Near(SKColors.Red, drawn.GetPixel(fromX, fromY));
            Near(SKColors.Blue, drawn.GetPixel(toX, toY));
        }
    }

    [Fact]
    public void A_circle_in_an_ellipse_reaches_its_edge()
    {
        using var drawn = Draw(new Document { Width = 300, Height = 100, Shapes = { new Shape
        {
            Kind = ShapeKind.Ellipse, Width = 300, Height = 100, Fill = "#FF0000", Fill2 = "#0000FF", GradientRadial = true
        } } });
        Near(SKColors.Red, drawn.GetPixel(150, 50));
        Near(SKColors.Blue, drawn.GetPixel(297, 50), 8);
    }

    [Theory]
    [InlineData(ShapeKind.Rectangle)]
    [InlineData(ShapeKind.Ellipse)]
    [InlineData(ShapeKind.Star)] // its outline is smaller than its box
    [InlineData(ShapeKind.Text)]
    public void Shapes_with_a_circle_look_the_same_in_svg(ShapeKind kind)
    {
        var doc = new Document { Width = 300, Height = 100, Background = "#FFFFFF", Shapes = { new Shape
        {
            Kind = kind, Text = "Hi", X = 60, Y = 10, Width = 180, Height = 80, Rotation = 10, Fill = "#FF0000", Fill2 = "#0000FF", GradientRadial = true
        } } };
        var svg = SvgFile.Write(doc);
        Assert.Contains("<radialGradient id=\"g0\"", svg);
        using var ours = Draw(doc);
        using var theirs = Draw(new Document { Width = 300, Height = 100, Shapes = { SvgImport.AsGraphic(svg, 300, 100) } });
        int inside = 0, different = 0;
        for (int x = 0; x < 300; x++)
            for (int y = 0; y < 100; y++)
            {
                SKColor a = ours.GetPixel(x, y), b = theirs.GetPixel(x, y);
                if (a.Green < 10) inside++; // the gradient itself has no green, the white around it does
                if (Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green) + Math.Abs(a.Blue - b.Blue) > 24) different++;
            }
        Assert.True(inside > 1000, $"{inside} pixels inside");
        Assert.InRange(different, 0, inside / 50); // edges may be smoothed a little differently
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
