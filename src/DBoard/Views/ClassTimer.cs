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

/// <summary>
/// The class timer: presets, minutes and seconds set with ▲/▼ (hold to repeat), start/pause, reset;
/// blinks with a sound when time is up. Tap the time to hide or show the buttons. Everything sits in a
/// Viewbox, so the timer grows with the room it gets: a maximized timer window or the "large" button
/// on the board fill the screen. Used floating over a board and in its own window.
/// </summary>
internal sealed partial class ClassTimer
{
    private static readonly Color TimerColor = Color.FromArgb(255, 38, 61, 51);
    private static readonly Color TimerDoneColor = Color.FromArgb(255, 176, 42, 42);
    private static readonly TimeSpan TimerMaximum = TimeSpan.FromMinutes(99) + TimeSpan.FromSeconds(59);

    private readonly bool floating;
    private readonly TextBlock minutes, seconds, doneText;
    private readonly StackPanel controls;
    private readonly Button start;
    private readonly Button? expand;
    private readonly List<RepeatButton> arrows = [];
    private readonly DispatcherQueueTimer tick;
    private readonly TranslateTransform move = new();
    private readonly Viewbox scaler;
    private TimeSpan set = TimeSpan.FromMinutes(5);
    private TimeSpan remaining = TimeSpan.FromMinutes(5);
    private DateTime? endsAt;
    private int flashes;
    private bool done;

    /// <summary>The timer card to put in a page.</summary>
    public Border Element { get; }
    public bool Expanded { get; private set; }
    public event Action? CloseRequested;
    /// <summary>Raised whenever the time shown changes (each tick, a preset, start, pause).</summary>
    public event Action? Updated;
    /// <summary>"MM:SS" now.</summary>
    public string TimeText { get; private set; } = "";
    /// <summary>Time left as a share of the time set (1 = full, 0 = up).</summary>
    public double Fraction => set <= TimeSpan.Zero ? 0 : Math.Clamp(CurrentRemaining() / set, 0, 1);
    public bool Running => endsAt is not null;
    public bool Done => done;

    public void StartOrPause() { if (endsAt is null) Start(); else Pause(); }
    public void Reset() { Pause(); SetRemaining(set); }

    /// <param name="floating">True over a board: a close button, a "large" button and dragging. False: it fills its window.</param>
    public ClassTimer(DispatcherQueue queue, bool floating, bool showTitle = true)
    {
        this.floating = floating;
        var white = new SolidColorBrush(Colors.White);
        // No layout rounding inside the scaled card: rounded sizes cut the edges of big digits.
        var panel = new StackPanel { Spacing = 8, Padding = new Thickness(16, 10, 16, 14), UseLayoutRounding = false };

        var header = new Grid();
        if (showTitle) header.Children.Add(new TextBlock { Text = Texts.Get("Timer"), Foreground = white, Opacity = .8, VerticalAlignment = VerticalAlignment.Center });
        if (floating)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
            expand = Button("", "TimerLarge", "TimerExpand", () => SetExpanded(!Expanded), icon: true);
            expand.Padding = new Thickness(6);
            buttons.Children.Add(expand);
            var close = Button("", "CloseTimer", "TimerClose", () => CloseRequested?.Invoke(), icon: true);
            close.Padding = new Thickness(6);
            buttons.Children.Add(close);
            header.Children.Add(buttons);
        }
        if (showTitle || floating) panel.Children.Add(header);

