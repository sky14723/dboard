using System.Globalization;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

/// <summary>
/// Math manipulatives on a card that floats over the board or the screen: a number line to hop along,
/// fraction bars and a fraction circle to shade by tapping, and base-ten blocks (hundreds, tens, ones) to count with.
/// </summary>
internal sealed class MathTool : ClassTool
{
    private static readonly Color Ink = Color.FromArgb(255, 30, 30, 30);
    private static readonly Color Paper = Color.FromArgb(255, 250, 248, 240);
    private static readonly Color Shade = Color.FromArgb(255, 52, 152, 219);
    private static readonly Color Hop = Color.FromArgb(255, 235, 72, 47);
    private static readonly Color Block = Color.FromArgb(255, 46, 174, 96);

    private readonly Button[] tabs = new Button[4];
    private Grid? body;
    private int tab;

    // Number line
    private CanvasControl? line;
    private int lineFrom = 0, lineTo = 10;
    private readonly List<double> marks = [];
    private TextBlock? lineStatus;

    // Fraction bars: a denominator per row, the shaded pieces of each.
    private readonly List<(int Parts, bool[] Shaded)> fractionRows = [];
    private StackPanel? barsPanel;

    // Fraction circle
    private CanvasControl? circle;
    private int circleParts = 4;
    private bool[] circleShaded = new bool[4];
    private TextBlock? circleStatus;

    // Base-ten blocks
    private int hundreds, tens = 2, ones = 3;
    private CanvasControl? blocks;
    private TextBlock? blocksStatus;

    public override string TitleKey => "MathTools";
    public override Windows.Foundation.Size DesignSize => new(900, 600);
    public override bool Scaled => false;

    public override FrameworkElement Build(ToolWindow window)
    {
        var root = new Grid { Padding = new Thickness(16, 4, 16, 16), RowSpacing = 12 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        string[] keys = ["MathNumberLine", "MathFractionBars", "MathFractionCircle", "MathBaseTen"];
        for (int i = 0; i < tabs.Length; i++)
        {
            int index = i;
            tabs[i] = ToolWindow.CardButton(Texts.Get(keys[i]), "MathTab" + i, () => Show(index), 16);
            row.Children.Add(tabs[i]);
        }
        root.Children.Add(row);
        body = new Grid { Background = new SolidColorBrush(Paper), CornerRadius = new CornerRadius(14), Padding = new Thickness(16), RequestedTheme = ElementTheme.Light };
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        foreach (int d in new[] { 1, 2, 3, 4 }) fractionRows.Add((d, new bool[d]));
        Show(Math.Clamp(ToolSettings.Int("MathTab", 0), 0, 3));
        return root;
    }

    private void Show(int index)
    {
        tab = index;
        ToolSettings.Set("MathTab", index);
        var accent = (Style)Application.Current.Resources["AccentButtonStyle"];
        for (int i = 0; i < tabs.Length; i++) tabs[i].Style = i == index ? accent : null;
        body!.Children.Clear();
        body.Children.Add(index switch
        {
            0 => NumberLine(),
            1 => FractionBars(),
            2 => FractionCircle(),
            _ => BaseTen(),
        });
    }

    private static Button Small(string text, string id, Action click)
    {
        var button = new Button { Content = text, FontSize = 16, MinWidth = 44, CornerRadius = new CornerRadius(8) };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click();
        return button;
    }

    private static TextBlock Status(string id) => new() { FontSize = 26, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Ink), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };

    // ---- Number line ----

