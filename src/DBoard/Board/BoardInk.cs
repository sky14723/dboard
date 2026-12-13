using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Windows.Foundation;
using Windows.UI;

namespace DBoard;

/// <summary>
/// The digital board: strokes, shapes and pictures drawn with Win2D. Board content lives in world
/// coordinates; the window shows it through a pan/zoom view (BoardInk.View.cs), so the board is
/// endless. The transparent overlay always uses the identity view.
/// Tools: 0 pen, 1 marker, 2 eraser, 3 select (lasso), 4 move the board.
/// </summary>
internal sealed partial class BoardInk : IDisposable
{
    public const int PenTool = 0, MarkerTool = 1, EraserTool = 2, SelectTool = 3, PanTool = 4, ShapeTool = 5;

    internal sealed record Stroke(List<Vector2> Points, Color Color, float Width, int Style, bool Marker, int PenKind = 0);

    private sealed class Picture(CanvasBitmap bitmap, Rect bounds)
    {
        public CanvasBitmap Bitmap { get; } = bitmap;
        public Rect Bounds { get; set; } = bounds;
    }

    private readonly List<Stroke> strokes = [];
    private readonly List<Picture> pictures = [];
    private Stroke? current;
    private bool eraseCheckpointPending;

    public CanvasControl View { get; } = new();
    public Color Color { get; set; } = Colors.White;
    public Color Background { get; set; } = Windows.UI.Color.FromArgb(255, 27, 32, 34);
    public float Width { get; set; } = 4;
    /// <summary>Eraser diameter in screen pixels.</summary>
    public float EraserSize { get; set; } = 30;
    /// <summary>True: the eraser removes whole strokes it touches. False: only the part under it.</summary>
    public bool EraseWholeStrokes { get; set; }
    public int Tool { get; set; }
    public int PenStyle { get; set; }
    public int PenKind { get; set; }
    public bool Dirty { get; set; }
    public event Action? Changed;
    public event Action? ToolsRequested;

    private readonly DispatcherQueueTimer holdTimer;

    public BoardInk()
    {
        holdTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        holdTimer.Interval = TimeSpan.FromMilliseconds(650);
        holdTimer.IsRepeating = false;
        holdTimer.Tick += (_, _) =>
        {
            if (pendingHold) { pendingHold = false; holdRecognized = true; }
        };
        View.ClearColor = Background;
        View.Draw += (_, args) => Draw(args.DrawingSession, false, false, true);
        AttachViewInput();
    }

    /// <summary>Starts a stroke, erase, selection or guide drag at a world point.</summary>
    public void Begin(Vector2 point)
    {
        if (BeginGuideInteraction(point)) return;
        if (Tool == SelectTool) { BeginSelection(point); return; }
        if (Tool == PanTool || OutsidePage(point)) return;
        if (Tool == ShapeTool) { BeginShapeDraw(point); return; }
        if (Tool == EraserTool)
        {
            eraseCheckpointPending = true;
            Erase(point);
            return;
        }

        point = BeginRulerLine(point);
        Checkpoint();
        lastRaw = point;
        current = new Stroke([point], Color, Width, PenStyle, Tool == MarkerTool, PenKind);
        strokes.Add(current);
        Touch();
    }

    /// <summary>Steadying of shaky lines: 0 off, 1 a little, 2 a lot.</summary>
    public int Smoothing { get; set; }
    private Vector2 lastRaw;

    public void Move(Vector2 point)
    {
        if (MoveGuideInteraction(point)) return;
        if (Tool == SelectTool) { MoveSelection(point); return; }
        if (Tool == ShapeTool) { MoveShapeDraw(point); return; }
        if (Tool == EraserTool) { Erase(point); return; }
        if (current is null) return;
        point = SnapRulerPoint(point);
        lastRaw = point;
        // Each point moves only part of the way to where the pen is: small shakes even out.
        if (Smoothing > 0 && current.Points.Count > 0) point = Vector2.Lerp(current.Points[^1], point, Smoothing == 1 ? .55f : .3f);
        if (Vector2.DistanceSquared(current.Points[^1], point) < .25f / (Zoom * Zoom)) return;
        current.Points.Add(point);
        Touch();
    }

    public void End()
    {
        // A steadied line catches up with the pen where it was lifted.
        if (current is not null && current != compassStroke && Smoothing > 0 && current.Points.Count > 1 && Vector2.DistanceSquared(current.Points[^1], lastRaw) > .25f / (Zoom * Zoom)) current.Points.Add(lastRaw);
        if (current is not null) FinishStroke(current);
        current = null;
        eraseCheckpointPending = false;
        EndShapeDraw();
        EndSelection();
        EndGuideInteraction();
    }

