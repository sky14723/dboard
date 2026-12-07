using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

/// <summary>Drawing lots: numbers (first to last) or the teacher's names, each drawn once until starting over.</summary>
internal sealed class LotteryTool : ClassTool
{
    private int from, to;
    private string[] names = [];
    private readonly List<string> left = [], drawn = [];
    private TextBlock? card, remaining, history;
    private Border? cardFrame;
    private DispatcherQueueTimer? timer;
    private DateTime shuffleStart;
    private string pick = "";

    public override string TitleKey => "Lottery";
    public override Windows.Foundation.Size DesignSize => new(380, 400);

    public override FrameworkElement Build(ToolWindow window)
    {
        from = Math.Clamp(ToolSettings.Int("LotteryFrom", 1), 1, 999);
        to = Math.Clamp(ToolSettings.Int("LotteryTo", 25), from, Math.Min(999, from + 199));
        names = ToolSettings.Lines("LotteryNames", []);
        var white = new SolidColorBrush(Colors.White);
        var panel = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        card = new TextBlock { FontSize = 72, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromArgb(255, 38, 61, 51)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Text = "?" };
        AutomationProperties.SetAutomationId(card, "LotteryCard");
        cardFrame = new Border
        {
            Width = 260, Height = 170, CornerRadius = new CornerRadius(18), HorizontalAlignment = HorizontalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(255, 255, 246, 214)), BorderBrush = new SolidColorBrush(Color.FromArgb(255, 241, 196, 15)), BorderThickness = new Thickness(4),
            Child = new Viewbox { Child = card, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(12) },
            RenderTransformOrigin = new Windows.Foundation.Point(.5, .5),
        };
        panel.Children.Add(cardFrame);
        remaining = new TextBlock { Foreground = white, Opacity = .8, HorizontalAlignment = HorizontalAlignment.Center, FontSize = 16 };
        AutomationProperties.SetAutomationId(remaining, "LotteryLeft");
        panel.Children.Add(remaining);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        var draw = ToolWindow.CardButton(Texts.Get("LotteryDraw"), "LotteryDraw", Draw, accent: true);
        draw.MinWidth = 120;
        buttons.Children.Add(draw);
        buttons.Children.Add(ToolWindow.CardButton(Texts.Get("LotteryRestart"), "LotteryRestart", Restart));
        var edit = ToolWindow.CardButton(Texts.Get("ToolSettings"), "LotterySettings", () => { });
        edit.Flyout = SettingsFlyout();
        buttons.Children.Add(edit);
        panel.Children.Add(buttons);
        history = new TextBlock { Foreground = white, Opacity = .7, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, MaxLines = 2, FontSize = 14 };
        AutomationProperties.SetAutomationId(history, "LotteryHistory");
        panel.Children.Add(history);
        timer = window.Queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(70);
        timer.Tick += (_, _) => Shuffle();
        Restart();
        return panel;
    }

    private IEnumerable<string> All() => names.Length > 0 ? names : Enumerable.Range(from, to - from + 1).Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private void Restart()
    {
        timer?.Stop();
        left.Clear();
        left.AddRange(All());
        drawn.Clear();
        if (card is not null) card.Text = "?";
        Show();
    }

    private void Draw()
    {
        if (timer is null || timer.IsRunning || left.Count == 0) return;
        int index = Random.Shared.Next(left.Count);
        pick = left[index];
        left.RemoveAt(index);
        shuffleStart = DateTime.UtcNow;
        timer.Start();
    }

    /// <summary>The card flicks through lots for a moment, then shows the one drawn.</summary>
    private void Shuffle()
    {
        var all = All().ToArray();
        bool finished = DateTime.UtcNow - shuffleStart > TimeSpan.FromSeconds(1.2);
        if (card is not null) card.Text = finished || all.Length == 0 ? pick : all[Random.Shared.Next(all.Length)];
        if (cardFrame is not null) cardFrame.RenderTransform = new RotateTransform { Angle = finished ? 0 : Random.Shared.Next(-4, 5) };
        if (!finished) return;
        timer!.Stop();
        drawn.Add(pick);
        Show();
    }

    private void Show()
    {
        if (remaining is not null) remaining.Text = left.Count == 0 && drawn.Count > 0 ? Texts.Get("LotteryAllDrawn") : Texts.Format("LotteryLeftCount", left.Count);
        if (history is not null) history.Text = string.Join("  ", drawn.TakeLast(20));
    }

    private Flyout SettingsFlyout()
    {
        NumberBox Box(string header, int value) => new()
        {
            Header = header, Minimum = 1, Maximum = 999, Value = value, Width = 130, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };
        var first = Box(Texts.Get("NumberBoardFrom"), from);
        var last = Box(Texts.Get("NumberBoardTo"), to);
        AutomationProperties.SetAutomationId(first, "LotteryFrom");
        AutomationProperties.SetAutomationId(last, "LotteryTo");
        var list = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 160, Width = 268, Header = Texts.Get("LotteryNamesHelp"), Text = string.Join("\r", names) };
        AutomationProperties.SetAutomationId(list, "LotteryNames");
        var flyout = new Flyout();
        var apply = new Button { Content = Texts.Get("ToolApply"), Style = (Style)Application.Current.Resources["AccentButtonStyle"], HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetAutomationId(apply, "LotteryApply");
        apply.Click += (_, _) =>
        {
            int a = double.IsNaN(first.Value) ? from : (int)Math.Clamp(first.Value, 1, 999);
            int b = double.IsNaN(last.Value) ? to : (int)Math.Clamp(last.Value, 1, 999);
            if (b < a) (a, b) = (b, a);
            from = a;
            to = Math.Min(b, a + 199);
            names = ToolSettings.Split(list.Text);
            ToolSettings.Set("LotteryFrom", from);
            ToolSettings.Set("LotteryTo", to);
            ToolSettings.Set("LotteryNames", names);
            Restart();
            flyout.Hide();
        };
        flyout.Content = new StackPanel
        {
            Spacing = 10,
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { first, last } }, list, apply },
        };
        return flyout;
    }

    public override void Closed() => timer?.Stop();
}
