using System.Numerics;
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

/// <summary>A wheel of the teacher's items: spin it, and the one under the arrow is picked.</summary>
internal sealed class RouletteTool : ClassTool
{
    private static readonly Color[] Slices =
    [
        Color.FromArgb(255, 231, 76, 60), Color.FromArgb(255, 241, 196, 15), Color.FromArgb(255, 46, 204, 113), Color.FromArgb(255, 52, 152, 219),
        Color.FromArgb(255, 155, 89, 182), Color.FromArgb(255, 230, 126, 34), Color.FromArgb(255, 26, 188, 156), Color.FromArgb(255, 236, 112, 160),
    ];

    private string[] items = [];
    private CanvasControl? wheel;
    private TextBlock? result;
    private Button? spin;
    private DispatcherQueueTimer? timer;
    private double angle, startAngle, turn;
    private DateTime spinStart;
    private static readonly TimeSpan SpinTime = TimeSpan.FromSeconds(4);

    public override string TitleKey => "Roulette";
    public override Windows.Foundation.Size DesignSize => new(380, 420);

    public override FrameworkElement Build(ToolWindow window)
    {
        items = ToolSettings.Lines("RouletteItems", ["1", "2", "3", "4", "5", "6"]);
        if (items.Length < 2) items = ["1", "2"];
        var panel = new Grid { RowSpacing = 8 };
        panel.RowDefinitions.Add(new RowDefinition());
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        wheel = new CanvasControl { Width = 300, Height = 300, ClearColor = Colors.Transparent };
        wheel.Draw += (_, args) => Draw(args.DrawingSession);
        AutomationProperties.SetName(wheel, Texts.Get("Roulette"));
        panel.Children.Add(wheel);
        result = new TextBlock { FontSize = 26, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Colors.White), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Text = Texts.Get("RouletteHint") };
        AutomationProperties.SetAutomationId(result, "RouletteResult");
        Grid.SetRow(result, 1);
        panel.Children.Add(result);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        spin = ToolWindow.CardButton(Texts.Get("RouletteSpin"), "RouletteSpin", Spin, accent: true);
        spin.MinWidth = 120;
        buttons.Children.Add(spin);
        var edit = ToolWindow.CardButton(Texts.Get("ToolEditItems"), "RouletteEdit", () => { });
        edit.Flyout = EditFlyout();
        buttons.Children.Add(edit);
        Grid.SetRow(buttons, 2);
        panel.Children.Add(buttons);
        timer = window.Queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(16);
        timer.Tick += (_, _) => Tick();
        return panel;
    }

    private Flyout EditFlyout()
    {
        var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 220, Width = 260, Header = Texts.Get("ToolItemsHelp"), Text = string.Join("\r", items) };
        box.TextChanged += (_, _) => box.Header = Texts.Get("ToolItemsHelp");
        AutomationProperties.SetAutomationId(box, "RouletteItems");
        var flyout = new Flyout();
        var apply = new Button { Content = Texts.Get("ToolApply"), Style = (Style)Application.Current.Resources["AccentButtonStyle"], HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetAutomationId(apply, "RouletteApply");
        apply.Click += (_, _) =>
        {
            var lines = ToolSettings.Split(box.Text);
            if (lines.Length < 2)
            {
                box.Header = Texts.Get("ToolItemsTooFew");
                return;
            }
            box.Header = Texts.Get("ToolItemsHelp");
            {
                items = lines;
                ToolSettings.Set("RouletteItems", items);
                angle = 0;
                if (result is not null) result.Text = Texts.Get("RouletteHint");
                wheel?.Invalidate();
            }
            flyout.Hide();
        };
        flyout.Opening += (_, _) => box.Text = string.Join("\r", items);
        flyout.Content = new StackPanel { Spacing = 8, Children = { box, apply } };
        return flyout;
    }

    private void Spin()
    {
        if (timer is null || timer.IsRunning) return;
        startAngle = angle % 360;
        turn = 360 * 6 + Random.Shared.NextDouble() * 360;
        spinStart = DateTime.UtcNow;
        if (result is not null) result.Text = "…";
        timer.Start();
    }

    private void Tick()
    {
        double t = Math.Min(1, (DateTime.UtcNow - spinStart) / SpinTime);
        double eased = 1 - Math.Pow(1 - t, 3);
        angle = startAngle + turn * eased;
        wheel?.Invalidate();
        if (t < 1) return;
        timer!.Stop();
        if (result is not null) result.Text = items[Picked()];
    }

    /// <summary>The slice under the arrow at the top.</summary>
    private int Picked()
    {
        double slice = 360.0 / items.Length;
        double under = ((360 - angle % 360) % 360 + 360) % 360;
        return Math.Clamp((int)(under / slice), 0, items.Length - 1);
    }

    private static Vector2 At(Vector2 center, float radius, double degrees)
    {
        double r = degrees * Math.PI / 180;
        return center + new Vector2((float)(Math.Sin(r) * radius), (float)(-Math.Cos(r) * radius));
    }

    private void Draw(CanvasDrawingSession drawing)
    {
        if (wheel is null) return;
        var size = wheel.Size;
        var center = new Vector2((float)size.Width / 2, (float)size.Height / 2 + 8);
        float radius = (float)Math.Min(size.Width, size.Height) / 2 - 14;
        int n = items.Length;
        double slice = 360.0 / n;
        using var format = new CanvasTextFormat
        {
            FontSize = n > 16 ? 11 : n > 10 ? 14 : 18,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = CanvasHorizontalAlignment.Center,
            VerticalAlignment = CanvasVerticalAlignment.Center,
            WordWrapping = CanvasWordWrapping.NoWrap,
        };
        for (int i = 0; i < n; i++)
        {
            double from = angle + i * slice, to = from + slice;
            using var builder = new CanvasPathBuilder(drawing);
            builder.BeginFigure(center);
            builder.AddLine(At(center, radius, from));
            builder.AddArc(At(center, radius, to), radius, radius, 0, CanvasSweepDirection.Clockwise, slice > 180 ? CanvasArcSize.Large : CanvasArcSize.Small);
            builder.EndFigure(CanvasFigureLoop.Closed);
            using var geometry = CanvasGeometry.CreatePath(builder);
            var color = Slices[i % Slices.Length];
            if (n % Slices.Length == 1 && i == n - 1) color = Slices[(i + 2) % Slices.Length];
            drawing.FillGeometry(geometry, color);
            drawing.DrawGeometry(geometry, Colors.White, 2);
            string text = items[i].Length > 10 ? items[i][..9] + "…" : items[i];
            var place = At(center, radius * .64f, from + slice / 2);
            drawing.Transform = Matrix3x2.CreateRotation((float)((from + slice / 2 - 90) * Math.PI / 180), place);
            drawing.DrawText(text, place, Colors.White, format);
            drawing.Transform = Matrix3x2.Identity;
        }
        drawing.DrawCircle(center, radius, Color.FromArgb(255, 255, 255, 255), 4);
        drawing.FillCircle(center, 16, Colors.White);
        drawing.FillCircle(center, 10, Color.FromArgb(255, 38, 61, 51));
        // The arrow at the top points down at the picked slice.
        using var arrow = CanvasGeometry.CreatePolygon(drawing, [new Vector2(center.X - 14, center.Y - radius - 14), new Vector2(center.X + 14, center.Y - radius - 14), new Vector2(center.X, center.Y - radius + 12)]);
        drawing.FillGeometry(arrow, Colors.White);
        drawing.DrawGeometry(arrow, Color.FromArgb(255, 38, 61, 51), 2);
    }

    public override void Closed() => timer?.Stop();
}
