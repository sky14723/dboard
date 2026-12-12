using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DBoard;

/// <summary>A big digital clock with the date; touch the time to switch 12-hour and 24-hour.</summary>
internal sealed class ClockTool : ClassTool
{
    private TextBlock? time, seconds, date;
    private DispatcherQueueTimer? timer;
    private bool twentyFour;
    private readonly List<(Button Button, bool TwentyFour)> formatButtons = [];

    public override string TitleKey => "DigitalClock";
    public override Windows.Foundation.Size DesignSize => new(460, 260);

    public override FrameworkElement Build(ToolWindow window)
    {
        twentyFour = ToolSettings.Int("Clock24", 0) != 0;
        var white = new SolidColorBrush(Colors.White);
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        date = new TextBlock { Foreground = white, Opacity = .8, FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetAutomationId(date, "ClockDate");
        panel.Children.Add(date);
        var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Background = new SolidColorBrush(Colors.Transparent) };
        time = new TextBlock { Foreground = white, FontSize = 104, FontWeight = FontWeights.SemiBold, Padding = new Thickness(6, 0, 6, 0) };
        AutomationProperties.SetAutomationId(time, "ClockTime");
        seconds = new TextBlock { Foreground = white, Opacity = .7, FontSize = 40, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, 22) };
        line.Children.Add(time);
        line.Children.Add(seconds);
        line.Tapped += (_, _) =>
        {
            twentyFour = !twentyFour;
            ToolSettings.Set("Clock24", twentyFour ? 1 : 0);
            Show();
        };
        ToolTipService.SetToolTip(line, Texts.Get("ClockSwitchHint"));
        panel.Children.Add(line);
        var formats = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var (key, value) in new[] { ("Clock12", false), ("Clock24", true) })
        {
            bool captured = value;
            var button = ToolWindow.CardButton(Texts.Get(key), key == "Clock12" ? "ClockFormat12" : "ClockFormat24", () => { twentyFour = captured; ToolSettings.Set("Clock24", twentyFour ? 1 : 0); Show(); }, 15);
            formatButtons.Add((button, value));
            formats.Children.Add(button);
        }
        panel.Children.Add(formats);
        timer = window.Queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.Tick += (_, _) => Show();
        timer.Start();
        Show();
        return panel;
    }

    private void Show()
    {
        var now = DateTime.Now;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        // 12-hour: "오전 7:11" in Korean, "7:11 AM" in English.
        string hours = twentyFour ? now.ToString("HH:mm", culture)
            : (culture.TwoLetterISOLanguageName is "ko" or "ja" or "zh" ? $"{now.ToString("tt", culture)} {now.ToString("h:mm", culture)}" : $"{now.ToString("h:mm", culture)} {now.ToString("tt", culture)}").Trim();
        if (time is not null && time.Text != hours) time.Text = hours;
        if (seconds is not null) seconds.Text = now.ToString("ss", culture);
        if (date is not null) date.Text = now.ToString(Texts.Get("ClockDateFormat"), culture);
        foreach (var (button, value) in formatButtons)
            button.Style = value == twentyFour ? (Style)Application.Current.Resources["AccentButtonStyle"] : null;
    }

    public override void Closed() => timer?.Stop();
}
