using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

/// <summary>
/// Quick vote and O/X quiz: a question, big answer buttons to tap once per vote (children come up and tap,
/// or the teacher counts hands), and the votes as bars. The result can stay hidden until "show"; the right
/// answer can be marked for a quiz.
/// </summary>
internal sealed class VoteTool : ClassTool
{
    private static readonly Color[] OptionColors =
    [
        Color.FromArgb(255, 52, 152, 219), Color.FromArgb(255, 231, 76, 60), Color.FromArgb(255, 46, 174, 96),
        Color.FromArgb(255, 243, 156, 18), Color.FromArgb(255, 155, 89, 182),
    ];

    private Grid? buttons, bars;
    private TextBlock? total;
    private Button? oxMode, choiceMode, revealButton;
    private readonly List<Button> modeCounts = [];
    private int[] votes = [0, 0];
    private bool ox = true, hidden;
    private int choices = 4, answer = -1;

    public override string TitleKey => "Vote";
    public override Windows.Foundation.Size DesignSize => new(900, 620);
    public override bool Scaled => false;

    private int Count => ox ? 2 : choices;

    private string Label(int i) => ox ? (i == 0 ? "O" : "X") : (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private Color ColorOf(int i) => ox ? (i == 0 ? OptionColors[0] : OptionColors[1]) : OptionColors[i % OptionColors.Length];

    public override FrameworkElement Build(ToolWindow window)
    {
        ox = ToolSettings.Int("VoteMode", 0) == 0;
        choices = Math.Clamp(ToolSettings.Int("VoteChoices", 4), 2, 5);
        var white = new SolidColorBrush(Colors.White);
        var root = new Grid { Padding = new Thickness(16, 4, 16, 16), RowSpacing = 12 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(.8, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        oxMode = ToolWindow.CardButton(Texts.Get("VoteOx"), "VoteModeOx", () => SetMode(true, choices), 16);
        choiceMode = ToolWindow.CardButton(Texts.Get("VoteChoices"), "VoteModeChoices", () => SetMode(false, choices), 16);
        top.Children.Add(oxMode);
        top.Children.Add(choiceMode);
        for (int n = 2; n <= 5; n++)
        {
            int value = n;
            var button = ToolWindow.CardButton(Texts.Format("VoteChoiceCount", n), "VoteChoices" + n, () => SetMode(false, value), 14);
            button.MinHeight = 36;
            button.Padding = new Thickness(10, 4, 10, 4);
            button.VerticalAlignment = VerticalAlignment.Center;
            modeCounts.Add(button);
            top.Children.Add(button);
        }
        root.Children.Add(top);

        // The question, typed or left empty (asked aloud or on the board).
        var question = new TextBox { PlaceholderText = Texts.Get("VoteQuestionHint"), FontSize = 24, TextWrapping = TextWrapping.Wrap, MaxLength = 200 };
        AutomationProperties.SetAutomationId(question, "VoteQuestion");
        AutomationProperties.SetName(question, Texts.Get("VoteQuestionHint"));
        Grid.SetRow(question, 1);
        root.Children.Add(question);

        buttons = new Grid { ColumnSpacing = 12 };
        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);
        bars = new Grid { ColumnSpacing = 12 };
        Grid.SetRow(bars, 3);
        root.Children.Add(bars);

        var actions = new Grid { ColumnSpacing = 10 };
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        total = new TextBlock { Foreground = white, Opacity = .85, FontSize = 18, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(total, "VoteTotal");
        actions.Children.Add(total);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        revealButton = ToolWindow.CardButton("", "VoteReveal", () => { hidden = !hidden; Show(); }, 16);
        right.Children.Add(revealButton);
        var mark = ToolWindow.CardButton(Texts.Get("VoteMarkAnswer"), "VoteMarkAnswer", () => { }, 16);
        mark.Flyout = AnswerFlyout();
        right.Children.Add(mark);
        right.Children.Add(ToolWindow.CardButton(Texts.Get("VoteReset"), "VoteReset", () => { votes = new int[Count]; answer = -1; Show(); }, 16));
        Grid.SetColumn(right, 1);
        actions.Children.Add(right);
        Grid.SetRow(actions, 4);
        root.Children.Add(actions);

        SetMode(ox, choices);
        return root;
    }

    private Flyout AnswerFlyout()
    {
        var flyout = new Flyout();
        var panel = new StackPanel { Spacing = 8, Width = 260 };
        flyout.Opening += (_, _) =>
        {
            panel.Children.Clear();
            panel.Children.Add(new TextBlock { Text = Texts.Get("VoteMarkAnswerHelp"), TextWrapping = TextWrapping.Wrap });
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            for (int i = 0; i < Count; i++)
            {
                int value = i;
                var button = new Button { Content = Label(i), FontSize = 22, MinWidth = 48 };
                AutomationProperties.SetAutomationId(button, "VoteAnswer" + i);
                button.Click += (_, _) => { answer = value; hidden = false; flyout.Hide(); Show(); };
                row.Children.Add(button);
            }
            panel.Children.Add(row);
            var none = new Button { Content = Texts.Get("VoteNoAnswer"), HorizontalAlignment = HorizontalAlignment.Stretch };
            none.Click += (_, _) => { answer = -1; flyout.Hide(); Show(); };
            panel.Children.Add(none);
        };
        flyout.Content = panel;
        return flyout;
    }

    private void SetMode(bool toOx, int count)
    {
        ox = toOx;
        choices = Math.Clamp(count, 2, 5);
        ToolSettings.Set("VoteMode", ox ? 0 : 1);
        ToolSettings.Set("VoteChoices", choices);
        votes = new int[Count];
        answer = -1;
        var accent = (Style)Application.Current.Resources["AccentButtonStyle"];
        if (oxMode is not null) oxMode.Style = ox ? accent : null;
        if (choiceMode is not null) choiceMode.Style = ox ? null : accent;
        for (int i = 0; i < modeCounts.Count; i++)
        {
            modeCounts[i].Visibility = ox ? Visibility.Collapsed : Visibility.Visible;
            modeCounts[i].Style = !ox && i + 2 == choices ? accent : null;
        }
        BuildButtons();
        Show();
    }

    private void BuildButtons()
    {
        if (buttons is null) return;
        buttons.Children.Clear();
        buttons.ColumnDefinitions.Clear();
        for (int i = 0; i < Count; i++)
        {
            int index = i;
            buttons.ColumnDefinitions.Add(new ColumnDefinition());
            var label = new TextBlock { Text = Label(i), FontSize = ox ? 96 : 72, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Colors.White), HorizontalAlignment = HorizontalAlignment.Center };
            var button = new Button
            {
                Content = new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = label },
                Background = new SolidColorBrush(ColorOf(i)),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                CornerRadius = new CornerRadius(18),
                BorderThickness = new Thickness(0),
            };
            AutomationProperties.SetAutomationId(button, "VoteOption" + i);
            AutomationProperties.SetName(button, Label(i));
            button.Click += (_, _) => { votes[index]++; Show(); };
            // Right-click (or press and hold) takes a vote back.
            button.RightTapped += (_, e) => { if (votes[index] > 0) votes[index]--; Show(); e.Handled = true; };
            Grid.SetColumn(button, i);
            buttons.Children.Add(button);
        }
    }

    private void Show()
    {
        if (bars is null || total is null) return;
        bars.Children.Clear();
        bars.ColumnDefinitions.Clear();
        int sum = votes.Sum(), most = Math.Max(1, votes.Max());
        var white = new SolidColorBrush(Colors.White);
        for (int i = 0; i < Count; i++)
        {
            bars.ColumnDefinitions.Add(new ColumnDefinition());
            var cell = new Grid { RowSpacing = 4 };
            cell.RowDefinitions.Add(new RowDefinition());
            cell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bool right = answer == i;
            var bar = new Border
            {
                Background = new SolidColorBrush(ColorOf(i)),
                CornerRadius = new CornerRadius(8, 8, 0, 0),
                VerticalAlignment = VerticalAlignment.Bottom,
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 255, 214, 64)),
                BorderThickness = new Thickness(right ? 4 : 0),
            };
            // Heights follow the cell: a fraction of it through a star row pair.
            var column = new Grid();
            column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(hidden ? 1 : most - votes[i] + 0.0001, GridUnitType.Star) });
            column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(hidden ? 0.0001 : votes[i] + 0.0001, GridUnitType.Star) });
            Grid.SetRow(bar, 1);
            column.Children.Add(bar);
            cell.Children.Add(column);
            string percent = sum > 0 ? $" ({votes[i] * 100 / sum}%)" : "";
            var count = new TextBlock
            {
                Text = hidden ? "?" : (right ? "★ " : "") + Texts.Format("VoteCount", votes[i]) + percent,
                Foreground = white,
                FontSize = 20,
                FontWeight = right ? FontWeights.Bold : FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            AutomationProperties.SetAutomationId(count, "VoteCount" + i);
            AutomationProperties.SetItemStatus(count, votes[i].ToString(System.Globalization.CultureInfo.InvariantCulture));
            Grid.SetRow(count, 1);
            cell.Children.Add(count);
            Grid.SetColumn(cell, i);
            bars.Children.Add(cell);
        }
        total.Text = Texts.Format("VoteTotal", sum) + (answer >= 0 ? "  ·  " + Texts.Format("VoteAnswerIs", Label(answer)) : "");
        if (revealButton is not null)
        {
            revealButton.Content = Texts.Get(hidden ? "VoteShow" : "VoteHide");
            revealButton.Style = hidden ? (Style)Application.Current.Resources["AccentButtonStyle"] : null;
        }
    }
}
