using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace DBoard;

internal sealed class ClassroomData
{
    public bool Waiting { get; set; }
    public string ClassName { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Period { get; set; } = "";
    public string Goal { get; set; } = "";
    public List<string> Steps { get; set; } = [];
    public int Current { get; set; }
    public List<int> Scores { get; set; } = [0, 0, 0, 0];
    public string Notice { get; set; } = "";
    /// <summary>Monday to Friday, one subject per period.</summary>
    public List<List<string>> Week { get; set; } = [[], [], [], [], []];
    public List<string> PeriodStarts { get; set; } = ["09:00", "09:50", "10:50", "11:40", "13:30", "14:20"];
    public string Notes { get; set; } = "";
    public string Footer { get; set; } = "";
}

[JsonSerializable(typeof(ClassroomData))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal partial class ClassroomJsonContext : JsonSerializerContext { }

/// <summary>
/// Classroom screens for the big display: the lesson dashboard (goal, ring timer, lesson steps,
/// group scores, notice) and the waiting screen (date, clock, timetable, today's notes, time to the
/// next period). Everything is edited in place and remembered for next time.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly Color ClassAccent = Color.FromArgb(255, 31, 122, 82);
    private static readonly Color ClassAccentSoft = Color.FromArgb(40, 31, 122, 82);
    private static string ClassroomFile => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DBoard", "classroom.json");

    private ClassroomData classroom = new();
    private Grid? dashboardView, waitingView;
    private Viewbox? dashboardBox, waitingBox;
    private ClassTimer? classTimer;
    private DispatcherQueueTimer? clockTick;
    private AppBarToggleButton? dashboardButton, waitingButton;
    private readonly Dictionary<string, Action> classroomRefresh = [];

    private void BuildClassroom()
    {
        classroom = LoadClassroom();
        ApplyClassroomTheme();
        Root.ActualThemeChanged += (_, _) => ApplyClassroomTheme();
        Root.Loaded += (_, _) => ApplyClassroomTheme();
        dashboardButton = new AppBarToggleButton { Label = Texts.Get("LessonDashboard"), Icon = new FontIcon { Glyph = "" } };
        dashboardButton.Checked += (_, _) => ShowClassroomView(false);
        dashboardButton.Unchecked += (_, _) => { if (!classroom.Waiting) dashboardButton.IsChecked = true; };
        AutomationProperties.SetAutomationId(dashboardButton, "ClassroomDashboard");
        Toolbar.PrimaryCommands.Add(dashboardButton);
        waitingButton = new AppBarToggleButton { Label = Texts.Get("WaitingScreen"), Icon = new FontIcon { Glyph = "" } };
        waitingButton.Checked += (_, _) => ShowClassroomView(true);
        waitingButton.Unchecked += (_, _) => { if (classroom.Waiting) waitingButton.IsChecked = true; };
        AutomationProperties.SetAutomationId(waitingButton, "ClassroomWaiting");
        Toolbar.PrimaryCommands.Add(waitingButton);
        Toolbar.PrimaryCommands.Add(new AppBarSeparator());
        AddButton("FullScreen", "", () => SetBoardFullScreen(!boardFullScreen));

        classTimer = new ClassTimer(DispatcherQueue, floating: false);
        classTimer.Element.Width = 380;
        dashboardView = BuildDashboard();
        waitingView = BuildWaiting();
        var host = new Grid();
        dashboardBox = Scaled(dashboardView);
        waitingBox = Scaled(waitingView);
        host.Children.Add(dashboardBox);
        host.Children.Add(waitingBox);
        Body.Children.Add(host);

        clockTick = DispatcherQueue.CreateTimer();
        clockTick.Interval = TimeSpan.FromSeconds(1);
        clockTick.Tick += (_, _) => RefreshWaiting();
        ShowClassroomView(classroom.Waiting);
        Closed += (_, _) => { clockTick.Stop(); classTimer.Stop(); };
    }

    /// <summary>A fixed 1600×900 (16:9) design scaled to the window, so it reads the same on any display.</summary>
    private static Viewbox Scaled(Grid view) => new() { Child = view, Stretch = Stretch.Uniform };

    private void ShowClassroomView(bool waiting)
    {
        if (dashboardBox is null || waitingBox is null) return;
        classroom.Waiting = waiting;
        SaveClassroom();
        // A Viewbox child's Parent is not the Viewbox in WinUI, so the boxes are kept themselves.
        dashboardBox.Visibility = waiting ? Visibility.Collapsed : Visibility.Visible;
        waitingBox.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
        dashboardButton!.IsChecked = !waiting;
        waitingButton!.IsChecked = waiting;
        if (waiting) { RefreshWaiting(); clockTick?.Start(); }
        else clockTick?.Stop();
    }

    // ---- storage ------------------------------------------------------------------------------

    private static ClassroomData LoadClassroom()
    {
        try
        {
            if (File.Exists(ClassroomFile) && new FileInfo(ClassroomFile).Length < 1024 * 1024)
            {
                var data = JsonSerializer.Deserialize(File.ReadAllText(ClassroomFile), ClassroomJsonContext.Default.ClassroomData);
                if (data is not null)
                {
                    data.Steps ??= [];
                    data.Scores = data.Scores is { Count: >= 1 and <= MaxGroups } ? data.Scores : [0, 0, 0, 0];
                    data.Week = data.Week is { Count: 5 } && data.Week.All(d => d is not null) ? data.Week : [[], [], [], [], []];
                    data.PeriodStarts ??= [];
                    data.Current = Math.Clamp(data.Current, 0, Math.Max(0, data.Steps.Count - 1));
                    return data;
                }
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            CrashLog.Append(Guid.Empty, "Classroom", error.ToString());
        }
        return new ClassroomData
        {
            Steps = [.. Texts.Get("DefaultSteps").Split('|')],
            Notice = "",
        };
    }

    private void SaveClassroom()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ClassroomFile)!);
            string temp = ClassroomFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(classroom, ClassroomJsonContext.Default.ClassroomData));
            File.Move(temp, ClassroomFile, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            CrashLog.Append(Guid.Empty, "Classroom", error.ToString());
        }
    }

    private void ClassroomChanged()
    {
        SaveClassroom();
        foreach (var refresh in classroomRefresh.Values) refresh();
    }

    // ---- building blocks ------------------------------------------------------------------------

    // Shared brushes recoloured for the window's light or dark theme. Application resources always give
    // the app's default theme, so dark mode showed dark text on light cards.
    private readonly SolidColorBrush classText = new(), classTextSecondary = new(), classCard = new(), classStroke = new(), classAccent = new(ClassAccent);

    private void ApplyClassroomTheme()
    {
        bool dark = Root.ActualTheme == ElementTheme.Dark;
        classText.Color = dark ? Colors.White : Color.FromArgb(228, 0, 0, 0);
        classTextSecondary.Color = dark ? Color.FromArgb(200, 255, 255, 255) : Color.FromArgb(158, 0, 0, 0);
        classCard.Color = dark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(200, 255, 255, 255);
        classStroke.Color = dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0);
        classAccent.Color = dark ? Color.FromArgb(255, 88, 200, 140) : ClassAccent;
    }

    private TextBlock Label(string text, double size, bool bold = false, Brush? brush = null) => new()
    {
        Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap,
        Foreground = brush ?? classText
    };

    /// <summary>A card with a title and, when it can be edited, a pencil button that opens <paramref name="editor"/>.</summary>
    private Border Card(string? title, UIElement content, Func<FrameworkElement>? editor = null, string? editId = null, UIElement? actions = null)
    {
        var grid = new Grid { RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        var header = new Grid();
        if (title is not null) header.Children.Add(Label(title, 18, brush: classTextSecondary));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
        if (actions is not null) buttons.Children.Add(actions);
        if (editor is not null)
        {
            var edit = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, Padding = new Thickness(8, 4, 8, 4), Background = new SolidColorBrush(Colors.Transparent) };
            AutomationProperties.SetName(edit, Texts.Get("Edit"));
            if (editId is not null) AutomationProperties.SetAutomationId(edit, editId);
            ToolTipService.SetToolTip(edit, Texts.Get("Edit"));
            edit.Click += (_, _) =>
            {
                var panel = editor();
                panel.Width = 420;
                var flyout = new Flyout { Content = panel };
                flyout.Closed += (_, _) => ClassroomChanged();
                flyout.ShowAt(edit);
            };
            buttons.Children.Add(edit);
        }
        header.Children.Add(buttons);
        grid.Children.Add(header);
        if (title is null)
        {
            // No title: the buttons sit in the top-right corner beside the content instead of taking a row.
            grid.RowSpacing = 0;
            header.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetRowSpan(header, 2);
            if (content is FrameworkElement element) element.Margin = new Thickness(48, 0, 48, 0);
        }
        Grid.SetRow((FrameworkElement)content, 1);
        grid.Children.Insert(0, content);
        return new Border
        {
            Child = grid, Padding = new Thickness(24, 16, 24, 16), CornerRadius = new CornerRadius(14),
            Background = classCard, BorderBrush = classStroke, BorderThickness = new Thickness(1)
        };
    }

    private static TextBox Field(string header, string text, Action<string> changed, bool multiline = false)
    {
        var box = new TextBox { Header = header, Text = text, AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? 140 : 0, MaxHeight = 320 };
        box.TextChanged += (_, _) => changed(box.Text);
        return box;
    }

    private static List<string> Lines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(30).ToList();

    private static Button SmallButton(string glyphOrText, string name, string id, Action click, bool glyph = true)
    {
        var button = new Button { Content = glyph ? new FontIcon { Glyph = glyphOrText, FontSize = 14 } : glyphOrText, Padding = new Thickness(10, 4, 10, 4) };
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    private static Grid Layout(int columns, params GridLength[] rows)
    {
        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 16 };
        for (int i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        foreach (var row in rows) grid.RowDefinitions.Add(new RowDefinition { Height = row });
        return grid;
    }

    private static T Place<T>(Grid grid, T element, int row, int column, int columnSpan = 1) where T : FrameworkElement
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, columnSpan);
        grid.Children.Add(element);
        return element;
    }

    // ---- lesson dashboard ----------------------------------------------------------------------

    private Grid BuildDashboard()
    {
        // No page title: the class, subject and period sit at the goal card's top right, so the cards get the room.
        var view = Layout(2, GridLength.Auto, new GridLength(1.1, GridUnitType.Star), new GridLength(1, GridUnitType.Star), GridLength.Auto);
        view.Width = 1600;
        view.Height = 900;
        view.Padding = new Thickness(8);

        var lesson = Label("", 18, brush: classTextSecondary);
        lesson.VerticalAlignment = VerticalAlignment.Center;
        lesson.Margin = new Thickness(0, 0, 12, 0);
        classroomRefresh["header"] = () =>
            lesson.Text = string.Join(" · ", new[] { classroom.ClassName, classroom.Subject, classroom.Period }.Where(s => s.Length > 0));

        var goal = Label("", 40, true);
        goal.MaxLines = 2;
        goal.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetAutomationId(goal, "DashboardGoal");
        Place(view, Card(Texts.Get("LessonGoal"), goal, () =>
        {
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(Field(Texts.Get("LessonGoal"), classroom.Goal, v => classroom.Goal = v, multiline: true));
            panel.Children.Add(Field(Texts.Get("Subject"), classroom.Subject, v => classroom.Subject = v));
            panel.Children.Add(Field(Texts.Get("PeriodName"), classroom.Period, v => classroom.Period = v));
            panel.Children.Add(Field(Texts.Get("ClassName"), classroom.ClassName, v => classroom.ClassName = v));
            return panel;
        }, "DashboardEditGoal", lesson), 0, 0, 2);
        classroomRefresh["goal"] = () =>
        {
            goal.Text = classroom.Goal.Length > 0 ? classroom.Goal : Texts.Get("LessonGoalHint");
            goal.Opacity = classroom.Goal.Length > 0 ? 1 : .5;
        };

        Place(view, BuildRingTimer(), 1, 0);
        Place(view, BuildSteps(), 1, 1);
        Place(view, BuildScores(), 2, 0, 2);

        var notice = Label("", 22);
        notice.HorizontalAlignment = HorizontalAlignment.Center;
        notice.TextAlignment = TextAlignment.Center;
        Place(view, Card(null, notice, () => Field(Texts.Get("NoticeText"), classroom.Notice, v => classroom.Notice = v, multiline: true), "DashboardEditNotice"), 3, 0, 2);
        classroomRefresh["notice"] = () =>
        {
            notice.Text = classroom.Notice.Length > 0 ? classroom.Notice : Texts.Get("NoticeHint");
            notice.Opacity = classroom.Notice.Length > 0 ? 1 : .5;
        };
        foreach (var refresh in classroomRefresh.Values) refresh();
        return view;
    }

    private Border BuildRingTimer()
    {
        const double size = 250, thickness = 18;
        var ring = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };
        ring.Children.Add(new Ellipse { Stroke = new SolidColorBrush(ClassAccentSoft), StrokeThickness = thickness });
        var arc = new Microsoft.UI.Xaml.Shapes.Path { Stroke = classAccent, StrokeThickness = thickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        ring.Children.Add(arc);
        var full = new Ellipse { Stroke = classAccent, StrokeThickness = thickness };
        ring.Children.Add(full);
        var time = Label("", 66, true);
        time.HorizontalAlignment = HorizontalAlignment.Center;
        time.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(time, "DashboardTime");
        ring.Children.Add(time);

        var activity = Label("", 30, true);
        var start = SmallButton("", Texts.Get("TimerStart"), "DashboardTimerStart", () => classTimer!.StartOrPause());
        var reset = SmallButton("", Texts.Get("TimerReset"), "DashboardTimerReset", () => classTimer!.Reset());
        var setTime = SmallButton("", Texts.Get("TimerSetTime"), "DashboardTimerSet", () => { });
        setTime.Flyout = new Flyout { Content = classTimer!.Element };
        foreach (var button in new[] { start, reset, setTime }) { button.Padding = new Thickness(18, 10, 18, 10); ((FontIcon)button.Content).FontSize = 22; }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        buttons.Children.Add(start);
        buttons.Children.Add(reset);
        buttons.Children.Add(setTime);
        var side = new StackPanel { Spacing = 20, VerticalAlignment = VerticalAlignment.Center };
        side.Children.Add(Label(Texts.Get("NowActivity"), 18, brush: classTextSecondary));
        side.Children.Add(activity);
        side.Children.Add(buttons);
        var content = new Grid { ColumnSpacing = 32 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition());
        // Shrinks when a two-line goal leaves less height.
        content.Children.Add(new Viewbox { Child = ring, StretchDirection = StretchDirection.DownOnly });
        Grid.SetColumn(side, 1);
        content.Children.Add(side);

        void Draw()
        {
            double fraction = classTimer!.Fraction;
            bool done = classTimer.Done;
            time.Text = done ? Texts.Get("TimerDone") : classTimer.TimeText;
            time.FontSize = done ? 42 : 66;
            AutomationProperties.SetName(time, time.Text);
            Brush color = done ? new SolidColorBrush(Color.FromArgb(255, 176, 42, 42)) : classAccent;
            arc.Stroke = full.Stroke = color;
            full.Visibility = fraction >= .9995 || done ? Visibility.Visible : Visibility.Collapsed;
            arc.Visibility = fraction is > 0 and < .9995 && !done ? Visibility.Visible : Visibility.Collapsed;
            double r = (size - thickness) / 2, c = size / 2, angle = fraction * 2 * Math.PI;
            var end = new Point(c + r * Math.Sin(angle), c - r * Math.Cos(angle));
            var figure = new PathFigure { StartPoint = new Point(c, c - r), IsClosed = false };
            figure.Segments.Add(new ArcSegment { Point = end, Size = new Size(r, r), IsLargeArc = fraction > .5, SweepDirection = SweepDirection.Clockwise });
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            arc.Data = geometry;
            ((FontIcon)start.Content).Glyph = classTimer.Running ? "" : "";
            AutomationProperties.SetName(start, Texts.Get(classTimer.Running ? "TimerPause" : "TimerStart"));
        }
        classTimer.Updated += Draw;
        Draw();
        classroomRefresh["activity"] = () => activity.Text = classroom.Steps.Count > 0 ? classroom.Steps[Math.Clamp(classroom.Current, 0, classroom.Steps.Count - 1)] : "";
        return Card(Texts.Get("ActivityTime"), content);
    }

    private Border BuildSteps()
    {
        var list = new StackPanel { Spacing = 6 };
        AutomationProperties.SetAutomationId(list, "DashboardSteps");
        var back = SmallButton("", Texts.Get("PreviousStep"), "DashboardPrevStep", () => MoveStep(-1));
        var next = SmallButton("", Texts.Get("NextStep"), "DashboardNextStep", () => MoveStep(1));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        actions.Children.Add(back);
        actions.Children.Add(next);
        classroomRefresh["steps"] = () =>
        {
            list.Children.Clear();
            for (int i = 0; i < classroom.Steps.Count; i++)
            {
                bool current = i == classroom.Current, done = i < classroom.Current;
                string mark = done ? "✓" : i < 20 ? ((char)(0x2460 + i)).ToString() : $"{i + 1}.";
                var text = Label($"{mark}  {classroom.Steps[i]}", current ? 24 : 20, current, classAccent);
                if (!done && !current) text.Foreground = classTextSecondary;
                var row = new Border { Child = text, Padding = new Thickness(14, current ? 12 : 4, 14, current ? 12 : 4), CornerRadius = new CornerRadius(10),
                    Background = new SolidColorBrush(current ? ClassAccentSoft : Colors.Transparent) };
                if (current)
                {
                    AutomationProperties.SetName(row, Texts.Format("CurrentStep", classroom.Steps[i]));
                    row.Loaded += (_, _) => row.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = .5, AnimationDesired = false });
                }
                list.Children.Add(row);
            }
            back.IsEnabled = classroom.Current > 0;
            next.IsEnabled = classroom.Current < classroom.Steps.Count - 1;
        };
        return Card(Texts.Get("LessonSteps"), new ScrollViewer { Content = list }, () =>
            Field(Texts.Get("LessonStepsHint"), string.Join("\n", classroom.Steps), v =>
            {
                classroom.Steps = Lines(v);
                classroom.Current = Math.Clamp(classroom.Current, 0, Math.Max(0, classroom.Steps.Count - 1));
            }, multiline: true), "DashboardEditSteps", actions);
    }

    private void MoveStep(int delta)
    {
        classroom.Current = Math.Clamp(classroom.Current + delta, 0, Math.Max(0, classroom.Steps.Count - 1));
        ClassroomChanged();
    }

    /// <summary>Some schools have up to 12 groups; past 6 the groups wrap onto a second row.</summary>
    private const int MaxGroups = 12;

    private Border BuildScores()
    {
        var row = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        actions.Children.Add(SmallButton("", Texts.Get("FewerGroups"), "GroupFewer", () => ResizeGroups(-1)));
        actions.Children.Add(SmallButton("", Texts.Get("MoreGroups"), "GroupMore", () => ResizeGroups(1)));
        actions.Children.Add(SmallButton("", Texts.Get("ResetScores"), "ScoresReset", () => { for (int i = 0; i < classroom.Scores.Count; i++) classroom.Scores[i] = 0; ClassroomChanged(); }));
        classroomRefresh["scores"] = () =>
        {
            row.Children.Clear();
            row.ColumnDefinitions.Clear();
            row.RowDefinitions.Clear();
            int count = classroom.Scores.Count, lines = count > 6 ? 2 : 1, perLine = (count + lines - 1) / lines;
            for (int c = 0; c < perLine; c++) row.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < lines; r++) row.RowDefinitions.Add(new RowDefinition());
            for (int i = 0; i < count; i++)
            {
                int group = i;
                var name = Label(Texts.Format("GroupName", i + 1), lines > 1 ? 22 : 26, true);
                name.HorizontalAlignment = HorizontalAlignment.Center;
                var score = Label(classroom.Scores[i].ToString(CultureInfo.CurrentCulture), lines > 1 ? 56 : 96, true, classAccent);
                score.LineHeight = lines > 1 ? 60 : 100;
                score.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                score.HorizontalAlignment = HorizontalAlignment.Center;
                var face = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
                face.Children.Add(name);
                face.Children.Add(score);
                // Tap the group to add a point; the small button takes one away.
                var add = new Button { Content = face, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8), CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(ClassAccentSoft) };
                AutomationProperties.SetName(add, Texts.Format("GroupAddPoint", i + 1, classroom.Scores[i]));
                AutomationProperties.SetAutomationId(add, $"GroupAdd{i + 1}");
                add.Click += (_, _) => { classroom.Scores[group] = Math.Min(999, classroom.Scores[group] + 1); ClassroomChanged(); };
                var subtract = SmallButton("", Texts.Format("GroupSubtractPoint", i + 1), $"GroupSubtract{i + 1}",
                    () => { classroom.Scores[group] = Math.Max(0, classroom.Scores[group] - 1); ClassroomChanged(); });
                // The minus button sits in the group's top-right corner so the row stays short.
                subtract.HorizontalAlignment = HorizontalAlignment.Right;
                subtract.VerticalAlignment = VerticalAlignment.Top;
                subtract.Margin = new Thickness(0, 6, 6, 0);
                var cell = new Grid();
                cell.Children.Add(add);
                cell.Children.Add(subtract);
                Grid.SetColumn(cell, i % perLine);
                Grid.SetRow(cell, i / perLine);
                row.Children.Add(cell);
            }
        };
        return Card(Texts.Get("GroupScores"), row, null, null, actions);
    }

    private void ResizeGroups(int delta)
    {
        int count = Math.Clamp(classroom.Scores.Count + delta, 1, MaxGroups);
        while (classroom.Scores.Count < count) classroom.Scores.Add(0);
        while (classroom.Scores.Count > count) classroom.Scores.RemoveAt(classroom.Scores.Count - 1);
        ClassroomChanged();
    }

    // ---- waiting screen -------------------------------------------------------------------------

    private TextBlock? waitingDate, waitingClass, waitingClock, waitingGreeting, waitingNextLabel, waitingNextTime;
    private StackPanel? waitingTimetable;

    private Grid BuildWaiting()
    {
        var view = Layout(2, GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto);
        view.Width = 1600;
        view.Height = 900;
        view.Padding = new Thickness(8);

        waitingDate = Label("", 22, true, classAccent);
        waitingClass = Label("", 22, brush: classTextSecondary);
        waitingClass.HorizontalAlignment = HorizontalAlignment.Right;
        var header = new Grid { Margin = new Thickness(8, 0, 8, 0) };
        header.Children.Add(waitingDate);
        header.Children.Add(waitingClass);
        Place(view, header, 0, 0, 2);
        waitingClock = Label("", 150, true);
        waitingClock.HorizontalAlignment = HorizontalAlignment.Center;
        AutomationProperties.SetAutomationId(waitingClock, "WaitingClock");
        Place(view, waitingClock, 1, 0, 2);
        waitingGreeting = Label("", 44, true);
        waitingGreeting.HorizontalAlignment = HorizontalAlignment.Center;
        Place(view, waitingGreeting, 2, 0, 2);

        waitingTimetable = new StackPanel { Spacing = 8 };
        Place(view, Card(Texts.Get("TodayTimetable"), waitingTimetable, () =>
        {
            var panel = new StackPanel { Spacing = 10 };
            string[] days = Texts.Get("WeekdayNames").Split('|');
            var columns = new Grid { ColumnSpacing = 8 };
            for (int d = 0; d < 5; d++)
            {
                int day = d;
                columns.ColumnDefinitions.Add(new ColumnDefinition());
                var box = Field(days.ElementAtOrDefault(d) ?? "", string.Join("\n", classroom.Week[d]), v => classroom.Week[day] = Lines(v), multiline: true);
                box.MinHeight = 200;
                Grid.SetColumn(box, d);
                columns.Children.Add(box);
            }
            panel.Children.Add(Label(Texts.Get("TimetableHint"), 14, brush: classTextSecondary));
            panel.Children.Add(columns);
            panel.Children.Add(Field(Texts.Get("PeriodStarts"), string.Join(", ", classroom.PeriodStarts),
                v => classroom.PeriodStarts = v.Split([',', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Take(12).ToList()));
            panel.Width = 640;
            return panel;
        }, "WaitingEditTimetable"), 3, 0);

        var notes = Label("", 28);
        waitingNextLabel = Label("", 20, brush: classTextSecondary);
        waitingNextTime = Label("", 56, true, classAccent);
        AutomationProperties.SetAutomationId(waitingNextTime, "WaitingNext");
        var right = new StackPanel { Spacing = 10 };
        right.Children.Add(notes);
        right.Children.Add(new Border { Height = 1, Background = classStroke, Margin = new Thickness(0, 8, 0, 8) });
        right.Children.Add(waitingNextLabel);
        right.Children.Add(waitingNextTime);
        Place(view, Card(Texts.Get("TodayNotes"), right, () =>
        {
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(Field(Texts.Get("TodayNotes"), classroom.Notes, v => classroom.Notes = v, multiline: true));
            panel.Children.Add(Field(Texts.Get("ClassName"), classroom.ClassName, v => classroom.ClassName = v));
            return panel;
        }, "WaitingEditNotes"), 3, 1);

        var footer = Label("", 24);
        footer.HorizontalAlignment = HorizontalAlignment.Center;
        footer.TextAlignment = TextAlignment.Center;
        var footerCard = Card(null, footer, () => Field(Texts.Get("FooterText"), classroom.Footer, v => classroom.Footer = v), "WaitingEditFooter");
        footerCard.Background = new SolidColorBrush(ClassAccentSoft);
        Place(view, footerCard, 4, 0, 2);

        classroomRefresh["waiting"] = () =>
        {
            notes.Text = classroom.Notes.Length > 0 ? classroom.Notes : Texts.Get("TodayNotesHint");
            notes.Opacity = classroom.Notes.Length > 0 ? 1 : .5;
            footer.Text = classroom.Footer.Length > 0 ? classroom.Footer : Texts.Get("FooterHint");
            footer.Opacity = classroom.Footer.Length > 0 ? 1 : .5;
            RefreshWaiting();
        };
        return view;
    }

    /// <summary>Clock, greeting, today's periods and the countdown to the next one; runs every second while shown.</summary>
    private void RefreshWaiting()
    {
        if (waitingClock is null) return;
        var now = DateTime.Now;
        var culture = CultureInfo.CurrentCulture;
        waitingDate!.Text = now.ToString(culture.DateTimeFormat.MonthDayPattern, culture) + " " + now.ToString("dddd", culture);
        waitingClass!.Text = classroom.ClassName;
        waitingClock.Text = now.ToString("HH:mm", culture);
        AutomationProperties.SetName(waitingClock, waitingClock.Text);
        waitingGreeting!.Text = Texts.Get(now.Hour < 12 ? "GreetingMorning" : now.Hour < 17 ? "GreetingAfternoon" : "GreetingEvening");

        int weekday = now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? -1 : (int)now.DayOfWeek - 1;
        var subjects = weekday >= 0 ? classroom.Week[weekday] : new List<string>();
        var starts = classroom.PeriodStarts.Select(s => TimeSpan.TryParse(s, CultureInfo.InvariantCulture, out var t) ? t : (TimeSpan?)null).ToList();
        int next = -1;
        for (int i = 0; i < subjects.Count; i++)
            if (i < starts.Count && starts[i] is { } t && t > now.TimeOfDay) { next = i; break; }

        waitingTimetable!.Children.Clear();
        if (subjects.Count == 0) waitingTimetable.Children.Add(Label(Texts.Get(weekday < 0 ? "NoClassesToday" : "TimetableEmpty"), 22, brush: classTextSecondary));
        for (int i = 0; i < subjects.Count; i++)
        {
            string at = i < starts.Count && starts[i] is { } t ? $"  {t:hh\\:mm}" : "";
            var line = Label($"{Texts.Format("PeriodNumber", i + 1)}  {subjects[i]}{at}", 28, i == next, i == next ? classAccent : null);
            waitingTimetable.Children.Add(line);
        }

        if (next >= 0 && starts[next] is { } start)
        {
            var left = start - now.TimeOfDay;
            waitingNextLabel!.Text = Texts.Format("UntilPeriod", Texts.Format("PeriodNumber", next + 1));
            waitingNextTime!.Text = left.TotalHours >= 1 ? left.ToString(@"h\:mm\:ss", culture) : left.ToString(@"mm\:ss", culture);
        }
        else
        {
            waitingNextLabel!.Text = subjects.Count > 0 ? Texts.Get("ClassesOver") : "";
            waitingNextTime!.Text = "";
        }
        AutomationProperties.SetName(waitingNextTime, waitingNextTime.Text);
    }
}
