using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

/// <summary>
/// The activity sign: one big sign for what the class is doing now ("조용히", "모둠 활동", "정리 시간" …),
/// chosen from the row below, or written by the teacher. The "large" button makes it fill the screen.
/// </summary>
internal sealed class SignTool : ClassTool
{
    internal static readonly (string Symbol, string Key, Color Color)[] Signs =
    [
        ("🤫", "SignQuiet", Color.FromArgb(255, 52, 120, 200)),
        ("👫", "SignPairs", Color.FromArgb(255, 46, 160, 96)),
        ("👥", "SignGroups", Color.FromArgb(255, 230, 126, 34)),
        ("✋", "SignHands", Color.FromArgb(255, 155, 89, 182)),
        ("🎤", "SignPresent", Color.FromArgb(255, 192, 57, 43)),
        ("✏️", "SignWork", Color.FromArgb(255, 22, 140, 120)),
        ("🧹", "SignTidy", Color.FromArgb(255, 127, 110, 90)),
        ("☕", "SignBreak", Color.FromArgb(255, 40, 160, 190)),
    ];

    private Border? sign;
    private TextBlock? symbol, text;
    private readonly List<Button> choices = [];

    public override string TitleKey => "Sign";
    public override Windows.Foundation.Size DesignSize => new(860, 560);
    public override bool Scaled => false;

    public override FrameworkElement Build(ToolWindow window)
    {
        var root = new Grid { Padding = new Thickness(16, 4, 16, 16), RowSpacing = 12 };
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        symbol = new TextBlock { FontSize = 120, HorizontalAlignment = HorizontalAlignment.Center, FontFamily = new FontFamily("Segoe UI Emoji") };
        text = new TextBlock { FontSize = 96, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Colors.White), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 1400 };
        AutomationProperties.SetAutomationId(text, "SignText");
        sign = new Border
        {
            CornerRadius = new CornerRadius(24),
            Padding = new Thickness(24),
            Child = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both, Child = new StackPanel { Spacing = 8, Children = { symbol, text } } },
        };
        root.Children.Add(sign);

        var row = new Grid { ColumnSpacing = 6 };
        for (int i = 0; i <= Signs.Length; i++) row.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < Signs.Length; i++)
        {
            int index = i;
            var (mark, key, _) = Signs[i];
            var button = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(2, 6, 2, 6),
                CornerRadius = new CornerRadius(10),
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = mark, FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, FontFamily = new FontFamily("Segoe UI Emoji") },
                        new TextBlock { Text = Texts.Get(key), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
                    },
                },
            };
            AutomationProperties.SetAutomationId(button, "Sign" + i);
            AutomationProperties.SetName(button, Texts.Get(key));
            button.Click += (_, _) => Choose(index);
            Grid.SetColumn(button, i);
            choices.Add(button);
            row.Children.Add(button);
        }
        // The teacher's own words.
        var own = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            CornerRadius = new CornerRadius(10),
            Content = new StackPanel
            {
                Children =
                {
                    new FontIcon { Glyph = "", FontSize = 20 },
                    new TextBlock { Text = Texts.Get("SignOwn"), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center },
                },
            },
        };
        AutomationProperties.SetAutomationId(own, "SignOwn");
        AutomationProperties.SetName(own, Texts.Get("SignOwn"));
        own.Flyout = OwnFlyout();
        Grid.SetColumn(own, Signs.Length);
        choices.Add(own);
        row.Children.Add(own);
        Grid.SetRow(row, 1);
        root.Children.Add(row);

        Choose(Math.Clamp(ToolSettings.Int("Sign", 0), 0, Signs.Length));
        return root;
    }

    private Flyout OwnFlyout()
    {
        var flyout = new Flyout();
        var box = new TextBox { Header = Texts.Get("SignOwnHelp"), MaxLength = 40, Width = 280 };
        AutomationProperties.SetAutomationId(box, "SignOwnText");
        var apply = new Button { Content = Texts.Get("SignShow"), Style = (Style)Application.Current.Resources["AccentButtonStyle"], HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(apply, "SignOwnShow");
        void Apply()
        {
            if (box.Text.Trim().Length == 0) return;
            ToolSettings.Set("SignOwnText", [box.Text.Trim()]);
            flyout.Hide();
            Choose(Signs.Length);
        }
        apply.Click += (_, _) => Apply();
        box.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) Apply(); };
        flyout.Opening += (_, _) => box.Text = OwnText;
        flyout.Content = new StackPanel { Spacing = 10, Children = { box, apply } };
        return flyout;
    }

    private static string OwnText => ToolSettings.Lines("SignOwnText", []).FirstOrDefault() ?? "";

    private void Choose(int index)
    {
        if (sign is null || symbol is null || text is null) return;
        if (index == Signs.Length && OwnText.Length == 0) index = 0;
        ToolSettings.Set("Sign", index);
        if (index < Signs.Length)
        {
            var (mark, key, color) = Signs[index];
            symbol.Text = mark;
            symbol.Visibility = Visibility.Visible;
            text.Text = Texts.Get(key);
            sign.Background = new SolidColorBrush(color);
        }
        else
        {
            symbol.Visibility = Visibility.Collapsed;
            text.Text = OwnText;
            sign.Background = new SolidColorBrush(Color.FromArgb(255, 60, 70, 80));
        }
        AutomationProperties.SetName(text, text.Text);
        var accent = (Style)Application.Current.Resources["AccentButtonStyle"];
        for (int i = 0; i < choices.Count; i++) choices[i].Style = i == index ? accent : null;
    }
}
