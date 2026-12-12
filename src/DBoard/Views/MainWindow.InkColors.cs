using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Windows.UI;

namespace DBoard;
public sealed partial class MainWindow
{
    private const string InkPreferenceKey=@"Software\DBoard\Ink";
    private readonly Color[] customPenColors=[Colors.White,Colors.OrangeRed,Colors.MediumPurple];
    private Color customMarkerColor=Colors.Gold;
    private readonly List<Color> savedInkColors=[];
    private Color PenColor(int slot)=>penColors[slot]>=0?colors[penColors[slot]]:customPenColors[slot];
    private static uint ColorValue(Color c)=>(uint)(c.A<<24|c.R<<16|c.G<<8|c.B);
    private static Color FromColorValue(uint value)=>Color.FromArgb((byte)(value>>24),(byte)(value>>16),(byte)(value>>8),(byte)value);
    private void LoadInkPreferences()
    {
        try
        {
            using var key=Registry.CurrentUser.OpenSubKey(InkPreferenceKey);
            for(int i=0;i<3;i++)
            {
                if(key?.GetValue("PenColor"+i) is string text && uint.TryParse(text,System.Globalization.NumberStyles.HexNumber,null,out var value))
                {customPenColors[i]=FromColorValue(value);penColors[i]=-1;}
                if(key?.GetValue("PenWidth"+i) is string width && float.TryParse(width,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var w))
                    penWidths[i]=Math.Clamp(w,2,24);
            }
            if(key?.GetValue("Palette") is string[] palette)
                foreach(var text in palette.Take(14)) if(uint.TryParse(text,System.Globalization.NumberStyles.HexNumber,null,out var value)) savedInkColors.Add(FromColorValue(value));
            for(int i=0;i<3;i++) if(key?.GetValue("PenStyle"+i) is int style) penStyles[i]=Math.Clamp(style,0,3);
            touchHold=key?.GetValue("TouchHold") is not int hold || hold!=0;
            palmCluster=key?.GetValue("PalmCluster") is int cluster && cluster!=0;
            if(key?.GetValue("EraserSize") is int eraser) eraserSize=Math.Clamp(eraser,8,150);
            palmErase=key?.GetValue("PalmErase") is not int palm || palm!=0;
            inkSmoothing=key?.GetValue("Smoothing") is int smoothing ? Math.Clamp(smoothing,0,2) : 0;
            eraseWholeStrokes=key?.GetValue("EraseWholeStrokes") is int whole && whole!=0;
            shapeRecognition=key?.GetValue("StraightenShapes") is int straighten && straighten!=0;
            selectedPenColor=penColors[activePen];
        }
        catch(Exception error) when(error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }
    /// <summary>The digital board's last background: 0 blackboard, 1 whiteboard, 2 transparent, 3 green board.</summary>
    private static int SavedBoardBackground()
    {
        try
        {
            using var key=Registry.CurrentUser.OpenSubKey(InkPreferenceKey);
            return key?.GetValue("Background") is int value && value is >= 0 and <= 3 ? value : 0;
        }
        catch(Exception error) when(error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return 0; }
    }
    private static void SaveBoardBackground(int value)
    {
        try
        {
            using var key=Registry.CurrentUser.CreateSubKey(InkPreferenceKey);
            key.SetValue("Background",value,RegistryValueKind.DWord);
        }
        catch(Exception error) when(error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }
    private void SaveInkPreferences()
    {
        try
        {
            using var key=Registry.CurrentUser.CreateSubKey(InkPreferenceKey);
            for(int i=0;i<3;i++) {key.SetValue("PenColor"+i,ColorValue(PenColor(i)).ToString("X8"));key.SetValue("PenWidth"+i,penWidths[i].ToString(System.Globalization.CultureInfo.InvariantCulture));}
            for(int i=0;i<3;i++) key.SetValue("PenStyle"+i,penStyles[i],RegistryValueKind.DWord);
            key.SetValue("TouchHold",touchHold?1:0,RegistryValueKind.DWord);
            key.SetValue("PalmCluster",palmCluster?1:0,RegistryValueKind.DWord);
            key.SetValue("EraserSize",(int)eraserSize,RegistryValueKind.DWord);
            key.SetValue("PalmErase",palmErase?1:0,RegistryValueKind.DWord);
            key.SetValue("Smoothing",inkSmoothing,RegistryValueKind.DWord);
            key.SetValue("EraseWholeStrokes",eraseWholeStrokes?1:0,RegistryValueKind.DWord);
            key.SetValue("StraightenShapes",shapeRecognition?1:0,RegistryValueKind.DWord);
            key.SetValue("Palette",savedInkColors.Select(c=>ColorValue(c).ToString("X8")).ToArray(),RegistryValueKind.MultiString);
        }
        catch(Exception error) when(error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }
    private void SelectInkColor(int tool,int slot,Color color)
    {
        selectedInkTool=tool;
        if(tool==0) {activePen=slot;penColors[slot]=selectedPenColor=-1;customPenColors[slot]=color;}
        else {selectedMarkerColor=-1;customMarkerColor=color;}
        ChangeInkTool();SaveInkPreferences();
    }
    private UIElement CreateInkColorEditor(int tool,int slot)
    {
        var panel=new StackPanel {Spacing=6};
        Color[][] palettes=
        [
            [Colors.Black,Colors.White,Colors.OrangeRed,Colors.DodgerBlue,Colors.LimeGreen,Colors.Gold,Colors.MediumPurple],
            [Colors.Crimson,Colors.DarkOrange,Colors.DeepPink,Colors.RoyalBlue,Colors.Teal,Colors.DarkViolet,Colors.Brown],
            [Colors.LightPink,Colors.PeachPuff,Colors.LightYellow,Colors.LightGreen,Colors.LightSkyBlue,Colors.Plum,Colors.LightGray]
        ];
        UIElement Swatches(IEnumerable<Color> values)
        {
            var grid=new Grid {ColumnSpacing=4,RowSpacing=4};
            for(int i=0;i<7;i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            int index=0;
            foreach(var color in values)
            {
                if(index%7==0) grid.RowDefinitions.Add(new RowDefinition());
                var swatch=new Button {Width=34,Height=34,Padding=new Thickness(5),Content=new Border {Width=22,Height=22,CornerRadius=new CornerRadius(11),
                    Background=new SolidColorBrush(color),BorderBrush=new SolidColorBrush(Colors.Gray),BorderThickness=new Thickness(1)}};
                AutomationProperties.SetName(swatch,"#"+ColorValue(color).ToString("X8"));
                swatch.Click+=(_,_)=>SelectInkColor(tool,slot,color);
                Grid.SetRow(swatch,index/7);Grid.SetColumn(swatch,index%7);grid.Children.Add(swatch);index++;
            }
            return grid;
        }
        string[] names=["BasicPalette","VividPalette","PastelPalette"];
        for(int i=0;i<3;i++) {panel.Children.Add(new TextBlock {Text=Texts.Get(names[i])});panel.Children.Add(Swatches(palettes[i]));}
        var saved=new ContentControl();
        void RefreshSaved() => saved.Content=savedInkColors.Count==0?null:Swatches(savedInkColors);
        panel.Children.Add(new TextBlock {Text=Texts.Get("MyPalette")});panel.Children.Add(saved);RefreshSaved();
        var custom=new Button {Content=Texts.Get("CustomColor")};
        custom.Click+=(_,_)=>
        {
            var content=new StackPanel {Spacing=8};
            var picker=new ColorPicker {Color=tool==0?PenColor(slot):ink!.Color,
                IsAlphaEnabled=true,IsAlphaSliderVisible=true,IsHexInputVisible=true,IsColorChannelTextInputVisible=true,Width=272};
            picker.ColorChanged+=(_,e)=>SelectInkColor(tool,slot,e.NewColor);
            var add=new Button {Content=Texts.Get("AddToPalette")};
            add.Click+=(_,_)=>{if(!savedInkColors.Contains(picker.Color)) {if(savedInkColors.Count>=14) savedInkColors.RemoveAt(0);savedInkColors.Add(picker.Color);SaveInkPreferences();RefreshSaved();}};
            content.Children.Add(picker);content.Children.Add(add);
            new Flyout {Content=content,ShouldConstrainToRootBounds=false}.ShowAt(custom);
        };
        panel.Children.Add(custom);return panel;
    }
}