        // MM:SS with ▲/▼ above and below the minutes and the seconds.
        var clock = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < 3; i++)
        {
            clock.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            clock.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        TextBlock Digits(int column)
        {
            var digits = new TextBlock { FontSize = 64, FontWeight = FontWeights.SemiBold, Foreground = white, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(4, 0, 4, 4) };
            digits.Tapped += (_, e) => { ToggleControls(); e.Handled = true; };
            Grid.SetRow(digits, 1);
            Grid.SetColumn(digits, column);
            clock.Children.Add(digits);
            return digits;
        }
        minutes = Digits(0);
        AutomationProperties.SetAutomationId(minutes, "TimerTime");
        var colon = Digits(1);
        colon.Text = ":";
        colon.Margin = new Thickness(4, 0, 4, 6);
        seconds = Digits(2);
        foreach (var (column, row, glyph, key, id, step) in new[]
        {
            (0, 0, "", "TimerAddMinute", "TimerMinuteUp", 60), (0, 2, "", "TimerSubtractMinute", "TimerMinuteDown", -60),
            (2, 0, "", "TimerAddSecond", "TimerSecondUp", 1), (2, 2, "", "TimerSubtractSecond", "TimerSecondDown", -1),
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
            int delta = step;
            arrow.Click += (_, _) => { set = Clamp(CurrentRemaining() + TimeSpan.FromSeconds(delta)); SetRemaining(set); };
            Grid.SetColumn(arrow, column);
            Grid.SetRow(arrow, row);
            clock.Children.Add(arrow);
            arrows.Add(arrow);
        }
        panel.Children.Add(clock);
        doneText = new TextBlock { Text = Texts.Get("TimerDone"), Foreground = white, FontSize = 22, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
        panel.Children.Add(doneText);

        controls = new StackPanel { Spacing = 8 };
        var presets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (int preset in new[] { 30, 60, 180, 300, 600 })
        {
            string label = preset < 60 ? Texts.Format("TimerSeconds", preset) : Texts.Format("TimerMinutes", preset / 60);
            var button = Button(label, null, preset < 60 ? "TimerPreset30s" : "TimerPreset" + preset / 60, () => { set = TimeSpan.FromSeconds(preset); SetRemaining(set); });
            button.Padding = new Thickness(10, 6, 10, 6);
            presets.Children.Add(button);
        }
        controls.Children.Add(presets);
        var row2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        start = Button("", "TimerStart", "TimerStart", () => { if (endsAt is null) Start(); else Pause(); }, icon: true);
        start.MinWidth = 96;
        row2.Children.Add(start);
        row2.Children.Add(Button("", "TimerReset", "TimerReset", () => { Pause(); SetRemaining(set); }, icon: true));
        controls.Children.Add(row2);
        panel.Children.Add(controls);

        Element = new Border
        {
            Child = scaler = new Viewbox { Child = panel, Stretch = Stretch.Uniform },
            Background = new SolidColorBrush(TimerColor), BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
            RequestedTheme = ElementTheme.Dark, MinWidth = 260,
        };
        AutomationProperties.SetAutomationId(Element, "BoardTimer");
        AutomationProperties.SetName(Element, Texts.Get("Timer"));
        if (floating)
        {
            Element.ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY;
            Element.RenderTransform = move;
            Element.ManipulationDelta += (_, e) => { if (!Expanded) { move.X += e.Delta.Translation.X; move.Y += e.Delta.Translation.Y; } };
        }
        SetExpanded(!floating);

        tick = queue.CreateTimer();
        tick.Interval = TimeSpan.FromMilliseconds(200);
        tick.Tick += (_, _) => Tick();
        Show();
    }

    /// <summary>Floating: a card in the corner, or the whole area ("large"). In its own window it always fills it.</summary>
    public void SetExpanded(bool expanded)
    {
        Expanded = expanded;
        Element.HorizontalAlignment = expanded ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        Element.VerticalAlignment = expanded ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        Element.Margin = expanded || !floating ? new Thickness(0) : new Thickness(0, 84, 24, 0);
        Element.CornerRadius = new CornerRadius(expanded ? 0 : 16);
        Element.BorderThickness = new Thickness(expanded ? 0 : 1);
        // A card keeps its natural size; a filled area scales the whole timer up.
        scaler.StretchDirection = expanded ? StretchDirection.Both : StretchDirection.DownOnly;
        if (expanded) { move.X = 0; move.Y = 0; }
        if (expand is not null)
        {
            ((FontIcon)expand.Content).Glyph = expanded ? "" : "";
            string label = Texts.Get(expanded ? "TimerSmall" : "TimerLarge");
            AutomationProperties.SetName(expand, label);
            ToolTipService.SetToolTip(expand, label);
        }
    }

    /// <summary>Closing stops the countdown and the alarm.</summary>
    public void Stop()
    {
        Pause();
        StopFlash();
        Show();
    }

    private Button Button(string content, string? key, string automationId, Action click, bool icon = false)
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

    private void ToggleControls()
    {
        bool show = controls.Visibility != Visibility.Visible;
        controls.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        // Hidden arrows keep their space, so the numbers don't jump.
        foreach (var arrow in arrows) { arrow.Opacity = show ? 1 : 0; arrow.IsHitTestVisible = show; }
    }

    private static TimeSpan Clamp(TimeSpan value) => value < TimeSpan.Zero ? TimeSpan.Zero : value > TimerMaximum ? TimerMaximum : value;

    private TimeSpan CurrentRemaining() => endsAt is { } end ? end - DateTime.UtcNow : remaining;

    private void SetRemaining(TimeSpan value)
    {
        remaining = Clamp(value);
        if (endsAt is not null)
        {
            if (remaining == TimeSpan.Zero) Pause();
            else endsAt = DateTime.UtcNow + remaining;
        }
        StopFlash();
        Show();
    }

    private void Start()
    {
        if (remaining <= TimeSpan.Zero) remaining = set;
        StopFlash();
        endsAt = DateTime.UtcNow + remaining;
        tick.Start();
        Show();
    }

    private void Pause()
    {
        if (endsAt is { } end) remaining = Clamp(end - DateTime.UtcNow);
        endsAt = null;
        if (flashes == 0) tick.Stop();
        Show();
    }

    private void Tick()
    {
        if (flashes > 0)
        {
            // Time's up: blink for a few seconds with a sound, then stay red until touched.
            flashes--;
            Element.Background = new SolidColorBrush(flashes % 2 == 0 ? TimerDoneColor : TimerColor);
            if (flashes % 5 == 0) MessageBeep(0x30);
            if (flashes == 0) { Element.Background = new SolidColorBrush(TimerDoneColor); tick.Stop(); }
            return;
        }
        if (endsAt is not { } end) return;
        if (end <= DateTime.UtcNow)
        {
            endsAt = null;
            remaining = TimeSpan.Zero;
            flashes = 20;
            done = true;
            MessageBeep(0x30);
        }
        Show();
    }

    private void StopFlash()
    {
        flashes = 0;
        done = false;
        Element.Background = new SolidColorBrush(TimerColor);
    }

    private void Show()
    {
        var left = CurrentRemaining();
        int total = left <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(left.TotalSeconds);
        TimeText = $"{total / 60:00}:{total % 60:00}";
        minutes.Text = $"{total / 60:00}";
        seconds.Text = $"{total % 60:00}";
        // The minutes carry the whole time for screen readers and tests.
        AutomationProperties.SetName(minutes, done ? Texts.Get("TimerDone") : $"{total / 60:00}:{total % 60:00}");
        doneText.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
        bool running = endsAt is not null;
        ((FontIcon)start.Content).Glyph = running ? "" : "";
        string label = Texts.Get(running ? "TimerPause" : "TimerStart");
        AutomationProperties.SetName(start, label);
        ToolTipService.SetToolTip(start, label);
        Updated?.Invoke();
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MessageBeep(uint type);
}
