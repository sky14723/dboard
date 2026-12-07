using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

public sealed partial class MainWindow
{
    private Button CreateShapeButton()
    {
        var button=PaletteButton(Texts.Get("Shapes"));
        AutomationProperties.SetAutomationId(button,"ShapeMenuTool");
        button.Content=new FontIcon {Glyph="\uEB3C",FontSize=22};
        var menu=new MenuFlyout {ShouldConstrainToRootBounds=false};
        foreach(var kind in Enum.GetValues<BoardShapeKind>())
        {
            var item=new MenuFlyoutItem {Text=Texts.Get("Shape"+kind)};
            item.Click+=(_,_)=>AddBoardShape(kind,button);
            menu.Items.Add(item);
        }
        foreach(var kind in Enum.GetValues<BoardGuideKind>())
        {
            var item=new MenuFlyoutItem {Text=Texts.Get(kind.ToString())};
            AutomationProperties.SetAutomationId(item,"GuideMenu"+kind);
            item.Click+=(_,_)=>DispatcherQueue.TryEnqueue(()=>UseGuide(kind,button));menu.Items.Add(item);
        }
        var guideEdit=new MenuFlyoutItem {Text=Texts.Get("GuideSettings")};
        AutomationProperties.SetAutomationId(guideEdit,"GuideSettingsMenu");
        guideEdit.Click+=(_,_)=>DispatcherQueue.TryEnqueue(()=>ShowGuideSettings(button));menu.Items.Add(guideEdit);
        menu.Items.Add(new MenuFlyoutSeparator());
        var edit=new MenuFlyoutItem {Text=Texts.Get("ObjectProperties")};
        edit.Click+=(_,_)=>DispatcherQueue.TryEnqueue(()=>ShowObjectProperties(button));
        menu.Opening+=(_,_)=>{edit.IsEnabled=ink?.HasSelectedObject==true;guideEdit.IsEnabled=ink?.Guide is not null;};
        menu.Items.Add(edit);button.Flyout=menu;
        return button;
    }

    private void ShowObjectProperties(FrameworkElement anchor,Windows.Foundation.Point? at=null)
    {
        if(ink?.SelectedBounds is not {} bounds) return;
        var panel=new StackPanel {Spacing=12,Width=300};
        panel.Children.Add(new TextBlock {Text=Texts.Get("ObjectProperties"),FontSize=18});
        TextBox? textEditor=null;
        if(ink.SelectedShape is {Kind:BoardShapeKind.Note or BoardShapeKind.Text} textShape)
        {
            textEditor=new TextBox {Text=textShape.Text,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=100,MaxHeight=180,MaxLength=100000,PlaceholderText=Texts.Get("EnterText")};
            AutomationProperties.SetAutomationId(textEditor,"BoardTextEditor");
            var editor=textEditor;
            editor.TextChanged+=(_,_)=>ink.UpdateSelectedShape(s=>s.Text=editor.Text);panel.Children.Add(editor);
            var keyboard=new Button {Content=Texts.Get("TouchKeyboard")};
            keyboard.Click+=(_,_)=>ShowTouchKeyboard(editor);panel.Children.Add(keyboard);
            var fontSize=new NumberBox {Header=Texts.Get("TextSize"),Minimum=8,Maximum=200,Value=textShape.FontSize,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline};
            fontSize.ValueChanged+=(_,_)=>{if(double.IsFinite(fontSize.Value)) ink.UpdateSelectedShape(s=>s.FontSize=(float)fontSize.Value);};panel.Children.Add(fontSize);
            panel.Children.Add(ColorButton(textShape.TextColor,Texts.Get("TextColor"),c=>ink.UpdateSelectedShape(s=>s.TextColor=c)));
        }
        var size=new StackPanel {Orientation=Orientation.Horizontal,Spacing=8};
        var width=new NumberBox {Header=Texts.Get("ObjectWidth"),Minimum=1,Maximum=16384,Value=bounds.Width,Width=144,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline};
        var height=new NumberBox {Header=Texts.Get("ObjectHeight"),Minimum=1,Maximum=16384,Value=bounds.Height,Width=144,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline};
        width.ValueChanged+=(_,_)=>ink.ResizeSelectedObject(width.Value,height.Value);
        height.ValueChanged+=(_,_)=>ink.ResizeSelectedObject(width.Value,height.Value);
        size.Children.Add(width);size.Children.Add(height);panel.Children.Add(size);
        if(ink.SelectedShape is {} shape)
        {
            var thickness=new NumberBox {Header=Texts.Get("OutlineWidth"),Minimum=0,Maximum=64,Value=shape.StrokeWidth,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline};
            thickness.ValueChanged+=(_,_)=>{if(double.IsFinite(thickness.Value)) ink.UpdateSelectedShape(s=>s.StrokeWidth=(float)thickness.Value);};
            panel.Children.Add(thickness);
            if(shape.Kind!=BoardShapeKind.Line)
            {
                var filled=new CheckBox {Content=Texts.Get("FillEnabled"),IsChecked=shape.FillEnabled};
                filled.Checked+=(_,_)=>ink.UpdateSelectedShape(s=>s.FillEnabled=true);
                filled.Unchecked+=(_,_)=>ink.UpdateSelectedShape(s=>s.FillEnabled=false);
                panel.Children.Add(filled);
                panel.Children.Add(PaintEditor("FillColor",shape.FillStart,shape.FillEnd,shape.FillGradient,
                    c=>ink.UpdateSelectedShape(s=>s.FillStart=c),c=>ink.UpdateSelectedShape(s=>s.FillEnd=c),g=>ink.UpdateSelectedShape(s=>s.FillGradient=g)));
            }
            panel.Children.Add(PaintEditor("OutlineColor",shape.StrokeStart,shape.StrokeEnd,shape.StrokeGradient,
                c=>ink.UpdateSelectedShape(s=>s.StrokeStart=c),c=>ink.UpdateSelectedShape(s=>s.StrokeEnd=c),g=>ink.UpdateSelectedShape(s=>s.StrokeGradient=g)));
            var vertical=new CheckBox {Content=Texts.Get("VerticalGradient"),IsChecked=shape.GradientVertical};
            vertical.Checked+=(_,_)=>ink.UpdateSelectedShape(s=>s.GradientVertical=true);
            vertical.Unchecked+=(_,_)=>ink.UpdateSelectedShape(s=>s.GradientVertical=false);
            panel.Children.Add(vertical);
        }
        var delete=new Button {Content=Texts.Get("DeleteObject")};
        var flyout=new Flyout {ShouldConstrainToRootBounds=false,Content=new ScrollViewer {Content=panel,MaxHeight=560}};
        var done=new Button {Content=Texts.Get("Done")};AutomationProperties.SetAutomationId(done,"FinishObjectEdit");
        done.Click+=(_,_)=>flyout.Hide();panel.Children.Insert(1,done);
        flyout.Opened+=(_,_)=>textEditor?.Focus(FocusState.Programmatic);
        flyout.Closed+=(_,_)=>{overlay?.Show();};
        delete.Click+=(_,_)=>{ink.DeleteSelectedPicture();flyout.Hide();};panel.Children.Add(delete);
        overlay?.Hide();
        if(at is {} point) flyout.ShowAt(anchor,new FlyoutShowOptions {Position=point,Placement=FlyoutPlacementMode.RightEdgeAlignedTop});
        else flyout.ShowAt(anchor);
    }

