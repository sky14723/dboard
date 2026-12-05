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
        button.Content=new FontIcon {Glyph="\uEB3C",FontSize=22};
        var menu=new MenuFlyout {ShouldConstrainToRootBounds=false};
        foreach(var kind in Enum.GetValues<BoardShapeKind>())
        {
            var item=new MenuFlyoutItem {Text=Texts.Get("Shape"+kind)};
            item.Click+=(_,_)=>
            {
                palettePopup?.Hide();
                ink!.AddShape(kind,overlay?.Width??(float)ink.View.ActualWidth,overlay?.Height??(float)ink.View.ActualHeight);
                selectedInkTool=3;ChangeInkTool();
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var edit=new MenuFlyoutItem {Text=Texts.Get("ObjectProperties")};
        edit.Click+=(_,_)=>DispatcherQueue.TryEnqueue(()=>ShowObjectProperties(button));
        menu.Opening+=(_,_)=>edit.IsEnabled=ink?.HasSelectedObject==true;
        menu.Items.Add(edit);button.Flyout=menu;
        return button;
    }

    private void ShowObjectProperties(Button anchor)
    {
        if(ink?.SelectedBounds is not {} bounds) return;
        var panel=new StackPanel {Spacing=12,Width=300};
        panel.Children.Add(new TextBlock {Text=Texts.Get("ObjectProperties"),FontSize=18});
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
        delete.Click+=(_,_)=>{ink.DeleteSelectedPicture();flyout.Hide();};panel.Children.Add(delete);
        flyout.ShowAt(anchor);
    }

    private UIElement PaintEditor(string label,Color first,Color second,bool gradient,Action<Color> setFirst,Action<Color> setSecond,Action<bool> setGradient)
    {
        var panel=new StackPanel {Spacing=6};
        panel.Children.Add(new TextBlock {Text=Texts.Get(label),FontWeight=Microsoft.UI.Text.FontWeights.SemiBold});
        var row=new StackPanel {Orientation=Orientation.Horizontal,Spacing=8};
        row.Children.Add(ColorButton(first,Texts.Get("StartColor"),setFirst));
        var end=ColorButton(second,Texts.Get("EndColor"),setSecond);end.IsEnabled=gradient;row.Children.Add(end);
        panel.Children.Add(row);
        var toggle=new CheckBox {Content=Texts.Get("Gradient"),IsChecked=gradient};
        toggle.Checked+=(_,_)=>{end.IsEnabled=true;setGradient(true);};
        toggle.Unchecked+=(_,_)=>{end.IsEnabled=false;setGradient(false);};
        panel.Children.Add(toggle);
        return panel;
    }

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
