using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI;
using Windows.Foundation;

namespace DBoard;

/// <summary>
/// The select tool: tap an object to pick it, or draw a loop (lasso) around strokes, shapes and
/// pictures. Drag inside the selection to move it, drag the corner handle to resize it.
/// </summary>
internal sealed partial class BoardInk
{
    private enum SelectionDrag { None, Lasso, Move, Scale }

    private readonly HashSet<Stroke> selectedStrokes = new(ReferenceEqualityComparer.Instance);
    private readonly List<BoardShape> selectedShapes = [];
    private readonly List<Picture> selectedPictures = [];
    private List<Vector2>? lasso;
    private SelectionDrag drag;
    private Vector2 dragLast, scaleAnchor;
    private Rect scaleStart;
    /// <summary>The handle being dragged: 0..7 clockwise from the top-left corner (odd ones are edge middles).</summary>
    private int scaleHandle;
    private Rect scaleNow;

    /// <summary>The selection's properties button was tapped (screen point in the board view).</summary>
    public event Action<Point>? PropertiesRequested;

    private static Vector2[] Handles(Rect r)
    {
        float l = (float)r.Left, t = (float)r.Top, rt = (float)r.Right, b = (float)r.Bottom, cx = (l + rt) / 2, cy = (t + b) / 2;
        return [new(l, t), new(cx, t), new(rt, t), new(rt, cy), new(rt, b), new(cx, b), new(l, b), new(l, cy)];
    }

    /// <summary>The round properties button just outside the selection's top-right corner.</summary>
    private Vector2 PropertiesHandle(Rect r) => new((float)r.Right + HandleRadius * 2.2f, (float)r.Top - HandleRadius * 2.2f);

    /// <summary>Only shapes selected: every handle stretches freely. Otherwise corners keep the proportions.</summary>
    private bool FreeResize => selectedStrokes.Count == 0 && selectedPictures.Count == 0;
    private bool dragCheckpointed;

    public event Action? SelectionChanged;

    private int SelectionCount => selectedStrokes.Count + selectedShapes.Count + selectedPictures.Count;
    public bool HasSelectedObject => SelectionCount > 0;
    /// <summary>The selected shape when exactly one shape is selected (its properties can be edited).</summary>
    public BoardShape? SelectedShape => SelectionCount == 1 && selectedShapes.Count == 1 ? selectedShapes[0] : null;

    public Rect? SelectedBounds
    {
        get
        {
            Rect? result = null;
            void Add(Rect r) => result = result is { } a ? Union(a, r) : r;
            foreach (var stroke in selectedStrokes) Add(StrokeBounds(stroke));
            foreach (var shape in selectedShapes) Add(shape.Bounds);
            foreach (var picture in selectedPictures) Add(picture.Bounds);
            return result;
        }
    }

