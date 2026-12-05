using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DBoard;

internal sealed class BoardInk : InkCanvas
{
    public int PenStyle { get; set; }

    internal BitmapSource RenderImage(bool transparent)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var width = Math.Max(1, (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY));
        var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY,
            PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            if (!transparent)
                drawing.DrawRectangle(Background, null, new Rect(new Point(), RenderSize));
            Strokes.Draw(drawing);
        }
        bitmap.Render(visual);
        return bitmap;
    }

    protected override void OnStrokeCollected(InkCanvasStrokeCollectedEventArgs e)
    {
        if (PenStyle is 1 or 3)
        {
            var stroke = new StyledStroke(e.Stroke.StylusPoints, e.Stroke.DrawingAttributes, PenStyle);
            Strokes.Remove(e.Stroke);
            Strokes.Add(stroke);
            base.OnStrokeCollected(new InkCanvasStrokeCollectedEventArgs(stroke));
            return;
        }

        base.OnStrokeCollected(e);
    }

    private sealed class StyledStroke(StylusPointCollection points, DrawingAttributes attributes, int style)
        : Stroke(points, attributes)
    {
        protected override void DrawCore(DrawingContext context, DrawingAttributes drawingAttributes)
        {
            var brush = new SolidColorBrush(drawingAttributes.Color);
            double width = drawingAttributes.Width;
            var pen = new Pen(brush, width)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                DashCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            if (style == 1)
                pen.DashStyle = new DashStyle(new[] { 0.3, 2.0 }, 0);

            Point start = StylusPoints[0].ToPoint();
            if (StylusPoints.Count == 1)
            {
                context.DrawEllipse(brush, null, start, width / 2, width / 2);
                return;
            }

            var geometry = new StreamGeometry();
            using (var drawing = geometry.Open())
            {
                drawing.BeginFigure(start, false, false);
                drawing.PolyLineTo(StylusPoints.Skip(1).Select(point => point.ToPoint()).ToArray(), true, false);
            }
            context.DrawGeometry(null, pen, geometry);
        }
    }
}
