using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

internal sealed class DDayItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>yyyy-MM-dd; empty until the teacher sets it.</summary>
    public string Date { get; set; } = "";
    public bool Open { get; set; } = true;
    /// <summary>Pinned: stays on top of other windows.</summary>
    public bool OnTop { get; set; }
    /// <summary>Where the widget was, in screen pixels (0 size: not placed yet).</summary>
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}

[JsonSerializable(typeof(List<DDayItem>))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal partial class DDayJsonContext : JsonSerializerContext { }

/// <summary>
/// One D-day as a small widget window of its own, like a sticky note: "현장체험학습 D-12" that stays where it was put,
/// with its place and size remembered. "+" makes another D-day; "⋯" changes it or deletes it.
/// </summary>
public sealed partial class DDayWindow : Window
{
    private static readonly Color Card = Color.FromArgb(255, 38, 61, 51);
    private static string DataFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DBoard", "ddays.json");
    private static readonly Dictionary<string, DDayWindow> openDays = [];

    private readonly DDayItem day;
    private readonly Grid view;
    private readonly StackPanel editor;
    private readonly TextBlock name, count, date;
    private readonly TextBox nameBox;
    private readonly CalendarDatePicker datePicker;
    private readonly DispatcherQueueTimer saveTimer, dayTimer;
    private DateTime shownDate;
    private readonly Button pin;
    private bool dragging, deleted;
    private Windows.Graphics.PointInt32 dragCursor, dragWindow;

    /// <summary>The "D-day" tool: shows every D-day left open; with none open, all of them come back, or a new one to fill in.</summary>
    internal static void OpenAll(bool onTop)
    {
        var days = Load();
        var shown = days.Where(d => d.Open).ToList();
        if (shown.Count == 0)
        {
            foreach (var d in days) d.Open = true;
            shown.AddRange(days);
            if (shown.Count == 0) { var fresh = new DDayItem(); days.Add(fresh); shown.Add(fresh); }
            Save(days);
        }
        foreach (var d in shown) Show(d, onTop);
    }

    /// <summary>Started with Windows: the D-days left open come back (none open: all of them); no new empty one.</summary>
    internal static void OpenSaved()
    {
        var days = Load().Where(d => d.Date.Length > 0).ToList();
        var shown = days.Where(d => d.Open).ToList();
        if (shown.Count == 0) shown = days;
        foreach (var d in shown) Show(d, false);
    }

    private static void Show(DDayItem d, bool onTop)
    {
        if (!openDays.TryGetValue(d.Id, out var window))
        {
            window = new DDayWindow(d);
            openDays[d.Id] = window;
            App.Track(window);
        }
        if (window.AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = onTop || d.OnTop;
        window.AppWindow.Show();
        window.Activate();
    }

    private static List<DDayItem> Load()
    {
        try
        {
            if (File.Exists(DataFile))
            {
                if (new FileInfo(DataFile).Length < 1024 * 1024
                    && JsonSerializer.Deserialize(File.ReadAllText(DataFile), DDayJsonContext.Default.ListDDayItem) is { } days)
                    return days.Where(d => d is not null && !string.IsNullOrEmpty(d.Id)).Take(50).ToList();
                return [];
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            CrashLog.Append(Guid.Empty, "D-day", error.ToString());
            return [];
        }
        // The first time: the D-days the earlier one-window tool kept become widgets.
        var old = ToolSettings.Lines("DDays", [])
            .Select(line => line.Split('|', 2))
            .Where(parts => parts.Length == 2 && DateTime.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            .Select(parts => new DDayItem { Date = parts[0], Name = parts[1] })
            .ToList();
        if (old.Count > 0) Save(old);
        return old;
    }

    private static void Save(List<DDayItem> days)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DataFile)!);
            string temp = DataFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(days, DDayJsonContext.Default.ListDDayItem));
            File.Move(temp, DataFile, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            CrashLog.Append(Guid.Empty, "D-day", error.ToString());
        }
    }

    /// <summary>Writes this D-day into the file, keeping the others as they are there.</summary>
    private void Store()
    {
        var days = Load();
        int at = days.FindIndex(d => d.Id == day.Id);
        if (deleted) { if (at >= 0) days.RemoveAt(at); }
        else if (at >= 0) days[at] = day;
        else days.Add(day);
        Save(days);
    }

    public static string Count(DateTime when)
    {
        int days = (when.Date - DateTime.Today).Days;
        return days > 0 ? $"D-{days}" : days == 0 ? "D-Day" : $"D+{-days}";
    }

    private DateTime? When => DateTime.TryParseExact(day.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var when) ? when : null;

    private DDayWindow(DDayItem day)
    {
        this.day = day;
        Title = $"DBoard · {Texts.Get("DDay")}";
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

        var root = new Grid { Background = new SolidColorBrush(Card), RequestedTheme = ElementTheme.Dark };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        var strip = new Grid { Height = 40, Background = new SolidColorBrush(Color.FromArgb(255, 30, 50, 42)) };
        var add = StripButton("", "DDayAdd", "DDayNew");
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Click += (_, _) => NewDay();
        strip.Children.Add(add);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        // The pin: this D-day stays on top of other windows.
        pin = StripButton("\uE718", "DDayPin", "DDayPin");
        pin.Click += (_, _) => { day.OnTop = !day.OnTop; ShowPin(); Store(); };
        right.Children.Add(pin);
        var more = StripButton("", "DDayMenu", "DDayMenu");
        more.Flyout = Menu();
        right.Children.Add(more);
        var close = StripButton("", "CloseTool", "DDayClose");
        close.Click += (_, _) => { day.Open = false; Store(); Close(); };
        right.Children.Add(close);
        strip.Children.Add(right);
        HookDrag(strip);
        root.Children.Add(strip);

        // The D-day itself, growing with the window.
        name = new TextBlock { Foreground = white, FontSize = 22, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300 };
        count = new TextBlock { Foreground = white, FontSize = 64, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetAutomationId(count, "DDayCount");
        date = new TextBlock { Foreground = white, Opacity = .7, FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center };
        view = new Grid { Padding = new Thickness(12, 4, 12, 12) };
        view.Children.Add(new Viewbox { Stretch = Stretch.Uniform, Child = new StackPanel { Children = { name, count, date } } });
        // Double-tap the D-day to change it.
        view.DoubleTapped += (_, _) => Edit(true);
        Grid.SetRow(view, 1);
        root.Children.Add(view);

        nameBox = new TextBox { Header = Texts.Get("DDayName"), PlaceholderText = Texts.Get("DDayNameHint"), MaxLength = 30 };
        AutomationProperties.SetAutomationId(nameBox, "DDayName");
        datePicker = new CalendarDatePicker { Header = Texts.Get("DDayDate"), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(datePicker, "DDayDate");
        var save = new Button { Content = Texts.Get("DDaySave"), Style = (Style)Application.Current.Resources["AccentButtonStyle"], HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(save, "DDaySave");
        save.Click += (_, _) => SaveEdit();
        nameBox.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) SaveEdit(); };
        editor = new StackPanel { Spacing = 10, Padding = new Thickness(16, 8, 16, 16), VerticalAlignment = VerticalAlignment.Center, Children = { nameBox, datePicker, save } };
        Grid.SetRow(editor, 1);
        root.Children.Add(editor);
        Content = root;
        TouchKeyboard.Attach(root, () => WinRT.Interop.WindowNative.GetWindowHandle(this));

        saveTimer = DispatcherQueue.CreateTimer();
        saveTimer.Interval = TimeSpan.FromMilliseconds(600);
        saveTimer.IsRepeating = false;
        saveTimer.Tick += (_, _) => Store();
        // Past midnight the count moves on by itself.
        dayTimer = DispatcherQueue.CreateTimer();
        dayTimer.Interval = TimeSpan.FromMinutes(1);
        dayTimer.Tick += (_, _) => { if (DateTime.Today != shownDate) ShowDay(); };
        dayTimer.Start();
        Edit(When is null);
        ShowPin();

        double scale = Native.GetDpiForWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id)) / 96.0;
        if (scale <= 0) scale = 1;
        if (day.Width > 100 && day.Height > 80 && OnSomeScreen(day))
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(day.X, day.Y, day.Width, day.Height));
        else
        {
            AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(320 * scale), (int)(290 * scale)));
            DisplayPlacement.CenterOnTarget(AppWindow);
            var at = AppWindow.Position;
            int step = (int)(28 * scale) * (openDays.Count % 8);
            AppWindow.Move(new Windows.Graphics.PointInt32(at.X + step, at.Y + step));
        }
        AppWindow.Changed += (_, change) =>
        {
            if (!change.DidPositionChange && !change.DidSizeChange) return;
            day.X = AppWindow.Position.X;
            day.Y = AppWindow.Position.Y;
            day.Width = AppWindow.Size.Width;
            day.Height = AppWindow.Size.Height;
            saveTimer.Stop();
            saveTimer.Start();
        };
        Closed += (_, _) =>
        {
            saveTimer.Stop();
            dayTimer.Stop();
            if (!deleted) Store();
            openDays.Remove(day.Id);
        };
    }

    private void ShowPin()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = day.OnTop;
        ((FontIcon)pin.Content).Glyph = day.OnTop ? "\uE841" : "\uE718";
        pin.Background = new SolidColorBrush(day.OnTop ? Color.FromArgb(255, 60, 110, 88) : Colors.Transparent);
        string label = Texts.Get(day.OnTop ? "DDayUnpin" : "DDayPin");
        AutomationProperties.SetName(pin, label);
        AutomationProperties.SetItemStatus(pin, day.OnTop ? "pinned" : "");
        ToolTipService.SetToolTip(pin, label);
    }

    private void Edit(bool editing)
    {
        if (editing)
        {
            nameBox.Text = day.Name;
            datePicker.Date = When is { } when ? new DateTimeOffset(when) : DateTimeOffset.Now.Date.AddDays(7);
        }
        editor.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        view.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        if (!editing) ShowDay();
    }

    private void SaveEdit()
    {
        string text = nameBox.Text.Trim();
        if (text.Length == 0 || datePicker.Date is not { } chosen) { nameBox.Focus(FocusState.Programmatic); return; }
        day.Name = text;
        day.Date = chosen.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Store();
        Edit(false);
    }

    private void ShowDay()
    {
        shownDate = DateTime.Today;
        if (When is not { } when) return;
        int left = (when.Date - DateTime.Today).Days;
        name.Text = day.Name;
        count.Text = Count(when);
        count.Foreground = new SolidColorBrush(left == 0 ? Color.FromArgb(255, 255, 214, 64) : left < 0 ? Color.FromArgb(255, 180, 190, 185) : Colors.White);
        date.Text = when.ToString(Texts.Get("DDayDateFormat"), CultureInfo.CurrentCulture);
        AutomationProperties.SetName(count, count.Text);
    }

    private static bool OnSomeScreen(DDayItem d)
    {
        try { return DisplayArea.GetFromRect(new Windows.Graphics.RectInt32(d.X, d.Y, d.Width, d.Height), DisplayAreaFallback.None) is not null; }
        catch (ArgumentException) { return false; }
    }

    private static Button StripButton(string glyph, string key, string id)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 14 },
            Width = 44,
            Height = 40,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
        };
        AutomationProperties.SetName(button, Texts.Get(key));
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, Texts.Get(key));
        return button;
    }

    private MenuFlyout Menu()
    {
        var flyout = new MenuFlyout();
        var edit = new MenuFlyoutItem { Text = Texts.Get("DDayEdit"), Icon = new FontIcon { Glyph = "" } };
        AutomationProperties.SetAutomationId(edit, "DDayEdit");
        edit.Click += (_, _) => Edit(true);
        flyout.Items.Add(edit);
        var delete = new MenuFlyoutItem { Text = Texts.Get("DDayDelete"), Icon = new FontIcon { Glyph = "" } };
        AutomationProperties.SetAutomationId(delete, "DDayDelete");
        delete.Click += (_, _) => { deleted = true; Store(); Close(); };
        flyout.Items.Add(delete);
        return flyout;
    }

    private void NewDay()
    {
        var fresh = new DDayItem();
        var days = Load();
        days.Add(fresh);
        Save(days);
        bool onTop = AppWindow.Presenter is OverlappedPresenter { IsAlwaysOnTop: true };
        Show(fresh, onTop);
        // Beside this one, not on top of it.
        if (openDays.TryGetValue(fresh.Id, out var window))
            window.AppWindow.Move(new Windows.Graphics.PointInt32(AppWindow.Position.X + AppWindow.Size.Width + 12, AppWindow.Position.Y));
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
        }
        grip.PointerReleased += End;
        grip.PointerCanceled += End;
        grip.PointerCaptureLost += (_, _) => dragging = false;
    }
}
