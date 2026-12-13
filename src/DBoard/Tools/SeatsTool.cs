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
/// Seats and groups: shuffles the class list (the classroom screen's, or numbers 1 to N) into a seating chart
/// facing the board, or deals it into n groups. Pairs that should not sit together (or be in one group) are
/// kept apart. The groups can go to the group scoreboard.
/// </summary>
internal sealed class SeatsTool : ClassTool
{
    private static readonly Color[] GroupColors =
    [
        Color.FromArgb(255, 231, 76, 60), Color.FromArgb(255, 52, 152, 219), Color.FromArgb(255, 46, 174, 96),
        Color.FromArgb(255, 243, 156, 18), Color.FromArgb(255, 155, 89, 182), Color.FromArgb(255, 26, 188, 156),
        Color.FromArgb(255, 236, 112, 160), Color.FromArgb(255, 127, 140, 141), Color.FromArgb(255, 211, 84, 0),
        Color.FromArgb(255, 41, 128, 185), Color.FromArgb(255, 192, 57, 43), Color.FromArgb(255, 22, 160, 133),
    ];

    private Grid? board;
    private Button? seatsMode, groupsMode, toScoreboard;
    private TextBlock? note;
    private DispatcherQueueTimer? shuffleTimer;
    private int shuffleTicks;
    private bool groups;
    private List<string> order = [];
    private readonly Random random = new();

    public override string TitleKey => "Seats";
    public override Windows.Foundation.Size DesignSize => new(920, 640);
    public override bool Scaled => false;

    private static int Columns => Math.Clamp(ToolSettings.Int("SeatsColumns", 6), 2, 10);
    private static int GroupCount => Math.Clamp(ToolSettings.Int("SeatsGroups", 6), 2, 12);
    private static bool Pairs => ToolSettings.Int("SeatsPairs", 1) != 0;

    /// <summary>The class list: the classroom screen's names, or 1 to N.</summary>
    private static List<string> Names()
    {
        var students = MainWindow.LoadClassroom().Students.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct().ToList();
        if (students.Count > 0) return students;
        int count = Math.Clamp(ToolSettings.Int("SeatsCount", 24), 2, 60);
        return Enumerable.Range(1, count).Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
    }

