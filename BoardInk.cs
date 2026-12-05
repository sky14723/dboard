using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml.Input;
using Windows.UI;

namespace DBoard;

internal sealed class BoardInk : IDisposable
{
    internal sealed record Stroke(List<Vector2> Points, Color Color, float Width, int Style, bool Marker);
    private readonly List<Stroke> strokes = [];
    private Stroke? current;
    private uint? pointer;
    public CanvasControl View { get; } = new();
    public Color Color { get; set; } = Colors.White;
    public Color Background { get; set; } = Windows.UI.Color.FromArgb(255,27,32,34);
    public float Width { get; set; } = 4;
    public float EraserSize { get; set; } = 30;
    public int Tool { get; set; }
    public int PenStyle { get; set; }
    public bool Dirty { get; set; }
    public event Action? Changed;

    public BoardInk()
    {
        View.ClearColor = Background;
        View.Draw += (_, args) => Draw(args.DrawingSession, false);
        View.PointerPressed += (_, args) =>
        {
            if (pointer.HasValue) return;
            pointer = args.Pointer.PointerId;
            View.CapturePointer(args.Pointer);
            var p = args.GetCurrentPoint(View).Position;
            Begin(new Vector2((float)p.X,(float)p.Y));
            args.Handled = true;
        };
        View.PointerMoved += (_, args) =>
        {
            if (pointer != args.Pointer.PointerId) return;
            foreach (var point in args.GetIntermediatePoints(View).Reverse())
                Move(new Vector2((float)point.Position.X,(float)point.Position.Y));
            args.Handled = true;
        };
        View.PointerReleased += (_, args) =>
        {
            if (pointer != args.Pointer.PointerId) return;
            End();
            View.ReleasePointerCapture(args.Pointer);
            pointer = null;
            args.Handled = true;
        };
        View.PointerCanceled += (_, _) => { End(); pointer = null; };
        View.PointerCaptureLost += (_, _) => { End(); pointer = null; };
    }

    public void Begin(Vector2 point)
    {
        if (Tool == 2) { Erase(point); return; }
        current = new Stroke([point],Color,Width,PenStyle,Tool == 1);
        strokes.Add(current);
        Touch();
    }

    public void Move(Vector2 point)
    {
        if (Tool == 2) { Erase(point); return; }
        if (current is null) return;
        if (Vector2.DistanceSquared(current.Points[^1],point) < .25f) return;
        current.Points.Add(point);
        Touch();
    }
    public void End() => current = null;
    public void Invalidate() { View.Invalidate(); Changed?.Invoke(); }
    private void Touch() { Dirty = true; Invalidate(); }

    private void Erase(Vector2 point)
    {
        bool changed = false;
        // Split strokes around erased points, including a hit in the middle of a long segment.
        var next = new List<Stroke>();
        foreach (var stroke in strokes)
        {
            var pieces = new List<List<Vector2>>();
            var piece = new List<Vector2>();
            float radius = (EraserSize + stroke.Width) / 2;
            for (int i = 0; i < stroke.Points.Count; i++)
            {
                var p = stroke.Points[i];
                bool hit = Vector2.DistanceSquared(point,p) <= radius * radius ||
                    i > 0 && DistanceToSegment(point,stroke.Points[i-1],p) <= radius;
                if (hit)
                {
                    changed = true;
                    if (piece.Count > 0) { pieces.Add(piece); piece = []; }
                }
                else piece.Add(p);
            }
            if (piece.Count > 0) pieces.Add(piece);
            next.AddRange(pieces.Select(points => stroke with { Points = points }));
        }
        if (!changed) return;
        strokes.Clear();
        strokes.AddRange(next);
        Touch();
    }

    private static float DistanceToSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        var ab = b-a;
        float t = ab.LengthSquared() == 0 ? 0 : Math.Clamp(Vector2.Dot(point-a,ab)/ab.LengthSquared(),0,1);
        return Vector2.Distance(point,a+ab*t);
    }

    public void Draw(CanvasDrawingSession drawing, bool transparent, bool captureInput = false)
    {
        drawing.Clear(transparent
            ? captureInput ? Windows.UI.Color.FromArgb(1, 0, 0, 0) : Colors.Transparent
            : Background);
        foreach (var stroke in strokes)
        {
            var color = stroke.Marker ? Windows.UI.Color.FromArgb(96,stroke.Color.R,stroke.Color.G,stroke.Color.B) : stroke.Color;
            using var style = new CanvasStrokeStyle
            {
                StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round,
                DashCap = CanvasCapStyle.Round, LineJoin = CanvasLineJoin.Round,
                DashStyle = stroke.Style == 1 ? CanvasDashStyle.Dot : CanvasDashStyle.Solid
            };
            if (stroke.Points.Count == 1) { drawing.FillCircle(stroke.Points[0],stroke.Width/2,color); continue; }
            using var builder = new CanvasPathBuilder(drawing);
            builder.BeginFigure(stroke.Points[0]);
            foreach (var p in stroke.Points.Skip(1)) builder.AddLine(p);
            builder.EndFigure(CanvasFigureLoop.Open);
            using var geometry = CanvasGeometry.CreatePath(builder);
            drawing.DrawGeometry(geometry,color,stroke.Width,style);
        }
    }

    public async Task SaveAsync(string path, bool transparent, float? width = null, float? height = null, float dpi = 96)
    {
        using var target = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(),
            Math.Max(1,width ?? (float)View.ActualWidth),Math.Max(1,height ?? (float)View.ActualHeight),dpi);
        using (var drawing = target.CreateDrawingSession()) Draw(drawing,transparent);
        await target.SaveAsync(path,CanvasBitmapFileFormat.Png);
    }

    public void Dispose() { View.RemoveFromVisualTree(); strokes.Clear(); }
}
