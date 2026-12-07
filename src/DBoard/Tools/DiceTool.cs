using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace DBoard;

/// <summary>One to four dice: roll them, they tumble for a moment and show the total.</summary>
internal sealed class DiceTool : ClassTool
{
    private const int MaxDice = 4;
    private static readonly int[][] Pips =
    [
        [4], [0, 8], [0, 4, 8], [0, 2, 6, 8], [0, 2, 4, 6, 8], [0, 2, 3, 5, 6, 8],
    ];

    private int count;
    private readonly List<Border> dice = [];
    private readonly List<int> faces = [];
    private StackPanel? row;
    private TextBlock? total, countText;
    private DispatcherQueueTimer? timer;
    private DateTime rollStart;

    public override string TitleKey => "Dice";
    public override Windows.Foundation.Size DesignSize => new(440, 340);

    public override FrameworkElement Build(ToolWindow window)
    {
        count = Math.Clamp(ToolSettings.Int("DiceCount", 2), 1, MaxDice);
        var white = new SolidColorBrush(Colors.White);
        var panel = new StackPanel { Spacing = 14, VerticalAlignment = VerticalAlignment.Center };
        row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center, Height = 120 };
        panel.Children.Add(row);
        total = new TextBlock { FontSize = 26, FontWeight = FontWeights.Bold, Foreground = white, HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetAutomationId(total, "DiceTotal");
        panel.Children.Add(total);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(ToolWindow.CardButton("−", "DiceFewer", () => SetCount(count - 1)));
        countText = new TextBlock { Foreground = white, VerticalAlignment = VerticalAlignment.Center, FontSize = 18, MinWidth = 56, TextAlignment = TextAlignment.Center };
        AutomationProperties.SetAutomationId(countText, "DiceCount");
        buttons.Children.Add(countText);
        buttons.Children.Add(ToolWindow.CardButton("+", "DiceMore", () => SetCount(count + 1)));
        var roll = ToolWindow.CardButton(Texts.Get("DiceRoll"), "DiceRoll", Roll, accent: true);
        roll.MinWidth = 120;
        roll.Margin = new Thickness(12, 0, 0, 0);
        buttons.Children.Add(roll);
        panel.Children.Add(buttons);
        timer = window.Queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(80);
        timer.Tick += (_, _) => Tumble();
        SetCount(count);
        return panel;
    }

    private void SetCount(int value)
    {
        if (timer?.IsRunning == true) return;
        count = Math.Clamp(value, 1, MaxDice);
        ToolSettings.Set("DiceCount", count);
        row!.Children.Clear();
        dice.Clear();
        faces.Clear();
        for (int i = 0; i < count; i++)
        {
            var die = new Border
            {
                Width = 96, Height = 96, CornerRadius = new CornerRadius(18), Background = new SolidColorBrush(Colors.White),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 210, 210, 210)), BorderThickness = new Thickness(2),
                RenderTransformOrigin = new Windows.Foundation.Point(.5, .5), VerticalAlignment = VerticalAlignment.Center,
            };
            dice.Add(die);
            faces.Add(i % 6 + 1);
            row.Children.Add(die);
        }
        countText!.Text = Texts.Format("DiceCountText", count);
        ShowFaces(false);
        total!.Text = "";
    }

    private void Roll()
    {
        if (timer is null || timer.IsRunning) return;
        rollStart = DateTime.UtcNow;
        total!.Text = "…";
        timer.Start();
    }

    private void Tumble()
    {
        bool finished = DateTime.UtcNow - rollStart > TimeSpan.FromSeconds(.9);
        for (int i = 0; i < faces.Count; i++) faces[i] = Random.Shared.Next(1, 7);
        ShowFaces(!finished);
        if (!finished) return;
        timer!.Stop();
        total!.Text = count == 1 ? Texts.Format("DiceOne", faces[0]) : Texts.Format("DiceSum", faces.Sum());
    }

    private void ShowFaces(bool tumbling)
    {
        for (int i = 0; i < dice.Count; i++)
        {
            var grid = new Grid { Margin = new Thickness(12) };
            for (int k = 0; k < 3; k++)
            {
                grid.RowDefinitions.Add(new RowDefinition());
                grid.ColumnDefinitions.Add(new ColumnDefinition());
            }
            int face = faces[i];
            foreach (int cell in Pips[face - 1])
            {
                var pip = new Ellipse
                {
                    Width = face == 1 ? 26 : 18, Height = face == 1 ? 26 : 18,
                    Fill = new SolidColorBrush(face == 1 ? Color.FromArgb(255, 214, 48, 49) : Color.FromArgb(255, 30, 30, 30)),
                };
                Grid.SetRow(pip, cell / 3);
                Grid.SetColumn(pip, cell % 3);
                grid.Children.Add(pip);
            }
            dice[i].Child = grid;
            dice[i].RenderTransform = new RotateTransform { Angle = tumbling ? Random.Shared.Next(-25, 26) : 0 };
            AutomationProperties.SetName(dice[i], face.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    public override void Closed() => timer?.Stop();
}