    /// <summary>Drops the stroke being drawn (a second finger turned the touch into a pan/zoom gesture).</summary>
    private void CancelStroke()
    {
        if (current is null) return;
        strokes.Remove(current);
        current = null;
        DiscardLastCheckpoint();
        Invalidate();
    }

    /// <summary>Straightens a finished pen stroke into a line, triangle, rectangle or ellipse when that option is on.</summary>
    private void FinishStroke(Stroke stroke)
    {
        if (stroke == compassStroke) { compassStroke = null; return; }
        if (!ShapeRecognition || stroke.Marker || rulerEdge is not null) return;
        if (Recognize(stroke.Points) is not { } shaped) return;
        int index = strokes.IndexOf(stroke);
        if (index < 0) return;
        strokes[index] = stroke with { Points = shaped };
        Touch();
    }

    public async Task InsertPictureAsync(string path, float width, float height)
    {
        var bitmap = await LoadPictureBitmapAsync(await File.ReadAllBytesAsync(path));
        ownedBitmaps.Add(bitmap);
        // Fit into 65% of what is visible, at the current zoom.
        float viewWidth = Math.Max(100, width) / Zoom, viewHeight = Math.Max(100, height) / Zoom;
        double factor = Math.Min(1 / Zoom, Math.Min(viewWidth * .65 / bitmap.Size.Width, viewHeight * .65 / bitmap.Size.Height));
        double w = bitmap.Size.Width * factor, h = bitmap.Size.Height * factor;
        var center = ViewCenter(width, height);
        var picture = new Picture(bitmap, new Rect(center.X - w / 2, center.Y - h / 2, w, h));
        Checkpoint();
        pictures.Add(picture);
        SelectOnly(picture);
        Tool = SelectTool;
        Touch();
    }

    public void Invalidate()
    {
        View.Invalidate();
        Changed?.Invoke();
    }

    private void Touch()
    {
        Dirty = true;
        Invalidate();
    }

    private static bool InSquare(Vector2 p, Vector2 center, float half) =>
        MathF.Abs(p.X - center.X) <= half && MathF.Abs(p.Y - center.Y) <= half;

