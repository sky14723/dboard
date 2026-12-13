using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

/// <summary>
/// A round timer: the red part is the time left and shrinks back to 0. Turn the hand (drag on the
/// dial) or pick a preset; 60-minute or 20-minute dial; add or take minutes while it runs; a beep
/// 10 seconds before the end and at the end, each of which can be turned off.
/// </summary>
internal sealed partial class DialTimerTool : ClassTool
{
    private static readonly Color Red = Color.FromArgb(255, 235, 72, 47);
    private static readonly Color Ink = Color.FromArgb(255, 25, 25, 25);

    private CanvasControl? dial;
    private TextBlock? time;
    private Button? start;
    private readonly List<Button> scaleButtons = [];
    /// <summary>The pomodoro dial's sizes, in minutes: the whole circle is this long.</summary>
    private static readonly int[] PomodoroSizes = [5, 10, 20, 40, 45, 50, 60, 90, 120];
    private readonly Dictionary<int, Button> pomodoroButtons = [];
    private Grid? pomodoroScales;
    private ToggleButton? warnToggle, endToggle;
    private DispatcherQueueTimer? tick;
    private int dialMinutes = 60;
    /// <summary>0 the 60-minute dial, 1 the 20-minute dial, 2 a clock face (1 to 12, digital time in the middle), 3 an hourglass,
    /// 4 big digital numbers, 5 LED segments and 6 flip cards (the digital clock's looks).</summary>
    private int style;
    private Viewbox? faceHost;
    private ClockTool.ClockFace? face;
    private TimeSpan set = TimeSpan.FromMinutes(5), remaining = TimeSpan.FromMinutes(5);
    private DateTime? endsAt;
    private bool dragging, warned;
    private int flashes;

    public override string TitleKey => "Timer";
    public override Windows.Foundation.Size DesignSize => new(740, 600);
    public override bool Scaled => false;

