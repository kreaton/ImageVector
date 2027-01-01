using SkiaSharp;

namespace ImageVector.Core;

/// <summary>A point of a path with the handles that bend the line before and after it. A handle at the point itself does nothing.</summary>
public sealed class PathNode(SKPoint p, SKPoint before, SKPoint after)
{
    public SKPoint P = p, In = before, Out = after;

    public PathNode(SKPoint p) : this(p, p, p) { }

    public bool IsCorner => In == P && Out == P;

    /// <summary>The line goes through without a kink: the handles are opposite each other.</summary>
    public bool IsSmooth
    {
        get
        {
            SKPoint a = P - In, b = Out - P;
            float size = a.Length * b.Length;
            return size > 0 && a.X * b.X + a.Y * b.Y > size * .9995f;
        }
    }

    public void MoveTo(SKPoint p) { var d = p - P; P = p; In += d; Out += d; }

    /// <summary>Moves one handle. At a smooth point the other one turns with it, keeping its length.</summary>
    public void MoveHandle(bool outgoing, SKPoint to, bool keepSmooth)
    {
        bool smooth = keepSmooth && IsSmooth;
        if (outgoing) Out = to; else In = to;
        var direction = to - P;
        if (!smooth || direction.Length < .0001f) return;
        float k = SKPoint.Distance(outgoing ? In : Out, P) / direction.Length;
        var other = new SKPoint(P.X - direction.X * k, P.Y - direction.Y * k);
        if (outgoing) In = other; else Out = other;
    }
}

/// <summary>One unbroken line of a path.</summary>
public sealed class PathContour
{
    public List<PathNode> Nodes { get; init; } = new();
    public bool Closed { get; set; }

    /// <summary>The number of lines between points. Line i runs from point i to the next one.</summary>
    public int Segments => Closed && Nodes.Count > 1 ? Nodes.Count : Nodes.Count - 1;
    public PathNode End(int segment) => Nodes[(segment + 1) % Nodes.Count];
}

/// <summary>A path as points and handles, so that its curves can be changed.</summary>
public sealed class PathNodes
{
    public List<PathContour> Contours { get; } = new();

    public PathNodes(SKPath path)
    {
        using var it = path.CreateRawIterator();
        var p = new SKPoint[4];
        PathContour? c = null;
        void Curve(SKPoint a, SKPoint b, SKPoint end)
        {
            c!.Nodes[^1].Out = a;
            c.Nodes.Add(new PathNode(end, b, end));
        }
        void Quad(SKPoint from, SKPoint control, SKPoint end) => Curve(Mix(from, control, 2 / 3f), Mix(end, control, 2 / 3f), end);
        for (var verb = it.Next(p); verb != SKPathVerb.Done; verb = it.Next(p))
        {
            if (verb == SKPathVerb.Move) { Contours.Add(c = new PathContour { Nodes = { new PathNode(p[0]) } }); continue; }
            if (c == null) continue;
            if (verb == SKPathVerb.Close)
            {
                // Some paths draw the last line back to the start themselves.
                if (c.Nodes.Count > 1 && SKPoint.Distance(c.Nodes[0].P, c.Nodes[^1].P) < .001f)
                {
                    c.Nodes[0].In = c.Nodes[^1].In;
                    c.Nodes.RemoveAt(c.Nodes.Count - 1);
                }
                c.Closed = true;
                continue;
            }
            // Without a new start, a path goes on from where the last closed line began.
            if (c.Closed) Contours.Add(c = new PathContour { Nodes = { new PathNode(p[0]) } });
            switch (verb)
            {
                case SKPathVerb.Line: c.Nodes.Add(new PathNode(p[1])); break;
                case SKPathVerb.Quad: Quad(p[0], p[1], p[2]); break;
                case SKPathVerb.Cubic: Curve(p[1], p[2], p[3]); break;
                case SKPathVerb.Conic:
                    var quads = SKPath.ConvertConicToQuads(p[0], p[1], p[2], it.ConicWeight(), 1);
                    for (int i = 0; i + 2 < quads.Length; i += 2) Quad(quads[i], quads[i + 1], quads[i + 2]);
                    break;
            }
        }
    }

    public SKPath ToPath()
    {
        var path = new SKPath();
        foreach (var c in Contours)
        {
            path.MoveTo(c.Nodes[0].P);
            for (int i = 0; i < c.Segments; i++)
            {
                PathNode a = c.Nodes[i], b = c.End(i);
                bool closing = i == c.Nodes.Count - 1;
                if (a.Out != a.P || b.In != b.P) path.CubicTo(a.Out, b.In, b.P);
                else if (!closing) path.LineTo(b.P); // closing the path draws the last straight line
            }
            if (c.Closed) path.Close();
        }
        return path;
    }