    /// <summary>Does the segment a-b pass through the square (Liang-Barsky clipping)?</summary>
    private static bool SegmentCrossesSquare(Vector2 a, Vector2 b, Vector2 center, float half)
    {
        float t0 = 0, t1 = 1;
        var d = b - a;
        bool Clip(float p, float q)
        {
            if (p == 0) return q >= 0;
            float r = q / p;
            if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }
            return true;
        }
        return Clip(-d.X, a.X - (center.X - half)) && Clip(d.X, center.X + half - a.X)
            && Clip(-d.Y, a.Y - (center.Y - half)) && Clip(d.Y, center.Y + half - a.Y);
    }

    private void Erase(Vector2 point)
    {
        bool changed = false;
        float eraser = EraserSize / Zoom;
        var next = new List<Stroke>();
        foreach (var stroke in strokes)
        {
            // The eraser is the square drawn as its pointer, grown by half the line's width.
            float half = (eraser + stroke.Width) / 2;
            bool Hit(int i) => InSquare(stroke.Points[i], point, half)
                || i > 0 && SegmentCrossesSquare(stroke.Points[i - 1], stroke.Points[i], point, half);

            if (EraseWholeStrokes)
            {
                bool hit = false;
                for (int i = 0; i < stroke.Points.Count && !hit; i++) hit = Hit(i);
                if (hit) changed = true;
                else next.Add(stroke);
                continue;
            }

            // Split strokes around erased points, including a hit in the middle of a long segment.
            var pieces = new List<List<Vector2>>();
            var piece = new List<Vector2>();
            bool strokeHit = false;
            for (int i = 0; i < stroke.Points.Count; i++)
            {
                if (Hit(i))
                {
                    strokeHit = true;
                    if (piece.Count > 0) { pieces.Add(piece); piece = []; }
                }
                else piece.Add(stroke.Points[i]);
            }

            if (!strokeHit) { next.Add(stroke); continue; }
            changed = true;
            if (piece.Count > 0) pieces.Add(piece);
            next.AddRange(pieces.Select(points => stroke with { Points = points }));
        }

        if (!changed) return;
        if (eraseCheckpointPending)
        {
            Checkpoint();
            eraseCheckpointPending = false;
        }

        selectedStrokes.Clear();
        strokes.Clear();
        strokes.AddRange(next);
        Touch();
    }

    private static float DistanceToSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float t = ab.LengthSquared() == 0 ? 0 : Math.Clamp(Vector2.Dot(point - a, ab) / ab.LengthSquared(), 0, 1);
        return Vector2.Distance(point, a + ab * t);
    }

    /// <summary>
    /// Draws the board. On the window (not transparent) it uses the pan/zoom view and the background
    /// pattern; the transparent overlay draws in screen coordinates.
    /// </summary>
    public void Draw(CanvasDrawingSession drawing, bool transparent, bool captureInput = false, bool showSelection = false)
    {
        drawing.Clear(transparent
            ? captureInput ? Windows.UI.Color.FromArgb(1, 0, 0, 0) : Colors.Transparent
            : Background);
        var outer = drawing.Transform;
        if (!transparent)
        {
            drawing.Transform = ViewMatrix * outer;
            DrawPattern(drawing);
        }

        try
        {
            if (!transparent) DrawPage(drawing);
            // On a lesson page the ink stays on the page.
            using (PageBounds is { } page && !transparent ? drawing.CreateLayer(1f, page) : null)
            {
                foreach (var picture in pictures) drawing.DrawImage(picture.Bitmap, picture.Bounds);
                DrawShapes(drawing);
                foreach (var stroke in strokes) DrawStroke(drawing, stroke);
            }
            if (showSelection)
            {
                DrawSelection(drawing);
                DrawGuide(drawing);
            }
        }
        finally
        {
            drawing.Transform = outer;
        }
    }

    /// <summary>Only the ink (pictures, shapes, strokes) through the pan/zoom view, without clearing: drawn over a camera capture.</summary>
    public void DrawInk(CanvasDrawingSession drawing)
    {
        var outer = drawing.Transform;
        drawing.Transform = ViewMatrix * outer;
        try
        {
            foreach (var picture in pictures) drawing.DrawImage(picture.Bitmap, picture.Bounds);
            DrawShapes(drawing);
            foreach (var stroke in strokes) DrawStroke(drawing, stroke);
        }
        finally { drawing.Transform = outer; }
    }

    public bool HasInk => strokes.Count > 0 || shapes.Count > 0 || pictures.Count > 0;

    /// <summary>Erases everything (undoable).</summary>
    public void ClearInk()
    {
        if (!HasInk) return;
        End();
        Checkpoint();
        ClearSelection();
        strokes.Clear();
        shapes.Clear();
        pictures.Clear();
        Dirty = true;
        Invalidate();
    }

    private static void DrawStroke(CanvasDrawingSession drawing, Stroke stroke)
    {
        if (!stroke.Marker && stroke.PenKind != 0 && stroke.Style != 1)
        {
            DrawArtisticStroke(drawing, stroke);
            return;
        }

        var color = stroke.Marker ? Windows.UI.Color.FromArgb(96, stroke.Color.R, stroke.Color.G, stroke.Color.B) : stroke.Color;
        if (stroke.Points.Count == 1)
        {
            drawing.FillCircle(stroke.Points[0], stroke.Width / 2, color);
            return;
        }

        using var style = new CanvasStrokeStyle
        {
            StartCap = CanvasCapStyle.Round,
            EndCap = CanvasCapStyle.Round,
            DashCap = CanvasCapStyle.Round,
            LineJoin = CanvasLineJoin.Round,
            DashStyle = stroke.Style == 1 ? CanvasDashStyle.Dot : CanvasDashStyle.Solid,
        };
        using var builder = new CanvasPathBuilder(drawing);
        builder.BeginFigure(stroke.Points[0]);
        for (int i = 1; i < stroke.Points.Count; i++) builder.AddLine(stroke.Points[i]);
        builder.EndFigure(CanvasFigureLoop.Open);
        using var geometry = CanvasGeometry.CreatePath(builder);
        drawing.DrawGeometry(geometry, color, stroke.Width, style);
    }

    /// <summary>Saves what is visible on the board (or the whole transparent overlay) as a PNG.</summary>
    public async Task SaveAsync(string path, bool transparent, float? width = null, float? height = null, float dpi = 96)
    {
        using var target = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(),
            Math.Max(1, width ?? (float)View.ActualWidth), Math.Max(1, height ?? (float)View.ActualHeight), dpi);
        using (var drawing = target.CreateDrawingSession()) Draw(drawing, transparent);
        await target.SaveAsync(path, CanvasBitmapFileFormat.Png);
    }

    public void Dispose()
    {
        holdTimer.Stop();
        View.RemoveFromVisualTree();
        strokes.Clear();
        pictures.Clear();
        ClearHistory();
        foreach (var bitmap in ownedBitmaps) bitmap.Dispose();
        ownedBitmaps.Clear();
    }
}
