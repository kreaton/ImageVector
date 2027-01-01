using System.Windows;
using System.Windows.Media;
using ImageVector.Core;

namespace ImageVector;

/// <summary>A choice in the Direction list of a background or a shape. Only the angle and "radial" are saved, never the name.</summary>
public sealed record GradientDirection(string Name, float? Angle, bool Radial = false)
{
    public static readonly GradientDirection Custom = new("Custom angle", null);

    public static readonly IReadOnlyList<GradientDirection> All =
    [
        new("Left to right", 0), new("Right to left", 180), new("Top to bottom", 90), new("Bottom to top", 270),
        new("To bottom right", 45), new("To bottom left", 135), new("To top right", 315), new("To top left", 225),
        new("Circle", null, Radial: true), Custom
    ];

    /// <summary>The direction for saved settings: a named one if its angle matches, so -90 is "Bottom to top".</summary>
    public static GradientDirection Of(float angle, bool radial)
    {
        if (radial) return All.First(d => d.Radial);
        angle = (angle % 360 + 360) % 360;
        return All.FirstOrDefault(d => d.Angle == angle) ?? Custom;
    }

    /// <summary>A small sample for the list, dark where the gradient starts. Custom has none.</summary>
    public Brush? Preview { get; } = MakePreview(Angle, Radial);

    private static Brush? MakePreview(float? angle, bool radial)
    {
        Color from = Color.FromRgb(0x1E, 0x40, 0xAF), to = Color.FromRgb(0xDB, 0xEA, 0xFE);
        Brush brush;
        if (radial) brush = new RadialGradientBrush(from, to);
        else if (angle is { } a)
        {
            var (start, end) = Renderer.GradientLine(1, 1, a);
            brush = new LinearGradientBrush(from, to, new Point(start.X, start.Y), new Point(end.X, end.Y));
        }
        else return null;
        brush.Freeze();
        return brush;
    }

    public override string ToString() => Name; // what screen readers say, and what typing in the list finds
}
