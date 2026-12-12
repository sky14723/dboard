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

/// <summary>A big classroom wall clock: numbers 1 to 12, minute marks, hour, minute and second hands, and the date.</summary>
internal sealed class AnalogClockTool : ClassTool
{
    private static readonly Color Ink = Color.FromArgb(255, 30, 30, 30);
    private static readonly Color Red = Color.FromArgb(255, 235, 72, 47);
    private CanvasControl? face;
    private TextBlock? date;
    private DispatcherQueueTimer? timer;
    private int shownSecond = -1;
    private bool showSeconds;
    private Button? secondsButton;

    public override string TitleKey => "AnalogClock";
    public override Windows.Foundation.Size DesignSize => new(440, 520);

    public override FrameworkElement Build(ToolWindow window)
    {
        showSeconds = ToolSettings.Int("AnalogSeconds", 1) != 0;
        var root = new Grid { RowSpacing = 8 };
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        face = new CanvasControl { Width = 400, Height = 400, ClearColor = Colors.Transparent };
        face.Draw += (_, args) => Draw(args.DrawingSession);
        AutomationProperties.SetAutomationId(face, "AnalogClockFace");
        root.Children.Add(face);
        date = new TextBlock { Foreground = new SolidColorBrush(Colors.White), Opacity = .85, FontSize = 24, HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetAutomationId(date, "AnalogClockDate");
        Grid.SetRow(date, 1);
        root.Children.Add(date);
        secondsButton = ToolWindow.CardButton(Texts.Get("AnalogClockSeconds"), "AnalogClockSeconds", () =>
        {
            showSeconds = !showSeconds;
            ToolSettings.Set("AnalogSeconds", showSeconds ? 1 : 0);
            ShowButton();
            face?.Invalidate();
        }, 15);
        Grid.SetRow(secondsButton, 2);
        root.Children.Add(secondsButton);
        ShowButton();
        timer = window.Queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(200);
        timer.Tick += (_, _) => Tick();
        timer.Start();
        Tick();
        return root;
    }

    private void ShowButton()
    {
        if (secondsButton is not null)
            secondsButton.Style = showSeconds ? (Style)Application.Current.Resources["AccentButtonStyle"] : null;
    }

    private void Tick()
    {
        var now = DateTime.Now;
        if (now.Second == shownSecond) return;
        shownSecond = now.Second;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        if (date is not null) date.Text = now.ToString(Texts.Get("ClockDateFormat"), culture);
        if (face is not null) AutomationProperties.SetName(face, now.ToString("t", culture));
        face?.Invalidate();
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
        var now = DateTime.Now;
        double seconds = now.Second, minutes = now.Minute + seconds / 60, hours = now.Hour % 12 + minutes / 60;
        void Hand(double degrees, float length, float width, Color color)
        {
            using var style = new Microsoft.Graphics.Canvas.Geometry.CanvasStrokeStyle { StartCap = Microsoft.Graphics.Canvas.Geometry.CanvasCapStyle.Round, EndCap = Microsoft.Graphics.Canvas.Geometry.CanvasCapStyle.Round };
            drawing.DrawLine(At(center, -length * .14f, degrees), At(center, length, degrees), color, width, style);
        }
        Hand(hours * 30, radius * .5f, radius * .06f, Ink);
        Hand(minutes * 6, radius * .76f, radius * .04f, Ink);
        if (showSeconds) Hand(seconds * 6, radius * .82f, radius * .015f, Red);
        drawing.FillCircle(center, radius * .045f, showSeconds ? Red : Ink);
    }

    public override void Closed() => timer?.Stop();
}
