using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

/// <summary>
/// Drawing lots: numbers (first to last, or boys and girls apart with their own numbers) or the
/// teacher's names, each drawn once until starting over. Apart, the teacher draws from everyone,
/// only boys or only girls.
/// </summary>
internal sealed class LotteryTool : ClassTool
{
    private static readonly Color Blue = Color.FromArgb(255, 47, 111, 219);
    private static readonly Color Pink = Color.FromArgb(255, 226, 82, 122);
    private static readonly Color Gold = Color.FromArgb(255, 241, 196, 15);

    private int from, to, boysFrom, boysTo, girlsFrom, girlsTo;
    private bool split;
    /// <summary>Apart: 0 everyone, 1 boys, 2 girls.</summary>
    private int pool;
    private string[] names = [];
    private readonly List<(string Text, bool Girl)> left = [], drawn = [];
    private TextBlock? card, remaining, history;
    private Border? cardFrame;
    private StackPanel? poolRow;
    private readonly List<Button> poolButtons = [];
    private DispatcherQueueTimer? timer;
    private DateTime shuffleStart;
    private (string Text, bool Girl) pick;

    public override string TitleKey => "Lottery";
    public override Windows.Foundation.Size DesignSize => new(400, 440);

    public override FrameworkElement Build(ToolWindow window)
    {
        (from, to) = Range(ToolSettings.Int("LotteryFrom", 1), ToolSettings.Int("LotteryTo", 25));
        (boysFrom, boysTo) = Range(ToolSettings.Int("LotteryBoysFrom", 1), ToolSettings.Int("LotteryBoysTo", 13));
        (girlsFrom, girlsTo) = Range(ToolSettings.Int("LotteryGirlsFrom", 51), ToolSettings.Int("LotteryGirlsTo", 62));
        split = ToolSettings.Int("LotterySplit", 0) != 0;
        names = ToolSettings.Lines("LotteryNames", []);
        var white = new SolidColorBrush(Colors.White);
        var panel = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center };

        poolRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var (key, value) in new[] { ("LotteryPoolAll", 0), ("NumberBoardBoys", 1), ("NumberBoardGirls", 2) })
        {
            int captured = value;
            var button = ToolWindow.CardButton(Texts.Get(key), "LotteryPool" + value, () => { pool = captured; ShowPool(); Show(); }, 16);
            poolButtons.Add(button);
            poolRow.Children.Add(button);
        }
        panel.Children.Add(poolRow);

        card = new TextBlock { FontSize = 72, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromArgb(255, 38, 61, 51)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Text = "?" };
        AutomationProperties.SetAutomationId(card, "LotteryCard");
        cardFrame = new Border
        {
            Width = 260, Height = 170, CornerRadius = new CornerRadius(18), HorizontalAlignment = HorizontalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(255, 255, 246, 214)), BorderBrush = new SolidColorBrush(Gold), BorderThickness = new Thickness(5),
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

    private static (int, int) Range(int a, int b)
    {
        a = Math.Clamp(a, 1, 999);
        b = Math.Clamp(b, 1, 999);
        if (b < a) (a, b) = (b, a);
        return (a, Math.Min(b, a + 199));
    }

    private static IEnumerable<string> Numbers(int a, int b) => Enumerable.Range(a, b - a + 1).Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private bool Apart => split && names.Length == 0;

    private IEnumerable<(string, bool)> All()
    {
        if (names.Length > 0) return names.Select(n => (n, false));
        if (!split) return Numbers(from, to).Select(n => (n, false));
        return Numbers(boysFrom, boysTo).Select(n => (n, false))
            .Concat(Enumerable.Range(girlsFrom, girlsTo - girlsFrom + 1).Where(n => n < boysFrom || n > boysTo)
                .Select(n => (n.ToString(System.Globalization.CultureInfo.InvariantCulture), true)));
    }

    private bool InPool((string Text, bool Girl) lot) => !Apart || pool == 0 || (pool == 2) == lot.Girl;

    private void ShowPool()
    {
        if (poolRow is null) return;
        poolRow.Visibility = Apart ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < poolButtons.Count; i++)
            poolButtons[i].Style = i == pool ? (Style)Application.Current.Resources["AccentButtonStyle"] : null;
    }

    private void Restart()
    {
        timer?.Stop();
        left.Clear();
        left.AddRange(All());
        drawn.Clear();
        if (card is not null) card.Text = "?";
        if (cardFrame is not null) cardFrame.BorderBrush = new SolidColorBrush(Gold);
        if (!Apart) pool = 0;
        ShowPool();
        Show();
    }

    private void Draw()
    {
        if (timer is null || timer.IsRunning) return;
        var choices = left.Where(InPool).ToList();
        if (choices.Count == 0) return;
        pick = choices[Random.Shared.Next(choices.Count)];
        left.Remove(pick);
        shuffleStart = DateTime.UtcNow;
        timer.Start();
    }

    /// <summary>The card flicks through lots for a moment, then shows the one drawn.</summary>
    private void Shuffle()
    {
        var all = All().Where(InPool).ToArray();
        bool finished = DateTime.UtcNow - shuffleStart > TimeSpan.FromSeconds(1.2);
        var shown = finished || all.Length == 0 ? pick : all[Random.Shared.Next(all.Length)];
        if (card is not null) card.Text = shown.Item1;
        if (cardFrame is not null)
        {
            cardFrame.RenderTransform = new RotateTransform { Angle = finished ? 0 : Random.Shared.Next(-4, 5) };
            cardFrame.BorderBrush = new SolidColorBrush(!Apart ? Gold : shown.Item2 ? Pink : Blue);
        }
        if (!finished) return;
        timer!.Stop();
        drawn.Add(pick);
        Show();
    }

    private void Show()
    {
        int count = left.Count(InPool);
        if (remaining is not null) remaining.Text = count == 0 && drawn.Count > 0 ? Texts.Get("LotteryAllDrawn") : Texts.Format("LotteryLeftCount", count);
        if (history is not null) history.Text = string.Join("  ", drawn.TakeLast(20).Select(d => d.Text));
    }

    private Flyout SettingsFlyout()
    {
        NumberBox Box(string header, int value, string id)
        {
            var box = new NumberBox { Header = header, Minimum = 1, Maximum = 999, Value = value, Width = 130, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
            AutomationProperties.SetAutomationId(box, id);
            return box;
        }
        StackPanel Pair(string title, NumberBox a, NumberBox b) => new()
        {
            Spacing = 4,
            Children = { new TextBlock { Text = title, FontWeight = FontWeights.SemiBold }, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { a, b } } },
        };
        var first = Box(Texts.Get("NumberBoardFrom"), from, "LotteryFrom");
        var last = Box(Texts.Get("NumberBoardTo"), to, "LotteryTo");
        var boyFirst = Box(Texts.Get("NumberBoardFrom"), boysFrom, "LotteryBoysFrom");
        var boyLast = Box(Texts.Get("NumberBoardTo"), boysTo, "LotteryBoysTo");
        var girlFirst = Box(Texts.Get("NumberBoardFrom"), girlsFrom, "LotteryGirlsFrom");
        var girlLast = Box(Texts.Get("NumberBoardTo"), girlsTo, "LotteryGirlsTo");
        var together = Pair(Texts.Get("NumberBoardAll"), first, last);
        var boys = Pair(Texts.Get("NumberBoardBoys"), boyFirst, boyLast);
        var girls = Pair(Texts.Get("NumberBoardGirls"), girlFirst, girlLast);
        var apart = new ToggleSwitch { Header = Texts.Get("NumberBoardSplit"), IsOn = split };
        AutomationProperties.SetAutomationId(apart, "LotterySplit");
        void ShowRanges()
        {
            together.Visibility = apart.IsOn ? Visibility.Collapsed : Visibility.Visible;
            boys.Visibility = girls.Visibility = apart.IsOn ? Visibility.Visible : Visibility.Collapsed;
        }
        apart.Toggled += (_, _) => ShowRanges();
        ShowRanges();
        var list = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 100, Width = 268, Header = Texts.Get("LotteryNamesHelp"), Text = string.Join("\r", names) };
        AutomationProperties.SetAutomationId(list, "LotteryNames");
        var flyout = new Flyout();
        var apply = new Button { Content = Texts.Get("ToolApply"), Style = (Style)Application.Current.Resources["AccentButtonStyle"], HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetAutomationId(apply, "LotteryApply");
        int Value(NumberBox box, int fallback) => double.IsNaN(box.Value) ? fallback : (int)Math.Clamp(box.Value, 1, 999);
        apply.Click += (_, _) =>
        {
            (from, to) = Range(Value(first, from), Value(last, to));
            (boysFrom, boysTo) = Range(Value(boyFirst, boysFrom), Value(boyLast, boysTo));
            (girlsFrom, girlsTo) = Range(Value(girlFirst, girlsFrom), Value(girlLast, girlsTo));
            split = apart.IsOn;
            names = ToolSettings.Split(list.Text);
            foreach (var (name, value) in new[] { ("LotteryFrom", from), ("LotteryTo", to), ("LotteryBoysFrom", boysFrom), ("LotteryBoysTo", boysTo), ("LotteryGirlsFrom", girlsFrom), ("LotteryGirlsTo", girlsTo), ("LotterySplit", split ? 1 : 0) })
                ToolSettings.Set(name, value);
            ToolSettings.Set("LotteryNames", names);
            Restart();
            flyout.Hide();
        };
        // "Apply" first, so it is always in view, however tall the settings get on a small screen.
        flyout.Content = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                apply,
                new ScrollViewer { MaxHeight = 440, Content = new StackPanel { Spacing = 10, Children = { apart, together, boys, girls, list } } },
            },
        };
        return flyout;
    }

    public override void Closed() => timer?.Stop();
}
