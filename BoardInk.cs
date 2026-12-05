using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml.Input;
using Windows.UI;
using Windows.Foundation;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;

namespace DBoard;

internal sealed partial class BoardInk : IDisposable
{
    internal sealed record Stroke(List<Vector2> Points, Color Color, float Width, int Style, bool Marker, int PenKind=0);
    private readonly List<Stroke> strokes = [];
    private Stroke? current;
    private uint? pointer;
    private sealed class Picture(CanvasBitmap bitmap,Rect bounds)
    {
        public CanvasBitmap Bitmap { get; } = bitmap;
        public Rect Bounds { get; set; } = bounds;
    }
    private readonly List<Picture> pictures = [];
    private Picture? selectedPicture;
    private Vector2? pictureDragPoint;
    public CanvasControl View { get; } = new();
    public Color Color { get; set; } = Colors.White;
    public Color Background { get; set; } = Windows.UI.Color.FromArgb(255,27,32,34);
    public float Width { get; set; } = 4;
    public float EraserSize { get; set; } = 30;
    public int Tool { get; set; }
    public int PenStyle { get; set; }
    public int PenKind { get; set; }
    public bool Dirty { get; set; }
    public event Action? Changed;
    public event Action? ToolsRequested;
    private readonly DispatcherQueueTimer holdTimer;
    private Vector2 pendingPoint;
    private bool pendingHold,holdRecognized;

    public BoardInk()
    {
        holdTimer=DispatcherQueue.GetForCurrentThread().CreateTimer();
        holdTimer.Interval=TimeSpan.FromMilliseconds(650);holdTimer.IsRepeating=false;
        holdTimer.Tick+=(_,_)=>{if(pendingHold){pendingHold=false;holdRecognized=true;}};
        View.ClearColor = Background;
        View.Draw += (_, args) => Draw(args.DrawingSession, false, false, true);
        View.PointerPressed += (_, args) =>
        {
            if (pointer.HasValue) return;
            pointer = args.Pointer.PointerId;
            View.CapturePointer(args.Pointer);
            var p = args.GetCurrentPoint(View).Position;
            pendingPoint=new Vector2((float)p.X,(float)p.Y);
            holdRecognized=false;
            pendingHold=args.Pointer.PointerDeviceType!=PointerDeviceType.Pen;
            if(pendingHold) holdTimer.Start();else Begin(pendingPoint);
            args.Handled = true;
        };
        View.PointerMoved += (_, args) =>
        {
            if (pointer != args.Pointer.PointerId) return;
            foreach (var point in args.GetIntermediatePoints(View).Reverse())
            {
                var position=new Vector2((float)point.Position.X,(float)point.Position.Y);
                if(pendingHold && Vector2.Distance(position,pendingPoint)>10) {pendingHold=false;holdTimer.Stop();Begin(pendingPoint);}
                if(!pendingHold && !holdRecognized) Move(position);
            }
            args.Handled = true;
        };
        View.PointerReleased += (_, args) =>
        {
            if (pointer != args.Pointer.PointerId) return;
            holdTimer.Stop();
            bool showTools=holdRecognized;
            if(pendingHold) Begin(pendingPoint);
            pendingHold=holdRecognized=false;
            End();
            View.ReleasePointerCapture(args.Pointer);
            pointer = null;
            if(showTools) ToolsRequested?.Invoke();
            args.Handled = true;
        };
        View.PointerCanceled += (_, _) => { holdTimer.Stop();pendingHold=holdRecognized=false;End(); pointer = null; };
        View.PointerCaptureLost += (_, _) => { holdTimer.Stop();pendingHold=holdRecognized=false;End(); pointer = null; };
    }

    public void Begin(Vector2 point)
    {
        if(BeginGuideInteraction(point)) return;
        if (Tool == 3)
        {
            BeginSelection(point);
            return;
        }
        if (Tool == 2) { Erase(point); return; }
        point=BeginRulerLine(point);
        current = new Stroke([point],Color,Width,PenStyle,Tool == 1,PenKind);
        strokes.Add(current);
        Touch();
    }

