using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace DBoard;

/// <summary>A big digital clock with the date in three looks: plain numbers, LED segments, or flip cards.
/// Touch the time to switch 12-hour and 24-hour.</summary>
internal sealed class ClockTool : ClassTool
{
    private TextBlock? date, meridiem;
    private ContentControl? face;
    private StackPanel? timeLine;
    private DispatcherQueueTimer? timer;
    private bool twentyFour;
    private int look;
    private ClockFace? current;
    private readonly List<(Button Button, bool TwentyFour)> formatButtons = [];
    private readonly List<(Button Button, int Look)> lookButtons = [];

    public override string TitleKey => "DigitalClock";
    public override Windows.Foundation.Size DesignSize => new(500, 280);

    public override FrameworkElement Build(ToolWindow window)
    {
        twentyFour = ToolSettings.Int("Clock24", 0) != 0;
        look = Math.Clamp(ToolSettings.Int("ClockLook", 1), 0, 2);
        var white = new SolidColorBrush(Colors.White);
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
        date = new TextBlock { Foreground = white, Opacity = .8, FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetAutomationId(date, "ClockDate");
        panel.Children.Add(date);

        var line = timeLine = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 10, Background = new SolidColorBrush(Colors.Transparent) };
        meridiem = new TextBlock { Foreground = white, Opacity = .8, FontSize = 28, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        face = new ContentControl { IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(face, "ClockTime");
        line.Children.Add(meridiem);
        line.Children.Add(face);
        line.Tapped += (_, _) =>
        {
            twentyFour = !twentyFour;
            ToolSettings.Set("Clock24", twentyFour ? 1 : 0);
            Show();
        };
        ToolTipService.SetToolTip(line, Texts.Get("ClockSwitchHint"));
        panel.Children.Add(line);

        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (key, value) in new[] { ("Clock12", false), ("Clock24", true) })
        {
            bool captured = value;
            var button = ToolWindow.CardButton(Texts.Get(key), key == "Clock12" ? "ClockFormat12" : "ClockFormat24", () => { twentyFour = captured; ToolSettings.Set("Clock24", twentyFour ? 1 : 0); Show(); }, 15);
            formatButtons.Add((button, value));
            options.Children.Add(button);
        }
        options.Children.Add(new Border { Width = 12 });
        foreach (var (key, value) in new[] { ("ClockLookPlain", 0), ("ClockLookSegment", 1), ("ClockLookFlip", 2) })
        {
            int captured = value;
            var button = ToolWindow.CardButton(Texts.Get(key), "ClockLook" + value, () => { look = captured; ToolSettings.Set("ClockLook", look); Show(); }, 15);
            lookButtons.Add((button, value));
            options.Children.Add(button);
        }
        panel.Children.Add(options);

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
        string clock = now.ToString(twentyFour ? "HH:mm" : "h:mm", culture);
        string tt = twentyFour ? "" : now.ToString("tt", culture);
        bool ttFirst = culture.TwoLetterISOLanguageName is "ko" or "ja" or "zh";
        if (meridiem is not null && face is not null && timeLine is { } line)
        {
            meridiem.Text = tt;
            meridiem.Visibility = tt.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            int at = line.Children.IndexOf(meridiem), want = ttFirst ? 0 : 1;
            if (at != want) { line.Children.RemoveAt(at); line.Children.Insert(want, meridiem); }
            if (current is null || current.Look != look)
            {
                current = look switch { 1 => new SegmentFace(), 2 => new FlipFace(), _ => new PlainFace() };
                face.Content = current.Root;
            }
            current.Show(clock, now.ToString("ss", culture), now.Second % 2 == 0);
            string spoken = (ttFirst ? $"{tt} {clock}" : $"{clock} {tt}").Trim();
            if (AutomationProperties.GetName(face) != spoken) AutomationProperties.SetName(face, spoken);
        }
        if (date is not null) date.Text = now.ToString(Texts.Get("ClockDateFormat"), culture);
        foreach (var (button, value) in formatButtons)
            button.Style = value == twentyFour ? (Style)Application.Current.Resources["AccentButtonStyle"] : null;
        foreach (var (button, value) in lookButtons)
            button.Style = value == look ? (Style)Application.Current.Resources["AccentButtonStyle"] : null;
    }

    public override void Closed() => timer?.Stop();

    internal abstract class ClockFace
    {
        public abstract int Look { get; }
        public abstract FrameworkElement Root { get; }
        /// <summary>Shows "7:11" or "17:11" with the seconds; the colon blinks with <paramref name="tick"/> where the look has one.</summary>
        public abstract void Show(string clock, string seconds, bool tick);
    }

    internal sealed class PlainFace : ClockFace
    {
        private readonly TextBlock time = new() { Foreground = new SolidColorBrush(Colors.White), FontSize = 104, FontWeight = FontWeights.SemiBold, Padding = new Thickness(6, 0, 6, 0) };
        private readonly TextBlock seconds = new() { Foreground = new SolidColorBrush(Colors.White), Opacity = .7, FontSize = 40, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, 22) };
        private readonly StackPanel root = new() { Orientation = Orientation.Horizontal };

        public PlainFace()
        {
            root.Children.Add(time);
            root.Children.Add(seconds);
        }

        public override int Look => 0;
        public override FrameworkElement Root => root;

        public override void Show(string clock, string secondsText, bool tick)
        {
            if (time.Text != clock) time.Text = clock;
            if (seconds.Text != secondsText) seconds.Text = secondsText;
        }
    }

