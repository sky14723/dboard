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

/// <summary>The time in other cities: a card per city with its time, today / yesterday / tomorrow, and the difference from here.</summary>
internal sealed class WorldClockTool : ClassTool
{
    /// <summary>Text key of the city's name, and its Windows time zone id.</summary>
    private static readonly (string Key, string Zone)[] Cities =
    [
        ("CitySeoul", "Korea Standard Time"), ("CityTokyo", "Tokyo Standard Time"), ("CityBeijing", "China Standard Time"),
        ("CityHanoi", "SE Asia Standard Time"), ("CitySingapore", "Singapore Standard Time"), ("CityDelhi", "India Standard Time"),
        ("CityDubai", "Arabian Standard Time"), ("CityMoscow", "Russian Standard Time"), ("CityCairo", "Egypt Standard Time"),
        ("CityParis", "Romance Standard Time"), ("CityLondon", "GMT Standard Time"), ("CityNewYork", "Eastern Standard Time"),
        ("CityChicago", "Central Standard Time"), ("CityLosAngeles", "Pacific Standard Time"), ("CityHonolulu", "Hawaiian Standard Time"),
        ("CitySaoPaulo", "E. South America Standard Time"), ("CitySydney", "AUS Eastern Standard Time"), ("CityAuckland", "New Zealand Standard Time"),
    ];

    private static readonly string[] DefaultCities = ["CitySeoul", "CityLondon", "CityNewYork", "CitySydney"];

    private readonly List<(string Key, TimeZoneInfo Zone, TextBlock Time, TextBlock Day)> cards = [];
    private Grid? grid;
    private DispatcherQueueTimer? timer;

    public override string TitleKey => "WorldClock";
    public override Windows.Foundation.Size DesignSize => new(720, 460);

    public override FrameworkElement Build(ToolWindow window)
    {
        var root = new Grid { RowSpacing = 10 };
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        root.Children.Add(grid);
        var choose = ToolWindow.CardButton(Texts.Get("WorldClockChoose"), "WorldClockChoose", () => { }, 15);
        choose.Flyout = ChooseFlyout();
        Grid.SetRow(choose, 1);
        root.Children.Add(choose);
        ShowCities();
        timer = window.Queue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += (_, _) => Show();
        timer.Start();
        return root;
    }

    private string[] Chosen() =>
        ToolSettings.Lines("WorldCities", DefaultCities).Where(k => Cities.Any(c => c.Key == k)).Take(8).ToArray() is { Length: > 0 } chosen ? chosen : DefaultCities;

    private void ShowCities()
    {
        if (grid is null) return;
        grid.Children.Clear();
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        cards.Clear();
        var chosen = Chosen();
        int columns = chosen.Length <= 2 ? chosen.Length : chosen.Length <= 4 ? 2 : chosen.Length <= 6 ? 3 : 4;
        int rows = (chosen.Length + columns - 1) / columns;
        for (int c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition());
        var white = new SolidColorBrush(Colors.White);
        for (int i = 0; i < chosen.Length; i++)
        {
            string key = chosen[i];
            TimeZoneInfo zone;
            try { zone = TimeZoneInfo.FindSystemTimeZoneById(Cities.First(c => c.Key == key).Zone); }
            catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException) { continue; }
            var name = new TextBlock { Text = Texts.Get(key), Foreground = white, FontSize = 22, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            var time = new TextBlock { Foreground = white, FontSize = 52, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
            var day = new TextBlock { Foreground = white, Opacity = .75, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
            AutomationProperties.SetAutomationId(time, "WorldClockTime" + i);
            var card = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)),
                Padding = new Thickness(10),
                Child = new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { name, time, day } } },
            };
            Grid.SetColumn(card, i % columns);
            Grid.SetRow(card, i / columns);
            grid.Children.Add(card);
            cards.Add((key, zone, time, day));
        }
        Show();
    }

    private void Show()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var utc = DateTime.UtcNow;
        var here = DateTime.Now;
        foreach (var (_, zone, time, day) in cards)
        {
            var there = TimeZoneInfo.ConvertTimeFromUtc(utc, zone);
            string text = there.ToString("t", culture);
            if (time.Text != text) time.Text = text;
            int days = (there.Date - here.Date).Days;
            double hours = Math.Round((there - here).TotalHours * 2) / 2;
            string when = Texts.Get(days < 0 ? "WorldClockYesterday" : days > 0 ? "WorldClockTomorrow" : "WorldClockToday");
            string diff = hours == 0 ? "" : " · " + Texts.Format("WorldClockHours", (hours > 0 ? "+" : "") + hours.ToString("0.#", culture));
            day.Text = when + diff;
        }
    }

    private Flyout ChooseFlyout()
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = Texts.Get("WorldClockChooseHelp"), TextWrapping = TextWrapping.Wrap, MaxWidth = 280, Opacity = .8 });
        var list = new StackPanel { Spacing = 0 };
        foreach (var (key, _) in Cities)
        {
            var box = new CheckBox { Content = Texts.Get(key), IsChecked = Chosen().Contains(key) };
            AutomationProperties.SetAutomationId(box, "WorldClock" + key);
            box.Click += (_, _) =>
            {
                var chosen = Chosen().ToList();
                if (box.IsChecked == true && !chosen.Contains(key) && chosen.Count < 8) chosen.Add(key);
                else if (box.IsChecked != true && chosen.Count > 1) chosen.Remove(key);
                box.IsChecked = chosen.Contains(key);
                // Keep the list's order, so the cards stay put as cities come and go.
                ToolSettings.Set("WorldCities", Cities.Select(c => c.Key).Where(chosen.Contains).ToArray());
                ShowCities();
            };
            list.Children.Add(box);
        }
        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 420 });
        return new Flyout { Content = panel, Placement = FlyoutPlacementMode.Top };
    }

    public override void Closed() => timer?.Stop();
}
