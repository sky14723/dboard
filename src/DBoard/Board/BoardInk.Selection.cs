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
    private float scaleCurrent = 1;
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
            var corner = new Vector2((float)bounds.Right, (float)bounds.Bottom);
            if (Vector2.Distance(point, corner) <= HandleRadius * 1.5f)
            {
                drag = SelectionDrag.Scale;
                scaleAnchor = new Vector2((float)bounds.Left, (float)bounds.Top);
                scaleStart = bounds;
                scaleCurrent = 1;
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
            ? DistanceToSegment(point, new Vector2((float)shape.Bounds.Left, (float)shape.Bounds.Top), new Vector2((float)shape.Bounds.Right, (float)shape.Bounds.Bottom)) <= Math.Max(tolerance, shape.StrokeWidth)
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
                float minimum = 16 / Zoom;
                float factor = Math.Max((point.X - scaleAnchor.X) / (float)Math.Max(1e-3, scaleStart.Width),
                    (point.Y - scaleAnchor.Y) / (float)Math.Max(1e-3, scaleStart.Height));
                factor = Math.Max(factor, minimum / (float)Math.Max(1e-3, Math.Max(scaleStart.Width, scaleStart.Height)));
                float step = factor / scaleCurrent;
                if (Math.Abs(step - 1) < .002f) return;
                TransformSelection(Matrix3x2.CreateScale(step, scaleAnchor), step);
                scaleCurrent = factor;
                break;
        }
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
        var corner = new Vector2((float)bounds.Right, (float)bounds.Bottom);
        drawing.FillCircle(corner, HandleRadius * .6f, Colors.White);
        drawing.DrawCircle(corner, HandleRadius * .6f, Colors.DodgerBlue, line * 1.4f);
    }
}
