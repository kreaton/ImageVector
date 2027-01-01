using System.Text;
using SkiaSharp;
using Svg.Skia;

namespace ImageVector.Core;

/// <summary>Draws documents with Skia, for the screen and every export alike.</summary>
public static class Renderer
{
    private static readonly Dictionary<string, object> Payloads = new();
    public static readonly SKSamplingOptions Sampling = new(SKCubicResampler.Mitchell);

    // SVGs must not fetch anything: a drawing somebody sends you could otherwise report that you opened it.
    static Renderer()
    {
        global::Svg.SvgDocument.ResolveExternalImages = global::Svg.ExternalType.None;
        global::Svg.SvgDocument.ResolveExternalElements = global::Svg.ExternalType.None;
        global::Svg.SvgDocument.ResolveExternalXmlEntites = global::Svg.ExternalType.None;
    }

    public static void Draw(SKCanvas canvas, Document doc, bool background = true)
    {
        if (background && Colors.TryParse(doc.Background, out var bg))
        {
            using var paint = new SKPaint { Color = bg };
            if (Colors.TryParse(doc.Background2, out var second))
            {
                paint.Color = SKColors.Black;
                paint.Shader = Gradient(doc.Width, doc.Height, doc.BackgroundAngle, doc.BackgroundRadial, bg, second);
            }
            canvas.DrawRect(SKRect.Create(doc.Width, doc.Height), paint);
        }
        foreach (var s in doc.Shapes) Draw(canvas, s);
    }

    public static SKImage? DecodeImage(string payload)
    {
        if (!Payloads.TryGetValue(payload, out var o))
        {
            var image = SKImage.FromEncodedData(Convert.FromBase64String(payload));
            if (image == null) return null;
            Payloads[payload] = o = image;
        }
        return o as SKImage;
    }

    public static SKSvg? LoadSvg(string source)
    {
        if (!Payloads.TryGetValue(source, out var o))
        {
            var svg = new SKSvg();
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(source));
            if (svg.Load(stream) == null) return null;
            Payloads[source] = o = svg;
        }
        return o as SKSvg;
    }

    /// <summary>How far a radial gradient goes in a 1 x 1 square: to the corners, or for an ellipse, which has none, to the edge.</summary>
    public static float RadialReach(bool ellipse) => ellipse ? .5f : .707107f;

    private static SKShader Gradient(float width, float height, float angle, bool radial, SKColor from, SKColor to, bool ellipse = false)
    {
        var colors = new[] { from, to };
        // Radial: made in a 1 x 1 square and stretched to the box. SvgFile writes the same.
        if (radial) return SKShader.CreateRadialGradient(new SKPoint(.5f, .5f), RadialReach(ellipse), colors, null, SKShaderTileMode.Clamp, SKMatrix.CreateScale(width, height));
        var (a, b) = GradientLine(width, height, angle);
        return SKShader.CreateLinearGradient(a, b, colors, null, SKShaderTileMode.Clamp);
    }

    /// <summary>Gradient end points across a box: the shape's, or the canvas for the background.</summary>
    public static (SKPoint, SKPoint) GradientLine(float width, float height, float angle)
    {
        double a = angle * Math.PI / 180;
        float dx = (float)Math.Cos(a), dy = (float)Math.Sin(a);
        float half = (Math.Abs(dx) * width + Math.Abs(dy) * height) / 2;
        var c = new SKPoint(width / 2, height / 2);
        return (new SKPoint(c.X - dx * half, c.Y - dy * half), new SKPoint(c.X + dx * half, c.Y + dy * half));
    }

    public static void Draw(SKCanvas canvas, Shape s)
    {
        if (s.Opacity <= 0) return;
        int save = canvas.Save();
        var m = Geometry.Transform(s);
        canvas.Concat(in m);
        if (s.Opacity < 1)
        {
            using var layer = new SKPaint { Color = SKColors.Black.WithAlpha((byte)(s.Opacity * 255)) };
            canvas.SaveLayer(layer);
        }

        if (s.Kind == ShapeKind.Image)
        {
            if (s.Payload != null && DecodeImage(s.Payload) is { } image)
            {
                using var p = new SKPaint { IsAntialias = true };
                canvas.DrawImage(image, SKRect.Create(s.Width, s.Height), Sampling, p);
            }
        }
        else if (s.Kind == ShapeKind.Svg)
        {
            if (s.Payload != null && LoadSvg(s.Payload)?.Picture is { } picture)
            {
                var c = picture.CullRect;
                if (c.Width > 0 && c.Height > 0)
                {
                    canvas.Scale(s.Width / c.Width, s.Height / c.Height);
                    canvas.Translate(-c.Left, -c.Top);
                    canvas.DrawPicture(picture);
                }
            }
        }
        else DrawVector(canvas, s);
        canvas.RestoreToCount(save);
    }

    private static void DrawVector(SKCanvas canvas, Shape s)
    {
        var pieces = Geometry.Pieces(s);
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        bool hasFill = s.Kind != ShapeKind.Line && Colors.TryParse(s.Fill, out var fc);
        fill.Color = Colors.Parse(s.Fill);
        if (hasFill && Colors.TryParse(s.Fill2, out var second))
        {
            fill.Color = SKColors.Black;
            fill.Shader = Gradient(s.Width, s.Height, s.GradientAngle, s.GradientRadial, Colors.Parse(s.Fill), second, s.Kind == ShapeKind.Ellipse);
        }

        using var dash = s.Dash == null ? null : SKPathEffect.CreateDash(s.Dash, s.DashOffset);
        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = s.StrokeWidth,
            Color = Colors.Parse(s.Stroke), StrokeJoin = s.StrokeJoin, StrokeCap = s.StrokeCap,
            StrokeMiter = s.MiterLimit, PathEffect = dash
        };
        bool hasStroke = s.Stroke != null && s.StrokeWidth > 0;

        // Text outlines are drawn behind the letters so thick outlines don't eat into them.
        bool strokeFirst = s.Kind == ShapeKind.Text;
        if (hasStroke && strokeFirst)
            foreach (var p in pieces.Where(p => p.Path != null)) canvas.DrawPath(p.Path, stroke);

        foreach (var p in pieces)
        {
            if (p.Image != null)
            {
                using var ip = new SKPaint { IsAntialias = true };
                canvas.DrawImage(p.Image, p.Rect, Sampling, ip);
            }
            else if (p.Color is { } color)
            {
                using var layer = new SKPaint { IsAntialias = true, Color = color };
                canvas.DrawPath(p.Path, layer);
            }
            else if (hasFill) canvas.DrawPath(p.Path, fill);
        }

        if (hasStroke && !strokeFirst)
            foreach (var p in pieces) canvas.DrawPath(p.Path, stroke);
    }
}
