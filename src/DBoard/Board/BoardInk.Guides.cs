using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using Windows.Foundation;

namespace DBoard;
internal enum BoardGuideKind { Ruler, Protractor, Compass }
internal sealed class BoardGuide
{
    public BoardGuideKind Kind { get; init; }
    public Vector2 Center { get; set; }
    public float Length { get; set; } = 400;
    public float Rotation { get; set; }
    public float MeasuredAngle { get; set; } = 45;
    /// <summary>Ruler length in millimetres, shown at its real size on the screen (10 cm to 100 cm).</summary>
    public float LengthMm { get; set; } = 300;
    /// <summary>Ruler numbers: false = centimetres (0, 1, 2 …), true = millimetres (0, 10, 20 …).</summary>
    public bool Millimetres { get; set; }
    /// <summary>Compass: how far the pencil is from the needle, in world units.</summary>
    public float Radius { get; set; } = 180;
}
internal sealed partial class BoardInk
{
    public BoardGuide? Guide { get; private set; }
    private int guideDrag;
    private Vector2 guideDragStart,guideOriginalCenter;
    private float? rulerEdge;

    /// <summary>Screen DIPs in one real millimetre on the board's monitor (from its physical size, then the teacher's correction).</summary>
    public float DipPerMm { get; set; } = 96 / 25.4f;
    /// <summary>World units in one real millimetre at the current zoom: the ruler stays real size while the board zooms.</summary>
    private float WorldPerMm => DipPerMm / Zoom;
    /// <summary>Half the guide's length in world units.</summary>
    private float GuideHalf(BoardGuide guide) => guide.Kind == BoardGuideKind.Ruler ? guide.LengthMm * WorldPerMm / 2 : guide.Length / 2;
    /// <summary>Half the ruler's width (from its middle line to an edge), constant on screen.</summary>
    private float RulerEdge => 36 / Zoom;

