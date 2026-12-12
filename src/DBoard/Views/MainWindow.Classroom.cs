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
    /// <summary>Kept for files from before <see cref="View"/>; true when the waiting screen is shown.</summary>
    public bool Waiting { get; set; }
    /// <summary>0 lesson dashboard, 1 waiting screen, 2 grouping, 3 group scoreboard.</summary>
    public int View { get; set; } = -1;
    /// <summary>The class list, one name per entry.</summary>
    public List<string> Students { get; set; } = [];
    /// <summary>Members of each group (same order as <see cref="Scores"/>). Students in no group are listed apart.</summary>
    public List<List<string>> Groups { get; set; } = [];
    public string ClassName { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Period { get; set; } = "";
    public string Goal { get; set; } = "";
    public List<string> Steps { get; set; } = [];
    public int Current { get; set; }
    public List<int> Scores { get; set; } = [0, 0, 0, 0];
    /// <summary>The scoreboard shows each point as a magnet instead of a number.</summary>
    public bool ScoreMagnets { get; set; }
    /// <summary>Where each group's magnets sit on its card: x0, y0, x1, y1, … as fractions of the card (0 to 1).</summary>
    public List<List<double>> MagnetSpots { get; set; } = [];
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
    private readonly List<(Viewbox Box, AppBarToggleButton Button)> classroomViews = [];
    /// <summary>The start window's "group scoreboard" asks the classroom screens to open on it.</summary>
    internal const string ClassroomStartViewKey = @"Software\DBoard\Classroom";
    private ClassTimer? classTimer;
    private DispatcherQueueTimer? clockTick;
    private AppBarToggleButton? dashboardButton, waitingButton;
    private readonly Dictionary<string, Action> classroomRefresh = [];

    private void BuildClassroom()
    {
        classroom = LoadClassroom();
        // The scoreboard card window (in the tray) changes the same file: take its points when coming back here.
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) return;
            var fresh = LoadClassroom();
            if (fresh.Scores.SequenceEqual(classroom.Scores) && fresh.ScoreMagnets == classroom.ScoreMagnets && fresh.Scores.Count == classroom.Scores.Count) return;
            classroom.Scores = fresh.Scores;
            classroom.ScoreMagnets = fresh.ScoreMagnets;
            classroom.MagnetSpots = fresh.MagnetSpots;
            if (fresh.Groups.Count > 0 || classroom.Groups.Count > 0) classroom.Groups = fresh.Groups;
            foreach (var refresh in classroomRefresh.Values) refresh();
        };
        ApplyClassroomTheme();
        Root.ActualThemeChanged += (_, _) => ApplyClassroomTheme();
        Root.Loaded += (_, _) => ApplyClassroomTheme();
        dashboardButton = ViewToggle("LessonDashboard", "\uE80F", "ClassroomDashboard", 0);
        waitingButton = ViewToggle("WaitingScreen", "\uE916", "ClassroomWaiting", 1);
        var groupingButton = ViewToggle("Grouping", "\uE902", "ClassroomGrouping", 2);
        var scoreboardButton = ViewToggle("GroupScoreboard", "\uE734", "ClassroomScoreboard", 3);
        Toolbar.PrimaryCommands.Add(new AppBarSeparator());
        AddClassToolsButton("ClassroomTool");
        AddButton("FullScreen", "", () => SetBoardFullScreen(!boardFullScreen));

        classTimer = new ClassTimer(DispatcherQueue, floating: false);
        classTimer.Element.Width = 380;
        dashboardView = BuildDashboard();
        waitingView = BuildWaiting();
        var host = new Grid();
        dashboardBox = Scaled(dashboardView);
        waitingBox = Scaled(waitingView);
        var groupingBox = Scaled(BuildGrouping());
        var scoreboardBox = Scaled(BuildScoreboard());
        classroomViews.AddRange([(dashboardBox, dashboardButton), (waitingBox, waitingButton), (groupingBox, groupingButton), (scoreboardBox, scoreboardButton)]);
        foreach (var (box, _) in classroomViews) host.Children.Add(box);
        Body.Children.Add(host);

        clockTick = DispatcherQueue.CreateTimer();
        clockTick.Interval = TimeSpan.FromSeconds(1);
        clockTick.Tick += (_, _) => RefreshWaiting();
        foreach (var refresh in classroomRefresh.Values) refresh();
        ShowClassroomView(classroom.View);
        Closed += (_, _) => { clockTick.Stop(); classTimer.Stop(); };
    }

    /// <summary>A fixed 1600×900 (16:9) design scaled to the window, so it reads the same on any display.</summary>
    private static Viewbox Scaled(Grid view) => new() { Child = view, Stretch = Stretch.Uniform };

    private AppBarToggleButton ViewToggle(string key, string glyph, string id, int view)
    {
        var button = new AppBarToggleButton { Label = Texts.Get(key), Icon = new FontIcon { Glyph = glyph } };
        button.Checked += (_, _) => ShowClassroomView(view);
        // The shown view's button stays pressed: a view is left by choosing another.
        button.Unchecked += (_, _) => { if (classroom.View == view) button.IsChecked = true; };
        AutomationProperties.SetAutomationId(button, id);
        Toolbar.PrimaryCommands.Add(button);
        return button;
    }

    private void ShowClassroomView(int view)
    {
        if (classroomViews.Count == 0) return;
        view = Math.Clamp(view, 0, classroomViews.Count - 1);
        classroom.View = view;
        classroom.Waiting = view == 1;
        SaveClassroom();
        // A Viewbox child's Parent is not the Viewbox in WinUI, so the boxes are kept themselves.
        for (int i = 0; i < classroomViews.Count; i++)
        {
            classroomViews[i].Box.Visibility = i == view ? Visibility.Visible : Visibility.Collapsed;
            classroomViews[i].Button.IsChecked = i == view;
        }
        if (view == 1) { RefreshWaiting(); clockTick?.Start(); }
        else clockTick?.Stop();
    }

    /// <summary>Opened from the start window's "group scoreboard": show it (once per request).</summary>
    private void ApplyClassroomStartView()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ClassroomStartViewKey, writable: true);
            if (key?.GetValue("StartView") is not int view) return;
            key.DeleteValue("StartView", false);
            ShowClassroomView(view);
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }

    // ---- storage ------------------------------------------------------------------------------

    internal static ClassroomData LoadClassroom()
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
                    data.MagnetSpots = data.MagnetSpots is { Count: <= MaxGroups } spots && spots.All(g => g is not null) ? spots : [];
                    data.Current = Math.Clamp(data.Current, 0, Math.Max(0, data.Steps.Count - 1));
                    if (data.View is < 0 or > 3) data.View = data.Waiting ? 1 : 0;
                    data.Students = data.Students?.Where(n => !string.IsNullOrWhiteSpace(n)).Take(MaxStudents).ToList() ?? [];
                    data.Groups = data.Groups is { Count: <= MaxGroups } groups && groups.All(g => g is not null) ? groups : [];
                    // Groups and scores go together: the same number of each.
                    if (data.Groups.Count > 0) ResizeList(data.Groups, data.Scores.Count, () => []);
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
            View = 0,
            Steps = [.. Texts.Get("DefaultSteps").Split('|')],
            Notice = "",
        };
    }

    private void SaveClassroom() => SaveClassroom(classroom);

    /// <summary>Also used by the scoreboard card window in the tray.</summary>
    internal static void SaveClassroom(ClassroomData classroom)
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
        // Refresh first: the scoreboard's magnets pick their spots for new points while it is drawn.
        foreach (var refresh in classroomRefresh.Values) refresh();
        SaveClassroom();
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

    private static List<string> Lines(string text, int limit = 30) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(limit).ToList();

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

    private Border BuildScores() =>
        Card(Texts.Get("GroupScores"), ScoreGrid("scores", "Group", large: false), null, null, ScoreActions("Group"));

    /// <summary>Fewer / more groups and reset, for the score card and the scoreboard.</summary>
    private StackPanel ScoreActions(string id)
    {
        bool big = id == "Scoreboard";
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = big ? 8 : 4 };
        Button Action(string glyph, string name, string automationId, Action click, string? label = null)
        {
            var button = SmallButton(glyph, name, automationId, click);
            if (big) Enlarge(button, glyph, label);
            return button;
        }
        actions.Children.Add(Action("\uE738", Texts.Get("FewerGroups"), id + "Fewer", () => ResizeGroups(-1), Texts.Get("GroupsShort")));
        actions.Children.Add(Action("\uE710", Texts.Get("MoreGroups"), id + "More", () => ResizeGroups(1), Texts.Get("GroupsShort")));
        actions.Children.Add(Action("\uE777", Texts.Get("ResetScores"), id == "Group" ? "ScoresReset" : id + "Reset",
            () => { for (int i = 0; i < classroom.Scores.Count; i++) classroom.Scores[i] = 0; classroom.MagnetSpots.Clear(); ClassroomChanged(); }, Texts.Get("ResetScores")));
        return actions;
    }

    /// <summary>A scoreboard button big enough to see and touch from the front of the room: icon plus a word.</summary>
    private static void Enlarge(Button button, string glyph, string? label)
    {
        button.Padding = new Thickness(16, 10, 16, 10);
        button.MinHeight = 52;
        button.CornerRadius = new CornerRadius(12);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 22 });
        if (!string.IsNullOrEmpty(label)) content.Children.Add(new TextBlock { Text = label, FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
        button.Content = content;
    }

    /// <summary>
    /// One button per group: tap it for a point, the small − takes one away. Past 6 groups they wrap
    /// onto a second row. <paramref name="large"/> (the scoreboard) also lists each group's members.
    /// </summary>
    private Grid ScoreGrid(string key, string id, bool large)
    {
        var row = new Grid { ColumnSpacing = large ? 16 : 12, RowSpacing = large ? 16 : 10 };
        classroomRefresh[key] = () =>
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
                var name = Label(Texts.Format("GroupName", i + 1), large ? (lines > 1 ? 30 : 40) : lines > 1 ? 22 : 26, true);
                name.HorizontalAlignment = HorizontalAlignment.Center;
                double scoreSize = large ? (lines > 1 ? 110 : 170) : lines > 1 ? 56 : 96;
                var score = Label(classroom.Scores[i].ToString(CultureInfo.CurrentCulture), scoreSize, true, classAccent);
                score.LineHeight = scoreSize * 1.05;
                score.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                score.HorizontalAlignment = HorizontalAlignment.Center;
                bool magnets = large && classroom.ScoreMagnets;
                var face = new StackPanel { Spacing = 0, VerticalAlignment = magnets ? VerticalAlignment.Top : VerticalAlignment.Center };
                face.Children.Add(name);
                if (magnets) face.Children.Add(MagnetCount(group, lines > 1 ? 34 : 48));
                else face.Children.Add(score);
                if (large && group < classroom.Groups.Count && classroom.Groups[group].Count > 0)
                {
                    var members = Label(string.Join(" · ", classroom.Groups[group]), lines > 1 ? 18 : 22, brush: classTextSecondary);
                    members.TextAlignment = TextAlignment.Center;
                    members.MaxLines = 3;
                    members.TextTrimming = TextTrimming.CharacterEllipsis;
                    face.Children.Add(members);
                }
                var add = new Button { Content = face, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = magnets ? VerticalAlignment.Top : VerticalAlignment.Center, Padding = new Thickness(8),
                    CornerRadius = new CornerRadius(large ? 18 : 12), Background = new SolidColorBrush(ClassAccentSoft) };
                AutomationProperties.SetName(add, Texts.Format("GroupAddPoint", i + 1, classroom.Scores[i]));
                AutomationProperties.SetAutomationId(add, $"{id}Add{i + 1}");
                add.Click += (_, _) => { classroom.Scores[group] = Math.Min(999, classroom.Scores[group] + 1); ClassroomChanged(); };
                var subtract = SmallButton("\uE738", Texts.Format("GroupSubtractPoint", i + 1), $"{id}Subtract{i + 1}",
                    () => { classroom.Scores[group] = Math.Max(0, classroom.Scores[group] - 1); ClassroomChanged(); });
                // The minus button sits in the group's top-right corner so the row stays short.
                subtract.HorizontalAlignment = HorizontalAlignment.Right;
                subtract.VerticalAlignment = VerticalAlignment.Top;
                subtract.Margin = new Thickness(0, 6, 6, 0);
                if (large) Enlarge(subtract, "\uE738", null);
                var cell = new Grid();
                cell.Children.Add(add);
                // Magnets sit on top of the card: drag one to move it; a tap on the card elsewhere adds a point.
                if (magnets) cell.Children.Add(MagnetBoard(group, lines > 1 ? 34 : 48));
                cell.Children.Add(subtract);
                Grid.SetColumn(cell, i % perLine);
                Grid.SetRow(cell, i / perLine);
                row.Children.Add(cell);
            }
        };
        return row;
    }

    private static readonly Windows.UI.Color[] MagnetColors =
    [
        Windows.UI.Color.FromArgb(255, 231, 76, 60), Windows.UI.Color.FromArgb(255, 52, 152, 219), Windows.UI.Color.FromArgb(255, 46, 174, 96),
        Windows.UI.Color.FromArgb(255, 243, 156, 18), Windows.UI.Color.FromArgb(255, 155, 89, 182), Windows.UI.Color.FromArgb(255, 26, 188, 156),
        Windows.UI.Color.FromArgb(255, 236, 112, 160), Windows.UI.Color.FromArgb(255, 127, 140, 141), Windows.UI.Color.FromArgb(255, 211, 84, 0),
        Windows.UI.Color.FromArgb(255, 41, 128, 185), Windows.UI.Color.FromArgb(255, 192, 57, 43), Windows.UI.Color.FromArgb(255, 22, 160, 133),
    ];

    private TextBlock MagnetCount(int group, double size)
    {
        var count = Label(classroom.Scores[group].ToString(CultureInfo.CurrentCulture), size * .7, true, classAccent);
        count.HorizontalAlignment = HorizontalAlignment.Center;
        AutomationProperties.SetAutomationId(count, $"ScoreboardMagnetCount{group + 1}");
        return count;
    }

    /// <summary>The group's spots, one per point: new points land somewhere free on the card, lost points take the last ones off.</summary>
    private List<double> Spots(int group)
    {
        while (classroom.MagnetSpots.Count < classroom.Scores.Count) classroom.MagnetSpots.Add([]);
        var spots = classroom.MagnetSpots[group];
        if (spots.Count % 2 != 0) spots.RemoveAt(spots.Count - 1);
        int points = Math.Min(classroom.Scores[group], MaxMagnets);
        while (spots.Count / 2 > points) spots.RemoveRange(spots.Count - 2, 2);
        while (spots.Count / 2 < points)
        {
            // A few tries for a place that does not cover another magnet much.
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

    private const int MaxMagnets = 60;

    /// <summary>Lines the group's magnets up in neat rows under the count.</summary>
    private void TidyMagnets()
    {
        for (int group = 0; group < classroom.Scores.Count; group++)
        {
            var spots = Spots(group);
            int n = spots.Count / 2, perRow = Math.Max(1, Math.Min(6, n));
            int rows = (n + perRow - 1) / perRow;
            for (int i = 0; i < n; i++)
            {
                int r = i / perRow, c = i % perRow, inRow = Math.Min(perRow, n - r * perRow);
                spots[i * 2] = Math.Round(.5 + (c - (inRow - 1) / 2.0) * .14, 3);
                spots[i * 2 + 1] = Math.Round(Math.Min(.92, .5 + r * .15 - (rows > 3 ? .05 : 0)), 3);
            }
        }
        ClassroomChanged();
    }

    /// <summary>The group's points as round magnets lying where they were put; drag one anywhere on the card.</summary>
    private Canvas MagnetBoard(int group, double size)
    {
        var spots = Spots(group);
        var board = new Canvas();
        var color = MagnetColors[group % MagnetColors.Length];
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
                SaveClassroom();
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

    private static Grid Magnet(Windows.UI.Color color, double size)
    {
        var shine = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(.2, 0), EndPoint = new Windows.Foundation.Point(.8, 1) };
        shine.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, (byte)Math.Min(255, color.R + 70), (byte)Math.Min(255, color.G + 70), (byte)Math.Min(255, color.B + 70)), Offset = 0 });
        shine.GradientStops.Add(new GradientStop { Color = color, Offset = .6 });
        return new Grid
        {
            Width = size, Height = size,
            Background = new SolidColorBrush(Colors.Transparent),
            Children =
            {
                new Ellipse { Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(60, 0, 0, 0)), RenderTransform = new TranslateTransform { X = size * .04, Y = size * .07 } },
                new Ellipse { Fill = shine, Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(90, 0, 0, 0)), StrokeThickness = 1.5 },
                new Ellipse { Width = size * .32, Height = size * .2, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(size * .2, size * .12, 0, 0), Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(110, 255, 255, 255)) },
            },
        };
    }

    /// <summary>More or fewer groups. With a grouping, a removed group's members become "no group".</summary>
    private void ResizeGroups(int delta)
    {
        int count = Math.Clamp(classroom.Scores.Count + delta, 1, MaxGroups);
        ResizeList(classroom.Scores, count, () => 0);
        if (classroom.Groups.Count > 0) ResizeList(classroom.Groups, count, () => []);
        ClassroomChanged();
    }

    private static void ResizeList<T>(List<T> list, int count, Func<T> make)
    {
        while (list.Count < count) list.Add(make());
        while (list.Count > count) list.RemoveAt(list.Count - 1);
    }

    // ---- grouping ---------------------------------------------------------------------------------

    private const int MaxStudents = 60;
    /// <summary>The student picked to move: tap a name, then tap the group it goes to.</summary>
    private string? movingStudent;

    private Grid BuildGrouping()
    {
        var view = Layout(2, new GridLength(1, GridUnitType.Star));
        view.ColumnDefinitions[0].Width = new GridLength(400);
        view.Width = 1600;
        view.Height = 900;
        view.Padding = new Thickness(8);

        // Left: the class list and how to split it.
        var left = new StackPanel { Spacing = 16 };
        var count = Label("", 22);
        var groupCount = Label("", 40, true, classAccent);
        groupCount.HorizontalAlignment = HorizontalAlignment.Center;
        AutomationProperties.SetAutomationId(groupCount, "GroupingCount");
        var counter = new Grid();
        counter.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        counter.ColumnDefinitions.Add(new ColumnDefinition());
        counter.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var fewer = SmallButton("\uE738", Texts.Get("FewerGroups"), "GroupingFewer", () => ResizeGroups(-1));
        var more = SmallButton("\uE710", Texts.Get("MoreGroups"), "GroupingMore", () => ResizeGroups(1));
        foreach (var b in new[] { fewer, more }) { b.Padding = new Thickness(18, 12, 18, 12); b.VerticalAlignment = VerticalAlignment.Center; }
        counter.Children.Add(fewer);
        Grid.SetColumn(groupCount, 1);
        counter.Children.Add(groupCount);
        Grid.SetColumn(more, 2);
        counter.Children.Add(more);
        var shuffle = new Button { Content = Texts.Get("RandomGroups"), HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12),
            FontSize = 22, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        AutomationProperties.SetAutomationId(shuffle, "GroupingShuffle");
        shuffle.Click += (_, _) => ShuffleGroups();
        var clear = new Button { Content = Texts.Get("ClearGroups"), HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10), FontSize = 18 };
        AutomationProperties.SetAutomationId(clear, "GroupingClear");
        clear.Click += (_, _) => { classroom.Groups.Clear(); movingStudent = null; ClassroomChanged(); };
        var hint = Label(Texts.Get("GroupingHint"), 17, brush: classTextSecondary);
        var setup = new StackPanel { Spacing = 14 };
        setup.Children.Add(count);
        setup.Children.Add(Label(Texts.Get("GroupCount"), 18, brush: classTextSecondary));
        setup.Children.Add(counter);
        setup.Children.Add(shuffle);
        setup.Children.Add(clear);
        setup.Children.Add(hint);
        left.Children.Add(Card(Texts.Get("ClassList"), setup, () =>
        {
            var panel = new StackPanel { Spacing = 10 };
            var names = Field(Texts.Get("ClassListHint"), string.Join("\n", classroom.Students), v => SetStudents(Lines(v, MaxStudents)), multiline: true);
            names.MinHeight = 300;
            AutomationProperties.SetAutomationId(names, "GroupingNames");
            panel.Children.Add(names);
            // Or simply numbers: 1번 … N번.
            var numbers = new NumberBox { Header = Texts.Get("NumberedStudents"), Minimum = 1, Maximum = MaxStudents, Value = Math.Max(1, classroom.Students.Count),
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
            var fill = new Button { Content = Texts.Get("FillNumbers") };
            fill.Click += (_, _) =>
            {
                if (!double.IsFinite(numbers.Value)) return;
                var list = Enumerable.Range(1, (int)numbers.Value).Select(n => Texts.Format("StudentNumber", n)).ToList();
                names.Text = string.Join("\n", list);
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(numbers);
            fill.VerticalAlignment = VerticalAlignment.Bottom;
            row.Children.Add(fill);
            panel.Children.Add(row);
            return panel;
        }, "GroupingEditNames"));
        Place(view, left, 0, 0);

        // Right: the groups (and anyone in no group). Tap a name, then a group, to move it.
        var groupsGrid = new Grid { ColumnSpacing = 14, RowSpacing = 14 };
        var unassigned = new StackPanel { Spacing = 8 };
        var right = new Grid { RowSpacing = 14 };
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition());
        right.Children.Add(unassigned);
        Grid.SetRow(groupsGrid, 1);
        right.Children.Add(groupsGrid);
        Place(view, right, 0, 1);

        classroomRefresh["grouping"] = () =>
        {
            count.Text = Texts.Format("StudentCount", classroom.Students.Count);
            groupCount.Text = classroom.Scores.Count.ToString(CultureInfo.CurrentCulture);
            AutomationProperties.SetName(groupCount, groupCount.Text);
            shuffle.IsEnabled = classroom.Students.Count > 0;
            var grouped = classroom.Groups.SelectMany(g => g).ToHashSet();
            var loose = classroom.Students.Where(n => !grouped.Contains(n)).ToList();

            unassigned.Children.Clear();
            if (loose.Count > 0 || movingStudent is not null)
            {
                var title = Label(classroom.Groups.Count > 0 ? Texts.Format("NoGroupCount", loose.Count) : Texts.Get("NotGroupedYet"), 20, true, classTextSecondary);
                unassigned.Children.Add(title);
                unassigned.Children.Add(NameWrap(loose, -1));
            }

            groupsGrid.Children.Clear();
            groupsGrid.ColumnDefinitions.Clear();
            groupsGrid.RowDefinitions.Clear();
            int groups = classroom.Scores.Count, lines = groups > 8 ? 3 : groups > 4 ? 2 : 1, perLine = (groups + lines - 1) / lines;
            for (int c = 0; c < perLine; c++) groupsGrid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < lines; r++) groupsGrid.RowDefinitions.Add(new RowDefinition());
            for (int i = 0; i < groups; i++)
            {
                int group = i;
                var members = group < classroom.Groups.Count ? classroom.Groups[group] : new List<string>();
                var header = new Button
                {
                    Content = Texts.Format("GroupWithCount", group + 1, members.Count), FontSize = 20, FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = new SolidColorBrush(movingStudent is null ? Colors.Transparent : ClassAccentSoft), BorderThickness = new Thickness(0),
                };
                AutomationProperties.SetAutomationId(header, $"GroupingGroup{group + 1}");
                header.Click += (_, _) => MoveStudent(group);
                var body = new StackPanel { Spacing = 8 };
                body.Children.Add(header);
                body.Children.Add(NameWrap(members, group));
                var card = new Border
                {
                    Child = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Padding = new Thickness(12),
                    CornerRadius = new CornerRadius(14), Background = classCard, BorderBrush = classStroke, BorderThickness = new Thickness(1),
                };
                Grid.SetColumn(card, group % perLine);
                Grid.SetRow(card, group / perLine);
                groupsGrid.Children.Add(card);
            }
        };
        return view;
    }

    /// <summary>Name chips; the picked one is highlighted.</summary>
    private VariableSizedWrapGrid NameWrap(List<string> names, int group)
    {
        var wrap = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 118, ItemHeight = 46 };
        foreach (var name in names)
        {
            bool picked = name == movingStudent;
            var chip = new Button
            {
                Content = name, FontSize = 18, Width = 112, Height = 40, Padding = new Thickness(4, 2, 4, 2),
                Background = new SolidColorBrush(picked ? ClassAccent : ClassAccentSoft),
                Foreground = picked ? new SolidColorBrush(Colors.White) : classText, CornerRadius = new CornerRadius(20),
            };
            AutomationProperties.SetName(chip, name);
            chip.Click += (_, _) =>
            {
                // Tap again to drop the pick; with a name picked, a name in a group moves it there.
                if (movingStudent == name) movingStudent = null;
                else if (movingStudent is not null && group >= 0) { MoveStudent(group); return; }
                else movingStudent = name;
                foreach (var refresh in classroomRefresh.Values) refresh();
            };
            wrap.Children.Add(chip);
        }
        return wrap;
    }

    private void MoveStudent(int group)
    {
        if (movingStudent is not { } name) return;
        if (classroom.Groups.Count == 0) ResizeList(classroom.Groups, classroom.Scores.Count, () => []);
        foreach (var members in classroom.Groups) members.Remove(name);
        if (group >= 0 && group < classroom.Groups.Count) classroom.Groups[group].Add(name);
        movingStudent = null;
        ClassroomChanged();
    }

    /// <summary>Shuffles the class and deals it into the groups in turn, so sizes differ by one at most.</summary>
    private void ShuffleGroups()
    {
        int count = classroom.Scores.Count;
        var groups = Enumerable.Range(0, count).Select(_ => new List<string>()).ToList();
        var shuffled = classroom.Students.ToArray();
        Random.Shared.Shuffle(shuffled);
        for (int i = 0; i < shuffled.Length; i++) groups[i % count].Add(shuffled[i]);
        classroom.Groups = groups;
        movingStudent = null;
        ClassroomChanged();
    }

    /// <summary>A new class list: groups keep the names still on it; names must be unique.</summary>
    private void SetStudents(List<string> names)
    {
        var unique = new List<string>();
        foreach (var name in names)
        {
            string value = name;
            for (int n = 2; unique.Contains(value); n++) value = $"{name} ({n})";
            unique.Add(value);
        }
        classroom.Students = unique;
        foreach (var members in classroom.Groups) members.RemoveAll(m => !unique.Contains(m));
    }

    // ---- group scoreboard (its own full screen) -------------------------------------------------

    private Grid BuildScoreboard()
    {
        var view = Layout(1, GridLength.Auto, new GridLength(1, GridUnitType.Star));
        view.Width = 1600;
        view.Height = 900;
        view.Padding = new Thickness(8);
        var header = new Grid { Margin = new Thickness(8, 0, 8, 0) };
        header.Children.Add(Label(Texts.Get("GroupScoreboard"), 34, true, classAccent));
        var actions = ScoreActions("Scoreboard");
        // Numbers or magnets: each point a magnet stuck on the group's card.
        var asNumbers = new Button { Margin = new Thickness(0, 0, 0, 0) };
        var asMagnets = new Button { Margin = new Thickness(0, 0, 8, 0) };
        Enlarge(asNumbers, "\uE8EF", Texts.Get("ScoreAsNumbers"));
        Enlarge(asMagnets, "\uEA3A", Texts.Get("ScoreAsMagnets"));
        AutomationProperties.SetAutomationId(asNumbers, "ScoreboardLookNumbers");
        AutomationProperties.SetName(asNumbers, Texts.Get("ScoreAsNumbers"));
        AutomationProperties.SetAutomationId(asMagnets, "ScoreboardLookMagnets");
        AutomationProperties.SetName(asMagnets, Texts.Get("ScoreAsMagnets"));
        var tidy = SmallButton("\uE8FD", Texts.Get("ScoreMagnetsTidy"), "ScoreboardMagnetsTidy", TidyMagnets);
        Enlarge(tidy, "\uE8FD", Texts.Get("ScoreMagnetsTidy"));
        tidy.Margin = new Thickness(0, 0, 8, 0);
        void ShowLook()
        {
            asNumbers.Style = classroom.ScoreMagnets ? null : (Style)Application.Current.Resources["AccentButtonStyle"];
            asMagnets.Style = classroom.ScoreMagnets ? (Style)Application.Current.Resources["AccentButtonStyle"] : null;
            tidy.Visibility = classroom.ScoreMagnets ? Visibility.Visible : Visibility.Collapsed;
        }
        asNumbers.Click += (_, _) => { classroom.ScoreMagnets = false; ShowLook(); ClassroomChanged(); };
        asMagnets.Click += (_, _) => { classroom.ScoreMagnets = true; ShowLook(); ClassroomChanged(); };
        ShowLook();
        actions.Children.Insert(0, tidy);
        actions.Children.Insert(0, asMagnets);
        actions.Children.Insert(0, asNumbers);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        actions.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(actions);
        Place(view, header, 0, 0);
        Place(view, ScoreGrid("scoreboard", "Scoreboard", large: true), 1, 0);
        return view;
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