    public void Move(Vector2 point)
    {
        if(MoveGuideInteraction(point)) return;
        if (Tool==3)
        {
            if(SelectedShape is not null && pictureDragPoint is {} last)
            {
                var delta=point-last;
                if(delta.LengthSquared()>.01f) {var rect=SelectedShape.Bounds;SelectedShape.Bounds=new Rect(rect.X+delta.X,rect.Y+delta.Y,rect.Width,rect.Height);pictureDragPoint=point;Touch();}
                return;
            }
            if(selectedPicture is not null && pictureDragPoint is {} previous)
            {
                var delta=point-previous;
                if(delta.LengthSquared()>.01f)
                {
                    var rect=selectedPicture.Bounds;
                    selectedPicture.Bounds=new Rect(rect.X+delta.X,rect.Y+delta.Y,rect.Width,rect.Height);
                    pictureDragPoint=point;
                    Touch();
                }
            }
            return;
        }
        if (Tool == 2) { Erase(point); return; }
        if (current is null) return;
        point=SnapRulerPoint(point);
        if (Vector2.DistanceSquared(current.Points[^1],point) < .25f) return;
        current.Points.Add(point);
        Touch();
    }
    public void End() {current = null;pictureDragPoint=null;EndGuideInteraction();}

    public async Task InsertPictureAsync(string path,float width,float height)
    {
        var bitmap=await LoadPictureBitmapAsync(await File.ReadAllBytesAsync(path));
        double factor=Math.Min(1,Math.Min(Math.Max(100,width)*.65/bitmap.Size.Width,Math.Max(100,height)*.65/bitmap.Size.Height));
        double w=bitmap.Size.Width*factor,h=bitmap.Size.Height*factor;
        var picture=new Picture(bitmap,new Rect(Math.Max(0,(width-w)/2),Math.Max(0,(height-h)/2),w,h));
        pictures.Add(picture);selectedPicture=picture;SelectedShape=null;Tool=3;Touch();SelectionChanged?.Invoke();
    }

    public void ScaleSelectedPicture(double factor)
    {
        if(SelectedBounds is not {} rect) return;
        double w=Math.Clamp(rect.Width*factor,16,16384),h=w*rect.Height/rect.Width;
        var bounds=new Rect(rect.X+(rect.Width-w)/2,rect.Y+(rect.Height-h)/2,w,h);
        if(SelectedShape is not null) SelectedShape.Bounds=bounds;else selectedPicture!.Bounds=bounds;
        Touch();
    }

    public void DeleteSelectedPicture()
    {
        if(SelectedShape is not null) {shapes.Remove(SelectedShape);SelectedShape=null;Touch();SelectionChanged?.Invoke();return;}
        if(selectedPicture is null) return;
        pictures.Remove(selectedPicture);selectedPicture.Bitmap.Dispose();selectedPicture=null;Touch();SelectionChanged?.Invoke();
    }
    public void Invalidate() { View.Invalidate(); Changed?.Invoke(); }
    private void Touch() { Dirty = true; Invalidate(); }

    private void Erase(Vector2 point)
    {
        bool changed = false;
        // Split strokes around erased points, including a hit in the middle of a long segment.
        var next = new List<Stroke>();
        foreach (var stroke in strokes)
        {
            if(!stroke.Marker && stroke.PenKind!=0 && stroke.Style!=1) {DrawArtisticStroke(drawing,stroke);continue;}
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

    public void Draw(CanvasDrawingSession drawing, bool transparent, bool captureInput = false, bool showSelection = false)
    {
        drawing.Clear(transparent
            ? captureInput ? Windows.UI.Color.FromArgb(1, 0, 0, 0) : Colors.Transparent
            : Background);
        foreach(var picture in pictures) drawing.DrawImage(picture.Bitmap,picture.Bounds);
        DrawShapes(drawing);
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
        if(showSelection && Tool==3 && SelectedBounds is {} selection)
            drawing.DrawRectangle(selection,Colors.DodgerBlue,2);
        if(showSelection) DrawGuide(drawing);
    }

    public async Task SaveAsync(string path, bool transparent, float? width = null, float? height = null, float dpi = 96)
    {
        using var target = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(),
            Math.Max(1,width ?? (float)View.ActualWidth),Math.Max(1,height ?? (float)View.ActualHeight),dpi);
        using (var drawing = target.CreateDrawingSession()) Draw(drawing,transparent);
        await target.SaveAsync(path,CanvasBitmapFileFormat.Png);
    }

    public void Dispose() { holdTimer.Stop();View.RemoveFromVisualTree(); strokes.Clear();foreach(var picture in pictures)picture.Bitmap.Dispose();pictures.Clear(); }
}