    /// <summary>LED digits: lit segments bright, the unlit ones faintly visible, like a real segment display.</summary>
    internal sealed class SegmentFace : ClockFace
    {
        private static readonly Color Lit = Color.FromArgb(255, 255, 255, 255);
        private static readonly Color Unlit = Color.FromArgb(14, 255, 255, 255);
        // Segments a b c d e f g for 0-9 (bit 0 = a).
        private static readonly int[] Masks = [0x3F, 0x06, 0x5B, 0x4F, 0x66, 0x6D, 0x7D, 0x07, 0x7F, 0x6F];

        private readonly StackPanel root = new() { Orientation = Orientation.Horizontal, Spacing = 10 };
        private readonly List<Polygon[]> big = [], small = [];
        private readonly Rectangle[] dots = new Rectangle[2];
        private readonly StackPanel bigRow = new() { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        private string shown = "";

        public SegmentFace(bool withSeconds = true)
        {
            root.RenderTransform = new SkewTransform { AngleX = -6 };
            root.RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
            root.Children.Add(bigRow);
            var secondsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4, 0, 0, 2) };
            for (int i = 0; i < 2; i++) secondsRow.Children.Add(Digit(28, 50, 6, small));
            if (withSeconds) root.Children.Add(secondsRow);
        }

        public override int Look => 1;
        public override FrameworkElement Root => root;

        public override void Show(string clock, string seconds, bool tick)
        {
            // Always four digit places so the clock does not jump; an empty hour place stays dark.
            string padded = clock.Length == 4 ? " " + clock : clock;
            if (padded != shown)
            {
                shown = padded;
                bigRow.Children.Clear();
                big.Clear();
                foreach (char c in padded)
                {
                    if (c == ':') bigRow.Children.Add(Colon());
                    else bigRow.Children.Add(Digit(64, 116, 13, big));
                }
            }
            int place = 0;
            foreach (char c in padded)
                if (c != ':') Light(big[place++], c);
            for (int i = 0; i < 2 && i < seconds.Length; i++) Light(small[i], seconds[i]);
            foreach (var dot in dots)
                if (dot is not null) dot.Fill = new SolidColorBrush(tick ? Lit : Unlit);
        }

        private static void Light(Polygon[] segments, char c)
        {
            int mask = c is >= '0' and <= '9' ? Masks[c - '0'] : 0;
            for (int s = 0; s < 7; s++)
            {
                var color = (mask >> s & 1) != 0 ? Lit : Unlit;
                if (segments[s].Fill is not SolidColorBrush brush || brush.Color != color) segments[s].Fill = new SolidColorBrush(color);
            }
        }

        private StackPanel Colon()
        {
            var column = new StackPanel { Spacing = 30, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < 2; i++)
            {
                dots[i] = new Rectangle { Width = 13, Height = 13, RadiusX = 2, RadiusY = 2, Fill = new SolidColorBrush(Lit) };
                column.Children.Add(dots[i]);
            }
            return column;
        }

        private static Canvas Digit(double w, double h, double t, List<Polygon[]> into)
        {
            var canvas = new Canvas { Width = w, Height = h };
            double g = Math.Max(1, t * .12), half = t / 2;
            var segments = new Polygon[]
            {
                Horizontal(half + g, w - half - g, half, t),       // a
                Vertical(w - half, half + g, h / 2 - g, t),       // b
                Vertical(w - half, h / 2 + g, h - half - g, t),   // c
                Horizontal(half + g, w - half - g, h - half, t),  // d
                Vertical(half, h / 2 + g, h - half - g, t),       // e
                Vertical(half, half + g, h / 2 - g, t),           // f
                Horizontal(half + g, w - half - g, h / 2, t),     // g
            };
            foreach (var segment in segments)
            {
                segment.Fill = new SolidColorBrush(Unlit);
                canvas.Children.Add(segment);
            }
            into.Add(segments);
            return canvas;
        }