    private static SKPoint Mix(SKPoint a, SKPoint b, float t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    private static SKPoint At(PathNode a, PathNode b, float t)
    {
        SKPoint ab = Mix(a.P, a.Out, t), bc = Mix(a.Out, b.In, t), cd = Mix(b.In, b.P, t);
        return Mix(Mix(ab, bc, t), Mix(bc, cd, t), t);
    }

    /// <summary>The place on the lines nearest to a point: which line, how far along it (0-1), and the distance.</summary>
    public (int Contour, int Segment, float T, float Distance)? Nearest(SKPoint p)
    {
        (int, int, float, float Distance)? best = null;
        for (int ci = 0; ci < Contours.Count; ci++)
            for (int i = 0; i < Contours[ci].Segments; i++)
            {
                PathNode a = Contours[ci].Nodes[i], b = Contours[ci].End(i);
                float t = 0, step = 1 / 32f;
                for (int k = 1; k <= 32; k++)
                    if (SKPoint.Distance(At(a, b, k * step), p) < SKPoint.Distance(At(a, b, t), p)) t = k * step;
                for (; step > .0001f; step /= 2)
                    foreach (float near in new[] { t - step, t + step })
                        if (near is >= 0 and <= 1 && SKPoint.Distance(At(a, b, near), p) < SKPoint.Distance(At(a, b, t), p)) t = near;
                float distance = SKPoint.Distance(At(a, b, t), p);
                if (best is not { } found || distance < found.Distance) best = (ci, i, t, distance);
            }
        return best;
    }

    /// <summary>The middle of a path that is a single open line, straight or bent; null for any other path.</summary>
    public SKPoint? Middle => Contours is [{ Closed: false, Nodes: [var a, var b] }] ? At(a, b, .5f) : null;

    /// <summary>Makes a single line straight if its middle is this close to where it would then be.</summary>
    public void Straighten(float within)
    {
        if (Middle is not { } middle) return;
        PathNode a = Contours[0].Nodes[0], b = Contours[0].Nodes[1];
        var along = b.P - a.P;
        if (along.Length < .001f || Math.Abs(along.X * (middle.Y - a.P.Y) - along.Y * (middle.X - a.P.X)) / along.Length > within) return;
        a.Out = a.P; b.In = b.P;
    }

    /// <summary>Pulls a line at the place <paramref name="t"/>, so that it bends and that place follows. Its ends stay.</summary>
    public void Bend(int contour, int segment, float t, SKPoint by)
    {
        PathNode a = Contours[contour].Nodes[segment], b = Contours[contour].End(segment);
        SKPoint first = a.Out, second = b.In;
        if (a.Out == a.P && b.In == b.P)
        {   // a straight line gets handles on it first; they also make t run evenly along it
            if (a.P != b.P) t = Math.Clamp(ProjectT(a, b, t), 0, 1);
            (first, second) = (Mix(a.P, b.P, 1 / 3f), Mix(a.P, b.P, 2 / 3f));
        }
        t = Math.Clamp(t, .1f, .9f); // near an end the handles would have to move very far
        float k = 1 / (3 * t * (1 - t));
        var move = new SKPoint(by.X * k, by.Y * k);
        a.MoveHandle(true, first + move, keepSmooth: true);
        b.MoveHandle(false, second + move, keepSmooth: true);
    }

    // How far along a straight line the place t of its curve is.
    private static float ProjectT(PathNode a, PathNode b, float t) =>
        SKPoint.Distance(a.P, At(a, b, t)) / SKPoint.Distance(a.P, b.P);

    /// <summary>Adds a point on a line without changing its form. Returns the number of the new point.</summary>
    public int Insert(int contour, int segment, float t)
    {
        var c = Contours[contour];
        PathNode a = c.Nodes[segment], b = c.End(segment);
        PathNode added;
        if (a.Out == a.P && b.In == b.P) added = new PathNode(At(a, b, t));
        else
        {
            SKPoint ab = Mix(a.P, a.Out, t), bc = Mix(a.Out, b.In, t), cd = Mix(b.In, b.P, t);
            SKPoint before = Mix(ab, bc, t), after = Mix(bc, cd, t);
            added = new PathNode(Mix(before, after, t), before, after);
            a.Out = ab; b.In = cd;
        }
        c.Nodes.Insert(segment + 1, added);
        return segment + 1;
    }

    /// <summary>Removes a point; what is left of a line with a single point goes too.</summary>
    public void Remove(int contour, int node)
    {
        var c = Contours[contour];
        c.Nodes.RemoveAt(node);
        if (c.Nodes.Count < 2) { Contours.RemoveAt(contour); return; }
        if (c.Closed) return;
        c.Nodes[0].In = c.Nodes[0].P; // an end has no line on its other side
        c.Nodes[^1].Out = c.Nodes[^1].P;
    }

    /// <summary>Makes a corner round, or a point with handles a corner.</summary>
    public void ToggleCorner(int contour, int node)
    {
        var c = Contours[contour];
        var n = c.Nodes[node];
        if (!n.IsCorner) { n.In = n.Out = n.P; return; }
        int last = c.Nodes.Count - 1;
        var before = node > 0 ? c.Nodes[node - 1] : c.Closed ? c.Nodes[last] : null;
        var after = node < last ? c.Nodes[node + 1] : c.Closed ? c.Nodes[0] : null;
        var direction = (after ?? n).P - (before ?? n).P;
        if (direction.Length < .0001f) return;
        SKPoint Along(PathNode to, int sign)
        {
            float k = sign * SKPoint.Distance(to.P, n.P) / 3 / direction.Length;
            return new SKPoint(n.P.X + direction.X * k, n.P.Y + direction.Y * k);
        }
        if (before != null) n.In = Along(before, -1);
        if (after != null) n.Out = Along(after, 1);
    }
}
