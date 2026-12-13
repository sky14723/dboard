using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

/// <summary>
/// Every sticky note in a window of its own, like Windows Sticky Notes' list: a search box over the notes as cards in
/// their colors, the newest first, with the day each was last changed. A tap opens the note; right-click deletes it.
/// </summary>
public sealed partial class StickyNoteListWindow : Window
{
    private static StickyNoteListWindow? shown;

    internal static void Open(bool onTop)
    {
        if (shown is null)
        {
            shown = new StickyNoteListWindow();
            App.Track(shown);
            shown.Closed += (_, _) => shown = null;
        }
        if (shown.AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = onTop;
        shown.Fill();
        shown.AppWindow.Show();
        shown.Activate();
    }

    /// <summary>A note was saved: the open list shows it as it is now (a moment later, once typing pauses).</summary>
    internal static void Refresh()
    {
        if (shown is null) return;
        shown.refreshTimer.Stop();
        shown.refreshTimer.Start();
    }

    private readonly TextBox search;
    private readonly StackPanel items;
    private readonly DispatcherQueueTimer refreshTimer;
    private bool dragging;
    private Windows.Graphics.PointInt32 dragCursor, dragWindow;

    private StickyNoteListWindow()
    {
        Title = $"DBoard · {Texts.Get("NoteList")}";
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        if (AppWindow.Presenter is OverlappedPresenter overlapped)
        {
            overlapped.SetBorderAndTitleBar(true, false);
            overlapped.IsMaximizable = false;
            overlapped.IsMinimizable = false;
        }
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DBoard.ico"));

        var root = new Grid { Background = new SolidColorBrush(Color.FromArgb(255, 249, 249, 249)), RequestedTheme = ElementTheme.Light };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());

        // Top strip: a new note, close; it moves the window.
        var strip = new Grid { Height = 44, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        var add = StickyNoteWindow.StripButton("", "NoteNew", "StickyNoteListNew");
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Click += (_, _) => NewNote();
        strip.Children.Add(add);
        var openFile = StickyNoteWindow.StripButton("\uE8E5", "NoteOpenFile", "StickyNoteListOpenFile");
        openFile.Margin = new Thickness(44, 0, 0, 0);
        openFile.HorizontalAlignment = HorizontalAlignment.Left;
        openFile.Click += async (_, _) => await StickyNoteWindow.OpenFileAsync(AppWindow, OnTop);
        strip.Children.Add(openFile);
        var close = StickyNoteWindow.StripButton("", "CloseTool", "StickyNoteListClose");
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Click += (_, _) => Close();
        strip.Children.Add(close);
        HookDrag(strip);
        root.Children.Add(strip);

        var heading = new TextBlock { Text = Texts.Get("StickyNotes"), FontSize = 24, FontWeight = FontWeights.Bold, Margin = new Thickness(20, 0, 20, 12) };
        Grid.SetRow(heading, 1);
        root.Children.Add(heading);

        search = new TextBox { PlaceholderText = Texts.Get("NoteSearch"), Margin = new Thickness(20, 0, 20, 14), FontSize = 15 };
        AutomationProperties.SetAutomationId(search, "StickyNoteSearch");
        AutomationProperties.SetName(search, Texts.Get("NoteSearch"));
        search.TextChanged += (_, _) => Fill();
        Grid.SetRow(search, 2);
        root.Children.Add(search);

        items = new StackPanel { Spacing = 10, Padding = new Thickness(20, 0, 20, 20) };
        var scroll = new ScrollViewer { Content = items };
        Grid.SetRow(scroll, 3);
        root.Children.Add(scroll);
        Content = root;
        TouchKeyboard.Attach(root, () => WinRT.Interop.WindowNative.GetWindowHandle(this));

        refreshTimer = DispatcherQueue.CreateTimer();
        refreshTimer.Interval = TimeSpan.FromMilliseconds(400);
        refreshTimer.IsRepeating = false;
        refreshTimer.Tick += (_, _) => Fill();

        double scale = Native.GetDpiForWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id)) / 96.0;
        if (scale <= 0) scale = 1;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int height = Math.Min((int)(660 * scale), (int)(area.Height * .9));
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(380 * scale), height));
        DisplayPlacement.CenterOnTarget(AppWindow);
    }

    private void Fill()
    {
        items.Children.Clear();
        string query = search.Text.Trim();
        int count = 0;
        foreach (var n in StickyNoteWindow.Load().OrderByDescending(n => n.Changed))
        {
            if (query.Length > 0 && !n.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase)) continue;
            items.Children.Add(Card(n, count++));
        }
        if (count == 0)
            items.Children.Add(new TextBlock { Text = Texts.Get(query.Length > 0 ? "NoteNoneFound" : "NoteEmpty"), Opacity = .6, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
    }

    private Button Card(StickyNote n, int index)
    {
        var (body, strip, _) = StickyNoteWindow.Colors[Math.Clamp(n.Color, 0, StickyNoteWindow.Colors.Length - 1)];
        var ink = new SolidColorBrush(StickyNoteWindow.IsDark(n.Color) ? Microsoft.UI.Colors.White : Color.FromArgb(255, 30, 30, 30));
        string text = n.Text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        string first = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
        var date = new TextBlock
        {
            Text = n.Changed.Date == DateTime.Today ? n.Changed.ToString("t", System.Globalization.CultureInfo.CurrentCulture) : n.Changed.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            FontSize = 12,
            Foreground = ink,
            Opacity = .6,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var preview = new TextBlock
        {
            Text = text.Length > 0 ? text : Texts.Get("NoteEmpty"),
            Foreground = ink,
            FontSize = 15,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 6,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Opacity = text.Length > 0 ? 1 : .6,
        };
        var card = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(body),
            BorderBrush = new SolidColorBrush(strip),
            BorderThickness = new Thickness(0, 4, 0, 0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(16, 8, 14, 14),
            Content = new StackPanel { Spacing = 4, Children = { date, preview } },
        };
        AutomationProperties.SetAutomationId(card, "StickyNoteListItem" + index);
        AutomationProperties.SetName(card, first.Length > 0 ? first : Texts.Get("NoteEmpty"));
        string id = n.Id;
        card.Click += (_, _) => OpenNote(id);
        var delete = new MenuFlyoutItem { Text = Texts.Get("NoteDelete"), Icon = new FontIcon { Glyph = "" } };
        delete.Click += (_, _) => DeleteNote(id);
        var openItem = new MenuFlyoutItem { Text = Texts.Get("Open"), Icon = new FontIcon { Glyph = "" } };
        openItem.Click += (_, _) => OpenNote(id);
        card.ContextFlyout = new MenuFlyout { Items = { openItem, delete } };
        return card;
    }

    private bool OnTop => AppWindow.Presenter is OverlappedPresenter { IsAlwaysOnTop: true };

    private void OpenNote(string id)
    {
        var notes = StickyNoteWindow.Load();
        if (notes.FirstOrDefault(x => x.Id == id) is not { } note) { Fill(); return; }
        if (!note.Open) { note.Open = true; StickyNoteWindow.Save(notes); }
        StickyNoteWindow.Show(note, OnTop);
    }

    private void DeleteNote(string id)
    {
        if (StickyNoteWindow.openNotes.TryGetValue(id, out var window)) { window.Delete(); return; }
        var notes = StickyNoteWindow.Load();
        notes.RemoveAll(x => x.Id == id);
        StickyNoteWindow.Save(notes);
        Fill();
    }

    private void NewNote()
    {
        var fresh = new StickyNote();
        var notes = StickyNoteWindow.Load();
        notes.Add(fresh);
        StickyNoteWindow.Save(notes);
        StickyNoteWindow.Show(fresh, OnTop);
    }

    private void HookDrag(FrameworkElement grip)
    {
        grip.PointerPressed += (_, e) =>
        {
            if (!Native.GetCursorPos(out var cursor)) return;
            dragging = grip.CapturePointer(e.Pointer);
            dragCursor = new Windows.Graphics.PointInt32(cursor.X, cursor.Y);
            dragWindow = AppWindow.Position;
        };
        grip.PointerMoved += (_, _) =>
        {
            if (!dragging || !Native.GetCursorPos(out var cursor)) return;
            AppWindow.Move(new Windows.Graphics.PointInt32(dragWindow.X + cursor.X - dragCursor.X, dragWindow.Y + cursor.Y - dragCursor.Y));
        };
        grip.PointerReleased += (_, e) => { dragging = false; grip.ReleasePointerCapture(e.Pointer); };
        grip.PointerCaptureLost += (_, _) => dragging = false;
    }
}