        private static Polygon Horizontal(double x0, double x1, double y, double t) =>
            Shape(P(x0, y), P(x0 + t / 2, y - t / 2), P(x1 - t / 2, y - t / 2), P(x1, y), P(x1 - t / 2, y + t / 2), P(x0 + t / 2, y + t / 2));

        private static Polygon Vertical(double x, double y0, double y1, double t) =>
            Shape(P(x, y0), P(x + t / 2, y0 + t / 2), P(x + t / 2, y1 - t / 2), P(x, y1), P(x - t / 2, y1 - t / 2), P(x - t / 2, y0 + t / 2));

        private static Polygon Shape(params Windows.Foundation.Point[] corners)
        {
            var points = new PointCollection();
            foreach (var corner in corners) points.Add(corner);
            return new Polygon { Points = points };
        }

        private static Windows.Foundation.Point P(double x, double y) => new(x, y);
    }

    /// <summary>Flip cards: each digit on a dark card split across the middle; a changed card flips down.</summary>
    internal sealed class FlipFace : ClockFace
    {
        private readonly StackPanel root = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        private readonly List<(TextBlock Text, Border Card)> cards = [];
        private string shown = "";

        public override int Look => 2;
        public override FrameworkElement Root => root;

        public override void Show(string clock, string seconds, bool tick)
        {
            string text = seconds.Length > 0 ? clock + " " + seconds : clock;
            if (text.Length != shown.Length)
            {
                root.Children.Clear();
                cards.Clear();
                shown = new string('\0', text.Length);
                foreach (char c in text)
                {
                    if (c == ':') root.Children.Add(new TextBlock { Text = ":", FontSize = 80, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 14) });
                    else if (c == ' ') root.Children.Add(new Border { Width = 4 });
                    else
                    {
                        bool small = root.Children.OfType<Border>().Any(b => b.Width == 4);
                        root.Children.Add(Card(small));
                    }
                }
            }
            int place = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] is ':' or ' ') continue;
                var (label, card) = cards[place++];
                if (shown[i] == text[i]) continue;
                bool first = shown[i] == '\0';
                label.Text = text[i].ToString();
                if (!first) Flip(card);
            }
            shown = text;
        }

        private Border Card(bool small)
        {
            double w = small ? 46 : 78, h = small ? 64 : 118;
            var label = new TextBlock
            {
                FontSize = small ? 48 : 92,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 240, 240, 236)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, small ? 4 : 8),
            };
            var shade = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
            shade.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 52, 52, 56), Offset = 0 });
            shade.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 40, 40, 44), Offset = .499 });
            shade.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 30, 30, 33), Offset = .501 });
            shade.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 24, 24, 27), Offset = 1 });
            var card = new Border
            {
                Width = w,
                Height = h,
                CornerRadius = new CornerRadius(small ? 6 : 10),
                Background = shade,
                BorderBrush = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = small ? VerticalAlignment.Bottom : VerticalAlignment.Center,
                Child = new Grid
                {
                    Children =
                    {
                        label,
                        // The split across the middle, with the little hinges on both sides.
                        new Rectangle { Height = 2, Fill = new SolidColorBrush(Color.FromArgb(255, 14, 14, 16)), VerticalAlignment = VerticalAlignment.Center },
                        new Rectangle { Width = 3, Height = small ? 8 : 12, Fill = new SolidColorBrush(Color.FromArgb(255, 70, 70, 74)), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center },
                        new Rectangle { Width = 3, Height = small ? 8 : 12, Fill = new SolidColorBrush(Color.FromArgb(255, 70, 70, 74)), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            cards.Add((label, card));
            return card;
        }

        private static void Flip(Border card)
        {
            var projection = card.Projection as PlaneProjection ?? new PlaneProjection();
            card.Projection = projection;
            var animation = new DoubleAnimation
            {
                From = 80,
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(280)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(animation, projection);
            Storyboard.SetTargetProperty(animation, "RotationX");
            var story = new Storyboard();
            story.Children.Add(animation);
            story.Begin();
        }
    }
}
