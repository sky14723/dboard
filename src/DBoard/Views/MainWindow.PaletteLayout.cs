using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Shape=Microsoft.UI.Xaml.Shapes;

namespace DBoard;
public sealed partial class MainWindow
{
    private sealed record PaletteLayout(Border Card,List<Button> Shapes,StackPanel Guides,List<Button> Extras,bool Popup);
    private readonly List<PaletteLayout> paletteLayouts=[];
    // Always-visible buttons, including undo. Optional groups take the room left, in this order:
    // direct shape buttons, then redo, the move-board tool, the timer and the camera, then the ruler/protractor buttons.
    private const double CompactPaletteWidth=664;

    private List<Button> AddDirectShapes(StackPanel row)
    {
        var group=new StackPanel {Orientation=Orientation.Horizontal,Spacing=4,Visibility=Visibility.Collapsed};
        var buttons=new List<Button>();
        foreach(var kind in new[]{BoardShapeKind.Rectangle,BoardShapeKind.Ellipse,BoardShapeKind.Triangle,BoardShapeKind.Line,BoardShapeKind.Note})
        {
            var button=PaletteButton(Texts.Get("Shape"+kind));button.Content=ShapeToolIcon(kind);
            AutomationProperties.SetAutomationId(button,"DirectShape"+kind);
            button.Click+=(_,_)=>AddBoardShape(kind,button);
            group.Children.Add(button);buttons.Add(button);
        }
        row.Children.Add(group);
        return buttons;
    }
    private StackPanel AddGuideButtons(StackPanel row)
    {
        var group=new StackPanel {Orientation=Orientation.Horizontal,Spacing=4,Visibility=Visibility.Collapsed};
        foreach(var kind in Enum.GetValues<BoardGuideKind>())
        {
            var button=PaletteButton(Texts.Get(kind.ToString()));button.Content=new TextBlock {Text=kind==BoardGuideKind.Ruler?"▱":"◠",FontSize=28};
            AutomationProperties.SetAutomationId(button,"Direct"+kind);
            button.Click+=(_,_)=>UseGuide(kind,button);group.Children.Add(button);
        }
        row.Children.Add(group);return group;
    }
    private static UIElement ShapeToolIcon(BoardShapeKind kind)
    {
        var brush=new SolidColorBrush(Colors.Gray);
        if(kind==BoardShapeKind.Ellipse) return new Shape.Ellipse {Width=26,Height=22,Stroke=brush,StrokeThickness=2};
        if(kind==BoardShapeKind.Line) return new Shape.Line {X1=0,Y1=24,X2=26,Y2=0,Stroke=brush,StrokeThickness=2};
        if(kind==BoardShapeKind.Triangle) return new Shape.Polygon {Points=new PointCollection {new Point(14,1),new Point(1,25),new Point(27,25)},Stroke=brush,StrokeThickness=2};
        return new Shape.Rectangle {Width=26,Height=24,Stroke=brush,StrokeThickness=2,RadiusX=kind==BoardShapeKind.Note?3:0,RadiusY=kind==BoardShapeKind.Note?3:0,
            Fill=kind==BoardShapeKind.Note?new SolidColorBrush(Colors.Gold):new SolidColorBrush(Colors.Transparent)};
    }
    private double PaletteAvailableWidth(bool popup)
    {
        double scale=Root.XamlRoot?.RasterizationScale??1;
        double screen=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest).WorkArea.Width/scale;
        return Math.Max(240,(popup?screen:Root.ActualWidth>0?Math.Min(Root.ActualWidth,screen):screen)-(popup?64:96));
    }
    private void UpdatePaletteLayout()
    {
        foreach(var layout in paletteLayouts)
        {
            double budget=PaletteAvailableWidth(layout.Popup);
            int count=Math.Clamp((int)Math.Floor((budget-CompactPaletteWidth)/52),0,layout.Shapes.Count);
            if(layout.Card.MaxWidth!=budget) layout.Card.MaxWidth=budget;
            if(layout.Shapes.Count>0 && layout.Shapes[0].Parent is StackPanel group)
            {
                group.Visibility=count>0?Visibility.Visible:Visibility.Collapsed;
                for(int i=0;i<layout.Shapes.Count;i++) layout.Shapes[i].Visibility=i<count?Visibility.Visible:Visibility.Collapsed;
            }
            double extrasWidth=layout.Extras.Count*52;
            bool extras=budget>=CompactPaletteWidth+count*52+extrasWidth;
            foreach(var button in layout.Extras) button.Visibility=extras?Visibility.Visible:Visibility.Collapsed;
            layout.Guides.Visibility=budget>=CompactPaletteWidth+count*52+(extras?extrasWidth:0)+104?Visibility.Visible:Visibility.Collapsed;
        }
    }
    private void ResizeOverlayToolbar()
    {
        double scale=Root.XamlRoot?.RasterizationScale??1;
        var work=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest).WorkArea;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)Math.Min(work.Width-16,(CompactPaletteWidth+128)*scale),(int)(150*scale)));
    }
    private void AddBoardShape(BoardShapeKind kind,Button anchor)
    {
        palettePopup?.Hide();
        if(overlay?.PassThrough==true) TogglePointer();
        ink!.AddShape(kind,overlay?.Width??(float)ink.View.ActualWidth,overlay?.Height??(float)ink.View.ActualHeight);
        selectedInkTool=3;ChangeInkTool();
        if(kind is BoardShapeKind.Note or BoardShapeKind.Text) DispatcherQueue.TryEnqueue(()=>ShowObjectProperties(inkPaletteHost is not null?FindTextAnchor():anchor));
    }
    private Button FindTextAnchor() => textToolButtons.First();
    private readonly List<Button> textToolButtons=[];
    private void UseGuide(BoardGuideKind kind,Button anchor)
    {
        if(overlay?.PassThrough==true) TogglePointer();
        if(ink!.Guide?.Kind==kind) {ShowGuideSettings(anchor);return;}
        ink.ToggleGuide(kind,overlay?.Width??(float)ink.View.ActualWidth,overlay?.Height??(float)ink.View.ActualHeight);
    }
    private void ShowGuideSettings(Button anchor)
    {
        if(ink?.Guide is not {} guide) return;
        var panel=new StackPanel {Width=272,Spacing=10};
        var rotation=new NumberBox {Header=Texts.Get("GuideRotation"),Minimum=-360,Maximum=360,Value=guide.Rotation*180/Math.PI,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline};
        rotation.ValueChanged+=(_,_)=>{if(double.IsFinite(rotation.Value)) ink.ChangeGuide(g=>g.Rotation=(float)(rotation.Value*Math.PI/180));};panel.Children.Add(rotation);
        var size=new NumberBox {Header=Texts.Get("ObjectWidth"),Minimum=160,Maximum=1200,Value=guide.Length,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline};
        size.ValueChanged+=(_,_)=>{if(double.IsFinite(size.Value)) ink.ChangeGuide(g=>g.Length=(float)size.Value);};panel.Children.Add(size);
        if(guide.Kind==BoardGuideKind.Protractor)
        {
            var angle=new NumberBox {Header=Texts.Get("MeasuredAngle"),Minimum=0,Maximum=180,Value=guide.MeasuredAngle,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline};
            angle.ValueChanged+=(_,_)=>{if(double.IsFinite(angle.Value)) ink.ChangeGuide(g=>g.MeasuredAngle=(float)angle.Value);};panel.Children.Add(angle);
        }
        panel.Children.Add(new TextBlock {Text=Texts.Get("GuideHelp"),TextWrapping=TextWrapping.Wrap});
        var close=new Button {Content=Texts.Get("HideGuide")};
        AutomationProperties.SetAutomationId(close,"HideGuideButton");
        var flyout=new Flyout {Content=panel,ShouldConstrainToRootBounds=false};
        close.Click+=(_,_)=>{ink.HideGuide();flyout.Hide();};panel.Children.Add(close);flyout.ShowAt(anchor);
    }
}
