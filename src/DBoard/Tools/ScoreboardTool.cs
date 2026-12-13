using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace DBoard;

/// <summary>
/// The group scoreboard in a card window like the number board, so it opens over the board or any screen.
/// It keeps its points in the classroom file, shared with the classroom screens' scoreboard.
/// </summary>
internal sealed class ScoreboardTool : ClassTool
{
    private const int MaxGroups = 12, MaxMagnets = 60;
    private static readonly Color[] MagnetColors =
    [
        Color.FromArgb(255, 231, 76, 60), Color.FromArgb(255, 52, 152, 219), Color.FromArgb(255, 46, 174, 96),
        Color.FromArgb(255, 243, 156, 18), Color.FromArgb(255, 155, 89, 182), Color.FromArgb(255, 26, 188, 156),
        Color.FromArgb(255, 236, 112, 160), Color.FromArgb(255, 127, 140, 141), Color.FromArgb(255, 211, 84, 0),
        Color.FromArgb(255, 41, 128, 185), Color.FromArgb(255, 192, 57, 43), Color.FromArgb(255, 22, 160, 133),
    ];

    private ClassroomData data = new();
    private Grid? grid;
    private Button? asNumbers, asMagnets, tidy;

    public override string TitleKey => "GroupScoreboard";
    public override Windows.Foundation.Size DesignSize => new(900, 580);
    public override bool Scaled => false;

