using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Windows.UI;

namespace DBoard;
internal sealed partial class BoardInk
{
    private static Color Fade(Color color,float factor) => Windows.UI.Color.FromArgb((byte)(color.A*factor),color.R,color.G,color.B);
    private static void DrawArtisticStroke(CanvasDrawingSession drawing,Stroke stroke)
    {
        var points=stroke.Points;
        if(points.Count==0) return;
        if(points.Count==1) {drawing.FillCircle(points[0],stroke.Width/2,stroke.PenKind==1?Fade(stroke.Color,.6f):stroke.Color);return;}
        if(stroke.PenKind==1)
        {
            // Two offset graphite traces give the pencil a softer, slightly broken edge.
            for(int pass=0;pass<2;pass++)
            {
                using var path=new CanvasPathBuilder(drawing);
                for(int i=0;i<points.Count;i++)
                {
                    float offset=pass==0?0:MathF.Sin(i*2.3f)*Math.Min(1.2f,stroke.Width*.2f);
                    var point=points[i]+new Vector2(offset,-offset);
                    if(i==0) path.BeginFigure(point);else path.AddLine(point);
                }
                path.EndFigure(CanvasFigureLoop.Open);
                using var geometry=CanvasGeometry.CreatePath(path);
                drawing.DrawGeometry(geometry,Fade(stroke.Color,pass==0?.55f:.24f),stroke.Width*(pass==0?.7f:.28f));
            }
            return;
        }
        // Brush width responds to point spacing and tapers at each end. This is
        // deterministic for mouse/touch input and survives editable-file reloads.
        var left=new Vector2[points.Count];var right=new Vector2[points.Count];
        float smooth=stroke.Width*.65f;
        for(int i=0;i<points.Count;i++)
        {
            var direction=points[Math.Min(i+1,points.Count-1)]-points[Math.Max(0,i-1)];
            var normal=direction.LengthSquared()>.001f?Vector2.Normalize(new Vector2(-direction.Y,direction.X)):Vector2.UnitY;
            float distance=i==0?0:Vector2.Distance(points[i],points[i-1]);
            float target=stroke.Width*(.3f+.7f/(1+distance/8));
            smooth=smooth*.65f+target*.35f;
            float taper=Math.Min(1,Math.Min((i+1)/3f,(points.Count-i)/3f));
            float radius=Math.Max(.35f,smooth*taper/2);
            left[i]=points[i]+normal*radius;right[i]=points[i]-normal*radius;
        }
        using var outline=new CanvasPathBuilder(drawing);outline.BeginFigure(left[0]);
        foreach(var point in left.Skip(1)) outline.AddLine(point);
        foreach(var point in right.Reverse()) outline.AddLine(point);
        outline.EndFigure(CanvasFigureLoop.Closed);
        using var brushGeometry=CanvasGeometry.CreatePath(outline);drawing.FillGeometry(brushGeometry,stroke.Color);
    }
}
