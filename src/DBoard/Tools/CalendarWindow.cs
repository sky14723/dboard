using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

/// <summary>An event the teacher typed into the calendar.</summary>
internal sealed class CalendarEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    /// <summary>yyyy-MM-dd.</summary>
    public string Date { get; set; } = "";
    /// <summary>HH:mm, or empty for the whole day.</summary>
    public string Time { get; set; } = "";
}

/// <summary>A calendar read from its iCal address (Google Calendar's secret address, the Korean holidays, ...).</summary>
internal sealed class CalendarFeed
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public int Color { get; set; }
    public bool Holidays { get; set; }
}

internal sealed class CalendarData
{
    public List<CalendarEntry> Entries { get; set; } = [];
    public List<CalendarFeed> Feeds { get; set; } = [];
    /// <summary>How opaque the widget's background is, 0–100.</summary>
    public int Opacity { get; set; } = 70;
    public bool Open { get; set; } = true;
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}

[JsonSerializable(typeof(CalendarData))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal partial class CalendarJsonContext : JsonSerializerContext { }

/// <summary>
/// The calendar as a desktop widget: a month with the teacher's own events and the events of Google calendars
/// (read through their iCal addresses), lying on the desktop under every window. Desktop icons stay on top of it
/// and take their clicks. The background's opacity is set in the settings (⚙).
/// </summary>
public sealed partial class CalendarWindow : Window
{
    internal const string HolidaysUrl = "https://calendar.google.com/calendar/ical/ko.south_korea%23holiday%40group.v.calendar.google.com/public/basic.ics";
    private static readonly Color[] FeedColors =
    [
        Color.FromArgb(255, 66, 133, 244), Color.FromArgb(255, 15, 157, 88), Color.FromArgb(255, 244, 160, 0),
        Color.FromArgb(255, 171, 71, 188), Color.FromArgb(255, 0, 172, 193), Color.FromArgb(255, 255, 112, 67),
    ];
    private static readonly Color HolidayColor = Color.FromArgb(255, 229, 57, 53);
    private static readonly Color OwnColor = Color.FromArgb(255, 255, 214, 64);
    private static string DataFile => Path.Combine(AppStorage.DataFolder, "calendar.json");
    private static string FeedFolder => Path.Combine(AppStorage.DataFolder, "calendars");
    private static CalendarWindow? shown;

    private CalendarData data;
    private readonly Dictionary<string, List<IcsEvent>> feedEvents = [];
    private readonly Dictionary<string, string> feedErrors = [];
    private readonly Grid root, days;
    private readonly TextBlock monthTitle, dayTitle, status;
    private readonly StackPanel dayList, feedList;
    private readonly TextBox entryBox, urlBox;
    private readonly Slider opacity;
    private readonly DispatcherQueueTimer saveTimer, syncTimer, dayTimer;
    private readonly DesktopWidget? widget;
    private DateTime month, selected, shownToday;
    private bool dragging, syncing;
    private Windows.Graphics.PointInt32 dragCursor, dragWindow;

    /// <summary>The calendar tool: the widget comes up (or forward) on the desktop.</summary>
    internal static void Open(bool onTop)
    {
        if (shown is null)
        {
            shown = new CalendarWindow();
            App.Track(shown);
        }
        shown.data.Open = true;
        shown.Store();
        shown.AppWindow.Show(true);
        shown.Activate();
    }

    /// <summary>Started with Windows: the calendar comes back if it was left open.</summary>
    internal static void OpenSaved()
    {
        if (Load().Open) Open(false);
    }

    private static CalendarData Load()
    {
        try
        {
            if (File.Exists(DataFile) && new FileInfo(DataFile).Length < 4 * 1024 * 1024
                && JsonSerializer.Deserialize(File.ReadAllText(DataFile), CalendarJsonContext.Default.CalendarData) is { } data)
            {
                data.Entries = data.Entries.Where(e => e is not null && e.Title.Length > 0 && e.Date.Length == 10).ToList();
                data.Feeds = data.Feeds.Where(f => f is not null && f.Url.Length > 0).ToList();
                data.Opacity = Math.Clamp(data.Opacity, 0, 100);
                return data;
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            CrashLog.Append(Guid.Empty, "Calendar", error.ToString());
        }
        return new CalendarData();
    }

    private void Store()
    {
        try
        {
            Directory.CreateDirectory(AppStorage.DataFolder);
            string temp = DataFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(data, CalendarJsonContext.Default.CalendarData));
            File.Move(temp, DataFile, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            CrashLog.Append(Guid.Empty, "Calendar", error.ToString());
        }
    }

    private CalendarWindow()
    {
        data = Load();
        month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        selected = shownToday = DateTime.Today;
        Title = $"DBoard · {Texts.Get("Calendar")}";
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        if (AppWindow.Presenter is OverlappedPresenter overlapped)
        {
            overlapped.SetBorderAndTitleBar(true, false);
            overlapped.IsMaximizable = false;
            overlapped.IsMinimizable = false;
        }
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DBoard.ico"));
        var white = new SolidColorBrush(Colors.White);

        root = new Grid { RequestedTheme = ElementTheme.Dark, CornerRadius = new CornerRadius(8) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 120 });

        // The strip on top: the month with its arrows, then sync, settings and close. It moves the widget.
        var strip = new Grid { Height = 44, Padding = new Thickness(6, 0, 0, 0), Background = new SolidColorBrush(Colors.Transparent) };
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(StripButton("\uE76B", "CalendarPrevious", "CalendarPrevious", () => ShowMonth(month.AddMonths(-1))));
        monthTitle = new TextBlock { Foreground = white, FontSize = 18, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 2) };
        AutomationProperties.SetAutomationId(monthTitle, "CalendarMonth");
        left.Children.Add(monthTitle);
        left.Children.Add(StripButton("\uE76C", "CalendarNext", "CalendarNext", () => ShowMonth(month.AddMonths(1))));
        var today = new Button { Content = Texts.Get("CalendarToday"), Padding = new Thickness(10, 3, 10, 4), Margin = new Thickness(6, 0, 0, 0), CornerRadius = new CornerRadius(6) };
        AutomationProperties.SetAutomationId(today, "CalendarToday");
        today.Click += (_, _) => { selected = DateTime.Today; ShowMonth(new DateTime(selected.Year, selected.Month, 1)); };
        left.Children.Add(today);
        strip.Children.Add(left);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(StripButton("\uE72C", "CalendarSync", "CalendarSync", () => _ = SyncAsync(true)));
        var settings = StripButton("\uE713", "CalendarSettings", "CalendarSettings", null);
        right.Children.Add(settings);
        right.Children.Add(StripButton("\uE711", "CloseTool", "CalendarClose", () => { data.Open = false; Close(); }));
        strip.Children.Add(right);
        HookDrag(strip);
        root.Children.Add(strip);

        // Sunday to Saturday.
        var names = new Grid { Margin = new Thickness(6, 0, 6, 2) };
        for (int i = 0; i < 7; i++)
        {
            names.ColumnDefinitions.Add(new ColumnDefinition());
            var name = new TextBlock
            {
                Text = CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedDayNames[i],
                Foreground = new SolidColorBrush(WeekdayColor((DayOfWeek)i)),
                FontSize = 12,
                Opacity = .85,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            Grid.SetColumn(name, i);
            names.Children.Add(name);
        }
        Grid.SetRow(names, 1);
        root.Children.Add(names);

        days = new Grid { Margin = new Thickness(6, 0, 6, 4), RowSpacing = 2, ColumnSpacing = 2 };
        for (int i = 0; i < 7; i++) days.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 6; i++) days.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(days, 2);
        root.Children.Add(days);

        // The chosen day: its events, and a box to add one ("9:00 학부모 상담").
        var dayPanel = new Grid { Margin = new Thickness(10, 2, 10, 10), RowSpacing = 6 };
        dayPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        dayPanel.RowDefinitions.Add(new RowDefinition());
        dayPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        dayTitle = new TextBlock { Foreground = white, FontSize = 15, FontWeight = FontWeights.SemiBold };
        AutomationProperties.SetAutomationId(dayTitle, "CalendarDayTitle");
        dayPanel.Children.Add(dayTitle);
        dayList = new StackPanel { Spacing = 3 };
        var scroll = new ScrollViewer { Content = dayList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 1);
        dayPanel.Children.Add(scroll);
        var addRow = new Grid { ColumnSpacing = 6 };
        addRow.ColumnDefinitions.Add(new ColumnDefinition());
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        entryBox = new TextBox { PlaceholderText = Texts.Get("CalendarAddHint"), MaxLength = 80 };
        AutomationProperties.SetAutomationId(entryBox, "CalendarEntryText");
        AutomationProperties.SetName(entryBox, Texts.Get("CalendarAddHint"));
        entryBox.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { AddEntry(); e.Handled = true; } };
        addRow.Children.Add(entryBox);
        var add = new Button { Content = new FontIcon { Glyph = "\uE710", FontSize = 14 }, MinWidth = 40, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        AutomationProperties.SetAutomationId(add, "CalendarEntryAdd");
        AutomationProperties.SetName(add, Texts.Get("CalendarAdd"));
        ToolTipService.SetToolTip(add, Texts.Get("CalendarAdd"));
        add.Click += (_, _) => AddEntry();
        Grid.SetColumn(add, 1);
        addRow.Children.Add(add);
        Grid.SetRow(addRow, 2);
        dayPanel.Children.Add(addRow);
        Grid.SetRow(dayPanel, 3);
        root.Children.Add(dayPanel);

        // Settings: the background's opacity and the Google calendars.
        opacity = new Slider { Header = Texts.Get("CalendarOpacity"), Minimum = 0, Maximum = 100, StepFrequency = 5, Value = data.Opacity, Width = 300 };
        AutomationProperties.SetAutomationId(opacity, "CalendarOpacity");
        opacity.ValueChanged += (_, e) => { data.Opacity = (int)e.NewValue; ShowBackground(); saveTimer!.Stop(); saveTimer.Start(); };
        urlBox = new TextBox { PlaceholderText = "https://calendar.google.com/calendar/ical/…/basic.ics", Width = 300 };
        AutomationProperties.SetAutomationId(urlBox, "CalendarFeedUrl");
        AutomationProperties.SetName(urlBox, Texts.Get("CalendarGoogleAddress"));
        var addFeed = new Button { Content = Texts.Get("CalendarConnect"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        AutomationProperties.SetAutomationId(addFeed, "CalendarFeedAdd");
        addFeed.Click += (_, _) => AddFeed(urlBox.Text, Texts.Get("CalendarGoogle"), false);
        urlBox.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) AddFeed(urlBox.Text, Texts.Get("CalendarGoogle"), false); };
        var holidays = new Button { Content = Texts.Get("CalendarAddHolidays") };
        AutomationProperties.SetAutomationId(holidays, "CalendarAddHolidays");
        holidays.Click += (_, _) => AddFeed(HolidaysUrl, Texts.Get("CalendarHolidays"), true);
        feedList = new StackPanel { Spacing = 4 };
        status = new TextBlock { FontSize = 12, Opacity = .75, TextWrapping = TextWrapping.Wrap, Width = 300 };
        AutomationProperties.SetAutomationId(status, "CalendarStatus");
        var help = new HyperlinkButton { Content = Texts.Get("CalendarGoogleOpen"), NavigateUri = new Uri("https://calendar.google.com/calendar/r/settings"), Padding = new Thickness(0) };
        settings.Flyout = new Flyout
        {
            Content = new StackPanel
            {
                Spacing = 10,
                Width = 300,
                Children =
                {
                    opacity,
                    new TextBlock { Text = Texts.Get("CalendarGoogle"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) },
                    new TextBlock { Text = Texts.Get("CalendarGoogleHelp"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = .8 },
                    help,
                    urlBox,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { addFeed, holidays } },
                    feedList,
                    status,
                },
            },
        };
        settings.Flyout.Opening += (_, _) => ShowFeeds();

        Content = root;
        TouchKeyboard.Attach(root, () => WinRT.Interop.WindowNative.GetWindowHandle(this));

        saveTimer = DispatcherQueue.CreateTimer();
        saveTimer.Interval = TimeSpan.FromMilliseconds(600);
        saveTimer.IsRepeating = false;
        saveTimer.Tick += (_, _) => Store();
        // Google calendars are read again every half hour.
        syncTimer = DispatcherQueue.CreateTimer();
        syncTimer.Interval = TimeSpan.FromMinutes(30);
        syncTimer.Tick += (_, _) => _ = SyncAsync(false);
        syncTimer.Start();
        // Past midnight today moves on by itself.
        dayTimer = DispatcherQueue.CreateTimer();
        dayTimer.Interval = TimeSpan.FromMinutes(1);
        dayTimer.Tick += (_, _) =>
        {
            if (DateTime.Today == shownToday) return;
            if (selected == shownToday) selected = DateTime.Today;
            shownToday = DateTime.Today;
            ShowMonth(month);
        };
        dayTimer.Start();

        try
        {
            DesktopWidget.MakeSeeThrough(this);
        }
        catch (Exception error)
        {
            // An older Windows without see-through windows: the widget keeps a plain background.
            CrashLog.Append(Guid.Empty, "Calendar backdrop", error.ToString());
        }
        ShowBackground();

        double scale = Native.GetDpiForWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id)) / 96.0;
        if (scale <= 0) scale = 1;
        if (data.Width > 200 && data.Height > 200 && OnSomeScreen(data))
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(data.X, data.Y, data.Width, data.Height));
        else
        {
            // The first time: the top right corner of the screen, where widgets usually go.
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int width = (int)(400 * scale), height = (int)(520 * scale), margin = (int)(24 * scale);
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(area.X + area.Width - width - margin, area.Y + margin, width, height));
        }
        try
        {
            widget = new DesktopWidget(this);
        }
        catch (Exception error)
        {
            CrashLog.Append(Guid.Empty, "Desktop widget", error.ToString());
        }
        AppWindow.Changed += (_, change) =>
        {
            if (!change.DidPositionChange && !change.DidSizeChange) return;
            data.X = AppWindow.Position.X;
            data.Y = AppWindow.Position.Y;
            data.Width = AppWindow.Size.Width;
            data.Height = AppWindow.Size.Height;
            if (!dragging) widget?.Refresh();
            saveTimer.Stop();
            saveTimer.Start();
        };
        Closed += (_, _) =>
        {
            saveTimer.Stop();
            syncTimer.Stop();
            dayTimer.Stop();
            widget?.Dispose();
            Store();
            shown = null;
        };

        LoadCachedFeeds();
        ShowMonth(month);
        _ = SyncAsync(false);
    }

    private void ShowBackground()
    {
        byte alpha = (byte)Math.Round(Math.Clamp(data.Opacity, 0, 100) * 2.55);
        // Never fully clear: the widget must still catch its clicks between the days.
        root.Background = new SolidColorBrush(Color.FromArgb(Math.Max(alpha, (byte)1), 24, 40, 33));
    }

    private static Color WeekdayColor(DayOfWeek day) => day switch
    {
        DayOfWeek.Sunday => Color.FromArgb(255, 255, 128, 120),
        DayOfWeek.Saturday => Color.FromArgb(255, 120, 170, 255),
        _ => Colors.White,
    };

    /// <summary>Every event shown between two days: the teacher's own and the calendars' ones.</summary>
    private List<(DateTime Start, DateTime End, bool AllDay, string Title, Color Color, string? EntryId, bool Holiday)> EventsBetween(DateTime from, DateTime to)
    {
        var all = new List<(DateTime, DateTime, bool, string, Color, string?, bool)>();
        foreach (var entry in data.Entries)
        {
            if (!DateTime.TryParseExact(entry.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) || day < from || day >= to) continue;
            bool allDay = !TimeSpan.TryParseExact(entry.Time, @"hh\:mm", CultureInfo.InvariantCulture, out var time);
            var start = allDay ? day : day + time;
            all.Add((start, allDay ? day.AddDays(1) : start, allDay, entry.Title, OwnColor, entry.Id, false));
        }
        for (int i = 0; i < data.Feeds.Count; i++)
        {
            var feed = data.Feeds[i];
            if (!feedEvents.TryGetValue(feed.Id, out var events)) continue;
            var color = feed.Holidays ? HolidayColor : FeedColors[feed.Color % FeedColors.Length];
            foreach (var o in ICalendar.Expand(events, from, to))
                all.Add((o.Start, o.End, o.AllDay, o.Title, color, null, feed.Holidays));
        }
        all.Sort((a, b) => a.Item3 != b.Item3 ? (a.Item3 ? -1 : 1) : a.Item1.CompareTo(b.Item1));
        return all;
    }

    private static bool Touches((DateTime Start, DateTime End, bool AllDay, string, Color, string?, bool) e, DateTime day) =>
        e.Start.Date == day || (e.Start < day && e.End > day);

    private void ShowMonth(DateTime first)
    {
        month = first;
        if (selected.Year != month.Year || selected.Month != month.Month)
            selected = month.Year == DateTime.Today.Year && month.Month == DateTime.Today.Month ? DateTime.Today : month;
        monthTitle.Text = month.ToString(Texts.Get("CalendarMonthFormat"), CultureInfo.CurrentCulture);
        AutomationProperties.SetName(monthTitle, monthTitle.Text);
        var start = month.AddDays(-(int)month.DayOfWeek);
        var events = EventsBetween(start, start.AddDays(42));
        days.Children.Clear();
        var white = new SolidColorBrush(Colors.White);
        for (int i = 0; i < 42; i++)
        {
            var day = start.AddDays(i);
            var onDay = events.Where(e => Touches(e, day)).ToList();
            bool inMonth = day.Month == month.Month, isToday = day == DateTime.Today, isSelected = day == selected;
            bool holiday = onDay.Any(e => e.Holiday);
            var number = new TextBlock
            {
                Text = day.Day.ToString(CultureInfo.CurrentCulture),
                FontSize = 13,
                FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal,
                Foreground = new SolidColorBrush(isToday ? Color.FromArgb(255, 24, 40, 33) : holiday ? WeekdayColor(DayOfWeek.Sunday) : WeekdayColor(day.DayOfWeek)),
            };
            var badge = new Border
            {
                Child = number,
                Padding = new Thickness(5, 0, 5, 1),
                CornerRadius = new CornerRadius(9),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = isToday ? new SolidColorBrush(OwnColor) : null,
            };
            var cell = new StackPanel { Spacing = 1 };
            cell.Children.Add(badge);
            // A line per event, as many as fit; the rest as "+2".
            foreach (var e in onDay.Take(2))
                cell.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(150, e.Color.R, e.Color.G, e.Color.B)),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(3, 0, 2, 1),
                    Child = new TextBlock { Text = e.Title, FontSize = 10.5, Foreground = white, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap },
                });
            if (onDay.Count > 2)
                cell.Children.Add(new TextBlock { Text = $"+{onDay.Count - 2}", FontSize = 10, Foreground = white, Opacity = .8 });
            var button = new Button
            {
                Content = cell,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Top,
                Padding = new Thickness(2, 2, 2, 0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(isSelected ? 1.5 : 0),
                BorderBrush = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)),
                Background = new SolidColorBrush(isSelected ? Color.FromArgb(60, 255, 255, 255) : Colors.Transparent),
                Opacity = inMonth ? 1 : .4,
            };
            AutomationProperties.SetAutomationId(button, "CalendarDay" + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            AutomationProperties.SetName(button, day.ToString(Texts.Get("CalendarDayFormat"), CultureInfo.CurrentCulture) + (onDay.Count > 0 ? $", {onDay.Count}" : ""));
            button.Click += (_, _) =>
            {
                selected = day;
                if (day.Month != month.Month || day.Year != month.Year) ShowMonth(new DateTime(day.Year, day.Month, 1));
                else ShowMonth(month);
            };
            Grid.SetRow(button, i / 7);
            Grid.SetColumn(button, i % 7);
            days.Children.Add(button);
        }
        ShowDay(events.Where(e => Touches(e, selected)).ToList());
    }

    private void ShowDay(List<(DateTime Start, DateTime End, bool AllDay, string Title, Color Color, string? EntryId, bool Holiday)> onDay)
    {
        dayTitle.Text = selected.ToString(Texts.Get("CalendarDayFormat"), CultureInfo.CurrentCulture);
        AutomationProperties.SetName(dayTitle, dayTitle.Text);
        dayList.Children.Clear();
        var white = new SolidColorBrush(Colors.White);
        if (onDay.Count == 0)
            dayList.Children.Add(new TextBlock { Text = Texts.Get("CalendarNoEvents"), Foreground = white, Opacity = .6, FontSize = 13 });
        int index = 0;
        foreach (var e in onDay)
        {
            var row = new Grid { ColumnSpacing = 8, MinHeight = 26 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new Border { Background = new SolidColorBrush(e.Color), CornerRadius = new CornerRadius(2) });
            var time = new TextBlock
            {
                Text = e.AllDay ? Texts.Get("CalendarAllDay") : e.Start.ToString("t", CultureInfo.CurrentCulture),
                Foreground = white,
                Opacity = .75,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(time, 1);
            row.Children.Add(time);
            var title = new TextBlock { Text = e.Title, Foreground = white, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(title, "CalendarEvent" + index++);
            AutomationProperties.SetName(title, e.Title);
            ToolTipService.SetToolTip(title, e.Title);
            Grid.SetColumn(title, 2);
            row.Children.Add(title);
            if (e.EntryId is { } id)
            {
                // Only the teacher's own events can be deleted here; Google's are changed in Google Calendar.
                var delete = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 11 }, Padding = new Thickness(6), Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0) };
                AutomationProperties.SetName(delete, Texts.Get("CalendarDelete"));
                AutomationProperties.SetAutomationId(delete, "CalendarDelete" + (index - 1));
                ToolTipService.SetToolTip(delete, Texts.Get("CalendarDelete"));
                delete.Click += (_, _) =>
                {
                    data.Entries.RemoveAll(x => x.Id == id);
                    Store();
                    ShowMonth(month);
                };
                Grid.SetColumn(delete, 3);
                row.Children.Add(delete);
            }
            dayList.Children.Add(row);
        }
    }

    /// <summary>"9:00 학부모 상담", "14시 회의", "오후 3시 30분 협의회" or just "현장체험학습" (the whole day).</summary>
    internal static (string Time, string Title) ParseEntry(string text)
    {
        text = text.Trim();
        var match = Regex.Match(text,
            @"^(?:(?<pre>오전|오후|AM|PM)\s*)?(?<h>\d{1,2})(?:\s*:\s*(?<m>\d{2})|\s*시(?:\s*(?<m>\d{1,2})\s*분|\s*(?<half>반)(?=\s))?)(?:\s*(?<post>AM|PM)(?=\s))?\s*(?<title>.+)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return ("", text);
        int hour = int.Parse(match.Groups["h"].Value, CultureInfo.InvariantCulture);
        int minute = match.Groups["m"].Success ? int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture) : match.Groups["half"].Success ? 30 : 0;
        string marker = (match.Groups["pre"].Success ? match.Groups["pre"].Value : match.Groups["post"].Value).ToUpperInvariant();
        if (marker is "오후" or "PM" && hour < 12) hour += 12;
        if (marker is "오전" or "AM" && hour == 12) hour = 0;
        string title = match.Groups["title"].Value.Trim();
        if (hour > 23 || minute > 59 || title.Length == 0) return ("", text);
        return ($"{hour:00}:{minute:00}", title);
    }

    private void AddEntry()
    {
        var (time, title) = ParseEntry(entryBox.Text);
        if (title.Length == 0) { entryBox.Focus(FocusState.Programmatic); return; }
        data.Entries.Add(new CalendarEntry { Title = title, Time = time, Date = selected.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        entryBox.Text = "";
        Store();
        ShowMonth(month);
    }

    private void AddFeed(string address, string name, bool holidays)
    {
        address = address.Trim();
        // Google shows the address as https; calendar apps sometimes copy it as webcal.
        if (address.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) address = "https://" + address["webcal://".Length..];
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            status.Text = Texts.Get("CalendarBadAddress");
            return;
        }
        if (data.Feeds.Any(f => f.Url == address)) { status.Text = Texts.Get("CalendarAlreadyAdded"); return; }
        var feed = new CalendarFeed
        {
            Name = holidays ? name : $"{name} {data.Feeds.Count(f => !f.Holidays) + 1}",
            Url = address,
            Holidays = holidays,
            Color = Enumerable.Range(0, FeedColors.Length).FirstOrDefault(c => !data.Feeds.Any(f => !f.Holidays && f.Color == c)),
        };
        data.Feeds.Add(feed);
        urlBox.Text = "";
        Store();
        ShowFeeds();
        _ = SyncAsync(true);
    }

    private void ShowFeeds()
    {
        feedList.Children.Clear();
        int index = 0;
        foreach (var feed in data.Feeds)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(feed.Holidays ? HolidayColor : FeedColors[feed.Color % FeedColors.Length]) });
            string state = feedErrors.TryGetValue(feed.Id, out var error) ? " · " + error : feedEvents.TryGetValue(feed.Id, out var events) ? " · " + Texts.Format("CalendarEventCount", events.Count) : "";
            var label = new TextBlock { Text = feed.Name + state, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(label, feed.Holidays ? feed.Name : feed.Name + "\n" + MaskAddress(feed.Url));
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            var remove = new Button { Content = Texts.Get("CalendarDisconnect"), Padding = new Thickness(8, 3, 8, 4) };
            AutomationProperties.SetAutomationId(remove, "CalendarFeedRemove" + index++);
            remove.Click += (_, _) =>
            {
                data.Feeds.Remove(feed);
                feedEvents.Remove(feed.Id);
                feedErrors.Remove(feed.Id);
                try { File.Delete(CachePath(feed)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                Store();
                ShowFeeds();
                ShowMonth(month);
            };
            Grid.SetColumn(remove, 2);
            row.Children.Add(remove);
            feedList.Children.Add(row);
        }
    }

    /// <summary>The secret address is a password for the calendar: shown only by its start.</summary>
    private static string MaskAddress(string url) => url.Length > 48 ? url[..48] + "…" : url;

    private static string CachePath(CalendarFeed feed) => Path.Combine(FeedFolder, feed.Id + ".ics");

    /// <summary>What was read last time, so the calendar shows at once and without the internet.</summary>
    private void LoadCachedFeeds()
    {
        foreach (var feed in data.Feeds)
        {
            try
            {
                if (File.Exists(CachePath(feed))) feedEvents[feed.Id] = ICalendar.Parse(File.ReadAllText(CachePath(feed)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                CrashLog.Append(Guid.Empty, "Calendar cache", error.ToString());
            }
        }
    }

    private async Task SyncAsync(bool showProgress)
    {
        if (syncing || data.Feeds.Count == 0) { if (showProgress && data.Feeds.Count == 0) status.Text = Texts.Get("CalendarNoFeeds"); return; }
        syncing = true;
        if (showProgress) status.Text = Texts.Get("CalendarSyncing");
        int failed = 0;
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"DBoard/{Update.UpdateService.CurrentText}");
            foreach (var feed in data.Feeds.ToList())
            {
                try
                {
                    using var response = await client.GetAsync(feed.Url, HttpCompletionOption.ResponseHeadersRead);
                    if (!response.IsSuccessStatusCode)
                    {
                        feedErrors[feed.Id] = response.StatusCode == System.Net.HttpStatusCode.NotFound ? Texts.Get("CalendarNotFound") : $"HTTP {(int)response.StatusCode}";
                        failed++;
                        continue;
                    }
                    if (response.Content.Headers.ContentLength > 30 * 1024 * 1024) { feedErrors[feed.Id] = Texts.Get("CalendarTooLarge"); failed++; continue; }
                    string text = await response.Content.ReadAsStringAsync();
                    if (!text.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
                    {
                        feedErrors[feed.Id] = Texts.Get("CalendarNotCalendar");
                        failed++;
                        continue;
                    }
                    var events = await Task.Run(() => ICalendar.Parse(text));
                    feedEvents[feed.Id] = events;
                    feedErrors.Remove(feed.Id);
                    try
                    {
                        Directory.CreateDirectory(FeedFolder);
                        await File.WriteAllTextAsync(CachePath(feed), text);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { CrashLog.Append(Guid.Empty, "Calendar cache", error.ToString()); }
                }
                catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException)
                {
                    feedErrors[feed.Id] = Texts.Get("CalendarOffline");
                    failed++;
                }
            }
        }
        finally { syncing = false; }
        status.Text = failed == 0 ? Texts.Format("CalendarSynced", DateTime.Now.ToString("t", CultureInfo.CurrentCulture)) : Texts.Get("CalendarSyncFailed");
        ShowFeeds();
        ShowMonth(month);
    }

    private static bool OnSomeScreen(CalendarData d)
    {
        try { return DisplayArea.GetFromRect(new Windows.Graphics.RectInt32(d.X, d.Y, d.Width, d.Height), DisplayAreaFallback.None) is not null; }
        catch (ArgumentException) { return false; }
    }

    private static Button StripButton(string glyph, string key, string id, Action? click)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 14 },
            Width = 40,
            Height = 40,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(button, Texts.Get(key));
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, Texts.Get(key));
        if (click is not null) button.Click += (_, _) => click();
        return button;
    }

    private void HookDrag(FrameworkElement grip)
    {
        grip.PointerPressed += (_, e) =>
        {
            if (!Native.GetCursorPos(out var cursor)) return;
            dragging = grip.CapturePointer(e.Pointer);
            dragCursor = new Windows.Graphics.PointInt32(cursor.X, cursor.Y);
            dragWindow = AppWindow.Position;
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (!dragging || !Native.GetCursorPos(out var cursor)) return;
            AppWindow.Move(new Windows.Graphics.PointInt32(dragWindow.X + cursor.X - dragCursor.X, dragWindow.Y + cursor.Y - dragCursor.Y));
            e.Handled = true;
        };
        void End(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (!dragging) return;
            dragging = false;
            grip.ReleasePointerCapture(e.Pointer);
            widget?.Refresh();
        }
        grip.PointerReleased += End;
        grip.PointerCanceled += End;
        grip.PointerCaptureLost += (_, _) => { if (dragging) { dragging = false; widget?.Refresh(); } };
    }
}
