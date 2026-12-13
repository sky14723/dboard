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
    private readonly float[] penWidths = [4,3,12];
    private int activePen;
    private float markerWidth = 22;
    private Flyout? palettePopup;

    private Border CreateInkPalette(bool popup=false)
    {
        var row = new StackPanel {Orientation=Orientation.Horizontal,Spacing=4};
        for (int slot=0;slot<3;slot++)
        {
            int captured=slot;
            var button=PaletteButton(Texts.Get(new[]{"Ballpoint","Pencil","Brush"}[slot]));
            AutomationProperties.SetAutomationId(button,"PenTool"+slot);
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
        // Undo is always in the row; redo and the move-board tool appear when there is room
        // (they are also in the … menu and on Ctrl+Y / two fingers / the mouse wheel).
        var extras=new List<Button>();
        var pan=CreatePanButton();row.Children.Add(pan);extras.Add(pan);
        var (undoButton,redoButton)=CreateHistoryButtons();
        row.Children.Add(undoButton);row.Children.Add(redoButton);extras.Add(redoButton);
        // Erase the whole board in one tap (undo brings it back).
        var clearAll=PaletteButton(Texts.Get("ClearInk"));clearAll.Content=new FontIcon {Glyph="\uE74D",FontSize=22};
        AutomationProperties.SetAutomationId(clearAll,popup?"ClearBoardPopupTool":"ClearBoardTool");
        clearAll.Click+=(_,_)=>ink?.ClearInk();row.Children.Add(clearAll);var first=new List<Button>{clearAll};
        // Class tools beside the board: a timer over it and the document camera in a small window.
        var timer=PaletteButton(Texts.Get("Timer"));timer.Content=new FontIcon {Glyph="\uE916",FontSize=22};
        AutomationProperties.SetAutomationId(timer,"BoardTimerTool");
        timer.Click+=(_,_)=>{palettePopup?.Hide();ToggleTimer();};row.Children.Add(timer);extras.Add(timer);
        var camera=PaletteButton(Texts.Get("CameraBeside"));camera.Content=new FontIcon {Glyph="\uE722",FontSize=22};
        AutomationProperties.SetAutomationId(camera,"BoardCameraTool");
        camera.Click+=(_,_)=>{palettePopup?.Hide();_=OpenCameraBesideAsync();};row.Children.Add(camera);extras.Add(camera);
        var insert=PaletteButton(Texts.Get("InsertPicture"));insert.Content=new FontIcon {Glyph="\uEB9F",FontSize=22};
        AutomationProperties.SetAutomationId(insert,"InsertPictureTool");
        insert.Click+=async (_,_)=>{palettePopup?.Hide();await InsertPictureAsync();};row.Children.Add(insert);
        var text=PaletteButton(Texts.Get("ShapeText"));text.Content=new TextBlock {Text="T",FontSize=24};
        AutomationProperties.SetAutomationId(text,"InsertTextTool");textToolButtons.Add(text);
        text.Click+=(_,_)=>AddBoardShape(BoardShapeKind.Text,text);row.Children.Add(text);
        var directShapes=AddDirectShapes(row);
        var guideButtons=AddGuideButtons(row);
        row.Children.Add(CreateShapeButton());
        var more=PaletteButton(Texts.Get("BoardOptions"));
        more.Content=new FontIcon {Glyph="\uE712",FontSize=22};
        AutomationProperties.SetAutomationId(more,popup?"BoardOptionsPopupMenu":"BoardOptionsMenu");
        var menu=new MenuFlyout {ShouldConstrainToRootBounds=false};
        var timerItem=new MenuFlyoutItem {Text=Texts.Get("Timer"),Icon=new FontIcon {Glyph="\uE916"}};
        AutomationProperties.SetAutomationId(timerItem,popup?"BoardTimerPopupMenu":"BoardTimerMenu");
        timerItem.Click+=(_,_)=>{palettePopup?.Hide();ToggleTimer();};menu.Items.Add(timerItem);
        var cameraItem=new MenuFlyoutItem {Text=Texts.Get("CameraBeside"),Icon=new FontIcon {Glyph="\uE722"}};
        AutomationProperties.SetAutomationId(cameraItem,popup?"BoardCameraPopupMenu":"BoardCameraMenu");
        cameraItem.Click+=(_,_)=>{palettePopup?.Hide();_=OpenCameraBesideAsync();};menu.Items.Add(cameraItem);
        var toolsItem=new MenuFlyoutSubItem {Text=Texts.Get("ClassTools"),Icon=new FontIcon {Glyph="\uE90F"}};
        AutomationProperties.SetAutomationId(toolsItem,popup?"BoardToolsPopupMenu":"BoardToolsMenu");
        foreach(var item in ClassToolItems(popup?"BoardPopupTool":"BoardTool")) toolsItem.Items.Add(item);
        menu.Items.Add(toolsItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach(var choice in mode==BoardMode.Lesson?[]:new[]{("Blackboard",0),("Greenboard",3),("Whiteboard",1),("Transparent",2)})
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
        // Also here for a narrow window, where the erase-all button doesn't fit on the bar.
        var clearItem=new MenuFlyoutItem {Text=Texts.Get("ClearInk"),Icon=new FontIcon {Glyph="\uE74D"}};
        clearItem.Click+=(_,_)=>{palettePopup?.Hide();ink?.ClearInk();};menu.Items.Add(clearItem);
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
        AddBoardViewMenuItems(menu);
        menu.Opening+=(_,_)=>
        {
            fullscreen.IsEnabled=overlay is null;
            timerItem.IsEnabled=overlay is null;
            interact.IsEnabled=overlay is not null;
            interact.Text=Texts.Get(overlay?.PassThrough==true?"BackToDrawing":"Interact");
        };
        more.Flyout=menu;
        row.Children.Add(more);
        var close=PaletteButton(Texts.Get("CloseBoard"));
        close.Content=new FontIcon {Glyph="\uE711",FontSize=20};
        close.Click+=(_,_)=>{palettePopup?.Hide(); Close();};
        var contents=new Grid {ColumnSpacing=4};contents.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(1,GridUnitType.Star)});contents.ColumnDefinitions.Add(new ColumnDefinition {Width=GridLength.Auto});
        var scroller=new ScrollViewer {Content=row,HorizontalScrollMode=ScrollMode.Enabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Hidden,
            VerticalScrollMode=ScrollMode.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,ZoomMode=ZoomMode.Disabled};
        contents.Children.Add(scroller);Grid.SetColumn(close,1);contents.Children.Add(close);
        var card=new Border {Child=contents,Padding=new Thickness(8,4,8,4),CornerRadius=new CornerRadius(12),BorderThickness=new Thickness(1),
            Margin=new Thickness(6,4,6,4)};
        paletteCards.Add(card);
        paletteLayouts.Add(new PaletteLayout(card,directShapes,guideButtons,extras,popup,first));
        AutomationProperties.SetName(card,Texts.Get("InkTools"));
        RefreshInkPalette();
        UpdatePaletteLayout();
        return card;
    }

    /// <summary>The tray starts (or shows) the camera as a small always-on-top window beside this board.</summary>
    /// <summary>Class tools open in the tray's own windows, on top of this screen.</summary>
    private async Task OpenClassToolAsync(int index)
    {
        if (!await TrayCommands.SendAsync((byte)(ClassTools.FirstCommand + index))) await ShowErrorAsync(Texts.Get("CannotContactTray"));
    }

    /// <summary>"Class tools": timer, number board, roulette, lots, dice, clock, magnifier, QR. Ids are prefix + tool id.</summary>
    private List<MenuFlyoutItem> ClassToolItems(string idPrefix)
    {
        var items = new List<MenuFlyoutItem>();
        for (int i = 0; i < ClassTools.All.Length; i++)
        {
            int index = i;
            var (key, glyph, id, _) = ClassTools.All[i];
            if (ClassTools.Hidden(id)) continue;
            var item = new MenuFlyoutItem { Text = Texts.Get(key), Icon = new FontIcon { Glyph = glyph } };
            AutomationProperties.SetAutomationId(item, idPrefix + id);
            item.Click += (_, _) => { palettePopup?.Hide(); _ = OpenClassToolAsync(index); };
            items.Add(item);
        }
        return items;
    }

    private AppBarButton AddClassToolsButton(string idPrefix)
    {
        var button = new AppBarButton { Label = Texts.Get("ClassTools"), Icon = new FontIcon { Glyph = "\uE90F" }, };
        var menu = new MenuFlyout();
        foreach (var item in ClassToolItems(idPrefix)) menu.Items.Add(item);
        button.Flyout = menu;
        AutomationProperties.SetAutomationId(button, idPrefix + "Menu");
        Toolbar.PrimaryCommands.Add(button);
        return button;
    }

    private async Task OpenCameraBesideAsync()
    {
        if (!await TrayCommands.SendAsync(TrayCommands.CameraBeside)) await ShowErrorAsync(Texts.Get("CannotContactTray"));
    }

    private void ShowToolSettings(Button button,int tool,int slot)
    {
        FlyoutBase.SetAttachedFlyout(button,new Flyout {Content=new ScrollViewer {Content=CreateToolSettings(tool,slot),MaxHeight=560},ShouldConstrainToRootBounds=false});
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
        panel.Children.Add(new TextBlock {Text=Texts.Get(tool==0?new[]{"Ballpoint","Pencil","Brush"}[slot]:tool==1?"Marker":"Eraser"),FontSize=18});
        if(tool!=2)
        {
            panel.Children.Add(CreateInkColorEditor(tool,slot));
            var thicknessLabel=new TextBlock {Text=Texts.Get("StrokeWidth")};
            panel.Children.Add(thicknessLabel);
            var slider=new Slider {Minimum=tool==0?2:10,Maximum=tool==0?24:48,StepFrequency=1,Value=tool==0?penWidths[slot]:markerWidth};
            AutomationProperties.SetName(slider,Texts.Get("StrokeWidth"));
            slider.ValueChanged+=(_,e)=>
            {
                selectedInkTool=tool;
                if(tool==0) {activePen=slot; selectedPenColor=penColors[slot]; penWidths[slot]=(float)e.NewValue;}
                if(overlay?.PassThrough==true) TogglePointer();
                else markerWidth=(float)e.NewValue;
                thicknessLabel.Text=Texts.Get("StrokeWidth")+" · "+(int)e.NewValue;
                ChangeInkTool();SaveInkPreferences();
            };
            panel.Children.Add(slider);
            if(tool==0)
            {
                var styles=new StackPanel {Orientation=Orientation.Horizontal,Spacing=6};
                var styleButtons=new List<Button>();
                // The pen's current style stays highlighted, so it is clear which one is in use.
                void ShowStyle(){for(int i=0;i<styleButtons.Count;i++) styleButtons[i].Style=i==penStyles[slot]?(Style)Application.Current.Resources["AccentButtonStyle"]:null;}
                foreach(var option in new[]{("Solid",0),("Dotted",1),("Thick",2),("Rounded",3)})
                {
                    int value=option.Item2;
                    var item=new Button {Content=Texts.Get(option.Item1),Padding=new Thickness(8)};
                    AutomationProperties.SetAutomationId(item,"PenStyle"+value);
                    item.Click+=(_,_)=>
                    {
                        activePen=slot; selectedPenColor=penColors[slot]; selectedInkTool=0; penStyles[slot]=value;
                        if(overlay?.PassThrough==true) TogglePointer();
                        ChangeInkTool();SaveInkPreferences();ShowStyle();
                    };
                    styles.Children.Add(item);styleButtons.Add(item);
                }
                ShowStyle();
                panel.Children.Add(styles);
            }
        }
        else
        {
            var sizes=new StackPanel {Orientation=Orientation.Horizontal,Spacing=10};
            var sizeLabel=new TextBlock {Text=Texts.Get("EraserSize")+" · "+(int)eraserSize};
            var sizeSlider=new Slider {Minimum=8,Maximum=150,StepFrequency=1,Value=eraserSize};
            AutomationProperties.SetName(sizeSlider,Texts.Get("EraserSize"));
            AutomationProperties.SetAutomationId(sizeSlider,"EraserSizeSlider");
            sizeSlider.ValueChanged+=(_,e)=>{selectedInkTool=2;eraserSize=(float)e.NewValue;sizeLabel.Text=Texts.Get("EraserSize")+" · "+(int)eraserSize;ChangeInkTool();SaveInkPreferences();};
            string[] names=["SmallEraser","MediumEraser","LargeEraser"];
            for(int i=0;i<3;i++)
            {
                int value=i;
                var size=12+i*8;
                var button=new Button {Width=76,Height=64,Content=new Shape.Ellipse {Width=size,Height=size,
                    Stroke=new SolidColorBrush(Colors.Gray),StrokeThickness=2}};
                AutomationProperties.SetName(button,Texts.Get(names[i]));
                ToolTipService.SetToolTip(button,Texts.Get(names[i]));
                button.Click+=(_,_)=>{selectedInkTool=2; sizeSlider.Value=EraserPresets[value];eraserSize=EraserPresets[value];ChangeInkTool();SaveInkPreferences();};
                sizes.Children.Add(button);
            }
            panel.Children.Add(sizes);
            panel.Children.Add(sizeLabel);
            panel.Children.Add(sizeSlider);
            panel.Children.Add(CreateEraserModeSetting());
        }
        return panel;
    }

    private void RefreshInkPalette()
    {
        bool dark=Root.ActualTheme==ElementTheme.Dark;
        // The floating toolbar window is the same colour as its card: one bar on the screen.
        if(overlay is not null && overlayGrip?.Visibility==Visibility.Visible) Root.Background=new SolidColorBrush(dark?Color.FromArgb(255,42,42,42):Colors.White);
        foreach(var card in paletteCards)
        {
            card.Background=new SolidColorBrush(dark?Color.FromArgb(255,42,42,42):Colors.White);
            card.BorderBrush=new SolidColorBrush(dark?Color.FromArgb(255,72,72,72):Color.FromArgb(255,222,222,222));
        }
        foreach(var entry in paletteButtons)
        {
            bool selected=selectedInkTool==entry.Tool && (entry.Tool!=0 || activePen==entry.Slot) && !(overlay?.PassThrough??false);
            entry.Button.BorderBrush=new SolidColorBrush(selected?Colors.DodgerBlue:Colors.Transparent);
            if(entry.Tool>=BoardInk.SelectTool) continue;
            Color[] markers=[Colors.Gold,Colors.LimeGreen,Colors.HotPink,Colors.DeepSkyBlue];
            var color=entry.Tool==0?PenColor(entry.Slot):entry.Tool==1?(selectedMarkerColor<0?customMarkerColor:markers[selectedMarkerColor]):Colors.LightPink;
            entry.Button.Content=ToolIcon(entry.Tool,color,entry.Slot);
        }
    }

    private static UIElement ToolIcon(int tool,Color color,int penKind=0)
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
            Rect(7,16,14,27,tool==0 && penKind==1?Colors.BurlyWood:tool==0 && penKind==2?Colors.SaddleBrown:Colors.WhiteSmoke,2);
            Rect(7,19,14,8,color);
            if(tool==1) Rect(6,5,16,9,color,1);
            else
            {
                var tip=new Shape.Polygon {Fill=new SolidColorBrush(color),Stroke=new SolidColorBrush(Colors.Gray),StrokeThickness=.6,
                    Points=penKind==2?new PointCollection {new Point(20,1),new Point(6,10),new Point(9,15),new Point(19,15)}:new PointCollection {new Point(14,1),new Point(8,14),new Point(20,14)}};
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
            palettePopup=new Flyout {Content=CreateInkPalette(true),ShouldConstrainToRootBounds=false,FlyoutPresenterStyle=style};
        }
        UpdatePaletteLayout();
        palettePopup.ShowAt(inkPaletteHost!);
    }
}
