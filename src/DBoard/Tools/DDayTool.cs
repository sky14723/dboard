using System.Globalization;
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

/// <summary>Days to go: "현장체험학습 D-12", "방학 D-30" … a card per day, counted from today (D-Day on the day, D+3 after).</summary>
internal sealed class DDayTool : ClassTool
{
    private const int MaxDays = 8;
    private Grid? grid;
    private DispatcherQueueTimer? timer;
    private DateTime shownDate;

    public override string TitleKey => "DDay";
    public override Windows.Foundation.Size DesignSize => new(720, 440);
    public override bool Scaled => false;

    private static List<(DateTime Date, string Name)> Load() =>
        ToolSettings.Lines("DDays", [])
            .Select(line => line.Split('|', 2))
            .Where(parts => parts.Length == 2 && DateTime.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            .Select(parts => (DateTime.ParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture), parts[1]))
            .Take(MaxDays).ToList();

    private static void Save(List<(DateTime Date, string Name)> days) =>
        ToolSettings.Set("DDays", days.OrderBy(d => d.Date).Select(d => d.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "|" + d.Name).ToArray());

    public override FrameworkElement Build(ToolWindow window)
    {
        var root = new Grid { Padding = new Thickness(16, 4, 16, 16), RowSpacing = 12 };
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        root.Children.Add(grid);
        var add = ToolWindow.CardButton("+ " + Texts.Get("DDayAdd"), "DDayAdd", () => { }, 16, accent: true);
        add.Flyout = AddFlyout();
        Grid.SetRow(add, 1);
        root.Children.Add(add);
        // Past midnight the counts move on by themselves.
        timer = window.Queue.CreateTimer();
        timer.Interval = TimeSpan.FromMinutes(1);
        timer.Tick += (_, _) => { if (DateTime.Today != shownDate) Show(); };
        timer.Start();
        Show();
        return root;
    }

    public static string Count(DateTime date)
    {
        int days = (date.Date - DateTime.Today).Days;
        return days > 0 ? $"D-{days}" : days == 0 ? "D-Day" : $"D+{-days}";
    }

    private void Show()
    {
        if (grid is null) return;
        shownDate = DateTime.Today;
        grid.Children.Clear();
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        var days = Load().OrderBy(d => d.Date).ToList();
        var white = new SolidColorBrush(Colors.White);
        if (days.Count == 0)
        {
            grid.Children.Add(new TextBlock { Text = Texts.Get("DDayEmpty"), Foreground = white, Opacity = .75, FontSize = 22, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            return;
        }
        int columns = days.Count <= 3 ? days.Count : days.Count == 4 ? 2 : days.Count <= 6 ? 3 : 4;
        int rows = (days.Count + columns - 1) / columns;
        for (int c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition());
        var culture = CultureInfo.CurrentCulture;
        for (int i = 0; i < days.Count; i++)
        {
            var (date, name) = days[i];
            int left = (date.Date - DateTime.Today).Days;
            var count = new TextBlock { Text = Count(date), Foreground = new SolidColorBrush(left == 0 ? Color.FromArgb(255, 255, 214, 64) : left < 0 ? Color.FromArgb(255, 180, 190, 185) : Colors.White), FontSize = 64, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
            AutomationProperties.SetAutomationId(count, "DDayCount" + i);
            var panel = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = name, Foreground = white, FontSize = 24, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                    count,
                    new TextBlock { Text = date.ToString(Texts.Get("DDayDateFormat"), culture), Foreground = white, Opacity = .7, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center },
                },
            };
            var remove = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, Padding = new Thickness(8), CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0) };
            AutomationProperties.SetName(remove, Texts.Format("DDayRemove", name));
            AutomationProperties.SetAutomationId(remove, "DDayRemove" + i);
            var removed = (date, name);
            remove.Click += (_, _) =>
            {
                var all = Load();
                all.Remove(removed);
                Save(all);
                Show();
            };
            var card = new Grid
            {
                Background = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(10),
                Children = { new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = panel }, remove },
            };
            Grid.SetColumn(card, i % columns);
            Grid.SetRow(card, i / columns);
            grid.Children.Add(card);
        }
    }

    private Flyout AddFlyout()
    {
        var name = new TextBox { Header = Texts.Get("DDayName"), PlaceholderText = Texts.Get("DDayNameHint"), MaxLength = 30 };
        AutomationProperties.SetAutomationId(name, "DDayName");
        var date = new CalendarDatePicker { Header = Texts.Get("DDayDate"), Date = DateTimeOffset.Now.Date.AddDays(7), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(date, "DDayDate");
        var flyout = new Flyout();
        var save = new Button { Content = Texts.Get("DDayAdd"), Style = (Style)Application.Current.Resources["AccentButtonStyle"], HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(save, "DDaySave");
        save.Click += (_, _) =>
        {
            string text = name.Text.Replace('|', ' ').Trim();
            if (text.Length == 0 || date.Date is not { } chosen) return;
            var all = Load();
            if (all.Count >= MaxDays) all.RemoveAt(0);
            all.Add((chosen.Date, text));
            Save(all);
            name.Text = "";
            flyout.Hide();
            Show();
        };
        flyout.Content = new StackPanel { Spacing = 12, Width = 280, Children = { name, date, save } };
        flyout.Placement = FlyoutPlacementMode.Top;
        return flyout;
    }

    public override void Closed() => timer?.Stop();
}
