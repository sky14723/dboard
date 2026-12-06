using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

/// <summary>A class timer that floats over the board: presets, ±1 minute, start/pause, reset.
/// Drag it by its background; tap the time to hide or show the buttons.</summary>
public sealed partial class MainWindow
{
    private static readonly Color TimerColor = Color.FromArgb(255, 38, 61, 51);
    private static readonly Color TimerDoneColor = Color.FromArgb(255, 176, 42, 42);
    private static readonly TimeSpan TimerMaximum = TimeSpan.FromMinutes(99) + TimeSpan.FromSeconds(59);

    private Border? timerPanel;
    private TextBlock? timerText;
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

        timerText = new TextBlock
        {
            FontSize = 64, FontWeight = FontWeights.SemiBold, Foreground = white, HorizontalAlignment = HorizontalAlignment.Center
        };
        AutomationProperties.SetAutomationId(timerText, "TimerTime");
        timerText.Tapped += (_, e) =>
        {
            timerControls!.Visibility = timerControls.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            e.Handled = true;
        };
        panel.Children.Add(timerText);

        timerControls = new StackPanel { Spacing = 8 };
        var presets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (int minutes in new[] { 1, 3, 5, 10 })
        {
            var preset = TimerButton(Texts.Format("TimerMinutes", minutes), null, "TimerPreset" + minutes, () =>
            {
                timerSet = TimeSpan.FromMinutes(minutes);
                SetTimerRemaining(timerSet);
            });
            presets.Children.Add(preset);
        }
        timerControls.Children.Add(presets);

        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        controls.Children.Add(TimerButton("", "TimerSubtractMinute", "TimerMinus", () => SetTimerRemaining(CurrentRemaining() - TimeSpan.FromMinutes(1)), icon: true));
        timerStart = TimerButton("", "TimerStart", "TimerStart", () => { if (timerEndsAt is null) StartTimer(); else PauseTimer(); }, icon: true);
        timerStart.MinWidth = 64;
        controls.Children.Add(timerStart);
        controls.Children.Add(TimerButton("", "TimerAddMinute", "TimerPlus", () => SetTimerRemaining(CurrentRemaining() + TimeSpan.FromMinutes(1)), icon: true));
        controls.Children.Add(TimerButton("", "TimerReset", "TimerReset", () => { PauseTimer(); SetTimerRemaining(timerSet); }, icon: true));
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

    private TimeSpan CurrentRemaining() => timerEndsAt is { } end ? end - DateTime.UtcNow : timerRemaining;

    private void SetTimerRemaining(TimeSpan value)
    {
        timerRemaining = value < TimeSpan.Zero ? TimeSpan.Zero : value > TimerMaximum ? TimerMaximum : value;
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
        timerText.Text = timerDone ? Texts.Get("TimerDone") : $"{seconds / 60:00}:{seconds % 60:00}";
        AutomationProperties.SetName(timerText, timerText.Text);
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