    private static Rect StrokeBounds(Stroke stroke)
    {
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var p in stroke.Points)
        {
            minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y);
        }

        float half = stroke.Width / 2;
        return new Rect(minX - half, minY - half, maxX - minX + stroke.Width, maxY - minY + stroke.Width);
    }

    private void ClearSelection()
    {
        selectedStrokes.Clear();
        selectedShapes.Clear();
        selectedPictures.Clear();
    }

    private void SelectOnly(BoardShape shape)
    {
        ClearSelection();
        selectedShapes.Add(shape);
        SelectionChanged?.Invoke();
    }

    private void SelectOnly(Picture picture)
    {
        ClearSelection();
        selectedPictures.Add(picture);
        SelectionChanged?.Invoke();
    }

    /// <summary>Handle size in world units, so it stays the same size on screen.</summary>
    private float HandleRadius => 14 / Zoom;

    private void BeginSelection(Vector2 point)
    {
        dragLast = point;
        dragCheckpointed = false;
        if (SelectedBounds is { } bounds)
        {
            if (Vector2.Distance(point, PropertiesHandle(bounds)) <= HandleRadius * 1.5f)
            {
                drag = SelectionDrag.None;
                var screen = ToScreen(PropertiesHandle(bounds));
                PropertiesRequested?.Invoke(new Point(screen.X, screen.Y));
                return;
            }

            var handles = Handles(bounds);
            for (int i = 0; i < handles.Length; i++)
            {
                if (Vector2.Distance(point, handles[i]) > HandleRadius * 1.5f) continue;
                drag = SelectionDrag.Scale;
                scaleHandle = i;
                scaleAnchor = handles[(i + 4) % 8];
                scaleStart = scaleNow = bounds;
                return;
            }

            if (bounds.Contains(new Point(point.X, point.Y)))
            {
                drag = SelectionDrag.Move;
                return;
            }
        }

        if (HitObject(point))
        {
            drag = SelectionDrag.Move;
            Invalidate();
            SelectionChanged?.Invoke();
            return;
        }

        ClearSelection();
        lasso = [point];
        drag = SelectionDrag.Lasso;
        Invalidate();
        SelectionChanged?.Invoke();
    }

    /// <summary>Selects the topmost object under the point: shapes, then strokes, then pictures.</summary>
    private bool HitObject(Vector2 point)
    {
        float tolerance = 10 / Zoom;
        var shape = shapes.LastOrDefault(shape => shape.Kind == BoardShapeKind.Line
            ? DistanceToSegment(point, shape.LineStart, shape.LineEnd) <= Math.Max(tolerance, shape.StrokeWidth)
            : shape.Bounds.Contains(new Point(point.X, point.Y)));
        if (shape is not null) { SelectOnly(shape); return true; }

        for (int s = strokes.Count - 1; s >= 0; s--)
        {
            var stroke = strokes[s];
            float radius = stroke.Width / 2 + tolerance;
            for (int i = 0; i < stroke.Points.Count; i++)
            {
                bool hit = i == 0 ? Vector2.Distance(point, stroke.Points[0]) <= radius
                    : DistanceToSegment(point, stroke.Points[i - 1], stroke.Points[i]) <= radius;
                if (!hit) continue;
                ClearSelection();
                selectedStrokes.Add(stroke);
                return true;
            }
        }

        var picture = pictures.LastOrDefault(p => p.Bounds.Contains(new Point(point.X, point.Y)));
        if (picture is not null) { SelectOnly(picture); return true; }
        return false;
    }

    private void MoveSelection(Vector2 point)
    {
        switch (drag)
        {
            case SelectionDrag.Lasso when lasso is not null:
                if (Vector2.Distance(lasso[^1], point) * Zoom >= 2)
                {
                    lasso.Add(point);
                    Invalidate();
                }

                break;
            case SelectionDrag.Move:
                var delta = point - dragLast;
                if (delta.LengthSquared() * Zoom * Zoom < .01f) return;
                TransformSelection(Matrix3x2.CreateTranslation(delta), 1);
                dragLast = point;
                break;
            case SelectionDrag.Scale:
                ScaleByHandle(point);
                break;
        }
    }

    /// <summary>Drags a handle: the opposite handle stays put; edge handles change one side only.</summary>
    private void ScaleByHandle(Vector2 point)
    {
        float minimum = 16 / Zoom;
        bool horizontal = scaleHandle != 1 && scaleHandle != 5, vertical = scaleHandle != 3 && scaleHandle != 7;
        // Which way the dragged handle lies from the anchor (+1 right/down, -1 left/up).
        float dirX = scaleHandle is 2 or 3 or 4 ? 1 : -1, dirY = scaleHandle is 4 or 5 or 6 ? 1 : -1;
        float width = horizontal ? Math.Max(minimum, (point.X - scaleAnchor.X) * dirX) : (float)scaleStart.Width;
        float height = vertical ? Math.Max(minimum, (point.Y - scaleAnchor.Y) * dirY) : (float)scaleStart.Height;
        if (horizontal && vertical && !FreeResize)
        {
            float factor = Math.Max(width / (float)Math.Max(1e-3, scaleStart.Width), height / (float)Math.Max(1e-3, scaleStart.Height));
            width = (float)scaleStart.Width * factor;
            height = (float)scaleStart.Height * factor;
        }

        float sx = width / (float)Math.Max(1e-3, scaleNow.Width), sy = height / (float)Math.Max(1e-3, scaleNow.Height);
        if (Math.Abs(sx - 1) < .002f && Math.Abs(sy - 1) < .002f) return;
        TransformSelection(Matrix3x2.CreateScale(sx, sy, scaleAnchor), MathF.Sqrt(sx * sy));
        scaleNow = new Rect(scaleNow.X, scaleNow.Y, width, height);
    }

    private void EndSelection()
    {
        if (drag == SelectionDrag.Lasso && lasso is { Count: >= 3 } loop)
        {
            foreach (var stroke in strokes)
            {
                int inside = stroke.Points.Count(p => Inside(loop, p));
                if (stroke.Points.Count > 0 && inside * 10 >= stroke.Points.Count * 6) selectedStrokes.Add(stroke);
            }

            selectedShapes.AddRange(shapes.Where(s => Inside(loop, Center(s.Bounds))));
            selectedPictures.AddRange(pictures.Where(p => Inside(loop, Center(p.Bounds))));
            SelectionChanged?.Invoke();
        }

        bool redraw = lasso is not null;
        lasso = null;
        drag = SelectionDrag.None;
        if (redraw) Invalidate();
    }

    private static Vector2 Center(Rect r) => new((float)(r.X + r.Width / 2), (float)(r.Y + r.Height / 2));

    /// <summary>Even-odd point-in-polygon test.</summary>
    private static bool Inside(List<Vector2> polygon, Vector2 p)
    {
        bool inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i];
            var b = polygon[j];
            if (a.Y > p.Y != b.Y > p.Y && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }

        return inside;
    }

    /// <summary>Moves or resizes everything selected. Strokes are replaced, never changed in place (see undo).</summary>
    private void TransformSelection(Matrix3x2 transform, float widthScale)
    {
        if (!HasSelectedObject) return;
        if (!dragCheckpointed)
        {
            Checkpoint();
            dragCheckpointed = true;
        }

        if (selectedStrokes.Count > 0)
        {
            var moved = new List<Stroke>();
            for (int i = 0; i < strokes.Count; i++)
            {
                if (!selectedStrokes.Contains(strokes[i])) continue;
                var stroke = strokes[i];
                strokes[i] = stroke with
                {
                    Points = stroke.Points.Select(p => Vector2.Transform(p, transform)).ToList(),
                    Width = Math.Clamp(stroke.Width * widthScale, .5f, 1024),
                };
                moved.Add(strokes[i]);
            }

            selectedStrokes.Clear();
            foreach (var stroke in moved) selectedStrokes.Add(stroke);
        }

        foreach (var shape in selectedShapes) shape.Bounds = TransformRect(shape.Bounds, transform);
        foreach (var picture in selectedPictures) picture.Bounds = TransformRect(picture.Bounds, transform);
        Touch();
    }

    private static Rect TransformRect(Rect r, Matrix3x2 transform)
    {
        var a = Vector2.Transform(new Vector2((float)r.Left, (float)r.Top), transform);
        var b = Vector2.Transform(new Vector2((float)r.Right, (float)r.Bottom), transform);
        return new Rect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(1, Math.Abs(b.X - a.X)), Math.Max(1, Math.Abs(b.Y - a.Y)));
    }

    /// <summary>Enlarges or shrinks the selection around its center.</summary>
    public void ScaleSelectedPicture(double factor)
    {
        if (SelectedBounds is not { } bounds || factor <= 0) return;
        dragCheckpointed = false;
        TransformSelection(Matrix3x2.CreateScale((float)factor, Center(bounds)), (float)factor);
    }

    /// <summary>Gives the selection a new width and height, keeping its top-left corner.</summary>
    public void ResizeSelectedObject(double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || SelectedBounds is not { } old) return;
        width = Math.Clamp(width, 1, 16384);
        height = Math.Clamp(height, 1, 16384);
        if (Math.Abs(width - old.Width) < .01 && Math.Abs(height - old.Height) < .01) return;
        Checkpoint("resize");
        dragCheckpointed = true;
        var origin = new Vector2((float)old.Left, (float)old.Top);
        float sx = (float)(width / Math.Max(1e-3, old.Width)), sy = (float)(height / Math.Max(1e-3, old.Height));
        TransformSelection(Matrix3x2.CreateScale(sx, sy, origin), MathF.Sqrt(sx * sy));
    }

    public void DeleteSelectedPicture()
    {
        if (!HasSelectedObject) return;
        Checkpoint();
        strokes.RemoveAll(selectedStrokes.Contains);
        shapes.RemoveAll(selectedShapes.Contains);
        pictures.RemoveAll(selectedPictures.Contains);
        ClearSelection();
        Touch();
        SelectionChanged?.Invoke();
    }

    private void DrawSelection(CanvasDrawingSession drawing)
    {
        float line = 1.5f / Zoom;
        if (lasso is { Count: >= 2 })
        {
            using var builder = new CanvasPathBuilder(drawing);
            builder.BeginFigure(lasso[0]);
            for (int i = 1; i < lasso.Count; i++) builder.AddLine(lasso[i]);
            builder.EndFigure(CanvasFigureLoop.Open);
            using var geometry = CanvasGeometry.CreatePath(builder);
            using var dashed = new CanvasStrokeStyle { DashStyle = CanvasDashStyle.Dash };
            drawing.DrawGeometry(geometry, Colors.DodgerBlue, line, dashed);
        }

        if (Tool != SelectTool || SelectedBounds is not { } bounds) return;
        using (var dashed = new CanvasStrokeStyle { DashStyle = CanvasDashStyle.Dash })
            drawing.DrawRectangle(bounds, Colors.DodgerBlue, line * 1.4f, dashed);
        foreach (var handle in Handles(bounds))
        {
            drawing.FillCircle(handle, HandleRadius * .6f, Colors.White);
            drawing.DrawCircle(handle, HandleRadius * .6f, Colors.DodgerBlue, line * 1.4f);
        }

        // Properties (fill, outline, size): a blue round button with three dots.
        var properties = PropertiesHandle(bounds);
        drawing.FillCircle(properties, HandleRadius * 1.1f, Colors.DodgerBlue);
        for (int i = -1; i <= 1; i++) drawing.FillCircle(properties + new Vector2(i * HandleRadius * .42f, 0), HandleRadius * .14f, Colors.White);
    }
}
