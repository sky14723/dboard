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
    /// <summary>A line goes from the top-left to the bottom-right corner; flipped, from the top-right to the bottom-left.</summary>
    public bool LineFlipped { get; set; }

    public Vector2 LineStart => LineFlipped ? new((float)Bounds.Right, (float)Bounds.Top) : new((float)Bounds.Left, (float)Bounds.Top);
    public Vector2 LineEnd => LineFlipped ? new((float)Bounds.Left, (float)Bounds.Bottom) : new((float)Bounds.Right, (float)Bounds.Bottom);

    public BoardShape Clone() => (BoardShape)MemberwiseClone();
}

internal sealed partial class BoardInk
{
    private readonly List<BoardShape> shapes = [];

    public void AddShape(BoardShapeKind kind,float width,float height)
    {
        double w=kind==BoardShapeKind.Ellipse?180:240,h=kind==BoardShapeKind.Line?80:160;
        if(kind is BoardShapeKind.Note or BoardShapeKind.Text) {w=280;h=200;}
        // Same size on screen at any zoom, in the middle of what is visible.
        w/=Zoom;h/=Zoom;
        var center=ViewCenter(width,height);
        var shape=kind is BoardShapeKind.Note or BoardShapeKind.Text?new BoardShape {Kind=kind,Bounds=new Rect(center.X-w/2,center.Y-h/2,w,h)}
            :NewShape(kind,new Rect(center.X-w/2,center.Y-h/2,w,h));
        if(kind is BoardShapeKind.Note or BoardShapeKind.Text)
        {
            shape.FillStart=Colors.Gold;shape.StrokeWidth=0;
            shape.FillEnabled=kind==BoardShapeKind.Note;
            if(kind==BoardShapeKind.Text) shape.TextColor=Background==Colors.White?Colors.Black:Colors.White;
        }
        Checkpoint();
        shapes.Add(shape);
        SelectOnly(shape);
        Tool=SelectTool;
        Touch();
    }

    /// <summary>The shape the shape tool draws next: drag on the board to give it any size, tap for the usual size.</summary>
    public BoardShapeKind PendingShape { get; set; }
    /// <summary>A shape was drawn with the shape tool; the board is back on the select tool.</summary>
    public event Action? ShapeDrawn;
    /// <summary>Remembered fill and outline for the next shape drawn, so a class can keep one look.</summary>
    public BoardShape ShapeStyle { get; } = new();
    private BoardShape? drawingShape;
    private Vector2 shapeStart;

    private BoardShape NewShape(BoardShapeKind kind, Rect bounds)
    {
        var shape = ShapeStyle.Clone();
        shape.Kind = kind;
        shape.Bounds = bounds;
        shape.LineFlipped = false;
        shape.Text = "";
        return shape;
    }

    private void BeginShapeDraw(Vector2 point)
    {
        Checkpoint();
        shapeStart = point;
        drawingShape = NewShape(PendingShape, new Rect(point.X, point.Y, 0, 0));
        shapes.Add(drawingShape);
        Touch();
    }

    private void MoveShapeDraw(Vector2 point)
    {
        if (drawingShape is null) return;
        var a = shapeStart;
        drawingShape.Bounds = new Rect(Math.Min(a.X, point.X), Math.Min(a.Y, point.Y), Math.Abs(point.X - a.X), Math.Abs(point.Y - a.Y));
        // A line keeps the direction it was drawn in.
        drawingShape.LineFlipped = (point.X - a.X) * (point.Y - a.Y) < 0;
        Touch();
    }

    private void EndShapeDraw()
    {
        if (drawingShape is not { } shape) return;
        drawingShape = null;
        var r = shape.Bounds;
        if (Math.Max(r.Width, r.Height) * Zoom < 12)
        {
            // A tap: the usual size, centred where it was tapped.
            double w = (shape.Kind == BoardShapeKind.Ellipse ? 180 : 240) / Zoom, h = (shape.Kind == BoardShapeKind.Line ? 80 : 160) / Zoom;
            shape.Bounds = new Rect(shapeStart.X - w / 2, shapeStart.Y - h / 2, w, h);
            shape.LineFlipped = false;
        }
        else shape.Bounds = new Rect(r.X, r.Y, Math.Max(r.Width, 1), Math.Max(r.Height, 1));
        SelectOnly(shape);
        Tool = SelectTool;
        Touch();
        ShapeDrawn?.Invoke();
    }

    public void UpdateSelectedShape(Action<BoardShape> update)
    {
        if(SelectedShape is not {} shape) return;
        Checkpoint(shape);
        update(shape);
        // The next shape drawn looks the same.
        update(ShapeStyle);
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
                if(shape.StrokeWidth>0) drawing.DrawLine(shape.LineStart,shape.LineEnd,stroke,shape.StrokeWidth);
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
