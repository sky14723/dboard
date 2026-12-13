using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

/// <summary>
/// A big classroom wall clock: numbers 1 to 12, minute marks, hour, minute and second hands, and the date.
/// "Clock practice" stops it and lets the children turn the hands themselves (the hour hand follows the
/// minute hand like a real clock), with the time read out below, or hidden for a quiz.
/// </summary>
internal sealed class AnalogClockTool : ClassTool
{
    private static readonly Color Ink = Color.FromArgb(255, 30, 30, 30);
    private static readonly Color Red = Color.FromArgb(255, 235, 72, 47);
    private CanvasControl? face;
    private TextBlock? date;
    private DispatcherQueueTimer? timer;
    private int shownSecond = -1;
    private bool showSeconds;
    private Button? secondsButton, answerButton;
    private StackPanel? learnRow;
    /// <summary>Practice mode: the hands show <see cref="learnMinutes"/> (0 to 719 minutes past 12) instead of now.</summary>
    private bool learning, answerShown = true;
    private int learnMinutes, learnSeconds;
    /// <summary>Practice with the second hand too (kept).</summary>
    private bool practiceSeconds;
    private Button? practiceSecondsButton;
    /// <summary>The hand being turned: 0 none, 1 hour, 2 minute.</summary>
    private int turning;

    /// <summary>"Clock practice" is a tool of its own: always stopped, the hands turned by the children.</summary>
    private readonly bool practice;

    public AnalogClockTool(bool practice = false)
    {
        this.practice = practice;
        learning = practice;
        if (practice) { var now = DateTime.Now; learnMinutes = now.Hour * 60 + now.Minute; }
    }

    public override string TitleKey => practice ? "ClockLearn" : "AnalogClock";
    public override Windows.Foundation.Size DesignSize => practice ? new(540, 680) : new(460, 620);

