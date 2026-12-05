using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using Shape = Microsoft.UI.Xaml.Shapes;

namespace DBoard;

public sealed partial class MainWindow
{
    private Border? inkPaletteHost;
    private readonly List<Border> paletteCards = [];
    private readonly List<(Button Button,int Tool,int Slot)> paletteButtons = [];
    private readonly int[] penColors = [0,2,6];
    private readonly float[] penWidths = [4,4,4];
    private int activePen;
    private float markerWidth = 22;
    private Flyout? palettePopup;

    private Border CreateInkPalette()
    {
        var row = new StackPanel {Orientation=Orientation.Horizontal,Spacing=4};
        for (int slot=0;slot<3;slot++)
        {
            int captured=slot;
            var button=PaletteButton(Texts.Get("Pen")+" "+(slot+1));
            paletteButtons.Add((button,0,slot));
            button.Click += (_,_) =>
            {
                bool same=selectedInkTool==0 && activePen==captured && !(overlay?.PassThrough??false);
                activePen=captured; selectedInkTool=0; selectedPenColor=penColors[captured];
                if(overlay?.PassThrough==true) TogglePointer();
                ChangeInkTool();
                if(same) ShowToolSettings(button,0,captured);
            };
            row.Children.Add(button);
        }
        foreach(int tool in new[]{1,2})
        {
            int captured=tool;
            var button=PaletteButton(Texts.Get(tool==1?"Marker":"Eraser"));
            paletteButtons.Add((button,tool,0));
            button.Click += (_,_) =>
            {
                bool same=selectedInkTool==captured && !(overlay?.PassThrough??false);
                selectedInkTool=captured;
                if(overlay?.PassThrough==true) TogglePointer();
                ChangeInkTool();
                if(same) ShowToolSettings(button,captured,0);
            };
            row.Children.Add(button);
        }
        row.Children.Add(new Border {Width=1,Margin=new Thickness(4,8,4,8),Background=new SolidColorBrush(Colors.Gray),Opacity=.25});
        var pointer=PaletteButton(Texts.Get("SelectMove"));
        pointer.Content=new FontIcon {Glyph="\uE7C9",FontSize=22};
        paletteButtons.Add((pointer,3,0));
        pointer.Click += (_,_)=>{selectedInkTool=3;if(overlay?.PassThrough==true) TogglePointer();ChangeInkTool();};
        row.Children.Add(pointer);
        row.Children.Add(CreateShapeButton());
        var more=PaletteButton(Texts.Get("BoardOptions"));
        more.Content=new FontIcon {Glyph="\uE712",FontSize=22};
        var menu=new MenuFlyout {ShouldConstrainToRootBounds=false};
        foreach(var choice in new[]{("Blackboard",0),("Greenboard",3),("Whiteboard",1),("Transparent",2)})
        {
            var item=new MenuFlyoutItem {Text=Texts.Get(choice.Item1)};
            int value=choice.Item2;
            item.Click+=(_,_)=>{palettePopup?.Hide(); SetBoardBackground(value);};
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var fullscreen=new MenuFlyoutItem {Text=Texts.Get("FullScreen"),Icon=new FontIcon {Glyph="\uE740"}};
        fullscreen.Click+=(_,_)=>{palettePopup?.Hide();SetBoardFullScreen(!boardFullScreen);};
        menu.Items.Add(fullscreen);
        var open=new MenuFlyoutItem {Text=Texts.Get("OpenBoard"),Icon=new FontIcon {Glyph="\uE8E5"}};
        open.Click+=(_,_)=>{palettePopup?.Hide();_=OpenInkDocumentAsync();};menu.Items.Add(open);
        var save=new MenuFlyoutItem {Text=Texts.Get("SaveBoard"),Icon=new FontIcon {Glyph="\uE74E"}};
        save.Click+=(_,_)=>{palettePopup?.Hide(); _=SaveInkDocumentAsync();};
        menu.Items.Add(save);
        var saveAs=new MenuFlyoutItem {Text=Texts.Get("SaveBoardAs")};
        saveAs.Click+=(_,_)=>{palettePopup?.Hide();_=SaveInkDocumentAsync(true);};menu.Items.Add(saveAs);
        var export=new MenuFlyoutItem {Text=Texts.Get("ExportPng")};
        export.Click+=(_,_)=>{palettePopup?.Hide();_=SaveInkImageAsync();};menu.Items.Add(export);
        var picture=new MenuFlyoutItem {Text=Texts.Get("InsertPicture"),Icon=new FontIcon {Glyph="\uEB9F"}};
        picture.Click+=(_,_)=>{palettePopup?.Hide();_=InsertPictureAsync();};
        menu.Items.Add(picture);
        foreach(var option in new[]{("EnlargePicture",1.2),("ShrinkPicture",1/1.2),("DeletePicture",0.0)})
        {
            double factor=option.Item2;
            var item=new MenuFlyoutItem {Text=Texts.Get(option.Item1)};
            item.Click+=(_,_)=>{if(factor==0) ink!.DeleteSelectedPicture();else ink!.ScaleSelectedPicture(factor);};
            menu.Items.Add(item);
        }
        var interact=new MenuFlyoutItem {Text=Texts.Get("Interact")};
        interact.Click+=(_,_)=>TogglePointer();
        menu.Items.Add(interact);
        menu.Opening+=(_,_)=>
        {
            fullscreen.IsEnabled=overlay is null;
            interact.IsEnabled=overlay is not null;
            interact.Text=Texts.Get(overlay?.PassThrough==true?"BackToDrawing":"Interact");
        };
        more.Flyout=menu;
        row.Children.Add(more);
        var close=PaletteButton(Texts.Get("CloseBoard"));
        close.Content=new FontIcon {Glyph="\uE711",FontSize=20};
        close.Click+=(_,_)=>{palettePopup?.Hide(); Close();};
        row.Children.Add(close);

        var card=new Border {Child=row,Padding=new Thickness(8,4,8,4),CornerRadius=new CornerRadius(12),BorderThickness=new Thickness(1),
            Margin=new Thickness(6,4,6,4)};
        paletteCards.Add(card);
        AutomationProperties.SetName(card,Texts.Get("InkTools"));
        RefreshInkPalette();
        return card;
    }

    private void ShowToolSettings(Button button,int tool,int slot)
    {
        FlyoutBase.SetAttachedFlyout(button,new Flyout {Content=CreateToolSettings(tool,slot),ShouldConstrainToRootBounds=false});
        FlyoutBase.ShowAttachedFlyout(button);
    }

    private static Button PaletteButton(string label)
    {
        var button=new Button {Width=48,Height=56,Padding=new Thickness(6,2,6,2),CornerRadius=new CornerRadius(8),
            BorderThickness=new Thickness(2),Background=new SolidColorBrush(Colors.Transparent)};
        AutomationProperties.SetName(button,label);
        ToolTipService.SetToolTip(button,label);
        return button;
    }

    private UIElement CreateToolSettings(int tool,int slot)
    {
        var panel=new StackPanel {Spacing=12,Width=272};
        panel.Children.Add(new TextBlock {Text=Texts.Get(tool==0?"Pen":tool==1?"Marker":"Eraser"),FontSize=18});
        if(tool!=2)
        {
            var swatches=new Grid {ColumnSpacing=6,RowSpacing=6};
            for(int i=0;i<4;i++) swatches.ColumnDefinitions.Add(new ColumnDefinition());
            for(int i=0;i<2;i++) swatches.RowDefinitions.Add(new RowDefinition());
            var names=tool==0?ColorNames():new[]{Texts.Get("Yellow"),Texts.Get("Green"),Texts.Get("Pink"),Texts.Get("SkyBlue")};
            Color[] markerColors=[Colors.Gold,Colors.LimeGreen,Colors.HotPink,Colors.DeepSkyBlue];
            for(int i=0;i<names.Length;i++)
            {
                int index=i;
                var color=tool==0?colors[i]:markerColors[i];
                var swatch=new Button {Width=52,Height=44,Padding=new Thickness(10),CornerRadius=new CornerRadius(7),
                    Content=new Shape.Ellipse {Width=22,Height=22,Fill=new SolidColorBrush(color),
                        Stroke=new SolidColorBrush(Colors.Gray),StrokeThickness=1}};
                AutomationProperties.SetName(swatch,names[i]);
                ToolTipService.SetToolTip(swatch,names[i]);
                swatch.Click+=(_,_) =>
                {
                    selectedInkTool=tool;
                    if(tool==0) {activePen=slot; penColors[slot]=selectedPenColor=index;}
                    else selectedMarkerColor=index;
                    ChangeInkTool();
                };
                Grid.SetColumn(swatch,i%4); Grid.SetRow(swatch,i/4); swatches.Children.Add(swatch);
            }
            panel.Children.Add(swatches);
            var thicknessLabel=new TextBlock {Text=Texts.Get("StrokeWidth")};
            panel.Children.Add(thicknessLabel);
            var slider=new Slider {Minimum=tool==0?2:10,Maximum=tool==0?24:48,StepFrequency=1,Value=tool==0?penWidths[slot]:markerWidth};
            AutomationProperties.SetName(slider,Texts.Get("StrokeWidth"));
            slider.ValueChanged+=(_,e)=>
            {
                selectedInkTool=tool;
                if(tool==0) {activePen=slot; selectedPenColor=penColors[slot]; penWidths[slot]=(float)e.NewValue; selectedPenStyle=0;}
                else markerWidth=(float)e.NewValue;
                thicknessLabel.Text=Texts.Get("StrokeWidth")+" · "+(int)e.NewValue;
                ChangeInkTool();
            };
            panel.Children.Add(slider);
            if(tool==0)
            {
                var styles=new StackPanel {Orientation=Orientation.Horizontal,Spacing=6};
                foreach(var option in new[]{("Solid",0),("Dotted",1),("Thick",2),("Rounded",3)})
                {
                    int value=option.Item2;
                    var item=new Button {Content=Texts.Get(option.Item1),Padding=new Thickness(8)};
                    item.Click+=(_,_)=>{activePen=slot; selectedPenColor=penColors[slot]; selectedInkTool=0;selectedPenStyle=value;ChangeInkTool();};
                    styles.Children.Add(item);
                }
                panel.Children.Add(styles);
            }
        }
        else
        {
            var sizes=new StackPanel {Orientation=Orientation.Horizontal,Spacing=10};
            string[] names=["SmallEraser","MediumEraser","LargeEraser"];
            for(int i=0;i<3;i++)
            {
                int value=i;
                var size=12+i*8;
                var button=new Button {Width=76,Height=64,Content=new Shape.Ellipse {Width=size,Height=size,
                    Stroke=new SolidColorBrush(Colors.Gray),StrokeThickness=2}};
                AutomationProperties.SetName(button,Texts.Get(names[i]));
                ToolTipService.SetToolTip(button,Texts.Get(names[i]));
                button.Click+=(_,_)=>{selectedInkTool=2; selectedEraserSize=value;ChangeInkTool();};
                sizes.Children.Add(button);
            }
            panel.Children.Add(sizes);
        }
        return panel;
    }

    private void RefreshInkPalette()
    {
        bool dark=Root.ActualTheme==ElementTheme.Dark;
        foreach(var card in paletteCards)
        {
            card.Background=new SolidColorBrush(dark?Color.FromArgb(255,42,42,42):Colors.White);
            card.BorderBrush=new SolidColorBrush(dark?Color.FromArgb(255,72,72,72):Color.FromArgb(255,222,222,222));
        }
        foreach(var entry in paletteButtons)
        {
            bool selected=selectedInkTool==entry.Tool && (entry.Tool!=0 || activePen==entry.Slot) && !(overlay?.PassThrough??false);
            entry.Button.BorderBrush=new SolidColorBrush(selected?Colors.DodgerBlue:Colors.Transparent);
            if(entry.Tool==3) continue;
            Color[] markers=[Colors.Gold,Colors.LimeGreen,Colors.HotPink,Colors.DeepSkyBlue];
            var color=entry.Tool==0?colors[penColors[entry.Slot]]:entry.Tool==1?markers[selectedMarkerColor]:Colors.LightPink;
            entry.Button.Content=ToolIcon(entry.Tool,color);
        }
    }

    private static UIElement ToolIcon(int tool,Color color)
    {
        var canvas=new Canvas {Width=28,Height=44};
        void Rect(double x,double y,double w,double h,Color fill,double radius=1)
        {
            var shape=new Shape.Rectangle {Width=w,Height=h,Fill=new SolidColorBrush(fill),RadiusX=radius,RadiusY=radius,
                Stroke=new SolidColorBrush(Color.FromArgb(255,160,160,160)),StrokeThickness=.6};
            Canvas.SetLeft(shape,x); Canvas.SetTop(shape,y);canvas.Children.Add(shape);
        }
        if(tool==2)
        {
            Rect(5,10,18,14,Colors.LightPink,3);
            Rect(5,24,18,17,Color.FromArgb(255,181,187,195),2);
        }
        else
        {
            Rect(7,16,14,27,Colors.WhiteSmoke,2);
            Rect(7,19,14,8,color);
            if(tool==1) Rect(6,5,16,9,color,1);
            else
            {
                var tip=new Shape.Polygon {Fill=new SolidColorBrush(color),Stroke=new SolidColorBrush(Colors.Gray),StrokeThickness=.6,
                    Points=new PointCollection {new Point(14,1),new Point(8,14),new Point(20,14)}};
                canvas.Children.Add(tip);
            }
            Rect(8,13,12,4,Colors.LightGray,1);
        }
        return canvas;
    }

    private void ShowInkPalette()
    {
        AppWindow.Show();
        Activate();
        if(palettePopup is null)
        {
            // FlyoutPresenter's theme maximum is narrower than the complete tool row.
            // Root-bound constraints and presenter constraints are independent.
            var style=new Style {TargetType=typeof(FlyoutPresenter)};
            style.Setters.Add(new Setter {Property=FrameworkElement.MaxWidthProperty,Value=double.PositiveInfinity});
            palettePopup=new Flyout {Content=CreateInkPalette(),ShouldConstrainToRootBounds=false,FlyoutPresenterStyle=style};
        }
        palettePopup.ShowAt(inkPaletteHost!);
    }
}
