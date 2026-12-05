using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using Windows.Foundation;

namespace DBoard;
internal enum BoardGuideKind { Ruler, Protractor }
internal sealed class BoardGuide
{
    public BoardGuideKind Kind { get; init; }
    public Vector2 Center { get; set; }
    public float Length { get; set; } = 400;
    public float Rotation { get; set; }
    public float MeasuredAngle { get; set; } = 45;
}
internal sealed partial class BoardInk
{
    public BoardGuide? Guide { get; private set; }
    private int guideDrag;
    private Vector2 guideDragStart,guideOriginalCenter;
    private float? rulerEdge;

    public void ToggleGuide(BoardGuideKind kind,float width,float height)
    {
        Guide=Guide?.Kind==kind?null:new BoardGuide {Kind=kind,Center=ToWorld(new Vector2(width/2,height*.65f))};
        guideDrag=0;rulerEdge=null;Invalidate();
    }
    public void HideGuide() {Guide=null;guideDrag=0;rulerEdge=null;Invalidate();}
    public void ChangeGuide(Action<BoardGuide> change) {if(Guide is not null) {change(Guide);Invalidate();}}
    private Vector2 GuideLocal(Vector2 point) => Guide is {} guide?Vector2.Transform(point-guide.Center,Matrix3x2.CreateRotation(-guide.Rotation)):point;
    private bool BeginGuideInteraction(Vector2 point)
    {
        guideDrag=0;
        if(Guide is not {} guide) return false;
        var local=GuideLocal(point);float half=guide.Length/2;
        if(Vector2.Distance(local,new Vector2(-half-24,0))<18) {HideGuide();return true;}
        if(Vector2.Distance(local,new Vector2(half+24,0))<20) guideDrag=2;
        else if(guide.Kind==BoardGuideKind.Protractor &&
            Vector2.Distance(local,new Vector2(MathF.Cos(-guide.MeasuredAngle*MathF.PI/180),MathF.Sin(-guide.MeasuredAngle*MathF.PI/180))*half*.8f)<20) guideDrag=3;
        else if(guide.Kind==BoardGuideKind.Ruler && Math.Abs(local.X)<=half && Math.Abs(local.Y)<24 ||
            guide.Kind==BoardGuideKind.Protractor && (local.Length()<28 || Tool==3 && local.Y<=0 && local.Length()<=half)) guideDrag=1;
        if(guideDrag==0) return false;
        guideDragStart=point;guideOriginalCenter=guide.Center;return true;
    }
    private bool MoveGuideInteraction(Vector2 point)
    {
        if(guideDrag==0 || Guide is not {} guide) return false;
        if(guideDrag==1) guide.Center=guideOriginalCenter+point-guideDragStart;
        else if(guideDrag==2) guide.Rotation=MathF.Round(MathF.Atan2(point.Y-guide.Center.Y,point.X-guide.Center.X)*180/MathF.PI)*MathF.PI/180;
        else
        {
            var p=GuideLocal(point);
            guide.MeasuredAngle=Math.Clamp(-MathF.Atan2(p.Y,p.X)*180/MathF.PI,0,180);
        }
        Invalidate();return true;
    }
    private Vector2 BeginRulerLine(Vector2 point)
    {
        rulerEdge=null;
        if(Guide?.Kind==BoardGuideKind.Ruler)
        {
            var p=GuideLocal(point);
            if(Math.Abs(p.X)<=Guide.Length/2+20 && Math.Abs(Math.Abs(p.Y)-32)<=20) rulerEdge=p.Y<0?-32:32;
        }
        return SnapRulerPoint(point);
    }
    private Vector2 SnapRulerPoint(Vector2 point)
    {
        if(rulerEdge is not {} edge || Guide is not {} guide) return point;
        var local=GuideLocal(point);
        local=new Vector2(Math.Clamp(local.X,-guide.Length/2,guide.Length/2),edge);
        return Vector2.Transform(local,Matrix3x2.CreateRotation(guide.Rotation))+guide.Center;
    }
    private void EndGuideInteraction() {guideDrag=0;rulerEdge=null;}

    private void DrawGuide(CanvasDrawingSession drawing)
    {
        if(Guide is not {} guide) return;
        var transform=drawing.Transform;
        drawing.Transform=Matrix3x2.CreateRotation(guide.Rotation)*Matrix3x2.CreateTranslation(guide.Center)*transform;
        try
        {
            float half=guide.Length/2;
            var line=Colors.DarkSlateGray;
            var fill=Windows.UI.Color.FromArgb(165,218,243,248);
            using var format=new CanvasTextFormat {FontFamily="Segoe UI",FontSize=12};
            if(guide.Kind==BoardGuideKind.Ruler)
            {
                drawing.FillRectangle(new Rect(-half,-32,guide.Length,64),fill);
                drawing.DrawRectangle(new Rect(-half,-32,guide.Length,64),line,1);
                for(float x=-half;x<=half;x+=10)
                {
                    int value=(int)MathF.Round(x+half);
                    float size=value%50==0?16:value%10==0?8:4;
                    drawing.DrawLine(x,-32,x,-32+size,line,1);
                    if(value%50==0) drawing.DrawText(value.ToString(),x+2,-12,line,format);
                }
                drawing.DrawText(MathF.Round(guide.Rotation*180/MathF.PI)+"°",-20,12,line,format);
            }
            else
            {
                using var arc=new CanvasPathBuilder(drawing);
                arc.BeginFigure(-half,0);
                for(int angle=180;angle>=0;angle--) arc.AddLine(half*MathF.Cos(angle*MathF.PI/180),-half*MathF.Sin(angle*MathF.PI/180));
                arc.EndFigure(CanvasFigureLoop.Closed);
                using var geometry=CanvasGeometry.CreatePath(arc);
                drawing.FillGeometry(geometry,fill);drawing.DrawGeometry(geometry,line,1);
                for(int angle=0;angle<=180;angle++)
                {
                    float radians=-angle*MathF.PI/180;var u=new Vector2(MathF.Cos(radians),MathF.Sin(radians));
                    drawing.DrawLine(u*(half-(angle%10==0?16:angle%5==0?10:5)),u*half,line,1);
                    if(angle%10==0)
                    {
                        var text=u*(half-34);drawing.DrawText(angle.ToString(),text.X-8,text.Y-8,line,format);
                    }
                }
                var measure=new Vector2(MathF.Cos(-guide.MeasuredAngle*MathF.PI/180),MathF.Sin(-guide.MeasuredAngle*MathF.PI/180))*half*.8f;
                drawing.DrawLine(Vector2.Zero,new Vector2(half*.85f,0),Colors.DodgerBlue,2);
                drawing.DrawLine(Vector2.Zero,measure,Colors.OrangeRed,3);
                drawing.FillCircle(measure,9,Colors.OrangeRed);
                drawing.DrawText(MathF.Round(guide.MeasuredAngle)+"°",-16,-44,line,format);
                drawing.FillCircle(Vector2.Zero,8,Colors.DodgerBlue);
            }
            drawing.FillCircle(new Vector2(-half-24,0),16,Colors.White);
            drawing.DrawText("×",-half-31,-10,Colors.Black,format);
            drawing.FillCircle(new Vector2(half+24,0),16,Colors.White);
            drawing.DrawText("↻",half+17,-10,Colors.Black,format);
        }
        finally {drawing.Transform=transform;}
    }
}
