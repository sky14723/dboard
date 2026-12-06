using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

/// <summary>A class timer that floats over the board: presets, minutes and seconds set with ▲/▼, start/pause, reset.
/// Drag it by its background; tap the time to hide or show the buttons.</summary>
public sealed partial class MainWindow
{
    private static readonly Color TimerColor = Color.FromArgb(255, 38, 61, 51);
    private static readonly Color TimerDoneColor = Color.FromArgb(255, 176, 42, 42);
    private static readonly TimeSpan TimerMaximum = TimeSpan.FromMinutes(99) + TimeSpan.FromSeconds(59);

    private Border? timerPanel;
    private TextBlock? timerText, timerSeconds;
    private readonly List<RepeatButton> timerArrows = [];
    private TextBlock? timerDoneText;
    private Button? timerStart;
    private StackPanel? timerControls;
    private DispatcherQueueTimer? timerTick;
    private TimeSpan timerSet = TimeSpan.FromMinutes(5);
    private TimeSpan timerRemaining = TimeSpan.FromMinutes(5);
    private DateTime? timerEndsAt;
    private int timerFlashes;
    private bool timerDone;
    private bool timerShown;

    private void ToggleTimer()
    {
        if (timerPanel is null) BuildTimer();
        timerShown = !timerShown;
        if (!timerShown) { PauseTimer(); StopTimerFlash(); }
        SyncTimerWithOverlay();
    }

