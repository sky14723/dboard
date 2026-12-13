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
    private sealed record PaletteLayout(Border Card,List<Button> Shapes,StackPanel Guides,List<Button> Extras,bool Popup,List<Button> First);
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
            var button=PaletteButton(Texts.Get(kind.ToString()));button.Content=new TextBlock {Text=kind switch {BoardGuideKind.Ruler=>"▱",BoardGuideKind.Compass=>"⊙",_=>"◠"},FontSize=28};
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
        // The transparent board's floating toolbar keeps its compact set; the window is sized to fit it.
        if(!popup && overlay is not null) return CompactPaletteWidth+32+52; // with the erase-all button
        return Math.Max(240,(popup?screen:Root.ActualWidth>0?Math.Min(Root.ActualWidth,screen):screen)-(popup?64:96));
    }
    private void UpdatePaletteLayout()
    {
        foreach(var layout in paletteLayouts)
        {
            double budget=PaletteAvailableWidth(layout.Popup);
            // Buttons that come before the shapes (erase all): shown whenever they fit, and they take their room first.
            bool first=budget>=CompactPaletteWidth+layout.First.Count*52;
            foreach(var button in layout.First) button.Visibility=first?Visibility.Visible:Visibility.Collapsed;
            if(first) budget-=layout.First.Count*52;
            int count=Math.Clamp((int)Math.Floor((budget-CompactPaletteWidth)/52),0,layout.Shapes.Count);
            // The floating toolbar's window is sized to the card, so the card must never be squeezed: a cap
            // there cut off the "more" button under the close button when buttons came out wider than planned.
            double cap=!layout.Popup && overlay is not null?double.PositiveInfinity:budget;
            if(layout.Card.MaxWidth!=cap) layout.Card.MaxWidth=cap;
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
    private const double OverlayGripWidth=28, OverlayBottomPadding=8;
    private const string OverlayBarName="OverlayBar";
    private BoardCursorArea? overlayGrip;
    private Brush? normalRootBackground;
    private bool placingOverlayBar;

    /// <summary>
    /// The transparent board's toolbar floats like a button bar: no title bar, just the tools and a
    /// grip to drag it by. It opens where it was last put on its monitor (first time: top centre).
    /// </summary>
    private void ShowFloatingToolbar(bool floating)
    {
        if(AppWindow.Presenter is OverlappedPresenter presenter) presenter.SetBorderAndTitleBar(true,!floating);
        if(floating && overlayGrip is null)
        {
            overlayGrip=new BoardCursorArea {Width=OverlayGripWidth,HorizontalAlignment=HorizontalAlignment.Left,Background=new SolidColorBrush(Colors.Transparent),
                Cursor=Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.SizeAll)};
            overlayGrip.Children.Add(new FontIcon {Glyph="\uE784",FontSize=16,Opacity=.6,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center});
            Grid.SetRow(overlayGrip,1);
            Grid.SetRowSpan(overlayGrip,2);
            HookToolbarDrag(overlayGrip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(overlayGrip,"OverlayToolbarGrip");
            ToolTipService.SetToolTip(overlayGrip,Texts.Get("MoveToolbar"));
            Root.Children.Add(overlayGrip);
        }
        if(overlayGrip is not null) overlayGrip.Visibility=floating?Visibility.Visible:Visibility.Collapsed;
        TitleBar.Visibility=floating?Visibility.Collapsed:Visibility.Visible;
        Root.RowDefinitions[0].Height=new GridLength(floating?0:40);
        Toolbar.Margin=new Thickness(floating?OverlayGripWidth:0,0,0,floating?OverlayBottomPadding:0);
        if(!floating) Toolbar.MinHeight=0;
        // Floating: the tools start right after the grip, so they never cover it even if the window is a pixel short.
        Toolbar.HorizontalAlignment=floating?HorizontalAlignment.Left:HorizontalAlignment.Center;
        Toolbar.OverflowButtonVisibility=floating?CommandBarOverflowButtonVisibility.Collapsed:CommandBarOverflowButtonVisibility.Auto;
        // Hide the caption buttons that a content-extended title bar still draws over the tools.
        try { AppWindow.TitleBar.PreferredHeightOption=floating?TitleBarHeightOption.Collapsed:TitleBarHeightOption.Standard; }
        catch (Exception error) when (error is ArgumentException or System.Runtime.InteropServices.COMException) { }
        if(floating)
        {
            normalRootBackground??=Root.Background;
            RefreshInkPalette();
        }
        else if(normalRootBackground is not null) Root.Background=normalRootBackground;
    }

    private bool watchingPaletteSize;

    /// <summary>The first time the transparent board opens, the tools may not be laid out yet when the window is
    /// sized (it came out too short and cut them off): size it again once they have their real size.</summary>
    private void WatchPaletteSize()
    {
        if (watchingPaletteSize || inkPaletteHost is null) return;
        watchingPaletteSize = true;
        inkPaletteHost.SizeChanged += (_, e) =>
        {
            if (overlay is null || placingOverlayBar || draggingToolbar) return;
            double needed = e.NewSize.Height + inkPaletteHost.Margin.Top + inkPaletteHost.Margin.Bottom;
            double scale = Root.XamlRoot?.RasterizationScale ?? 1;
            if (Toolbar.MinHeight + .5 < needed || AppWindow.Size.Height < (needed + OverlayBottomPadding) * scale - 1)
                DispatcherQueue.TryEnqueue(ResizeOverlayToolbar);
        };
    }

    private void ResizeOverlayToolbar()
    {
        WatchPaletteSize();
        double scale=Root.XamlRoot?.RasterizationScale??1;
        var work=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest).WorkArea;
        UpdatePaletteLayout();
        // The bar's compact height can be less than the tool card in it, which then spilled out below
        // and was cut off by the window: make the bar at least as tall as the card.
        if(inkPaletteHost is { } tools)
        {
            tools.Measure(new Windows.Foundation.Size(double.PositiveInfinity,double.PositiveInfinity));
            if(tools.DesiredSize.Height>0) Toolbar.MinHeight=tools.DesiredSize.Height;
        }
        Toolbar.Measure(new Windows.Foundation.Size(double.PositiveInfinity,double.PositiveInfinity));
        var want=Toolbar.DesiredSize;
        // The desired size already holds the toolbar's margins: the grip on the left, the padding below.
        if(want.Width<200 || want.Height<40) want=new Windows.Foundation.Size(CompactPaletteWidth+16+OverlayGripWidth,80+OverlayBottomPadding);
        // Never wider than the tool card needs: the bar's own measure can come out far wider than the tools
        // (an empty stretch on the right on a high-DPI screen).
        double wantWidth=want.Width+8;
        if(inkPaletteHost is { } card && card.DesiredSize.Width>100) wantWidth=Math.Min(wantWidth,OverlayGripWidth+card.DesiredSize.Width+16);
        int width=(int)Math.Min(work.Width-16,Math.Ceiling(wantWidth*scale));
        int height=(int)Math.Ceiling((want.Height+2)*scale);
        int x,y;
        if(overlayAnchor is { } pen)
        {
            // Opened from the pen button: unfold beside it, towards the middle of the screen.
            overlayAnchor=null;
            bool leftHalf=pen.X+pen.Width/2<work.X+work.Width/2;
            x=leftHalf?pen.X+pen.Width+(int)(8*scale):pen.X-width-(int)(8*scale);
            y=pen.Y+pen.Height/2-height/2;
        }
        else
        {
            var offset=DisplayPlacement.Offset(OverlayBarName)??new Windows.Graphics.PointInt32((work.Width-width)/2,12);
            x=work.X+offset.X;y=work.Y+offset.Y;
        }
        x=Math.Clamp(x,work.X,Math.Max(work.X,work.X+work.Width-width));y=Math.Clamp(y,work.Y,Math.Max(work.Y,work.Y+work.Height-height));
        placingOverlayBar=true;
        try { AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x,y,width,height)); }
        finally { placingOverlayBar=false; }
    }

    private Windows.Graphics.PointInt32 dragCursor,dragWindow;
    private bool draggingToolbar;

    /// <summary>Drag the floating toolbar by its grip (mouse, pen or finger).</summary>
    private void HookToolbarDrag(UIElement grip)
    {
        grip.PointerPressed+=(_,e)=>
        {
            if(!Native.GetCursorPos(out var cursor)) return;
            draggingToolbar=grip.CapturePointer(e.Pointer);
            dragCursor=new Windows.Graphics.PointInt32(cursor.X,cursor.Y);
            dragWindow=AppWindow.Position;
            e.Handled=true;
        };
        grip.PointerMoved+=(_,e)=>
        {
            if(!draggingToolbar || !Native.GetCursorPos(out var cursor)) return;
            var work=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest).WorkArea;
            int x=dragWindow.X+cursor.X-dragCursor.X, y=dragWindow.Y+cursor.Y-dragCursor.Y;
            // Keep it on the board's monitor: the transparent board covers only that one.
            x=Math.Clamp(x,work.X,Math.Max(work.X,work.X+work.Width-AppWindow.Size.Width));
            y=Math.Clamp(y,work.Y,Math.Max(work.Y,work.Y+work.Height-AppWindow.Size.Height));
            AppWindow.Move(new Windows.Graphics.PointInt32(x,y));
            e.Handled=true;
        };
        void End(object sender,Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if(!draggingToolbar) return;
            draggingToolbar=false;
            grip.ReleasePointerCapture(e.Pointer);
            SaveOverlayToolbarPlace();
        }
        grip.PointerReleased+=End;
        grip.PointerCaptureLost+=(_,_)=>{ if(draggingToolbar){ draggingToolbar=false; SaveOverlayToolbarPlace(); } };
        grip.PointerCanceled+=End;
    }

    /// <summary>Dragged by its grip: remember where, from the monitor's top-left.</summary>
    private void SaveOverlayToolbarPlace()
    {
        if(overlay is null || placingOverlayBar) return;
        var work=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest).WorkArea;
        DisplayPlacement.SaveOffset(OverlayBarName,new Windows.Graphics.PointInt32(AppWindow.Position.X-work.X,AppWindow.Position.Y-work.Y));
    }

    private void AddBoardShape(BoardShapeKind kind,Button anchor)
    {
        palettePopup?.Hide();
        if(overlay?.PassThrough==true) TogglePointer();
        if(kind is BoardShapeKind.Note or BoardShapeKind.Text)
        {
            ink!.AddShape(kind,overlay?.Width??(float)ink.View.ActualWidth,overlay?.Height??(float)ink.View.ActualHeight);
            selectedInkTool=3;ChangeInkTool();
            DispatcherQueue.TryEnqueue(()=>ShowObjectProperties(inkPaletteHost is not null?FindTextAnchor():anchor));
            return;
        }
        // Rectangle, ellipse, triangle, line: drag on the board to draw it at any size (a tap gives the usual size).
        ink!.PendingShape=kind;
        ink.Tool=BoardInk.ShapeTool;
    }

    /// <summary>After a shape is drawn the palette shows the select tool; the selection's ⋯ button opens its properties.</summary>
    private void HookShapeEvents()
    {
        ink!.ShapeDrawn+=()=>{selectedInkTool=3;ChangeInkTool();};
        rulerCorrection=ReadRulerCorrection();
        Root.Loaded+=(_,_)=>UpdateRulerScale();
        Root.SizeChanged+=(_,_)=>UpdateRulerScale();
        AppWindow.Changed+=(_,e)=>{if(e.DidPositionChange||e.DidSizeChange) UpdateRulerScale(); if(e.DidPositionChange) SaveOverlayToolbarPlace();};
        ink.PropertiesRequested+=at=>DispatcherQueue.TryEnqueue(()=>{if(overlay is null) ShowObjectProperties(ink.View,at); else ShowObjectProperties(FindTextAnchor());});
    }
    private Button FindTextAnchor() => textToolButtons.First();
    private readonly List<Button> textToolButtons=[];
    private void UseGuide(BoardGuideKind kind,Button anchor)
    {
        if(overlay?.PassThrough==true) TogglePointer();
        if(ink!.Guide?.Kind==kind) {ShowGuideSettings(anchor);return;}
        ink.ToggleGuide(kind,overlay?.Width??(float)ink.View.ActualWidth,overlay?.Height??(float)ink.View.ActualHeight);
    }
    /// <summary>The teacher's correction when the ruler doesn't match a real one (100 = as the monitor reports).</summary>
    private double rulerCorrection=100;

    /// <summary>
    /// Real millimetres on this monitor: Windows knows its physical size (from the display's EDID).
    /// Some projectors and TVs report none or a wrong one; then 96 DPI is assumed and the correction fixes it.
    /// </summary>
    private void UpdateRulerScale()
    {
        if(ink is null) return;
        double scale=Root.XamlRoot?.RasterizationScale??1;
        double dipPerMm=96/25.4;
        try
        {
            var monitor=Native.MonitorFromWindow(WinRT.Interop.WindowNative.GetWindowHandle(this),2);
            if(monitor!=0 && Native.GetDpiForMonitor(monitor,2,out uint dpi,out _)==0 && dpi is >=20 and <=1200) dipPerMm=dpi/25.4/scale;
        }
        catch(Exception error) when(error is DllNotFoundException or EntryPointNotFoundException) { }
        float value=(float)(dipPerMm*rulerCorrection/100);
        if(Math.Abs(ink.DipPerMm-value)<.0001f) return;
        ink.DipPerMm=value;ink.Invalidate();
    }

    private double ReadRulerCorrection()
    {
        try
        {
            using var key=AppStorage.OpenSubKey(InkPreferenceKey);
            if(key?.GetValue("RulerCorrection") is string text && double.TryParse(text,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var value))
                return Math.Clamp(value,50,200);
        }
        catch(Exception error) when(error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return 100;
    }

    private void SaveRulerCorrection()
    {
        try
        {
            using var key=AppStorage.CreateSubKey(InkPreferenceKey);
            key.SetValue("RulerCorrection",rulerCorrection.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch(Exception error) when(error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }

    private void ShowGuideSettings(Button anchor)
    {
        if(ink?.Guide is not {} guide) return;
        var panel=new StackPanel {Width=272,Spacing=10};
        var rotation=new NumberBox {Header=Texts.Get("GuideRotation"),Minimum=-360,Maximum=360,Value=guide.Rotation*180/Math.PI,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline};
        rotation.ValueChanged+=(_,_)=>{if(double.IsFinite(rotation.Value)) ink.ChangeGuide(g=>g.Rotation=(float)(rotation.Value*Math.PI/180));};panel.Children.Add(rotation);
        if(guide.Kind==BoardGuideKind.Ruler)
        {
            // Length in the unit shown on the ruler: 10–100 cm or 100–1000 mm.
            var units=new RadioButtons {Header=Texts.Get("RulerUnit"),MaxColumns=2,ItemsSource=new[]{"cm","mm"},SelectedIndex=guide.Millimetres?1:0};
            AutomationProperties.SetAutomationId(units,"RulerUnit");
            var length=new NumberBox {SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline,SmallChange=1,LargeChange=10};
            AutomationProperties.SetAutomationId(length,"RulerLength");
            bool updating=false;
            void ShowLength()
            {
                updating=true;
                bool mm=guide.Millimetres;
                length.Header=Texts.Get(mm?"RulerLengthMm":"RulerLengthCm");
                length.Minimum=mm?100:10;length.Maximum=mm?1000:100;length.SmallChange=mm?10:1;
                length.Value=mm?Math.Round(guide.LengthMm):Math.Round(guide.LengthMm/10,1);
                updating=false;
            }
            units.SelectionChanged+=(_,_)=>{ink.ChangeGuide(g=>g.Millimetres=units.SelectedIndex==1);ShowLength();};
            length.ValueChanged+=(_,_)=>
            {
                if(updating || !double.IsFinite(length.Value)) return;
                double mm=guide.Millimetres?length.Value:length.Value*10;
                ink.ChangeGuide(g=>g.LengthMm=(float)Math.Clamp(mm,100,1000));
            };
            ShowLength();
            panel.Children.Add(units);panel.Children.Add(length);
            var correction=new NumberBox {Header=Texts.Get("RulerCorrection"),Minimum=50,Maximum=200,Value=rulerCorrection,SmallChange=1,LargeChange=5,
                SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline};
            AutomationProperties.SetAutomationId(correction,"RulerCorrection");
            correction.ValueChanged+=(_,_)=>
            {
                if(!double.IsFinite(correction.Value)) return;
                rulerCorrection=Math.Clamp(correction.Value,50,200);
                SaveRulerCorrection();UpdateRulerScale();
            };
            panel.Children.Add(correction);
            panel.Children.Add(new TextBlock {Text=Texts.Get("RulerCorrectionHelp"),TextWrapping=TextWrapping.Wrap,Opacity=.75});
        }
        else if(guide.Kind==BoardGuideKind.Compass)
        {
            // The radius in real centimetres, like the ruler.
            double perCm=ink.DipPerMm*10/ink.Zoom;
            var radius=new NumberBox {Header=Texts.Get("CompassRadius"),Minimum=.5,Maximum=100,SmallChange=.5,LargeChange=1,Value=Math.Round(guide.Radius/perCm,1),
                SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline};
            AutomationProperties.SetAutomationId(radius,"CompassRadius");
            radius.ValueChanged+=(_,_)=>{if(double.IsFinite(radius.Value)) ink.ChangeGuide(g=>g.Radius=(float)(Math.Clamp(radius.Value,.5,100)*perCm));};
            panel.Children.Add(radius);
            panel.Children.Add(new TextBlock {Text=Texts.Get("CompassHelp"),TextWrapping=TextWrapping.Wrap,Opacity=.75});
        }
        else
        {
            var size=new NumberBox {Header=Texts.Get("ObjectWidth"),Minimum=160,Maximum=1200,Value=guide.Length,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline};
            size.ValueChanged+=(_,_)=>{if(double.IsFinite(size.Value)) ink.ChangeGuide(g=>g.Length=(float)size.Value);};panel.Children.Add(size);
        }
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