    /// <summary>"철수, 영희" per line: these two are kept apart.</summary>
    private static List<(string, string)> Apart() =>
        ToolSettings.Lines("SeatsApart", [])
            .Select(line => line.Split([',', '，', '/', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(parts => parts.Length >= 2)
            .Select(parts => (parts[0], parts[1]))
            .ToList();

    public override FrameworkElement Build(ToolWindow window)
    {
        groups = ToolSettings.Int("SeatsMode", 0) == 1;
        var white = new SolidColorBrush(Colors.White);
        var root = new Grid { Padding = new Thickness(16, 4, 16, 16), RowSpacing = 12 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        seatsMode = ToolWindow.CardButton(Texts.Get("SeatsShuffleSeats"), "SeatsModeSeats", () => SetMode(false), 16);
        groupsMode = ToolWindow.CardButton(Texts.Get("SeatsMakeGroups"), "SeatsModeGroups", () => SetMode(true), 16);
        Grid.SetColumn(groupsMode, 1);
        note = new TextBlock { Foreground = white, Opacity = .75, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0, 0, 0) };
        AutomationProperties.SetAutomationId(note, "SeatsNote");
        Grid.SetColumn(note, 2);
        var settings = ToolWindow.CardButton(Texts.Get("SeatsSettings"), "SeatsSettings", () => { }, 16);
        settings.Flyout = SettingsFlyout();
        Grid.SetColumn(settings, 3);
        top.Children.Add(seatsMode);
        top.Children.Add(groupsMode);
        top.Children.Add(note);
        top.Children.Add(settings);
        root.Children.Add(top);

        board = new Grid();
        Grid.SetRow(board, 1);
        root.Children.Add(board);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        var shuffle = ToolWindow.CardButton(Texts.Get("SeatsShuffle"), "SeatsShuffle", Shuffle, 20, accent: true);
        shuffle.MinWidth = 180;
        actions.Children.Add(shuffle);
        toScoreboard = ToolWindow.CardButton(Texts.Get("SeatsToScoreboard"), "SeatsToScoreboard", ToScoreboard, 16);
        actions.Children.Add(toScoreboard);
        Grid.SetRow(actions, 2);
        root.Children.Add(actions);

        // The last arrangement comes back as it was, as long as the class list is the same.
        var names = Names();
        var last = ToolSettings.Lines("SeatsLast", []).ToList();
        order = last.Count == names.Count && !last.Except(names).Any() ? last : names;
        shuffleTimer = window.Queue.CreateTimer();
        shuffleTimer.Interval = TimeSpan.FromMilliseconds(70);
        shuffleTimer.Tick += (_, _) => ShuffleTick();
        SetMode(groups);
        return root;
    }

    private void SetMode(bool toGroups)
    {
        groups = toGroups;
        ToolSettings.Set("SeatsMode", groups ? 1 : 0);
        var accent = (Style)Application.Current.Resources["AccentButtonStyle"];
        if (seatsMode is not null) seatsMode.Style = groups ? null : accent;
        if (groupsMode is not null) groupsMode.Style = groups ? accent : null;
        if (toScoreboard is not null) toScoreboard.Visibility = groups ? Visibility.Visible : Visibility.Collapsed;
        if (note is not null) note.Text = "";
        Show();
    }

    private void Shuffle()
    {
        var names = Names();
        if (order.Count != names.Count || order.Except(names).Any()) order = names;
        shuffleTicks = 10;
        shuffleTimer?.Start();
    }

    private void ShuffleTick()
    {
        if (--shuffleTicks > 0)
        {
            // A quick shuffle to watch, then the real one.
            order = order.OrderBy(_ => random.Next()).ToList();
            Show();
            return;
        }
        shuffleTimer?.Stop();
        var apart = Apart().Where(p => order.Contains(p.Item1) && order.Contains(p.Item2)).ToList();
        List<string> best = order;
        int bestBroken = int.MaxValue;
        for (int attempt = 0; attempt < 3000 && bestBroken > 0; attempt++)
        {
            var tryOrder = order.OrderBy(_ => random.Next()).ToList();
            int broken = apart.Count(p => Together(tryOrder, p.Item1, p.Item2));
            if (broken < bestBroken) { best = tryOrder; bestBroken = broken; }
        }
        order = best;
        ToolSettings.Set("SeatsLast", order.ToArray());
        if (note is not null) note.Text = bestBroken > 0 ? Texts.Get("SeatsApartFailed") : apart.Count > 0 ? Texts.Format("SeatsApartKept", apart.Count) : "";
        Show();
    }

    /// <summary>Whether two students end up side by side, in front of or behind each other, or in one group.</summary>
    private bool Together(List<string> arrangement, string a, string b)
    {
        int i = arrangement.IndexOf(a), j = arrangement.IndexOf(b);
        if (i < 0 || j < 0) return false;
        if (groups) return i % GroupCount == j % GroupCount;
        int columns = Columns;
        int ri = i / columns, ci = i % columns, rj = j / columns, cj = j % columns;
        return (ri == rj && Math.Abs(ci - cj) == 1) || (ci == cj && Math.Abs(ri - rj) == 1);
    }

    private void Show()
    {
        if (board is null) return;
        board.Children.Clear();
        board.RowDefinitions.Clear();
        board.ColumnDefinitions.Clear();
        if (groups) ShowGroups();
        else ShowSeats();
    }

    private static TextBlock Name(string text, double size) => new()
    {
        Text = text,
        Foreground = new SolidColorBrush(Color.FromArgb(255, 30, 30, 30)),
        FontSize = size,
        FontWeight = FontWeights.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private void ShowSeats()
    {
        int columns = Columns, rows = (order.Count + columns - 1) / columns;
        bool pairs = Pairs;
        board!.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        board.RowDefinitions.Add(new RowDefinition());
        // The board (and the teacher's desk) at the front.
        var front = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 24, 40, 33)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8),
            Margin = new Thickness(80, 0, 80, 10),
            Child = new TextBlock { Text = Texts.Get("SeatsFront"), Foreground = new SolidColorBrush(Colors.White), Opacity = .8, HorizontalAlignment = HorizontalAlignment.Center, FontSize = 16 },
        };
        board.Children.Add(front);
        var seats = new Grid { RowSpacing = 8 };
        Grid.SetRow(seats, 1);
        board.Children.Add(seats);
        for (int c = 0; c < columns; c++)
        {
            seats.ColumnDefinitions.Add(new ColumnDefinition());
            // Desks in pairs: an aisle after every second column.
            if (pairs && c % 2 == 1 && c < columns - 1) seats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        }
        for (int r = 0; r < rows; r++) seats.RowDefinitions.Add(new RowDefinition());
        double size = order.Count > 30 ? 18 : 22;
        for (int i = 0; i < order.Count; i++)
        {
            int c = i % columns, column = pairs ? c + Math.Min(c / 2, (columns - 1) / 2) : c;
            var name = Name(order[i], size);
            AutomationProperties.SetAutomationId(name, "Seat" + i);
            var seat = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 246, 240, 222)),
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(pairs ? (c % 2 == 0 ? 3 : 1) : 4, 0, pairs ? (c % 2 == 0 ? 1 : 3) : 4, 0),
                Padding = new Thickness(4),
                Child = name,
            };
            Grid.SetRow(seat, i / columns);
            Grid.SetColumn(seat, column);
            seats.Children.Add(seat);
        }
    }

    private void ShowGroups()
    {
        int count = Math.Min(GroupCount, Math.Max(1, order.Count));
        int perLine = count <= 4 ? count : count <= 6 ? 3 : 4;
        int lines = (count + perLine - 1) / perLine;
        board!.ColumnSpacing = 10;
        board.RowSpacing = 10;
        for (int c = 0; c < perLine; c++) board.ColumnDefinitions.Add(new ColumnDefinition());
        for (int r = 0; r < lines; r++) board.RowDefinitions.Add(new RowDefinition());
        var white = new SolidColorBrush(Colors.White);
        for (int g = 0; g < count; g++)
        {
            var members = order.Where((_, i) => i % count == g).ToList();
            var list = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            foreach (var member in members) list.Children.Add(new TextBlock { Text = member, Foreground = white, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var title = new TextBlock { Text = Texts.Format("SeatsGroupName", g + 1), Foreground = white, FontSize = 20, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
            AutomationProperties.SetAutomationId(title, "SeatsGroup" + g);
            AutomationProperties.SetItemStatus(title, string.Join(",", members));
            var card = new Border
            {
                Background = new SolidColorBrush(GroupColors[g % GroupColors.Length]) { Opacity = .85 },
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(8),
                Child = new Grid
                {
                    RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition() },
                    Children = { title, WithRow(new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = list }, 1) },
                },
            };
            Grid.SetRow(card, g / perLine);
            Grid.SetColumn(card, g % perLine);
            board.Children.Add(card);
        }
    }

    private static FrameworkElement WithRow(FrameworkElement element, int row)
    {
        Grid.SetRow(element, row);
        return element;
    }

    /// <summary>The groups become the group scoreboard's groups (scores kept where the group count stays).</summary>
    private void ToScoreboard()
    {
        int count = Math.Min(GroupCount, Math.Max(1, order.Count));
        var data = MainWindow.LoadClassroom();
        data.Groups = Enumerable.Range(0, count).Select(g => order.Where((_, i) => i % count == g).ToList()).ToList();
        while (data.Scores.Count < count) data.Scores.Add(0);
        while (data.Scores.Count > count) data.Scores.RemoveAt(data.Scores.Count - 1);
        while (data.MagnetSpots.Count > count) data.MagnetSpots.RemoveAt(data.MagnetSpots.Count - 1);
        MainWindow.SaveClassroom(data);
        if (note is not null) note.Text = Texts.Get("SeatsSentToScoreboard");
    }

    private Flyout SettingsFlyout()
    {
        var flyout = new Flyout();
        var names = new TextBox
        {
            Header = Texts.Get("SeatsNames"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 140,
            PlaceholderText = Texts.Get("SeatsNamesHint"),
        };
        AutomationProperties.SetAutomationId(names, "SeatsNames");
        ScrollViewer.SetVerticalScrollBarVisibility(names, ScrollBarVisibility.Auto);
        var count = new NumberBox { Header = Texts.Get("SeatsCount"), Minimum = 2, Maximum = 60, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        AutomationProperties.SetAutomationId(count, "SeatsCount");
        var columns = new NumberBox { Header = Texts.Get("SeatsColumns"), Minimum = 2, Maximum = 10, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        AutomationProperties.SetAutomationId(columns, "SeatsColumns");
        var groupCount = new NumberBox { Header = Texts.Get("SeatsGroupCount"), Minimum = 2, Maximum = 12, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        AutomationProperties.SetAutomationId(groupCount, "SeatsGroupCount");
        var pairs = new CheckBox { Content = Texts.Get("SeatsPairs") };
        var apart = new TextBox { Header = Texts.Get("SeatsApart"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 90, PlaceholderText = Texts.Get("SeatsApartHint") };
        AutomationProperties.SetAutomationId(apart, "SeatsApart");
        var apply = new Button { Content = Texts.Get("SeatsApply"), Style = (Style)Application.Current.Resources["AccentButtonStyle"], HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(apply, "SeatsApply");
        flyout.Opening += (_, _) =>
        {
            names.Text = string.Join("\r", MainWindow.LoadClassroom().Students);
            count.Value = Math.Clamp(ToolSettings.Int("SeatsCount", 24), 2, 60);
            columns.Value = Columns;
            groupCount.Value = GroupCount;
            pairs.IsChecked = Pairs;
            apart.Text = string.Join("\r", ToolSettings.Lines("SeatsApart", []));
        };
        apply.Click += (_, _) =>
        {
            var data = MainWindow.LoadClassroom();
            data.Students = ToolSettings.Split(names.Text).ToList();
            MainWindow.SaveClassroom(data);
            if (!double.IsNaN(count.Value)) ToolSettings.Set("SeatsCount", (int)count.Value);
            if (!double.IsNaN(columns.Value)) ToolSettings.Set("SeatsColumns", (int)columns.Value);
            if (!double.IsNaN(groupCount.Value)) ToolSettings.Set("SeatsGroups", (int)groupCount.Value);
            ToolSettings.Set("SeatsPairs", pairs.IsChecked == true ? 1 : 0);
            ToolSettings.Set("SeatsApart", apart.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            var fresh = Names();
            if (order.Count != fresh.Count || order.Except(fresh).Any()) order = fresh;
            flyout.Hide();
            Show();
        };
        flyout.Content = new ScrollViewer
        {
            MaxHeight = 560,
            Content = new StackPanel { Spacing = 10, Width = 300, Children = { names, count, columns, groupCount, pairs, apart, apply } },
        };
        return flyout;
    }

    public override void Closed() => shuffleTimer?.Stop();
}