    private void BuildTimer()
    {
        var white = new SolidColorBrush(Colors.White);
        var panel = new StackPanel { Spacing = 8 };

        var header = new Grid();
        header.Children.Add(new TextBlock { Text = Texts.Get("Timer"), Foreground = white, Opacity = .8, VerticalAlignment = VerticalAlignment.Center });
        var close = TimerButton("", "CloseTimer", "TimerClose", () => ToggleTimer(), icon: true);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Padding = new Thickness(6);
        header.Children.Add(close);
        panel.Children.Add(header);

        // MM:SS with ▲/▼ above and below the minutes and the seconds (hold to repeat).
        var clock = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto }) clock.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto }) clock.RowDefinitions.Add(new RowDefinition { Height = height });
        TextBlock Digits(int column)
        {
            var digits = new TextBlock { FontSize = 64, FontWeight = FontWeights.SemiBold, Foreground = white, HorizontalAlignment = HorizontalAlignment.Center };
            digits.Tapped += (_, e) => { ToggleTimerControls(); e.Handled = true; };
            Grid.SetRow(digits, 1);
            Grid.SetColumn(digits, column);
            clock.Children.Add(digits);
            return digits;
        }
        timerText = Digits(0);
        AutomationProperties.SetAutomationId(timerText, "TimerTime");
        var colon = Digits(1);
        colon.Text = ":";
        colon.Margin = new Thickness(4, 0, 4, 6);
        timerSeconds = Digits(2);
        foreach (var (column, row, glyph, key, id, step) in new[]
        {
            (0, 0, "\uE70E", "TimerAddMinute", "TimerMinuteUp", 60), (0, 2, "\uE70D", "TimerSubtractMinute", "TimerMinuteDown", -60),
            (2, 0, "\uE70E", "TimerAddSecond", "TimerSecondUp", 1), (2, 2, "\uE70D", "TimerSubtractSecond", "TimerSecondDown", -1),
        })
        {
            var arrow = new RepeatButton
            {
                Content = new FontIcon { Glyph = glyph, FontSize = 14 }, HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0, 4, 0, 4), MinWidth = 72, Delay = 400, Interval = 90, CornerRadius = new CornerRadius(8)
            };
            AutomationProperties.SetName(arrow, Texts.Get(key));
            AutomationProperties.SetAutomationId(arrow, id);
            ToolTipService.SetToolTip(arrow, Texts.Get(key));
            int seconds = step;
            arrow.Click += (_, _) => { timerSet = Clamp(CurrentRemaining() + TimeSpan.FromSeconds(seconds)); SetTimerRemaining(timerSet); };
            Grid.SetColumn(arrow, column);
            Grid.SetRow(arrow, row);
            clock.Children.Add(arrow);
            timerArrows.Add(arrow);
        }
        panel.Children.Add(clock);
        timerDoneText = new TextBlock { Text = Texts.Get("TimerDone"), Foreground = white, FontSize = 22, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
        panel.Children.Add(timerDoneText);

        timerControls = new StackPanel { Spacing = 8 };
        var presets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (int seconds in new[] { 30, 60, 180, 300, 600 })
        {
            string label = seconds < 60 ? Texts.Format("TimerSeconds", seconds) : Texts.Format("TimerMinutes", seconds / 60);
            var preset = TimerButton(label, null, seconds < 60 ? "TimerPreset30s" : "TimerPreset" + seconds / 60, () =>
            {
                timerSet = TimeSpan.FromSeconds(seconds);
                SetTimerRemaining(timerSet);
            });
            preset.Padding = new Thickness(10, 6, 10, 6);
            presets.Children.Add(preset);
        }
        timerControls.Children.Add(presets);

        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        timerStart = TimerButton("\uE768", "TimerStart", "TimerStart", () => { if (timerEndsAt is null) StartTimer(); else PauseTimer(); }, icon: true);
        timerStart.MinWidth = 96;
        controls.Children.Add(timerStart);
        controls.Children.Add(TimerButton("\uE777", "TimerReset", "TimerReset", () => { PauseTimer(); SetTimerRemaining(timerSet); }, icon: true));
        timerControls.Children.Add(controls);
        panel.Children.Add(timerControls);

        var move = new TranslateTransform();
        timerPanel = new Border
        {
            Child = panel, Padding = new Thickness(16, 10, 16, 14), CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(TimerColor), BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
            BorderThickness = new Thickness(1), RequestedTheme = ElementTheme.Dark,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 84, 24, 0), MinWidth = 260, Visibility = Visibility.Collapsed,
            ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY, RenderTransform = move
        };
        timerPanel.ManipulationDelta += (_, e) => { move.X += e.Delta.Translation.X; move.Y += e.Delta.Translation.Y; };
        AutomationProperties.SetAutomationId(timerPanel, "BoardTimer");
        AutomationProperties.SetName(timerPanel, Texts.Get("Timer"));
        Grid.SetRow(timerPanel, 1);
        Grid.SetRowSpan(timerPanel, 2);
        Root.Children.Add(timerPanel);

        timerTick = DispatcherQueue.CreateTimer();
        timerTick.Interval = TimeSpan.FromMilliseconds(200);
        timerTick.Tick += (_, _) => TickTimer();
        ShowTimerTime();
    }

    private Button TimerButton(string content, string? key, string automationId, Action click, bool icon = false)
    {
        var button = new Button
        {
            Content = icon ? new FontIcon { Glyph = content, FontSize = 18 } : content,
            Padding = new Thickness(12, 6, 12, 6), MinHeight = 40, CornerRadius = new CornerRadius(8)
        };
        string label = key is null ? content : Texts.Get(key);
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetAutomationId(button, automationId);
        ToolTipService.SetToolTip(button, label);
        button.Click += (_, _) => click();
        return button;
    }

    private void ToggleTimerControls()
    {
        var visibility = timerControls!.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        timerControls.Visibility = visibility;
        // Hidden arrows keep their space, so the numbers don't jump.
        foreach (var arrow in timerArrows) arrow.Opacity = visibility == Visibility.Visible ? 1 : 0;
        foreach (var arrow in timerArrows) arrow.IsHitTestVisible = visibility == Visibility.Visible;
    }

    private static TimeSpan Clamp(TimeSpan value) => value < TimeSpan.Zero ? TimeSpan.Zero : value > TimerMaximum ? TimerMaximum : value;

    private TimeSpan CurrentRemaining() => timerEndsAt is { } end ? end - DateTime.UtcNow : timerRemaining;

    private void SetTimerRemaining(TimeSpan value)
    {
        timerRemaining = Clamp(value);
        if (timerEndsAt is not null)
        {
            if (timerRemaining == TimeSpan.Zero) PauseTimer();
            else timerEndsAt = DateTime.UtcNow + timerRemaining;
        }
        StopTimerFlash();
        ShowTimerTime();
    }

    private void StartTimer()
    {
        if (timerRemaining <= TimeSpan.Zero) timerRemaining = timerSet;
        StopTimerFlash();
        timerEndsAt = DateTime.UtcNow + timerRemaining;
        timerTick!.Start();
        ShowTimerTime();
    }

    private void PauseTimer()
    {
        if (timerEndsAt is { } end) timerRemaining = end - DateTime.UtcNow < TimeSpan.Zero ? TimeSpan.Zero : end - DateTime.UtcNow;
        timerEndsAt = null;
        if (timerFlashes == 0) timerTick?.Stop();
        ShowTimerTime();
    }

    private void TickTimer()
    {
        if (timerFlashes > 0)
        {
            // Time's up: blink for a few seconds with a sound, then stay red until touched.
            timerFlashes--;
            timerPanel!.Background = new SolidColorBrush(timerFlashes % 2 == 0 ? TimerDoneColor : TimerColor);
            if (timerFlashes % 5 == 0) MessageBeep(0x30);
            if (timerFlashes == 0) { timerPanel.Background = new SolidColorBrush(TimerDoneColor); timerTick!.Stop(); }
            return;
        }
        if (timerEndsAt is not { } end) return;
        if (end <= DateTime.UtcNow)
        {
            timerEndsAt = null;
            timerRemaining = TimeSpan.Zero;
            timerFlashes = 20;
            timerDone = true;
            MessageBeep(0x30);
        }
        ShowTimerTime();
    }

    private void StopTimerFlash()
    {
        timerFlashes = 0;
        timerDone = false;
        if (timerPanel is not null) timerPanel.Background = new SolidColorBrush(TimerColor);
    }

    private void ShowTimerTime()
    {
        if (timerText is null) return;
        var left = CurrentRemaining();
        int seconds = left <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(left.TotalSeconds);
        timerText.Text = $"{seconds / 60:00}";
        timerSeconds!.Text = $"{seconds % 60:00}";
        // The minutes carry the whole time for screen readers and tests.
        AutomationProperties.SetName(timerText, timerDone ? Texts.Get("TimerDone") : $"{seconds / 60:00}:{seconds % 60:00}");
        if (timerDoneText is not null) timerDoneText.Visibility = timerDone ? Visibility.Visible : Visibility.Collapsed;
        bool running = timerEndsAt is not null;
        if (timerStart is not null)
        {
            ((FontIcon)timerStart.Content).Glyph = running ? "" : "";
            string label = Texts.Get(running ? "TimerPause" : "TimerStart");
            AutomationProperties.SetName(timerStart, label);
            ToolTipService.SetToolTip(timerStart, label);
        }
    }

    /// <summary>The transparent board is a toolbar-sized window: the timer waits until the board is back.</summary>
    private void SyncTimerWithOverlay()
    {
        if (timerPanel is null) return;
        timerPanel.Visibility = overlay is null && timerShown ? Visibility.Visible : Visibility.Collapsed;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MessageBeep(uint type);
}
