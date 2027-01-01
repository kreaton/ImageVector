using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using SkiaSharp;

namespace ImageVector.Core;

/// <summary>What a shape is. Saved by name, so never rename a kind.</summary>
public enum ShapeKind { Rectangle, Ellipse, Line, Triangle, Polygon, Star, Heart, Arrow, Path, Text, Image, Svg }

/// <summary>One object on the canvas. X/Y/Width/Height is the unrotated box; rotation is about its centre.</summary>
public sealed class Shape
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>The layer's name. Null for text that was never renamed, which shows its text instead.</summary>
    public string? Name { get; set; }
    public ShapeKind Kind { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Width { get; set; }
    public float Height { get; set; }
    public float Rotation { get; set; }
    public bool FlipX { get; set; }
    public bool FlipY { get; set; }

    /// <summary>"#RRGGBB" or "#RRGGBBAA"; null means no fill.</summary>
    public string? Fill { get; set; } = "#2563EB";
    public string? Fill2 { get; set; }          // set => gradient Fill -> Fill2
    public float GradientAngle { get; set; } = 90;
    public bool GradientRadial { get; set; }    // from the centre outwards; the angle is not used
    public string? Stroke { get; set; }
    public float StrokeWidth { get; set; } = 4;
    // Outlines drawn here are round and solid; imported ones keep the look they had.
    public SKStrokeCap StrokeCap { get; set; } = SKStrokeCap.Round;
    public SKStrokeJoin StrokeJoin { get; set; } = SKStrokeJoin.Round;
    public float MiterLimit { get; set; } = 4;
    public float[]? Dash { get; set; }          // lengths of dash, gap, dash, gap, ...; replaced, never changed in place
    public float DashOffset { get; set; }
    public float Opacity { get; set; } = 1;

    public float CornerRadius { get; set; }
    public int Sides { get; set; } = 6;         // polygon sides / star points
    public float InnerRatio { get; set; } = 0.5f;
    public float ArrowHead { get; set; } = 0.9f;  // length of the arrow head, relative to the height
    public float ArrowShaft { get; set; } = 0.4f; // thickness of the shaft, relative to the height

    public string Text { get; set; } = "";
    public string FontFamily { get; set; } = "Segoe UI";
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public float LetterSpacing { get; set; }    // percent of font size
    public bool SingleColor { get; set; }       // draw emoji as one-colour silhouettes

    public string PathData { get; set; } = "";  // SVG path data in its own units
    public float PathWidth { get; set; }        // size of those units
    public float PathHeight { get; set; }
    public bool EvenOdd { get; set; }

    public string? Payload { get; set; }        // base64 PNG (Image) or SVG source (Svg)
    public string? GroupId { get; set; }

    [JsonIgnore] public float CenterX => X + Width / 2;
    [JsonIgnore] public float CenterY => Y + Height / 2;

    public Shape Clone() => (Shape)MemberwiseClone();

    private static readonly PropertyInfo[] Stored = typeof(Shape).GetProperties().Where(p => p.CanWrite).ToArray();

    /// <summary>True if everything that is saved is equal. Cheap for a clone's pictures, as it shares their text.</summary>
    public bool SameAs(Shape other) => Stored.All(p => Equals(p.GetValue(this), p.GetValue(other)));

    [JsonIgnore]
    public string DisplayName => Name ?? (Kind == ShapeKind.Text
        ? "Text: " + (Text.Length > 18 ? Text[..Cut(Text, 18)] + "…" : Text).Replace('\n', ' ')
        : KindName);

    [JsonIgnore]
    public string KindName => Kind switch
    {
        ShapeKind.Svg => "SVG graphic",
        ShapeKind.Rectangle when CornerRadius > 0 => "Rounded rectangle",
        _ => Kind.ToString()
    };

    private static int Cut(string s, int n) => char.IsHighSurrogate(s[n - 1]) ? n - 1 : n;
}

/// <summary>A drawing: the canvas and its shapes, from the lowest to the topmost.</summary>
public sealed class Document
{
    public float Width { get; set; } = 512;
    public float Height { get; set; } = 512;
    public string? Background { get; set; }     // null = transparent
    public string? Background2 { get; set; }    // set => gradient Background -> Background2
    public float BackgroundAngle { get; set; } = 90;
    public bool BackgroundRadial { get; set; }  // from the centre to the corners; the angle is not used
    public List<Shape> Shapes { get; set; } = new();

    /// <summary>Set by the SVG import when gradients were replaced by a single colour.</summary>
    [JsonIgnore] public bool GradientsFlattened { get; set; }

    /// <summary>Set by the SVG import when the file links to pictures elsewhere, which are not fetched.</summary>
    [JsonIgnore] public bool LinksBlocked { get; set; }

    private static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() } };

    public Document Clone() => new()
    {
        Width = Width, Height = Height, Background = Background,
        Background2 = Background2, BackgroundAngle = BackgroundAngle, BackgroundRadial = BackgroundRadial,
        Shapes = Shapes.Select(s => s.Clone()).ToList()
    };

    public bool SameAs(Document other) =>
        Width == other.Width && Height == other.Height && Background == other.Background &&
        Background2 == other.Background2 && BackgroundAngle == other.BackgroundAngle && BackgroundRadial == other.BackgroundRadial &&
        Shapes.Count == other.Shapes.Count && Shapes.Zip(other.Shapes).All(x => x.First.SameAs(x.Second));

    /// <summary>
    /// Gives shapes that are new to the drawing their names: "Rectangle 1", "Rectangle 2" and so on. A copy whose
    /// name is taken gets the next number. Text keeps showing its text until it is renamed.
    /// </summary>
    public void NameNew(IReadOnlyCollection<Shape> added)
    {
        var fresh = added.ToHashSet();
        var taken = new HashSet<string>();
        var highest = new Dictionary<string, int>();
        void Use(string name)
        {
            taken.Add(name);
            var (stem, number) = SplitName(name);
            highest[stem] = Math.Max(highest.GetValueOrDefault(stem), number);
        }
        foreach (var s in Shapes) if (s.Name != null && !fresh.Contains(s)) Use(s.Name);
        foreach (var s in added)
        {
            if (s.Name == null && s.Kind == ShapeKind.Text) continue;
            if (s.Name == null || taken.Contains(s.Name))
            {
                var stem = s.Name == null ? s.KindName : SplitName(s.Name).Stem;
                s.Name = $"{stem} {highest.GetValueOrDefault(stem) + 1}";
            }
            Use(s.Name);
        }
    }

    // "Hull 3" is number 3 of "Hull"; a plain "Hull" counts as the first.
    private static (string Stem, int Number) SplitName(string name)
    {
        int space = name.LastIndexOf(' ');
        return space > 0 && int.TryParse(name.AsSpan(space + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n < int.MaxValue
            ? (name[..space], n) : (name, 1);
    }

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static Document FromJson(string json)
    {
        var d = JsonSerializer.Deserialize<Document>(json, Options) ?? throw new InvalidDataException("Empty document.");
        d.Width = Math.Clamp(d.Width, 1, 16384);
        d.Height = Math.Clamp(d.Height, 1, 16384);
        return d;
    }
}