    public override FrameworkElement Build(ToolWindow window)
    {
        showSeconds = ToolSettings.Int("AnalogSeconds", 1) != 0;
        var root = new Grid { RowSpacing = 8 };
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        face = new CanvasControl { Width = 400, Height = 400, ClearColor = Colors.Transparent };
        face.Draw += (_, args) => Draw(args.DrawingSession);
        AutomationProperties.SetAutomationId(face, "AnalogClockFace");
        face.PointerPressed += (_, e) =>
        {
            if (!learning || face is null) return;
            turning = PickHand(e.GetCurrentPoint(face).Position);
            if (turning != 0 && face.CapturePointer(e.Pointer)) { Turn(e.GetCurrentPoint(face).Position); e.Handled = true; }
            else turning = 0;
        };
        face.PointerMoved += (_, e) => { if (turning != 0 && face is not null) { Turn(e.GetCurrentPoint(face).Position); e.Handled = true; } };
        face.PointerReleased += (_, e) => { turning = 0; face?.ReleasePointerCapture(e.Pointer); };
        face.PointerCaptureLost += (_, _) => turning = 0;
        root.Children.Add(face);
        date = new TextBlock { Foreground = new SolidColorBrush(Colors.White), Opacity = .85, FontSize = 24, HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetAutomationId(date, "AnalogClockDate");
        Grid.SetRow(date, 1);
        root.Children.Add(date);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        secondsButton = ToolWindow.CardButton(Texts.Get("AnalogClockSeconds"), "AnalogClockSeconds", () =>
        {
            showSeconds = !showSeconds;
            ToolSettings.Set("AnalogSeconds", showSeconds ? 1 : 0);
            ShowButton();
            face?.Invalidate();
        }, 15);
        buttons.Children.Add(secondsButton);
        Grid.SetRow(buttons, 2);
        if (!practice) root.Children.Add(buttons);
        // Practice: turn by 5 minutes or an hour with a tap, show or hide the answer, back to now.
        learnRow = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
        var turnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        var answerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        learnRow.Children.Add(turnRow);
        learnRow.Children.Add(answerRow);
        foreach (var (label, id, minutes) in new[] { ("−1" + Texts.Get("AnalogClockHourUnit"), "AnalogClockHourBack", -60), ("−5" + Texts.Get("AnalogClockMinuteUnit"), "AnalogClockBack", -5), ("+5" + Texts.Get("AnalogClockMinuteUnit"), "AnalogClockForward", 5), ("+1" + Texts.Get("AnalogClockHourUnit"), "AnalogClockHourForward", 60) })
        {
            int step = minutes;
            turnRow.Children.Add(ToolWindow.CardButton(label, id, () => { learnMinutes = ((learnMinutes + step) % 1440 + 1440) % 1440; ShowTime(); }, 15));
        }
        answerButton = ToolWindow.CardButton(Texts.Get("AnalogClockAnswer"), "AnalogClockAnswer", () => { answerShown = !answerShown; ShowButton(); ShowTime(); }, 15);
        answerRow.Children.Add(answerButton);
        answerRow.Children.Add(ToolWindow.CardButton(Texts.Get("AnalogClockNow"), "AnalogClockNow", () => { var now = DateTime.Now; learnMinutes = now.Hour * 60 + now.Minute; learnSeconds = now.Second; ShowTime(); }, 15));
        // The second hand: shown, turned like the others, and read out.
        practiceSeconds = ToolSettings.Int("ClockLearnSeconds", 0) != 0;
        practiceSecondsButton = ToolWindow.CardButton(Texts.Get("AnalogClockSeconds"), "AnalogClockLearnSeconds", () =>
        {
            practiceSeconds = !practiceSeconds;
            ToolSettings.Set("ClockLearnSeconds", practiceSeconds ? 1 : 0);
            ShowButton();
            ShowTime();
        }, 15);
        answerRow.Children.Add(practiceSecondsButton);
        // Morning or afternoon: the same hands, 12 hours apart; the 24-hour time is read out too.
        turnRow.Children.Insert(0, ToolWindow.CardButton(Texts.Get("AnalogClockAmPm"), "AnalogClockAmPm", () => { learnMinutes = (learnMinutes + 720) % 1440; ShowTime(); }, 15));
        Grid.SetRow(learnRow, 3);
        root.Children.Add(learnRow);
        ShowButton();
        timer = window.Queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(200);
        timer.Tick += (_, _) => Tick();
        timer.Start();
        if (learning) ShowTime(); else Tick();
        return root;
    }

    private void ShowButton()
    {
        var accent = (Style)Application.Current.Resources["AccentButtonStyle"];
        if (secondsButton is not null)
        {
            secondsButton.Style = showSeconds && !learning ? accent : null;
            secondsButton.IsEnabled = !learning;
        }
        if (answerButton is not null) answerButton.Style = answerShown ? accent : null;
        if (practiceSecondsButton is not null) practiceSecondsButton.Style = practiceSeconds ? accent : null;
        if (learnRow is not null) learnRow.Visibility = learning ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>"3시 25분" / "3:25" for the practice time; "3시 정각" on the hour.</summary>
    internal static string Spoken(int minutes)
    {
        int hour = minutes / 60 % 12, minute = minutes % 60;
        if (hour == 0) hour = 12;
        return minute == 0 ? Texts.Format("AnalogClockOClock", hour) : Texts.Format("AnalogClockTime", hour, minute.ToString("00", System.Globalization.CultureInfo.InvariantCulture), minute);
    }

    /// <summary>The same time on the 24-hour clock: "13시 12분" (with seconds when the second hand is on).</summary>
    private string Spoken24() => practiceSeconds
        ? Texts.Format("AnalogClockTimeSeconds", learnMinutes / 60, learnMinutes % 60, learnSeconds)
        : Texts.Format("AnalogClock24", learnMinutes / 60, learnMinutes % 60);

    private string SpokenNow() => practiceSeconds
        ? Texts.Format("AnalogClockTimeSeconds", learnMinutes / 60 % 12 == 0 ? 12 : learnMinutes / 60 % 12, learnMinutes % 60, learnSeconds)
        : Spoken(learnMinutes);

    private void ShowTime()
    {
        shownSecond = -1;
        if (learning && date is not null)
        {
            date.Inlines.Clear();
            if (answerShown)
            {
                date.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = Texts.Get(learnMinutes < 720 ? "AnalogClockAm" : "AnalogClockPm") + " " + SpokenNow() });
                date.Inlines.Add(new Microsoft.UI.Xaml.Documents.LineBreak());
                date.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = Spoken24(), FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.Normal });
            }
            else date.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "?" });
            date.TextAlignment = TextAlignment.Center;
            date.FontSize = 34;
            date.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            date.Opacity = 1;
            if (face is not null) AutomationProperties.SetName(face, SpokenNow());
            AutomationProperties.SetItemStatus(date, SpokenNow() + " / " + Spoken24());
            face?.Invalidate();
        }
        else if (date is not null)
        {
            date.FontSize = 24;
            date.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
            date.Opacity = .85;
            Tick();
        }
    }

    private void Tick()
    {
        if (learning) return;
        var now = DateTime.Now;
        if (now.Second == shownSecond) return;
        shownSecond = now.Second;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        if (date is not null) date.Text = now.ToString(Texts.Get("ClockDateFormat"), culture);
        if (face is not null) AutomationProperties.SetName(face, now.ToString("t", culture));
        face?.Invalidate();
    }

    /// <summary>Angle of a point on the face, in degrees clockwise from 12.</summary>
    private double AngleOf(Windows.Foundation.Point point)
    {
        if (face is null) return 0;
        double dx = point.X - face.ActualWidth / 2, dy = point.Y - face.ActualHeight / 2;
        double degrees = Math.Atan2(dx, -dy) * 180 / Math.PI;
        return degrees < 0 ? degrees + 360 : degrees;
    }

    private static double Apart(double a, double b)
    {
        double d = Math.Abs(a - b) % 360;
        return d > 180 ? 360 - d : d;
    }

    /// <summary>Which hand a press grabs: the one nearest in angle; near the middle, the hour hand wins a close call.</summary>
    private int PickHand(Windows.Foundation.Point point)
    {
        if (face is null) return 0;
        double radius = Math.Min(face.ActualWidth, face.ActualHeight) / 2;
        double distance = Math.Sqrt(Math.Pow(point.X - face.ActualWidth / 2, 2) + Math.Pow(point.Y - face.ActualHeight / 2, 2));
        if (distance > radius) return 0;
        double angle = AngleOf(point);
        double hour = Apart(angle, learnMinutes % 720 / 2.0), minute = Apart(angle, learnMinutes % 60 * 6);
        double second = practiceSeconds ? Apart(angle, learnSeconds * 6) : double.MaxValue;
        if (distance < radius * .55 && hour < 30) return 1;
        if (second < minute && second + 10 < hour) return 3;
        return hour + 10 < minute ? 1 : 2;
    }

    private void Turn(Windows.Foundation.Point point)
    {
        double angle = AngleOf(point);
        int delta;
        if (turning == 3)
        {
            // The second hand carries the minute hand over 12, like a real clock.
            int second = (int)Math.Round(angle / 6) % 60;
            int step = second - learnSeconds;
            if (step > 30) step -= 60;
            else if (step < -30) step += 60;
            if (step == 0) return;
            int total = learnSeconds + step;
            if (total >= 60) learnMinutes = (learnMinutes + 1) % 1440;
            else if (total < 0) learnMinutes = (learnMinutes + 1439) % 1440;
            learnSeconds = (total % 60 + 60) % 60;
            ShowTime();
            return;
        }
        if (turning == 2)
        {
            // The minute hand carries the hour hand along, past 12 too, like a real clock.
            int minute = (int)Math.Round(angle / 6) % 60;
            delta = minute - learnMinutes % 60;
            if (delta > 30) delta -= 60;
            else if (delta < -30) delta += 60;
        }
        else
        {
            int target = (int)Math.Round(angle * 2) % 720;
            delta = target - learnMinutes % 720;
            if (delta > 360) delta -= 720;
            else if (delta < -360) delta += 720;
        }
        if (delta == 0) return;
        learnMinutes = ((learnMinutes + delta) % 1440 + 1440) % 1440;
        ShowTime();
    }

    private static Vector2 At(Vector2 center, float radius, double degrees)
    {
        double r = degrees * Math.PI / 180;
        return center + new Vector2((float)(Math.Sin(r) * radius), (float)(-Math.Cos(r) * radius));
    }

    private void Draw(CanvasDrawingSession drawing)
    {
        if (face is null) return;
        var size = face.Size;
        var center = new Vector2((float)size.Width / 2, (float)size.Height / 2);
        float radius = (float)Math.Min(size.Width, size.Height) / 2 - 6;
        if (radius < 40) return;
        drawing.FillCircle(center + new Vector2(0, radius * .02f), radius, Color.FromArgb(60, 0, 0, 0));
        drawing.FillCircle(center, radius, Colors.White);
        drawing.DrawCircle(center, radius, Ink, Math.Max(4, radius * .035f));
        for (int i = 0; i < 60; i++)
        {
            bool hour = i % 5 == 0;
            float outer = radius * .93f, inner = radius * (hour ? .83f : .89f);
            drawing.DrawLine(At(center, inner, i * 6), At(center, outer, i * 6), Ink, hour ? radius * .025f : radius * .009f);
        }
        using var numbers = new CanvasTextFormat
        {
            FontSize = radius * .17f,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = CanvasHorizontalAlignment.Center,
            VerticalAlignment = CanvasVerticalAlignment.Center,
        };
        for (int h = 1; h <= 12; h++)
        {
            var at = At(center, radius * .68f, h * 30);
            drawing.DrawText(h.ToString(System.Globalization.CultureInfo.InvariantCulture), new Windows.Foundation.Rect(at.X - radius * .2f, at.Y - radius * .15f, radius * .4f, radius * .3f), Ink, numbers);
        }
        if (practice)
        {
            // The afternoon hours, smaller, inside the numbers: 13 under 1 … 24 under 12, as on a teaching clock.
            using var afternoon = new CanvasTextFormat
            {
                FontSize = radius * .085f,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                HorizontalAlignment = CanvasHorizontalAlignment.Center,
                VerticalAlignment = CanvasVerticalAlignment.Center,
            };
            for (int h = 1; h <= 12; h++)
            {
                var at = At(center, radius * .5f, h * 30);
                drawing.DrawText((h + 12).ToString(System.Globalization.CultureInfo.InvariantCulture), new Windows.Foundation.Rect(at.X - radius * .1f, at.Y - radius * .07f, radius * .2f, radius * .14f), Color.FromArgb(255, 40, 110, 220), afternoon);
            }
        }
        var now = DateTime.Now;
        double seconds = now.Second, minutes = now.Minute + seconds / 60, hours = now.Hour % 12 + minutes / 60;
        if (learning)
        {
            seconds = practiceSeconds ? learnSeconds : 0;
            minutes = learnMinutes % 60 + seconds / 60;
            hours = (learnMinutes + seconds / 60) / 60.0;
        }
        void Hand(double degrees, float length, float width, Color color)
        {
            using var style = new Microsoft.Graphics.Canvas.Geometry.CanvasStrokeStyle { StartCap = Microsoft.Graphics.Canvas.Geometry.CanvasCapStyle.Round, EndCap = Microsoft.Graphics.Canvas.Geometry.CanvasCapStyle.Round };
            drawing.DrawLine(At(center, -length * .14f, degrees), At(center, length, degrees), color, width, style);
        }
        // In practice the hands are colored like a teaching clock: hour hand red, minute hand blue.
        Hand(hours * 30, radius * .5f, radius * .06f, learning ? Red : Ink);
        Hand(minutes * 6, radius * .76f, radius * .04f, learning ? Color.FromArgb(255, 40, 110, 220) : Ink);
        if (showSeconds && !learning) Hand(seconds * 6, radius * .82f, radius * .015f, Red);
        if (learning && practiceSeconds) Hand(seconds * 6, radius * .84f, radius * .018f, Color.FromArgb(255, 245, 150, 0));
        drawing.FillCircle(center, radius * .045f, showSeconds || learning ? Red : Ink);
    }

    public override void Closed() => timer?.Stop();
}
