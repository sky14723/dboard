using System.Numerics;

namespace DBoard;

/// <summary>
/// Optional "straighten shapes": a finished pen stroke that looks like a line, triangle, rectangle
/// or ellipse is redrawn as a clean one. It stays an ordinary stroke (same color, width and pen),
/// so it can be erased, selected and undone like any other.
/// </summary>
internal sealed partial class BoardInk
{
    public bool ShapeRecognition { get; set; }

    internal static List<Vector2>? Recognize(List<Vector2> points)
    {
        if (points.Count < 6) return null;
        float length = 0;
        for (int i = 1; i < points.Count; i++) length += Vector2.Distance(points[i - 1], points[i]);
        if (length < 40) return null;

        Vector2 min = points[0], max = points[0];
        foreach (var p in points)
        {
            min = Vector2.Min(min, p);
            max = Vector2.Max(max, p);
        }

        float diagonal = Vector2.Distance(min, max);
        Vector2 start = points[0], end = points[^1];

        // Straight line: the ends are nearly as far apart as the path is long, and nothing bulges.
        float chord = Vector2.Distance(start, end);
        if (chord > length * .9f && points.Max(p => DistanceToSegment(p, start, end)) < Math.Max(6, length * .06f))
            return [start, end];

        // Everything else must be a closed loop.
        if (chord > Math.Max(24, diagonal * .25f)) return null;

        var loop = new List<Vector2>(points) { start };
        var corners = Simplify(loop, diagonal * .07f);
        if (corners.Count > 1 && Vector2.Distance(corners[0], corners[^1]) < diagonal * .25f) corners.RemoveAt(corners.Count - 1);
        DropStraightCorners(corners);

        if (corners.Count == 3) return [corners[0], corners[1], corners[2], corners[0]];
        if (corners.Count == 4 && RightAngles(corners))
        {
            // A nearly level rectangle snaps to the axes; a tilted one keeps its corners.
            var edge = corners[1] - corners[0];
            float angle = MathF.Abs(MathF.Atan2(edge.Y, edge.X) * 180 / MathF.PI) % 90;
            if (angle < 12 || angle > 78)
                return [min, new Vector2(max.X, min.Y), max, new Vector2(min.X, max.Y), min];
            return [corners[0], corners[1], corners[2], corners[3], corners[0]];
        }

        // Ellipse: every point is about the same normalized distance from the center.
        var center = (min + max) / 2;
        var radius = (max - min) / 2;
        if (radius.X < 10 || radius.Y < 10) return null;
        float error = points.Average(p => MathF.Abs(((p - center) / radius).Length() - 1));
        if (error > .14f) return null;
        var ellipse = new List<Vector2>(65);
        for (int i = 0; i <= 64; i++)
        {
            float t = i * MathF.PI * 2 / 64;
            ellipse.Add(center + new Vector2(MathF.Cos(t) * radius.X, MathF.Sin(t) * radius.Y));
        }

        return ellipse;
    }

    /// <summary>Removes corners where the outline just continues straight (e.g. where the pen started mid-edge).</summary>
    private static void DropStraightCorners(List<Vector2> corners)
    {
        bool removed = true;
        while (removed && corners.Count > 3)
        {
            removed = false;
            for (int i = 0; i < corners.Count; i++)
            {
                var a = corners[(i + corners.Count - 1) % corners.Count] - corners[i];
                var b = corners[(i + 1) % corners.Count] - corners[i];
                if (a.LengthSquared() < 1e-6f || b.LengthSquared() < 1e-6f || Vector2.Dot(Vector2.Normalize(a), Vector2.Normalize(b)) < -.9f)
                {
                    corners.RemoveAt(i);
                    removed = true;
                    break;
                }
            }
        }
    }

    private static bool RightAngles(List<Vector2> corners)
    {
        for (int i = 0; i < corners.Count; i++)
        {
            var a = corners[(i + corners.Count - 1) % corners.Count] - corners[i];
            var b = corners[(i + 1) % corners.Count] - corners[i];
            float cos = Vector2.Dot(Vector2.Normalize(a), Vector2.Normalize(b));
            if (MathF.Abs(cos) > .35f) return false; // more than about 20° away from square
        }

        return true;
    }

    /// <summary>Ramer–Douglas–Peucker: keeps the points that matter for the outline.</summary>
    private static List<Vector2> Simplify(List<Vector2> points, float tolerance)
    {
        var keep = new bool[points.Count];
        keep[0] = keep[^1] = true;
        var stack = new Stack<(int First, int Last)>();
        stack.Push((0, points.Count - 1));
        while (stack.Count > 0)
        {
            var (first, last) = stack.Pop();
            float farthest = 0;
            int index = -1;
            for (int i = first + 1; i < last; i++)
            {
                float distance = Vector2.Distance(points[first], points[last]) < 1e-3f
                    ? Vector2.Distance(points[i], points[first])
                    : DistanceToSegment(points[i], points[first], points[last]);
                if (distance > farthest) { farthest = distance; index = i; }
            }

            if (index < 0 || farthest <= tolerance) continue;
            keep[index] = true;
            stack.Push((first, index));
            stack.Push((index, last));
        }

        var result = new List<Vector2>();
        for (int i = 0; i < points.Count; i++)
            if (keep[i]) result.Add(points[i]);
        return result;
    }
}