    private FrameworkElement NumberLine()
    {
        var grid = new Grid { RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var from = new NumberBox { Header = Texts.Get("MathFrom"), Value = lineFrom, Minimum = -100, Maximum = 990, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Width = 130 };
        var to = new NumberBox { Header = Texts.Get("MathTo"), Value = lineTo, Minimum = -90, Maximum = 1000, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Width = 130 };
        AutomationProperties.SetAutomationId(from, "MathLineFrom");
        AutomationProperties.SetAutomationId(to, "MathLineTo");
        void SetRange()
        {
            if (double.IsNaN(from.Value) || double.IsNaN(to.Value)) return;
            int a = (int)from.Value, b = (int)to.Value;
            if (b - a < 2 || b - a > 100) return;
            lineFrom = a;
            lineTo = b;
            marks.Clear();
            ShowHops();
        }
        from.ValueChanged += (_, _) => SetRange();
        to.ValueChanged += (_, _) => SetRange();
        controls.Children.Add(from);
        controls.Children.Add(to);
        var clear = Small(Texts.Get("MathClear"), "MathLineClear", () => { marks.Clear(); ShowHops(); });
        clear.VerticalAlignment = VerticalAlignment.Bottom;
        controls.Children.Add(clear);
        lineStatus = Status("MathLineStatus");
        lineStatus.VerticalAlignment = VerticalAlignment.Bottom;
        AutomationProperties.SetAutomationId(lineStatus, "MathLineStatus");
        controls.Children.Add(lineStatus);
        grid.Children.Add(controls);
        line = new CanvasControl { ClearColor = Colors.Transparent };
        AutomationProperties.SetAutomationId(line, "MathLine");
        AutomationProperties.SetName(line, Texts.Get("MathLineHint"));
        ToolTipService.SetToolTip(line, Texts.Get("MathLineHint"));
        line.Draw += (_, e) => DrawLine(e.DrawingSession);
        line.Tapped += (_, e) =>
        {
            var p = e.GetPosition(line);
            double value = ValueAt(p.X);
            if (value < lineFrom || value > lineTo) return;
            marks.Add(Math.Round(value));
            ShowHops();
        };
        Grid.SetRow(line, 1);
        grid.Children.Add(line);
        ShowHops();
        return grid;
    }

    private float LineLeft => 30;
    private float LineRight => (float)(line?.ActualWidth ?? 600) - 30;

    private double ValueAt(double x) => lineFrom + (x - LineLeft) / Math.Max(1, LineRight - LineLeft) * (lineTo - lineFrom);

    private float XOf(double value) => LineLeft + (float)((value - lineFrom) / (lineTo - lineFrom)) * (LineRight - LineLeft);

    private void ShowHops()
    {
        if (lineStatus is not null)
        {
            if (marks.Count == 0) lineStatus.Text = Texts.Get("MathLineHint");
            else
            {
                var parts = new List<string> { marks[0].ToString(CultureInfo.InvariantCulture) };
                for (int i = 1; i < marks.Count; i++)
                {
                    double d = marks[i] - marks[i - 1];
                    parts.Add((d >= 0 ? "+" : "−") + Math.Abs(d).ToString(CultureInfo.InvariantCulture));
                }
                lineStatus.Text = string.Join(" ", parts) + (marks.Count > 1 ? " = " + marks[^1].ToString(CultureInfo.InvariantCulture) : "");
            }
            AutomationProperties.SetItemStatus(lineStatus, lineStatus.Text);
        }
        line?.Invalidate();
    }

    private void DrawLine(CanvasDrawingSession drawing)
    {
        if (line is null) return;
        float y = (float)line.ActualHeight * .62f;
        float left = LineLeft, right = LineRight;
        if (right - left < 50) return;
        drawing.DrawLine(left - 16, y, right + 16, y, Ink, 3);
        drawing.DrawLine(right + 16, y, right + 4, y - 8, Ink, 3);
        drawing.DrawLine(left - 16, y, left - 4, y - 8, Ink, 3);
        int span = lineTo - lineFrom;
        int labelEvery = span <= 20 ? 1 : span <= 50 ? 5 : 10;
        using var format = new CanvasTextFormat { FontSize = span <= 20 ? 22 : 18, HorizontalAlignment = CanvasHorizontalAlignment.Center };
        for (int v = lineFrom; v <= lineTo; v++)
        {
            float x = XOf(v);
            bool labelled = (v - lineFrom) % labelEvery == 0 || v == 0;
            drawing.DrawLine(x, y - (labelled ? 12 : 6), x, y + (labelled ? 12 : 6), Ink, labelled ? 2.5f : 1.5f);
            if (labelled) drawing.DrawText(v.ToString(CultureInfo.InvariantCulture), new Windows.Foundation.Rect(x - 30, y + 16, 60, 30), Ink, format);
        }
        // Hops between the marks, as arcs with the step written above.
        using var small = new CanvasTextFormat { FontSize = 20, HorizontalAlignment = CanvasHorizontalAlignment.Center, FontWeight = FontWeights.Bold };
        for (int i = 1; i < marks.Count; i++)
        {
            float a = XOf(marks[i - 1]), b = XOf(marks[i]);
            float height = Math.Min(120, Math.Abs(b - a) * .5f + 20);
            using (var path = new CanvasPathBuilder(drawing))
            {
                path.BeginFigure(a, y);
                path.AddCubicBezier(new Vector2(a, y - height), new Vector2(b, y - height), new Vector2(b, y));
                path.EndFigure(CanvasFigureLoop.Open);
                using var arc = CanvasGeometry.CreatePath(path);
                drawing.DrawGeometry(arc, Hop, 3);
            }
            double d = marks[i] - marks[i - 1];
            string label = (d >= 0 ? "+" : "−") + Math.Abs(d).ToString(CultureInfo.InvariantCulture);
            drawing.DrawText(label, new Windows.Foundation.Rect((a + b) / 2 - 40, y - height * .75f - 30, 80, 28), Hop, small);
        }
        foreach (double m in marks) drawing.FillCircle(XOf(m), y, 8, Hop);
    }

    // ---- Fraction bars ----

    private FrameworkElement FractionBars()
    {
        var grid = new Grid { RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        controls.Children.Add(new TextBlock { Text = Texts.Get("MathAddBar"), Foreground = new SolidColorBrush(Ink), VerticalAlignment = VerticalAlignment.Center, FontSize = 16 });
        foreach (int d in new[] { 1, 2, 3, 4, 5, 6, 8, 10, 12 })
        {
            int parts = d;
            controls.Children.Add(Small(d == 1 ? "1" : "1/" + d, "MathBar" + d, () => { if (fractionRows.Count >= 8) fractionRows.RemoveAt(0); fractionRows.Add((parts, new bool[parts])); ShowBars(); }));
        }
        controls.Children.Add(Small(Texts.Get("MathClear"), "MathBarsClear", () => { fractionRows.Clear(); ShowBars(); }));
        grid.Children.Add(controls);
        barsPanel = new StackPanel { Spacing = 8 };
        var scroll = new ScrollViewer { Content = barsPanel };
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);
        ShowBars();
        return grid;
    }

    private void ShowBars()
    {
        if (barsPanel is null) return;
        barsPanel.Children.Clear();
        for (int r = 0; r < fractionRows.Count; r++)
        {
            var (parts, shaded) = fractionRows[r];
            var row = new Grid { ColumnSpacing = 12, Height = 54 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            var pieces = new Grid();
            for (int p = 0; p < parts; p++)
            {
                pieces.ColumnDefinitions.Add(new ColumnDefinition());
                int index = p, rowIndex = r;
                var piece = new Border
                {
                    Background = new SolidColorBrush(shaded[p] ? Shade : Colors.White),
                    BorderBrush = new SolidColorBrush(Ink),
                    BorderThickness = new Thickness(p == 0 ? 2 : 1, 2, p == parts - 1 ? 2 : 1, 2),
                    Child = new TextBlock { Text = parts == 1 ? "1" : "1/" + parts, Foreground = new SolidColorBrush(shaded[p] ? Colors.White : Ink), FontSize = parts > 8 ? 13 : 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                };
                piece.Tapped += (_, _) => { fractionRows[rowIndex].Shaded[index] = !fractionRows[rowIndex].Shaded[index]; ShowBars(); };
                Grid.SetColumn(piece, p);
                pieces.Children.Add(piece);
            }
            row.Children.Add(pieces);
            int count = shaded.Count(s => s);
            var label = new TextBlock { Text = parts == 1 ? count.ToString(CultureInfo.InvariantCulture) : $"{count}/{parts}", FontSize = 26, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Ink), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(label, "MathBarValue" + r);
            AutomationProperties.SetName(label, label.Text);
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            barsPanel.Children.Add(row);
        }
    }

    // ---- Fraction circle ----

    private FrameworkElement FractionCircle()
    {
        var grid = new Grid { RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        controls.Children.Add(Small("−", "MathCircleFewer", () => SetCircle(circleParts - 1)));
        controls.Children.Add(Small("+", "MathCircleMore", () => SetCircle(circleParts + 1)));
        controls.Children.Add(Small(Texts.Get("MathClear"), "MathCircleClear", () => SetCircle(circleParts)));
        circleStatus = Status("MathCircleStatus");
        AutomationProperties.SetAutomationId(circleStatus, "MathCircleStatus");
        controls.Children.Add(circleStatus);
        grid.Children.Add(controls);
        circle = new CanvasControl { ClearColor = Colors.Transparent };
        AutomationProperties.SetAutomationId(circle, "MathCircle");
        circle.Draw += (_, e) => DrawCircle(e.DrawingSession);
        circle.Tapped += (_, e) =>
        {
            var p = e.GetPosition(circle);
            double cx = circle.ActualWidth / 2, cy = circle.ActualHeight / 2;
            double r = Math.Min(cx, cy) - 10;
            double dx = p.X - cx, dy = p.Y - cy;
            if (dx * dx + dy * dy > r * r) return;
            double angle = Math.Atan2(dx, -dy) * 180 / Math.PI;
            if (angle < 0) angle += 360;
            int piece = Math.Min(circleParts - 1, (int)(angle / (360.0 / circleParts)));
            circleShaded[piece] = !circleShaded[piece];
            ShowCircle();
        };
        Grid.SetRow(circle, 1);
        grid.Children.Add(circle);
        ShowCircle();
        return grid;
    }

    private void SetCircle(int parts)
    {
        circleParts = Math.Clamp(parts, 1, 16);
        circleShaded = new bool[circleParts];
        ShowCircle();
    }

    private void ShowCircle()
    {
        if (circleStatus is not null)
        {
            int count = circleShaded.Count(s => s);
            circleStatus.Text = circleParts == 1 ? count.ToString(CultureInfo.InvariantCulture) : $"{count}/{circleParts}";
            AutomationProperties.SetName(circleStatus, circleStatus.Text);
        }
        circle?.Invalidate();
    }

    private void DrawCircle(CanvasDrawingSession drawing)
    {
        if (circle is null) return;
        var center = new Vector2((float)circle.ActualWidth / 2, (float)circle.ActualHeight / 2);
        float r = Math.Min(center.X, center.Y) - 10;
        if (r < 20) return;
        drawing.FillCircle(center, r, Colors.White);
        float step = MathF.PI * 2 / circleParts;
        for (int i = 0; i < circleParts; i++)
        {
            if (!circleShaded[i] || circleParts == 1) continue;
            using var path = new CanvasPathBuilder(drawing);
            path.BeginFigure(center);
            path.AddArc(center, r, r, -MathF.PI / 2 + i * step, step);
            path.EndFigure(CanvasFigureLoop.Closed);
            using var piece = CanvasGeometry.CreatePath(path);
            drawing.FillGeometry(piece, Shade);
        }
        if (circleParts == 1 && circleShaded[0]) drawing.FillCircle(center, r, Shade);
        if (circleParts > 1)
            for (int i = 0; i < circleParts; i++)
            {
                float a = -MathF.PI / 2 + i * step;
                drawing.DrawLine(center, center + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r, Ink, 2);
            }
        drawing.DrawCircle(center, r, Ink, 3);
    }

    // ---- Base-ten blocks ----

    private FrameworkElement BaseTen()
    {
        var grid = new Grid { RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        void Add(string key, string id, Action<int> change)
        {
            controls.Children.Add(new TextBlock { Text = Texts.Get(key), Foreground = new SolidColorBrush(Ink), FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
            controls.Children.Add(Small("−", id + "Less", () => change(-1)));
            controls.Children.Add(Small("+", id + "More", () => change(1)));
        }
        Add("MathHundreds", "MathHundreds", d => { hundreds = Math.Clamp(hundreds + d, 0, 9); ShowBlocks(); });
        Add("MathTens", "MathTens", d => { tens = Math.Clamp(tens + d, 0, 19); ShowBlocks(); });
        Add("MathOnes", "MathOnes", d => { ones = Math.Clamp(ones + d, 0, 19); ShowBlocks(); });
        // Ten ones make a ten, ten tens a hundred.
        controls.Children.Add(Small(Texts.Get("MathRegroup"), "MathRegroup", () =>
        {
            while (ones >= 10 && tens < 19) { ones -= 10; tens++; }
            while (tens >= 10 && hundreds < 9) { tens -= 10; hundreds++; }
            ShowBlocks();
        }));
        controls.Children.Add(Small(Texts.Get("MathClear"), "MathBlocksClear", () => { hundreds = tens = ones = 0; ShowBlocks(); }));
        blocksStatus = Status("MathBlocksStatus");
        AutomationProperties.SetAutomationId(blocksStatus, "MathBlocksStatus");
        controls.Children.Add(blocksStatus);
        grid.Children.Add(new ScrollViewer { Content = controls, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Auto, VerticalScrollMode = ScrollMode.Disabled });
        blocks = new CanvasControl { ClearColor = Colors.Transparent };
        blocks.Draw += (_, e) => DrawBlocks(e.DrawingSession);
        Grid.SetRow(blocks, 1);
        grid.Children.Add(blocks);
        ShowBlocks();
        return grid;
    }

    private void ShowBlocks()
    {
        if (blocksStatus is not null)
        {
            blocksStatus.Text = (hundreds * 100 + tens * 10 + ones).ToString(CultureInfo.InvariantCulture);
            AutomationProperties.SetName(blocksStatus, blocksStatus.Text);
        }
        blocks?.Invalidate();
    }

    private void DrawBlocks(CanvasDrawingSession drawing)
    {
        if (blocks is null) return;
        float width = (float)blocks.ActualWidth, height = (float)blocks.ActualHeight;
        if (width < 100 || height < 60) return;
        // A unit cube's size: everything fits in the height (a hundred is 10 × 10, a ten 10 × 1).
        float u = Math.Min(height / 11.5f, width / 60f);
        u = Math.Max(6, u);
        float x = 4, top = 4;
        var edge = Color.FromArgb(255, 20, 90, 50);
        void Square(float sx, float sy, float w, float h)
        {
            drawing.FillRectangle(sx, sy, w, h, Block);
            drawing.DrawRectangle(sx, sy, w, h, edge, 1);
        }
        for (int h = 0; h < hundreds; h++)
        {
            for (int i = 0; i < 10; i++)
                for (int j = 0; j < 10; j++) Square(x + i * u, top + j * u, u, u);
            drawing.DrawRectangle(x, top, u * 10, u * 10, edge, 2.5f);
            x += u * 10 + u * .6f;
            if (x + u * 10 > width) break;
        }
        for (int t = 0; t < tens; t++)
        {
            for (int j = 0; j < 10; j++) Square(x, top + j * u, u, u);
            drawing.DrawRectangle(x, top, u, u * 10, edge, 2.5f);
            x += u * 1.5f;
        }
        x += u * .5f;
        for (int o = 0; o < ones; o++)
        {
            int column = o / 10, rowIndex = o % 10;
            Square(x + column * u * 1.5f, top + (9 - rowIndex) * u, u, u);
        }
    }
}
