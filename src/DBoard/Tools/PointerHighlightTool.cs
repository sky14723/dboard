using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

/// <summary>Turns the pointer highlight on or off and sets its look: highlighter, ring or spotlight; color; size.
/// The highlight stays on after this card is closed (the tray's menu turns it off too).</summary>
internal sealed class PointerHighlightTool : ClassTool
{
    private Button? toggle;
    private readonly Button[] shapes = new Button[3];
    private readonly List<Button> swatches = [];

    public override string TitleKey => "PointerHighlight";
    public override Windows.Foundation.Size DesignSize => new(440, 430);

    public override FrameworkElement Build(ToolWindow window)
    {
        var white = new SolidColorBrush(Colors.White);
        var root = new StackPanel { Spacing = 12, Padding = new Thickness(16, 4, 16, 16) };
        toggle = ToolWindow.CardButton("", "PointerHighlightToggle", PointerHighlight.Toggle, 20);
        toggle.HorizontalAlignment = HorizontalAlignment.Stretch;
        toggle.MinHeight = 60;
        root.Children.Add(toggle);

        root.Children.Add(new TextBlock { Text = Texts.Get("PointerShapeLabel"), Foreground = white, Opacity = .8 });
        var shapeRow = new Grid { ColumnSpacing = 6 };
        string[] keys = ["PointerShapeHighlighter", "PointerShapeRing", "PointerShapeSpotlight"];
        for (int i = 0; i < 3; i++)
        {
            int value = i;
            shapeRow.ColumnDefinitions.Add(new ColumnDefinition());
            shapes[i] = ToolWindow.CardButton(Texts.Get(keys[i]), "PointerShape" + i, () => { ToolSettings.Set("PointerShape", value); Changed(); }, 15);
            shapes[i].HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(shapes[i], i);
            shapeRow.Children.Add(shapes[i]);
        }
        root.Children.Add(shapeRow);

        root.Children.Add(new TextBlock { Text = Texts.Get("PointerColorLabel"), Foreground = white, Opacity = .8 });
        var colorRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        for (int i = 0; i < PointerHighlight.Colors.Length; i++)
        {
            int value = i;
            var swatch = new Button
            {
                Width = 44, Height = 44, Padding = new Thickness(0), CornerRadius = new CornerRadius(22),
                Background = new SolidColorBrush(PointerHighlight.Colors[i]),
                BorderBrush = white,
            };
            AutomationProperties.SetAutomationId(swatch, "PointerColor" + i);
            AutomationProperties.SetName(swatch, Texts.Get("PointerColor" + i));
            swatch.Click += (_, _) => { ToolSettings.Set("PointerColor", value); Changed(); };
            swatches.Add(swatch);
            colorRow.Children.Add(swatch);
        }
        root.Children.Add(colorRow);

        root.Children.Add(new TextBlock { Text = Texts.Get("PointerSizeLabel"), Foreground = white, Opacity = .8 });
        var size = new Slider { Minimum = 20, Maximum = 200, StepFrequency = 5, Value = PointerHighlight.Radius };
        AutomationProperties.SetAutomationId(size, "PointerSize");
        AutomationProperties.SetName(size, Texts.Get("PointerSizeLabel"));
        size.ValueChanged += (_, e) => { ToolSettings.Set("PointerSize", (int)e.NewValue); PointerHighlight.Refresh(); };
        root.Children.Add(size);

        PointerHighlight.Changed += Show;
        Show();
        return root;
    }

    private void Changed()
    {
        PointerHighlight.Refresh();
        Show();
    }

    private void Show()
    {
        var accent = (Style)Application.Current.Resources["AccentButtonStyle"];
        if (toggle is not null)
        {
            toggle.Content = Texts.Get(PointerHighlight.IsOn ? "PointerHighlightOff" : "PointerHighlightOn");
            toggle.Style = PointerHighlight.IsOn ? accent : null;
            AutomationProperties.SetItemStatus(toggle, PointerHighlight.IsOn ? "on" : "off");
        }
        for (int i = 0; i < shapes.Length; i++) shapes[i].Style = i == PointerHighlight.Shape ? accent : null;
        for (int i = 0; i < swatches.Count; i++) swatches[i].BorderThickness = new Thickness(i == PointerHighlight.ColorIndex ? 4 : 0);
    }

    public override void Closed() => PointerHighlight.Changed -= Show;
}