    public void ToggleGuide(BoardGuideKind kind,float width,float height)
    {
        Guide=Guide?.Kind==kind?null:new BoardGuide {Kind=kind,Center=ToWorld(new Vector2(width/2,height*(kind==BoardGuideKind.Compass?.5f:.65f))),Radius=150/Zoom};
        guideDrag=0;rulerEdge=null;Invalidate();
    }
    public void HideGuide() {Guide=null;guideDrag=0;rulerEdge=null;Invalidate();}
    public void ChangeGuide(Action<BoardGuide> change) {if(Guide is not null) {change(Guide);Invalidate();}}
    private Vector2 GuideLocal(Vector2 point) => Guide is {} guide?Vector2.Transform(point-guide.Center,Matrix3x2.CreateRotation(-guide.Rotation)):point;
    private bool BeginGuideInteraction(Vector2 point)
    {
        guideDrag=0;
        if(Guide is not {} guide) return false;
        var local=GuideLocal(point);
        if(guide.Kind==BoardGuideKind.Compass) return BeginCompass(guide,point,local);
        float half=GuideHalf(guide);
        if(Vector2.Distance(local,new Vector2(-half-24,0))<18) {HideGuide();return true;}
        if(Vector2.Distance(local,new Vector2(half+24,0))<20) guideDrag=2;
        else if(guide.Kind==BoardGuideKind.Protractor &&
            Vector2.Distance(local,new Vector2(MathF.Cos(-guide.MeasuredAngle*MathF.PI/180),MathF.Sin(-guide.MeasuredAngle*MathF.PI/180))*half*.8f)<20) guideDrag=3;
        else if(guide.Kind==BoardGuideKind.Ruler && Math.Abs(local.X)<=half && Math.Abs(local.Y)<RulerEdge*.75f ||
            guide.Kind==BoardGuideKind.Protractor && (local.Length()<28 || Tool==3 && local.Y<=0 && local.Length()<=half)) guideDrag=1;
        if(guideDrag==0) return false;
        guideDragStart=point;guideOriginalCenter=guide.Center;return true;
    }
    private bool MoveGuideInteraction(Vector2 point)
    {
        if(guideDrag==0 || Guide is not {} guide) return false;
        if(guideDrag>=4) {MoveCompass(guide,point);return true;}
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
            if(Math.Abs(p.X)<=GuideHalf(Guide)+20/Zoom && Math.Abs(Math.Abs(p.Y)-RulerEdge)<=20/Zoom) rulerEdge=p.Y<0?-RulerEdge:RulerEdge;
        }
        return SnapRulerPoint(point);
    }
    private Vector2 SnapRulerPoint(Vector2 point)
    {
        if(rulerEdge is not {} edge || Guide is not {} guide) return point;
        var local=GuideLocal(point);
        local=new Vector2(Math.Clamp(local.X,-GuideHalf(guide),GuideHalf(guide)),edge);
        return Vector2.Transform(local,Matrix3x2.CreateRotation(guide.Rotation))+guide.Center;
    }
    private void EndGuideInteraction() {guideDrag=0;rulerEdge=null;compassAngle=null;}

    // ---- The compass: a needle that stays put and a pencil that turns around it ----
    // Drag the needle to move it, the ↔ knob to open or close it (and turn it without drawing),
    // and the pencil to draw a circle or an arc with the pen's color and width.

    /// <summary>The pencil's angle while drawing, unwound (it can go round more than once).</summary>
    private float? compassAngle;
    /// <summary>The stroke being drawn by the compass: it is never straightened into a shape.</summary>
    private Stroke? compassStroke;

    private const float CompassKnob=34,CompassClose=44;

    private bool BeginCompass(BoardGuide guide,Vector2 point,Vector2 local)
    {
        float r=guide.Radius,s=1/Zoom;
        if(Vector2.Distance(local,new Vector2(-CompassClose*s,0))<18*s) {HideGuide();return true;}
        if(Vector2.Distance(local,new Vector2(r+CompassKnob*s,0))<20*s) guideDrag=4;
        else if(Vector2.Distance(local,new Vector2(r,0))<22*s)
        {
            guideDrag=5;
            compassAngle=guide.Rotation;
            if(Tool is PenTool or MarkerTool)
            {
                var start=guide.Center+new Vector2(MathF.Cos(guide.Rotation),MathF.Sin(guide.Rotation))*r;
                Checkpoint();
                current=compassStroke=new Stroke([start],Color,Width,PenStyle,Tool==MarkerTool,PenKind);
                strokes.Add(current);
                Touch();
            }
        }
        else if(local.Length()<24*s || MathF.Abs(local.Y)<10*s && local.X>0 && local.X<r) guideDrag=1;
        if(guideDrag==0) return false;
        guideDragStart=point;guideOriginalCenter=guide.Center;return true;
    }

    private void MoveCompass(BoardGuide guide,Vector2 point)
    {
        var offset=point-guide.Center;
        if(offset.LengthSquared()<1) return;
        float angle=MathF.Atan2(offset.Y,offset.X);
        if(guideDrag==4)
        {
            guide.Radius=Math.Clamp(offset.Length()-CompassKnob/Zoom,20/Zoom,4000);
            guide.Rotation=angle;
            Invalidate();return;
        }
        // The pencil follows the pointer round the needle; the line follows the circle in small steps.
        float from=compassAngle??guide.Rotation;
        float delta=angle-Wrap(from);
        while(delta>MathF.PI) delta-=2*MathF.PI;
        while(delta<-MathF.PI) delta+=2*MathF.PI;
        float to=from+delta;
        if(compassStroke is {} arc && current==arc)
        {
            float step=Math.Max(.01f,Math.Min(.05f,3/(guide.Radius*Zoom)));
            int count=Math.Max(1,(int)MathF.Ceiling(MathF.Abs(delta)/step));
            for(int i=1;i<=count;i++)
            {
                float a=from+delta*i/count;
                arc.Points.Add(guide.Center+new Vector2(MathF.Cos(a),MathF.Sin(a))*guide.Radius);
            }
            Touch();
        }
        compassAngle=to;
        guide.Rotation=Wrap(to);
        Invalidate();
    }

    private static float Wrap(float angle)
    {
        angle%=2*MathF.PI;
        return angle<-MathF.PI?angle+2*MathF.PI:angle>MathF.PI?angle-2*MathF.PI:angle;
    }

    /// <summary>Needle, arm, pencil, the ↔ knob and ×, drawn turned to the pencil's angle; the circle it would draw faintly.</summary>
    private void DrawCompass(CanvasDrawingSession drawing,BoardGuide guide,Windows.UI.Color line)
    {
        float r=guide.Radius,s=1/Zoom;
        // The whole circle, faint, around the needle (the drawing is turned, so it is drawn about the origin).
        using(var dash=new CanvasStrokeStyle {DashStyle=CanvasDashStyle.Dash})
            drawing.DrawCircle(Vector2.Zero,r,Windows.UI.Color.FromArgb(70,30,144,255),1.5f*s,dash);
        // The arm, with a hinge at the top like a real compass.
        var hinge=new Vector2(r/2,-Math.Min(r*.35f,90*s));
        drawing.DrawLine(Vector2.Zero,hinge,Windows.UI.Color.FromArgb(230,96,106,120),7*s);
        drawing.DrawLine(hinge,new Vector2(r,0),Windows.UI.Color.FromArgb(230,96,106,120),7*s);
        drawing.FillCircle(hinge,9*s,Windows.UI.Color.FromArgb(255,70,78,90));
        // The needle.
        drawing.FillCircle(Vector2.Zero,12*s,Windows.UI.Color.FromArgb(255,70,78,90));
        drawing.FillCircle(Vector2.Zero,4*s,Colors.White);
        // The pencil: its point on the circle, in the pen's color.
        drawing.FillCircle(new Vector2(r,0),12*s,Colors.White);
        drawing.FillCircle(new Vector2(r,0),8*s,Color);
        drawing.DrawCircle(new Vector2(r,0),12*s,line,1.5f*s);
        // Open or close it, and take it away.
        drawing.FillCircle(new Vector2(r+CompassKnob*s,0),16*s,Colors.White);
        drawing.DrawCircle(new Vector2(r+CompassKnob*s,0),16*s,line,s);
        using var format=new CanvasTextFormat {FontFamily="Segoe UI",FontSize=14*s,HorizontalAlignment=CanvasHorizontalAlignment.Center,VerticalAlignment=CanvasVerticalAlignment.Center};
        drawing.DrawText("↔",new Rect(r+(CompassKnob-16)*s,-16*s,32*s,32*s),Colors.Black,format);
        drawing.FillCircle(new Vector2(-CompassClose*s,0),16*s,Colors.White);
        drawing.DrawCircle(new Vector2(-CompassClose*s,0),16*s,line,s);
        drawing.DrawText("×",new Rect(-(CompassClose+16)*s,-16*s,32*s,32*s),Colors.Black,format);
        // The radius, in real centimetres.
        float cm=r/WorldPerMm/10;
        drawing.DrawText(cm.ToString("0.0")+" cm",new Rect(r/2-50*s,6*s,100*s,24*s),line,format);
    }

    /// <summary>
    /// A real-size ruler: millimetre ticks along the top edge, numbered in centimetres or millimetres.
    /// Sizes are divided by the zoom so it looks the same however the board is zoomed.
    /// </summary>
    private void DrawRuler(CanvasDrawingSession drawing,BoardGuide guide,float half,Windows.UI.Color line,Windows.UI.Color fill)
    {
        float edge=RulerEdge,mm=WorldPerMm,px=1/Zoom;
        var body=new Rect(-half,-edge,half*2,edge*2);
        drawing.FillRectangle(body,fill);
        drawing.DrawRectangle(body,line,px);
        using var format=new CanvasTextFormat {FontFamily="Segoe UI",FontSize=13*px};
        // Thin out ticks and numbers when millimetres are too close together on the screen.
        float onScreen=DipPerMm;
        int tickStep=onScreen>=3?1:onScreen>=1?5:10;
        float labelWidth=(guide.Millimetres?30:20)/onScreen;          // mm one number needs
        int labelStep=new[]{10,20,50,100,200}.First(s=>s>=labelWidth || s==200);
        int length=(int)MathF.Round(guide.LengthMm);
        for(int value=0;value<=length;value+=tickStep)
        {
            float x=-half+value*mm;
            float size=(value%10==0?18:value%5==0?12:7)*px;
            drawing.DrawLine(x,-edge,x,-edge+size,line,px);
            drawing.DrawLine(x,edge,x,edge-size*.6f,line,px);
            if(value%labelStep==0)
            {
                string text=guide.Millimetres?value.ToString():(value/10).ToString();
                drawing.DrawText(text,x-(text.Length*3.5f*px),-edge+19*px,line,format);
            }
        }
        string unit=guide.Millimetres?"mm":"cm";
        string total=guide.Millimetres?length+" mm":(length/10f).ToString("0.#")+" cm";
        drawing.DrawText($"{total} · {MathF.Round(guide.Rotation*180/MathF.PI)}°",-half+6*px,edge-18*px,line,format);
        drawing.DrawText(unit,half-26*px,edge-18*px,line,format);
    }

    private void DrawGuide(CanvasDrawingSession drawing)
    {
        if(Guide is not {} guide) return;
        var transform=drawing.Transform;
        drawing.Transform=Matrix3x2.CreateRotation(guide.Rotation)*Matrix3x2.CreateTranslation(guide.Center)*transform;
        try
        {
            float half=GuideHalf(guide);
            var line=Colors.DarkSlateGray;
            var fill=Windows.UI.Color.FromArgb(165,218,243,248);
            using var format=new CanvasTextFormat {FontFamily="Segoe UI",FontSize=12};
            if(guide.Kind==BoardGuideKind.Compass)
            {
                DrawCompass(drawing,guide,line);
                return;
            }
            if(guide.Kind==BoardGuideKind.Ruler)
            {
                DrawRuler(drawing,guide,half,line,fill);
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