    private void ShowTouchKeyboard(TextBox editor)
    {
        editor.Focus(FocusState.Programmatic);
        try
        {
            if(Windows.UI.ViewManagement.InputPaneInterop.GetForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)).TryShow()) return;
        }
        catch(Exception error) {((App)Application.Current).LogOperation("Touch keyboard",error.Message);}
        try {System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"osk.exe")) {UseShellExecute=true});}
        catch(Exception error) {_=ShowErrorAsync(Texts.Format("BoardFileError",error.Message));}
    }

    private UIElement PaintEditor(string label,Color first,Color second,bool gradient,Action<Color> setFirst,Action<Color> setSecond,Action<bool> setGradient)
    {
        var panel=new StackPanel {Spacing=6};
        panel.Children.Add(new TextBlock {Text=Texts.Get(label),FontWeight=Microsoft.UI.Text.FontWeights.SemiBold});
        // One tap colours: the common ones, then the full picker below.
        var quick=new VariableSizedWrapGrid {Orientation=Orientation.Horizontal,MaximumRowsOrColumns=8,ItemWidth=34,ItemHeight=34};
        var firstButton=ColorButton(first,Texts.Get("StartColor"),setFirst);
        foreach(var color in QuickColors)
        {
            var swatch=new Button {Width=30,Height=30,Padding=new Thickness(0),Background=new SolidColorBrush(color),
                BorderBrush=new SolidColorBrush(Colors.Gray),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(15)};
            AutomationProperties.SetName(swatch,Texts.Get(label)+" "+ColorName(color));
            swatch.Click+=(_,_)=>{setFirst(color);((Border)((StackPanel)firstButton.Content).Children[0]).Background=new SolidColorBrush(color);};
            quick.Children.Add(swatch);
        }
        panel.Children.Add(quick);
        var row=new StackPanel {Orientation=Orientation.Horizontal,Spacing=8};
        row.Children.Add(firstButton);
        var end=ColorButton(second,Texts.Get("EndColor"),setSecond);end.IsEnabled=gradient;row.Children.Add(end);
        panel.Children.Add(row);
        var toggle=new CheckBox {Content=Texts.Get("Gradient"),IsChecked=gradient};
        toggle.Checked+=(_,_)=>{end.IsEnabled=true;setGradient(true);};
        toggle.Unchecked+=(_,_)=>{end.IsEnabled=false;setGradient(false);};
        panel.Children.Add(toggle);
        return panel;
    }

    private static readonly Color[] QuickColors=
    [
        Colors.Black,Colors.White,Color.FromArgb(255,229,57,53),Color.FromArgb(255,251,140,0),Color.FromArgb(255,253,216,53),
        Color.FromArgb(255,67,160,71),Color.FromArgb(255,30,136,229),Color.FromArgb(255,142,36,170),
    ];
    private static string ColorName(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static Button ColorButton(Color color,string name,Action<Color> changed)
    {
        var swatch=new Border {Width=34,Height=24,Background=new SolidColorBrush(color),BorderBrush=new SolidColorBrush(Colors.Gray),BorderThickness=new Thickness(1)};
        var content=new StackPanel {Orientation=Orientation.Horizontal,Spacing=6};content.Children.Add(swatch);content.Children.Add(new TextBlock {Text=name,VerticalAlignment=VerticalAlignment.Center});
        var button=new Button {Content=content};AutomationProperties.SetName(button,name);
        button.Click+=(_,_)=>
        {
            var picker=new ColorPicker {Color=((SolidColorBrush)swatch.Background).Color,IsAlphaEnabled=true,IsAlphaSliderVisible=true,
                IsColorSliderVisible=true,IsColorChannelTextInputVisible=true,IsHexInputVisible=true,Width=272};
            picker.ColorChanged+=(_,e)=>{swatch.Background=new SolidColorBrush(e.NewColor);changed(e.NewColor);};
            new Flyout {Content=picker,ShouldConstrainToRootBounds=false}.ShowAt(button);
        };
        return button;
    }
}