    public override FrameworkElement Build(ToolWindow window)
    {
        data = MainWindow.LoadClassroom();
        var white = new SolidColorBrush(Colors.White);
        var root = new Grid { Padding = new Thickness(16, 4, 16, 16), RowSpacing = 12 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        var top = new Grid();
        var looks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        asNumbers = ToolWindow.CardButton(Texts.Get("ScoreAsNumbers"), "ToolScoreNumbers", () => Change(d => d.ScoreMagnets = false), 15);
        asMagnets = ToolWindow.CardButton(Texts.Get("ScoreAsMagnets"), "ToolScoreMagnets", () => Change(d => d.ScoreMagnets = true), 15);
        tidy = ToolWindow.CardButton(Texts.Get("ScoreMagnetsTidy"), "ToolScoreTidy", () => Change(Tidy), 15);
        looks.Children.Add(asNumbers);
        looks.Children.Add(asMagnets);
        looks.Children.Add(tidy);
        top.Children.Add(looks);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(ToolWindow.CardButton("− " + Texts.Get("GroupsShort"), "ToolScoreFewer", () => Change(d => Resize(d, -1)), 15));
        actions.Children.Add(ToolWindow.CardButton("+ " + Texts.Get("GroupsShort"), "ToolScoreMore", () => Change(d => Resize(d, 1)), 15));
        actions.Children.Add(ToolWindow.CardButton(Texts.Get("ResetScores"), "ToolScoreReset", () => Change(d => { for (int i = 0; i < d.Scores.Count; i++) d.Scores[i] = 0; d.MagnetSpots.Clear(); }), 15));
        top.Children.Add(actions);
        root.Children.Add(top);
        grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        Grid.SetRow(grid, 1);
        root.Children.Add(grid);
        // The classroom screens may have changed the points meanwhile.
        window.Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) return;
            data = MainWindow.LoadClassroom();
            Show();
        };
        Show();
        return root;
    }

    /// <summary>Reads the file again, changes it, saves it: the classroom screens may have changed something else.</summary>
    private void Change(Action<ClassroomData> change)
    {
        data = MainWindow.LoadClassroom();
        change(data);
        Show(); // places new magnets
        MainWindow.SaveClassroom(data);
    }

    private static void Resize(ClassroomData d, int delta)
    {
        int count = Math.Clamp(d.Scores.Count + delta, 1, MaxGroups);
        while (d.Scores.Count < count) d.Scores.Add(0);
        while (d.Scores.Count > count) d.Scores.RemoveAt(d.Scores.Count - 1);
        if (d.Groups.Count > 0)
        {
            while (d.Groups.Count < count) d.Groups.Add([]);
            while (d.Groups.Count > count) d.Groups.RemoveAt(d.Groups.Count - 1);
        }
        while (d.MagnetSpots.Count > count) d.MagnetSpots.RemoveAt(d.MagnetSpots.Count - 1);
    }

    private void Show()
    {
        if (grid is null) return;
        var accent = (Style)Application.Current.Resources["AccentButtonStyle"];
        asNumbers!.Style = data.ScoreMagnets ? null : accent;
        asMagnets!.Style = data.ScoreMagnets ? accent : null;
        tidy!.Visibility = data.ScoreMagnets ? Visibility.Visible : Visibility.Collapsed;
        grid.Children.Clear();
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        int count = data.Scores.Count, lines = count > 8 ? 3 : count > 4 ? 2 : 1, perLine = (count + lines - 1) / lines;
        for (int c = 0; c < perLine; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int r = 0; r < lines; r++) grid.RowDefinitions.Add(new RowDefinition());
        double magnet = lines > 2 ? 26 : lines > 1 ? 32 : 42;
        var white = new SolidColorBrush(Colors.White);
        for (int i = 0; i < count; i++)
        {
            int group = i;
            var color = MagnetColors[i % MagnetColors.Length];
            var face = new StackPanel { VerticalAlignment = data.ScoreMagnets ? VerticalAlignment.Top : VerticalAlignment.Center };
            face.Children.Add(new TextBlock { Text = Texts.Format("GroupName", i + 1), Foreground = white, FontSize = lines > 1 ? 22 : 28, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            var score = new TextBlock
            {
                Text = data.Scores[i].ToString(CultureInfo.CurrentCulture), Foreground = new SolidColorBrush(Mix(color, Colors.White, .35)),
                FontSize = data.ScoreMagnets ? magnet * .8 : lines > 2 ? 52 : lines > 1 ? 72 : 110, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center,
            };
            AutomationProperties.SetAutomationId(score, $"ToolScore{i + 1}");
            face.Children.Add(score);
            if (!data.ScoreMagnets && group < data.Groups.Count && data.Groups[group].Count > 0)
                face.Children.Add(new TextBlock { Text = string.Join(" · ", data.Groups[group]), Foreground = white, Opacity = .7, FontSize = 15, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
            var add = new Button
            {
                Content = face, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = data.ScoreMagnets ? VerticalAlignment.Top : VerticalAlignment.Center,
                CornerRadius = new CornerRadius(14), Padding = new Thickness(8), Background = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(120, color.R, color.G, color.B)), BorderThickness = new Thickness(2),
            };
            AutomationProperties.SetAutomationId(add, $"ToolScoreAdd{i + 1}");
            AutomationProperties.SetName(add, Texts.Format("GroupAddPoint", i + 1, data.Scores[i]));
            add.Click += (_, _) => Change(d => { if (group < d.Scores.Count) d.Scores[group] = Math.Min(999, d.Scores[group] + 1); });
            var subtract = new Button { Content = new FontIcon { Glyph = "", FontSize = 18 }, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(10), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 6, 0) };
            AutomationProperties.SetAutomationId(subtract, $"ToolScoreSubtract{i + 1}");
            AutomationProperties.SetName(subtract, Texts.Format("GroupSubtractPoint", i + 1));
            subtract.Click += (_, _) => Change(d => { if (group < d.Scores.Count) d.Scores[group] = Math.Max(0, d.Scores[group] - 1); });
            var cell = new Grid();
            cell.Children.Add(add);
            if (data.ScoreMagnets) cell.Children.Add(MagnetBoard(group, magnet, color));
            cell.Children.Add(subtract);
            Grid.SetColumn(cell, i % perLine);
            Grid.SetRow(cell, i / perLine);
            grid.Children.Add(cell);
        }
    }

    /// <summary>One spot per point (fractions of the card): new points land somewhere free, lost points take the last ones off.</summary>
    private static List<double> Spots(ClassroomData d, int group)
    {
        while (d.MagnetSpots.Count < d.Scores.Count) d.MagnetSpots.Add([]);
        var spots = d.MagnetSpots[group];
        if (spots.Count % 2 != 0) spots.RemoveAt(spots.Count - 1);
        int points = Math.Min(d.Scores[group], MaxMagnets);
        while (spots.Count / 2 > points) spots.RemoveRange(spots.Count - 2, 2);
        while (spots.Count / 2 < points)
        {
            double bestX = .5, bestY = .6, bestGap = -1;
            for (int t = 0; t < 12; t++)
            {
                double x = .1 + Random.Shared.NextDouble() * .8, y = .38 + Random.Shared.NextDouble() * .52, gap = double.MaxValue;
                for (int k = 0; k < spots.Count; k += 2) gap = Math.Min(gap, Math.Abs(spots[k] - x) + Math.Abs(spots[k + 1] - y));
                if (gap > bestGap) { bestGap = gap; bestX = x; bestY = y; }
            }
            spots.Add(Math.Round(bestX, 3));
            spots.Add(Math.Round(bestY, 3));
        }
        return spots;
    }

    private static void Tidy(ClassroomData d)
    {
        for (int group = 0; group < d.Scores.Count; group++)
        {
            var spots = Spots(d, group);
            int n = spots.Count / 2, perRow = Math.Max(1, Math.Min(6, n)), rows = (n + perRow - 1) / perRow;
            for (int i = 0; i < n; i++)
            {
                int r = i / perRow, c = i % perRow, inRow = Math.Min(perRow, n - r * perRow);
                spots[i * 2] = Math.Round(.5 + (c - (inRow - 1) / 2.0) * .14, 3);
                spots[i * 2 + 1] = Math.Round(Math.Min(.92, .5 + r * .15 - (rows > 3 ? .05 : 0)), 3);
            }
        }
    }

    private Canvas MagnetBoard(int group, double size, Color color)
    {
        var spots = Spots(data, group);
        var board = new Canvas();
        var magnets = new List<FrameworkElement>();
        void Place()
        {
            double w = board.ActualWidth, h = board.ActualHeight;
            if (w <= 0 || h <= 0) return;
            for (int i = 0; i < magnets.Count; i++)
            {
                Canvas.SetLeft(magnets[i], Math.Clamp(spots[i * 2] * w - size / 2, 0, Math.Max(0, w - size)));
                Canvas.SetTop(magnets[i], Math.Clamp(spots[i * 2 + 1] * h - size / 2, 0, Math.Max(0, h - size)));
            }
        }
        for (int p = 0; p < spots.Count / 2; p++)
        {
            int index = p;
            var magnet = Magnet(color, size);
            bool dragging = false;
            Windows.Foundation.Point grab = default;
            magnet.PointerPressed += (_, e) =>
            {
                dragging = magnet.CapturePointer(e.Pointer);
                var at = e.GetCurrentPoint(board).Position;
                grab = new Windows.Foundation.Point(at.X - Canvas.GetLeft(magnet), at.Y - Canvas.GetTop(magnet));
                Canvas.SetZIndex(magnet, 1);
                e.Handled = true;
            };
            magnet.PointerMoved += (_, e) =>
            {
                if (!dragging) return;
                var at = e.GetCurrentPoint(board).Position;
                double w = Math.Max(1, board.ActualWidth), h = Math.Max(1, board.ActualHeight);
                double left = Math.Clamp(at.X - grab.X, 0, Math.Max(0, w - size)), top = Math.Clamp(at.Y - grab.Y, 0, Math.Max(0, h - size));
                Canvas.SetLeft(magnet, left);
                Canvas.SetTop(magnet, top);
                spots[index * 2] = Math.Round((left + size / 2) / w, 3);
                spots[index * 2 + 1] = Math.Round((top + size / 2) / h, 3);
                e.Handled = true;
            };
            void Drop()
            {
                if (!dragging) return;
                dragging = false;
                Canvas.SetZIndex(magnet, 0);
                // Only this magnet's place changes: keep everything else as the file has it.
                var fresh = MainWindow.LoadClassroom();
                var freshSpots = Spots(fresh, group);
                if (index * 2 + 1 < freshSpots.Count) { freshSpots[index * 2] = spots[index * 2]; freshSpots[index * 2 + 1] = spots[index * 2 + 1]; }
                MainWindow.SaveClassroom(fresh);
                data = fresh;
            }
            magnet.PointerReleased += (_, e) => { magnet.ReleasePointerCapture(e.Pointer); Drop(); e.Handled = true; };
            magnet.PointerCaptureLost += (_, _) => Drop();
            magnet.Tapped += (_, e) => e.Handled = true;
            magnets.Add(magnet);
            board.Children.Add(magnet);
        }
        board.SizeChanged += (_, _) => Place();
        board.Loaded += (_, _) => Place();
        return board;
    }

    private static Grid Magnet(Color color, double size)
    {
        var shine = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(.2, 0), EndPoint = new Windows.Foundation.Point(.8, 1) };
        shine.GradientStops.Add(new GradientStop { Color = Mix(color, Colors.White, .3), Offset = 0 });
        shine.GradientStops.Add(new GradientStop { Color = color, Offset = .6 });
        return new Grid
        {
            Width = size, Height = size, Background = new SolidColorBrush(Colors.Transparent),
            Children =
            {
                new Ellipse { Fill = new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)), RenderTransform = new TranslateTransform { X = size * .04, Y = size * .07 } },
                new Ellipse { Fill = shine, Stroke = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), StrokeThickness = 1.5 },
                new Ellipse { Width = size * .32, Height = size * .2, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(size * .2, size * .12, 0, 0), Fill = new SolidColorBrush(Color.FromArgb(110, 255, 255, 255)) },
            },
        };
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromArgb(255,
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