    public override FrameworkElement Build(ToolWindow window)
    {
        style = Math.Clamp(ToolSettings.Int("DialStyle", 4), 0, 6);
        // The old 20-minute look (1) is now the pomodoro dial at 20 minutes.
        if (style == 1) { style = 0; ToolSettings.Set("PomodoroMinutes", 20); }
        var white = new SolidColorBrush(Colors.White);
        var root = new Grid { Padding = new Thickness(12, 0, 12, 12), ColumnSpacing = 16 };
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new Grid { RowSpacing = 8 };
        left.RowDefinitions.Add(new RowDefinition());
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        dial = new CanvasControl { ClearColor = Colors.Transparent, MinWidth = 220, MinHeight = 220 };
        dial.Draw += (_, args) => Draw(args.DrawingSession);
        AutomationProperties.SetAutomationId(dial, "DialTimerDial");
        AutomationProperties.SetName(dial, Texts.Get("DialTimerHint"));
        ToolTipService.SetToolTip(dial, Texts.Get("DialTimerHint"));
        dial.PointerPressed += (_, e) => { dragging = dial.CapturePointer(e.Pointer); SetFromPoint(e.GetCurrentPoint(dial).Position); e.Handled = true; };
        dial.PointerMoved += (_, e) => { if (dragging) { SetFromPoint(e.GetCurrentPoint(dial).Position); e.Handled = true; } };
        dial.PointerReleased += (_, e) => { dragging = false; dial.ReleasePointerCapture(e.Pointer); };
        dial.PointerCaptureLost += (_, _) => dragging = false;
        left.Children.Add(dial);
        faceHost = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both, Margin = new Thickness(8, 20, 8, 20), Visibility = Visibility.Collapsed };
        left.Children.Add(faceHost);
        time = new TextBlock { Foreground = white, FontSize = 44, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetAutomationId(time, "DialTimerTime");
        Grid.SetRow(time, 1);
        left.Children.Add(time);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        start = ToolWindow.CardButton(Texts.Get("DialTimerStart"), "DialTimerStart", StartOrPause, accent: true);
        start.MinWidth = 130;
        actions.Children.Add(start);
        actions.Children.Add(ToolWindow.CardButton(Texts.Get("DialTimerReset"), "DialTimerReset", Reset));
        Grid.SetRow(actions, 2);
        left.Children.Add(actions);
        root.Children.Add(left);

        var side = new StackPanel { Spacing = 8, Width = 280, Padding = new Thickness(0, 0, 0, 4) };
        side.Children.Add(new TextBlock { Text = Texts.Get("TimerLook"), Foreground = white, Opacity = .8 });
        var scales = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (int i = 0; i < 3; i++) scales.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 2; i++) scales.RowDefinitions.Add(new RowDefinition());
        // The 60- and 20-minute dials are one look, "pomodoro": its scale is chosen just below.
        var looks = new[]
        {
            (Texts.Get("TimerLookClock"), 2), (Texts.Get("DialTimerHourglass"), 3), (Texts.Get("TimerLookDigital"), 4),
            (Texts.Get("ClockLookSegment"), 5), (Texts.Get("ClockLookFlip"), 6), (Texts.Get("TimerLookPomodoro"), 0),
        };
        scaleButtons.AddRange(new Button[7]);
        for (int i = 0; i < looks.Length; i++)
        {
            var (label, value) = looks[i];
            var button = ToolWindow.CardButton(label, value == 0 ? "DialTimerPomodoro" : "DialTimerStyle" + value,
                () => SetStyle(value), 14);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            // Long names ("아날로그 시계") fit on two short lines instead of being cut off.
            button.Padding = new Thickness(4, 6, 4, 6);
            button.Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontSize = 14 };
            AutomationProperties.SetName(button, label);
            Grid.SetColumn(button, i % 3);
            Grid.SetRow(button, i / 3);
            scaleButtons[value] = button;
            scales.Children.Add(button);
        }
        side.Children.Add(scales);
        // The pomodoro dial's size, in a box of its own under the looks.
        pomodoroScales = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (int c = 0; c < 3; c++) pomodoroScales.ColumnDefinitions.Add(new ColumnDefinition());
        pomodoroScales.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int r = 0; r < (PomodoroSizes.Length + 2) / 3; r++) pomodoroScales.RowDefinitions.Add(new RowDefinition());
        pomodoroScales.Children.Add(new TextBlock { Text = Texts.Get("PomodoroSize"), Foreground = white, Opacity = .8, Margin = new Thickness(0, 4, 0, 0) });
        Grid.SetColumnSpan(pomodoroScales.Children[0] as FrameworkElement, 3);
        for (int i = 0; i < PomodoroSizes.Length; i++)
        {
            int minutes = PomodoroSizes[i];
            var button = ToolWindow.CardButton(Texts.Format("TimerMinutes", minutes), "DialTimerScale" + minutes, () => SetPomodoro(minutes), 14);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.MinHeight = 36;
            button.Padding = new Thickness(4, 4, 4, 4);
            Grid.SetColumn(button, i % 3);
            Grid.SetRow(button, 1 + i / 3);
            pomodoroButtons[minutes] = button;
            pomodoroScales.Children.Add(button);
        }
        side.Children.Add(pomodoroScales);
        side.Children.Add(new TextBlock { Text = Texts.Get("TimerQuick"), Foreground = white, Opacity = .8, Margin = new Thickness(0, 4, 0, 0) });
        var presets = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (int i = 0; i < 3; i++)
        {
            presets.ColumnDefinitions.Add(new ColumnDefinition());
            presets.RowDefinitions.Add(new RowDefinition());
        }
        int[] presetMinutes = [1, 2, 3, 5, 10, 20, 30, 40, 50];
        for (int i = 0; i < presetMinutes.Length; i++)
        {
            int minutes = presetMinutes[i];
            var button = ToolWindow.CardButton(Texts.Format("TimerMinutes", minutes), "DialTimerPreset" + minutes, () => SetTime(TimeSpan.FromMinutes(minutes), true), 16);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetRow(button, i / 3);
            Grid.SetColumn(button, i % 3);
            presets.Children.Add(button);
        }
        side.Children.Add(presets);
        side.Children.Add(new TextBlock { Text = Texts.Get("DialTimerAdjust"), Foreground = white, Opacity = .8 });
        var adjust = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (int i = 0; i < 3; i++) adjust.ColumnDefinitions.Add(new ColumnDefinition());
        adjust.RowDefinitions.Add(new RowDefinition());
        adjust.RowDefinitions.Add(new RowDefinition());
        int[] steps = [1, 5, 10];
        for (int i = 0; i < steps.Length; i++)
            foreach (int sign in new[] { 1, -1 })
            {
                int minutes = steps[i] * sign;
                var button = ToolWindow.CardButton((sign > 0 ? "+" : "−") + Texts.Format("TimerMinutes", steps[i]), $"DialTimer{(sign > 0 ? "Add" : "Take")}{steps[i]}", () => SetTime(Current() + TimeSpan.FromMinutes(minutes), false), 15);
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                Grid.SetColumn(button, i);
                Grid.SetRow(button, sign > 0 ? 0 : 1);
                adjust.Children.Add(button);
            }
        side.Children.Add(adjust);
        var sounds = new Grid { ColumnSpacing = 6 };
        sounds.ColumnDefinitions.Add(new ColumnDefinition());
        sounds.ColumnDefinitions.Add(new ColumnDefinition());
        warnToggle = new ToggleButton { Content = Texts.Get("DialTimerWarn"), IsChecked = ToolSettings.Int("DialWarn", 1) != 0, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 6, 10, 6) };
        warnToggle.Click += (_, _) => ToolSettings.Set("DialWarn", warnToggle.IsChecked == true ? 1 : 0);
        AutomationProperties.SetAutomationId(warnToggle, "DialTimerWarn");
        endToggle = new ToggleButton { Content = Texts.Get("DialTimerEndSound"), IsChecked = ToolSettings.Int("DialEndSound", 1) != 0, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 6, 10, 6) };
        endToggle.Click += (_, _) => ToolSettings.Set("DialEndSound", endToggle.IsChecked == true ? 1 : 0);
        AutomationProperties.SetAutomationId(endToggle, "DialTimerEndSound");
        warnToggle.HorizontalAlignment = endToggle.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(endToggle, 1);
        sounds.Children.Add(warnToggle);
        sounds.Children.Add(endToggle);
        side.Children.Add(sounds);
        // On a small or short window the buttons scroll instead of being cut off at the bottom.
        var sideScroll = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(sideScroll, 1);
        root.Children.Add(sideScroll);

        tick = window.Queue.CreateTimer();
        tick.Interval = TimeSpan.FromMilliseconds(100);
        tick.Tick += (_, _) => Tick();
        SetStyle(style);
        Show();
        return root;
    }

    private TimeSpan Max => TimeSpan.FromMinutes(dialMinutes);
    /// <summary>The longest time to set: the pomodoro dial's size, else two hours.</summary>
    private TimeSpan Limit => style == 0 ? Max : TimeSpan.FromMinutes(120);

    private static int PomodoroMinutes
    {
        get
        {
            // Earlier versions kept 0 (60-minute) or 1 (20-minute) dial.
            int saved = ToolSettings.Int("PomodoroMinutes", ToolSettings.Int("PomodoroScale", 0) == 1 ? 20 : 60);
            return PomodoroSizes.Contains(saved) ? saved : 60;
        }
        set => ToolSettings.Set("PomodoroMinutes", value);
    }

    private void SetPomodoro(int minutes)
    {
        PomodoroMinutes = minutes;
        SetStyle(0);
    }
    private TimeSpan Current() => endsAt is { } end ? end - DateTime.UtcNow : remaining;

    private void SetStyle(int value)
    {
        if (value == 1) { PomodoroMinutes = 20; value = 0; }
        style = value;
        bool pomodoro = value == 0;
        dialMinutes = pomodoro ? PomodoroMinutes : 60;
        ToolSettings.Set("DialStyle", value);
        var accent = (Style)Application.Current.Resources["AccentButtonStyle"];
        for (int i = 0; i < scaleButtons.Count; i++)
            if (scaleButtons[i] is { } button) button.Style = i == value ? accent : null;
        foreach (var (minutes, button) in pomodoroButtons) button.Style = minutes == dialMinutes ? accent : null;
        if (pomodoroScales is not null) pomodoroScales.Visibility = pomodoro ? Visibility.Visible : Visibility.Collapsed;

        // What each look shows, all in one place: the dial (Win2D), the LED/flip face, the plain time.
        bool drawn = value <= 3, faced = value is 5 or 6, big = value == 4;
        if (dial is not null) dial.Visibility = drawn ? Visibility.Visible : Visibility.Collapsed;
        if (faceHost is not null)
        {
            face = value == 5 ? new ClockTool.SegmentFace(withSeconds: false) : value == 6 ? new ClockTool.FlipFace() : null;
            faceHost.Child = face?.Root;
            faceHost.Visibility = faced ? Visibility.Visible : Visibility.Collapsed;
        }
        if (time is not null)
        {
            // The clock face draws its own digital time; LED and flip show it in their face.
            time.Visibility = value == 2 || faced ? Visibility.Collapsed : Visibility.Visible;
            Grid.SetRow(time, big ? 0 : 1);
            time.FontSize = big ? 150 : 44;
            time.VerticalAlignment = big ? VerticalAlignment.Center : VerticalAlignment.Top;
        }
        if (dial is not null) AutomationProperties.SetName(dial, Texts.Get(value == 3 ? "DialTimerHourglass" : "DialTimerHint"));
        if (Current() > Limit) SetTime(Limit, true);
        Show(); // a new face is empty until it is shown the time
        dial?.Invalidate();
    }

    /// <summary>A new time; "fresh" makes it the time Reset goes back to.</summary>
    private void SetTime(TimeSpan value, bool fresh)
    {
        if (value < TimeSpan.Zero) value = TimeSpan.Zero;
        if (value > TimeSpan.FromMinutes(120)) value = TimeSpan.FromMinutes(120);
        if (style == 0 && value > Max)
        {
            // Longer than the pomodoro dial: the smallest dial it fits on.
            PomodoroMinutes = PomodoroSizes.First(m => TimeSpan.FromMinutes(m) >= value);
            SetStyle(0);
        }
        remaining = value;
        if (fresh || endsAt is null) set = value;
        if (endsAt is not null) endsAt = DateTime.UtcNow + value;
        warned = value <= TimeSpan.FromSeconds(10);
        StopFlash();
        Show();
    }

    /// <summary>Turning the hand: the angle from the top, clockwise, is the time (whole minutes; quarter minutes on the 20-minute dial).</summary>
    private void SetFromPoint(Windows.Foundation.Point point)
    {
        if (dial is null || style == 3) return;
        var (center, _) = Geometry();
        double angle = Math.Atan2(point.X - center.X, -(point.Y - center.Y)) * 180 / Math.PI;
        if (angle < 0) angle += 360;
        double minutes = angle / 360 * dialMinutes;
        double step = dialMinutes <= 20 ? .25 : 1;
        minutes = Math.Round(minutes / step) * step;
        // Near the top coming from the right means 0, not the full dial.
        if (minutes >= dialMinutes - step / 2 && Current() < Max / 2) minutes = 0;
        SetTime(TimeSpan.FromMinutes(minutes), true);
    }

    private void StartOrPause()
    {
        if (endsAt is null)
        {
            if (remaining <= TimeSpan.Zero) remaining = set;
            if (remaining <= TimeSpan.Zero) return;
            StopFlash();
            endsAt = DateTime.UtcNow + remaining;
            warned = remaining <= TimeSpan.FromSeconds(10);
            tick?.Start();
        }
        else
        {
            remaining = Current();
            endsAt = null;
            tick?.Stop();
        }
        Show();
    }

    private void Reset()
    {
        endsAt = null;
        tick?.Stop();
        StopFlash();
        remaining = set;
        Show();
    }

    private void Tick()
    {
        if (endsAt is null)
        {
            // Flashing after the end.
            if (flashes > 0 && --flashes % 5 == 0 && endToggle?.IsChecked == true) MessageBeep(0x40);
            if (flashes <= 0) tick?.Stop();
            Show();
            return;
        }
        var left = Current();
        if (!warned && left <= TimeSpan.FromSeconds(10))
        {
            warned = true;
            if (warnToggle?.IsChecked == true) MessageBeep(0x30);
        }
        if (left <= TimeSpan.Zero)
        {
            endsAt = null;
            remaining = TimeSpan.Zero;
            flashes = 30;
            if (endToggle?.IsChecked == true) MessageBeep(0x40);
        }
        Show();
    }

    private void StopFlash() => flashes = 0;

    private void Show()
    {
        var left = Current();
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        int seconds = (int)Math.Ceiling(left.TotalSeconds);
        if (time is not null)
        {
            time.Text = $"{seconds / 60:00}:{seconds % 60:00}";
            face?.Show(time.Text, "", true);
            bool flashing = flashes > 0 && flashes % 10 >= 5;
            time.Foreground = new SolidColorBrush(flashing || (endsAt is not null && left <= TimeSpan.FromSeconds(10)) ? Color.FromArgb(255, 255, 120, 100) : Colors.White);
        }
        if (start is not null) start.Content = Texts.Get(endsAt is null ? "DialTimerStart" : "DialTimerPause");
        dial?.Invalidate();
    }

    private (Vector2 Center, float Radius) Geometry()
    {
        var size = dial!.Size;
        return (new Vector2((float)size.Width / 2, (float)size.Height / 2), (float)Math.Min(size.Width, size.Height) / 2 - 6);
    }

    private static Vector2 At(Vector2 center, float radius, double degrees)
    {
        double r = degrees * Math.PI / 180;
        return center + new Vector2((float)(Math.Sin(r) * radius), (float)(-Math.Cos(r) * radius));
    }

    private void Draw(CanvasDrawingSession drawing)
    {
        if (dial is null) return;
        var (center, radius) = Geometry();
        if (radius < 40) return;
        if (style == 3) { DrawHourglass(drawing, center, radius); return; }
        bool flashing = flashes > 0 && flashes % 10 >= 5;
        drawing.FillCircle(center, radius, flashing ? Color.FromArgb(255, 255, 220, 214) : Colors.White);
        drawing.DrawCircle(center, radius, Ink, Math.Max(3, radius * .02f));
        float face = radius * .72f;
        // The time left: a red part from the top, clockwise.
        var left = Current();
        double fraction = Math.Clamp(left / Max, 0, 1);
        bool clock = style == 2;
        var wedgeColor = clock ? Color.FromArgb(70, 235, 72, 47) : Red;
        if (clock) face = radius * .8f;
        if (fraction > 0.0005)
        {
            if (fraction >= .9995) drawing.FillCircle(center, face, wedgeColor);
            else
            {
                using var builder = new CanvasPathBuilder(drawing);
                builder.BeginFigure(center);
                builder.AddLine(At(center, face, 0));
                builder.AddArc(At(center, face, fraction * 360), face, face, 0, CanvasSweepDirection.Clockwise, fraction > .5 ? CanvasArcSize.Large : CanvasArcSize.Small);
                builder.EndFigure(CanvasFigureLoop.Closed);
                using var wedge = CanvasGeometry.CreatePath(builder);
                drawing.FillGeometry(wedge, wedgeColor);
            }
        }
        // Ticks and numbers.
        // A tick every quarter, half, one or two minutes; numbers every 1, 5 or 10 minutes, as the dial is long.
        int dialLength = clock ? 60 : dialMinutes;
        double tickMinutes = dialLength switch { 5 or 20 => .25, 10 => .5, <= 60 => 1, _ => 2 };
        int labelMinutes = dialLength switch { <= 20 => 1, <= 60 => 5, _ => 10 };
        int ticks = (int)Math.Round(dialLength / tickMinutes), majorEvery = (int)Math.Round(labelMinutes / tickMinutes);
        using var format = new CanvasTextFormat
        {
            FontSize = radius * .13f, FontWeight = FontWeights.Bold,
            HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center,
        };
        for (int i = 0; i < ticks; i++)
        {
            double degrees = i * 360.0 / ticks;
            bool major = i % majorEvery == 0;
            float outer = clock ? radius * .97f : face + radius * .03f;
            float inner = clock ? outer - (major ? radius * .09f : radius * .05f) : outer + (major ? radius * .09f : radius * .05f);
            drawing.DrawLine(At(center, outer, degrees), At(center, inner, degrees), Ink, major ? Math.Max(3, radius * .018f) : Math.Max(1.5f, radius * .008f));
            if (major)
            {
                int label = clock ? (i == 0 ? 12 : i / 5) : (int)Math.Round(i * tickMinutes);
                drawing.DrawText(label.ToString(System.Globalization.CultureInfo.InvariantCulture), At(center, clock ? radius * .76f : radius * .89f, degrees), Ink, format);
            }
        }
        if (clock)
        {
            // The time left in big digits in the middle, under the hand.
            int seconds = (int)Math.Ceiling(Math.Max(0, left.TotalSeconds));
            using var digits = new CanvasTextFormat
            {
                FontSize = radius * .3f, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center,
            };
            drawing.FillRoundedRectangle(center.X - radius * .5f, center.Y + radius * .1f, radius, radius * .38f, radius * .08f, radius * .08f, Color.FromArgb(235, 245, 245, 245));
            drawing.DrawText($"{seconds / 60:00}:{seconds % 60:00}", new Vector2(center.X, center.Y + radius * .29f), Ink, digits);
        }
        // The hand at the end of the red part, and the knob.
        double handAngle = fraction * 360;
        drawing.DrawLine(center, At(center, (clock ? radius * .95f : face * .96f), handAngle), clock ? Red : Ink, Math.Max(4, radius * .025f));
        drawing.FillCircle(center, radius * .07f, Ink);
        drawing.FillCircle(center, radius * .025f, Colors.White);
    }

    /// <summary>The sand left on top is the time left; what has run out piles up below.</summary>
    private void DrawHourglass(CanvasDrawingSession drawing, Vector2 center, float radius)
    {
        float h = radius * 1.9f, w = h * .62f, top = center.Y - h / 2, bottom = center.Y + h / 2, neck = w * .07f;
        float cap = h * .055f, glassTop = top + cap, glassBottom = bottom - cap, middle = center.Y;
        double fraction = Math.Clamp(Current() / (set > TimeSpan.Zero ? set : Max), 0, 1);
        if (flashes > 0 && flashes % 10 >= 5) drawing.FillRoundedRectangle(center.X - w * .6f, top - 4, w * 1.2f, h + 8, 16, 16, Color.FromArgb(90, 255, 220, 214));
        CanvasGeometry Bulb(bool upper)
        {
            using var b = new CanvasPathBuilder(drawing);
            float y0 = upper ? glassTop : glassBottom, sign = upper ? 1 : -1;
            b.BeginFigure(center.X - w / 2 + w * .04f, y0);
            b.AddLine(center.X + w / 2 - w * .04f, y0);
            b.AddCubicBezier(new Vector2(center.X + w / 2, y0 + sign * h * .28f), new Vector2(center.X + neck * 3, middle - sign * h * .06f), new Vector2(center.X + neck, middle));
            b.AddLine(center.X - neck, middle);
            b.AddCubicBezier(new Vector2(center.X - neck * 3, middle - sign * h * .06f), new Vector2(center.X - w / 2, y0 + sign * h * .28f), new Vector2(center.X - w / 2 + w * .04f, y0));
            b.EndFigure(CanvasFigureLoop.Closed);
            return CanvasGeometry.CreatePath(b);
        }
        using var upperBulb = Bulb(true);
        using var lowerBulb = Bulb(false);
        drawing.FillGeometry(upperBulb, Colors.White);
        drawing.FillGeometry(lowerBulb, Colors.White);
        float half = middle - glassTop;
        // Sand on top: from the neck up to a level that drops as time runs.
        if (fraction > 0.001)
        {
            float level = middle - (float)Math.Sqrt(fraction) * half * .92f;
            using var sandTop = upperBulb.CombineWith(CanvasGeometry.CreateRectangle(drawing, center.X - w, level, w * 2, middle - level), Matrix3x2.Identity, CanvasGeometryCombine.Intersect);
            drawing.FillGeometry(sandTop, Red);
        }
        // Sand below: a pile rising from the bottom.
        if (fraction < .999)
        {
            float level = glassBottom - (float)Math.Sqrt(1 - fraction) * half * .85f;
            using var sandBottom = lowerBulb.CombineWith(CanvasGeometry.CreateRectangle(drawing, center.X - w, level, w * 2, glassBottom - level), Matrix3x2.Identity, CanvasGeometryCombine.Intersect);
            drawing.FillGeometry(sandBottom, Red);
            if (endsAt is not null && fraction > .001) drawing.DrawLine(center.X, middle, center.X, level, Red, Math.Max(2, neck * .6f));
        }
        float stroke = Math.Max(3, radius * .025f);
        drawing.DrawGeometry(upperBulb, Ink, stroke);
        drawing.DrawGeometry(lowerBulb, Ink, stroke);
        drawing.FillRoundedRectangle(center.X - w * .58f, top, w * 1.16f, cap, cap / 2, cap / 2, Color.FromArgb(255, 225, 225, 225));
        drawing.DrawRoundedRectangle(center.X - w * .58f, top, w * 1.16f, cap, cap / 2, cap / 2, Ink, stroke);
        drawing.FillRoundedRectangle(center.X - w * .58f, bottom - cap, w * 1.16f, cap, cap / 2, cap / 2, Color.FromArgb(255, 225, 225, 225));
        drawing.DrawRoundedRectangle(center.X - w * .58f, bottom - cap, w * 1.16f, cap, cap / 2, cap / 2, Ink, stroke);
    }

    public override void Closed() => tick?.Stop();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MessageBeep(uint type);
}
