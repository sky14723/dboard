using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI;
using Windows.Foundation;
using Windows.UI;

namespace DBoard;

internal enum BoardShapeKind { Rectangle, Ellipse, Triangle, Line, Note, Text }

internal sealed class BoardShape
{
    public BoardShapeKind Kind { get; set; }
    public Rect Bounds { get; set; }
    public bool FillEnabled { get; set; } = true;
    public bool FillGradient { get; set; }
    public Color FillStart { get; set; } = Colors.DodgerBlue;
    public Color FillEnd { get; set; } = Colors.MediumPurple;
    public bool StrokeGradient { get; set; }
    public Color StrokeStart { get; set; } = Colors.White;
    public Color StrokeEnd { get; set; } = Colors.Gold;
    public float StrokeWidth { get; set; } = 4;
    public bool GradientVertical { get; set; }
    public string Text { get; set; } = "";
    public float FontSize { get; set; } = 28;
    public Color TextColor { get; set; } = Colors.Black;
}

internal sealed partial class BoardInk
{
    private readonly List<BoardShape> shapes = [];
    public BoardShape? SelectedShape { get; private set; }
    public bool HasSelectedObject => SelectedShape is not null || selectedPicture is not null;
    public Rect? SelectedBounds => SelectedShape?.Bounds ?? selectedPicture?.Bounds;
    public event Action? SelectionChanged;

    public void AddShape(BoardShapeKind kind,float width,float height)
    {
        double w=kind==BoardShapeKind.Ellipse?180:240,h=kind==BoardShapeKind.Line?80:160;
        var shape=new BoardShape {Kind=kind,Bounds=new Rect(Math.Max(0,(width-w)/2),Math.Max(0,(height-h)/2),w,h)};
        if(kind is BoardShapeKind.Note or BoardShapeKind.Text)
        {
            shape.Bounds=new Rect(shape.Bounds.X,shape.Bounds.Y,280,200);
            shape.FillStart=Colors.Gold;shape.StrokeWidth=0;
            shape.FillEnabled=kind==BoardShapeKind.Note;
            if(kind==BoardShapeKind.Text) shape.TextColor=Background==Colors.White?Colors.Black:Colors.White;
        }
        shapes.Add(shape); SelectedShape=shape; selectedPicture=null;Tool=3;
        Touch();SelectionChanged?.Invoke();
    }

    private void BeginSelection(Vector2 point)
    {
        SelectedShape=shapes.LastOrDefault(shape=>shape.Kind==BoardShapeKind.Line
            ? DistanceToSegment(point,new Vector2((float)shape.Bounds.Left,(float)shape.Bounds.Top),new Vector2((float)shape.Bounds.Right,(float)shape.Bounds.Bottom))<=Math.Max(10,shape.StrokeWidth)
            : shape.Bounds.Contains(new Point(point.X,point.Y)));
        selectedPicture=SelectedShape is not null?null:pictures.LastOrDefault(p=>p.Bounds.Contains(new Point(point.X,point.Y)));
        pictureDragPoint=HasSelectedObject?point:null;
        Invalidate();SelectionChanged?.Invoke();
    }

    public void UpdateSelectedShape(Action<BoardShape> update)
    {
        if(SelectedShape is null) return;
        update(SelectedShape);Touch();
    }

    public void ResizeSelectedObject(double width,double height)
    {
        if(!double.IsFinite(width) || !double.IsFinite(height) || SelectedBounds is not {} old) return;
        var bounds=new Rect(old.X,old.Y,Math.Clamp(width,1,16384),Math.Clamp(height,1,16384));
        if(SelectedShape is not null) SelectedShape.Bounds=bounds;
        else if(selectedPicture is not null) selectedPicture.Bounds=bounds;
        Touch();
    }

    private static ICanvasBrush Paint(CanvasDrawingSession drawing,Rect bounds,Color start,Color end,bool gradient,bool vertical)
    {
        if(!gradient) return new CanvasSolidColorBrush(drawing,start);
        return new CanvasLinearGradientBrush(drawing,start,end)
        {
            StartPoint=new Vector2((float)bounds.Left,(float)bounds.Top),
            EndPoint=vertical?new Vector2((float)bounds.Left,(float)bounds.Bottom):new Vector2((float)bounds.Right,(float)bounds.Top)
        };
    }

    private void DrawShapes(CanvasDrawingSession drawing)
    {
        foreach(var shape in shapes)
        {
            var r=shape.Bounds;
            using var fill=Paint(drawing,r,shape.FillStart,shape.FillEnd,shape.FillGradient,shape.GradientVertical);
            using var stroke=Paint(drawing,r,shape.StrokeStart,shape.StrokeEnd,shape.StrokeGradient,shape.GradientVertical);
            if(shape.Kind==BoardShapeKind.Line)
            {
                if(shape.StrokeWidth>0) drawing.DrawLine(new Vector2((float)r.Left,(float)r.Top),new Vector2((float)r.Right,(float)r.Bottom),stroke,shape.StrokeWidth);
            }
            else if(shape.Kind==BoardShapeKind.Ellipse)
            {
                var center=new Vector2((float)(r.X+r.Width/2),(float)(r.Y+r.Height/2));
                if(shape.FillEnabled) drawing.FillEllipse(center,(float)r.Width/2,(float)r.Height/2,fill);
                if(shape.StrokeWidth>0) drawing.DrawEllipse(center,(float)r.Width/2,(float)r.Height/2,stroke,shape.StrokeWidth);
            }
            else if(shape.Kind==BoardShapeKind.Triangle)
            {
                using var path=new CanvasPathBuilder(drawing);
                path.BeginFigure((float)(r.X+r.Width/2),(float)r.Top);
                path.AddLine((float)r.Right,(float)r.Bottom);path.AddLine((float)r.Left,(float)r.Bottom);path.EndFigure(CanvasFigureLoop.Closed);
                using var geometry=CanvasGeometry.CreatePath(path);
                if(shape.FillEnabled) drawing.FillGeometry(geometry,fill);
                if(shape.StrokeWidth>0) drawing.DrawGeometry(geometry,stroke,shape.StrokeWidth);
            }
            else
            {
                if(shape.FillEnabled) drawing.FillRectangle(r,fill);
                if(shape.StrokeWidth>0) drawing.DrawRectangle(r,stroke,shape.StrokeWidth);
            }
            if(shape.Kind is BoardShapeKind.Note or BoardShapeKind.Text)
            {
                using var textFormat=new Microsoft.Graphics.Canvas.Text.CanvasTextFormat {FontFamily="Segoe UI",FontSize=shape.FontSize,
                    WordWrapping=Microsoft.Graphics.Canvas.Text.CanvasWordWrapping.Wrap};
                drawing.DrawText(shape.Text,new Rect(r.X+12,r.Y+12,Math.Max(1,r.Width-24),Math.Max(1,r.Height-24)),shape.TextColor,textFormat);
            }
        }
    }
}
