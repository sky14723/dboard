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

/// <summary>One class tool (roulette, dice, …): its content and how big its window starts.</summary>
internal abstract class ClassTool
{
    public abstract string TitleKey { get; }
    /// <summary>The tool's content. Scaled tools are designed at <see cref="DesignSize"/> and grow with the window.</summary>
    public abstract FrameworkElement Build(ToolWindow window);
    public virtual Windows.Foundation.Size DesignSize => new(380, 360);
    public virtual bool Scaled => true;
    public virtual void Closed() { }
}

/// <summary>
/// A small card window for a class tool, like the timer: dark green, a title to drag it by,
/// "large" (fill the screen) and close. Opened from the start window, the tray, the classroom
/// screens and the board; over a board it stays on top.
/// </summary>
public sealed partial class ToolWindow : Window
{
    internal static readonly Color CardColor = Color.FromArgb(255, 38, 61, 51);
    private static readonly Dictionary<string, ToolWindow> open = [];

    internal static void Open(string id, Func<ClassTool> create, bool onTop) => Open(id, create, onTop, null, -1);

    /// <summary>A window with tabs in its title row (the clock: digital, analog, world time). <paramref name="tab"/> -1 opens
    /// the tab used last, or keeps the open window's tab.</summary>
    internal static void OpenTabs(string id, string titleKey, (string Key, Func<ClassTool> Create)[] tabs, int tab, bool onTop)
    {
        if (open.TryGetValue(id, out var shown))
        {
            if (tab >= 0) shown.SelectTab(tab);
        }
        else if (tab < 0) tab = Math.Clamp(ToolSettings.Int(id + "Tab", 0), 0, tabs.Length - 1);
        Open(id, () => tabs[Math.Max(tab, 0)].Create(), onTop, (titleKey, tabs), Math.Max(tab, 0));
    }

    private static void Open(string id, Func<ClassTool> create, bool onTop, (string TitleKey, (string Key, Func<ClassTool> Create)[] List)? tabs, int tab)
    {
        if (!open.TryGetValue(id, out var window))
        {
            window = new ToolWindow(id, create(), tabs, tab);
            open[id] = window;
            App.Track(window);
            window.Closed += (_, _) => open.Remove(id);
        }
        if (window.AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = onTop;
        window.AppWindow.Show();
        window.Activate();
        if (onTop) ToolLayer.Lift(WinRT.Interop.WindowNative.GetWindowHandle(window));
    }

    /// <summary>Lifts the open on-top tool windows over the board again (it is always on top over the screen too).</summary>
    internal static void LiftAll()
    {
        foreach (var window in open.Values)
            if (window.AppWindow is { IsVisible: true, Presenter: OverlappedPresenter { IsAlwaysOnTop: true } })
                ToolLayer.Lift(WinRT.Interop.WindowNative.GetWindowHandle(window));
    }

    private ClassTool tool;
    private readonly string id;
    private readonly Grid root;
    private FrameworkElement? body;
    private readonly (string TitleKey, (string Key, Func<ClassTool> Create)[] List)? tabs;
    private readonly List<Button> tabButtons = [];
    private int tab;
    private readonly Button expand;
    private bool dragging;
    private Windows.Graphics.PointInt32 dragCursor, dragWindow;

    internal DispatcherQueue Queue => DispatcherQueue;

    private ToolWindow(string id, ClassTool tool, (string TitleKey, (string Key, Func<ClassTool> Create)[] List)? tabs = null, int tab = 0)
    {
        this.tool = tool;
        this.id = id;
        this.tabs = tabs;
        this.tab = tab;
        string title = Texts.Get(tabs?.TitleKey ?? tool.TitleKey);
        Title = $"DBoard · {title}";
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        if (AppWindow.Presenter is OverlappedPresenter overlapped) overlapped.SetBorderAndTitleBar(true, false);

        var white = new SolidColorBrush(Colors.White);
        root = new Grid { Background = new SolidColorBrush(CardColor), RequestedTheme = ElementTheme.Dark };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());

        // The title row moves the window.
        var header = new Grid { Padding = new Thickness(16, 8, 8, 4), Background = new SolidColorBrush(Colors.Transparent) };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(0, 0, 100, 0) };
        titleRow.Children.Add(new TextBlock { Text = title, Foreground = white, Opacity = .8, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold });
        if (tabs is { } list)
        {
            // The tabs: one window, several faces of the same tool.
            var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Padding = new Thickness(3), CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)) };
            for (int i = 0; i < list.List.Length; i++)
            {
                int index = i;
                var button = new Button
                {
                    Content = Texts.Get(list.List[i].Key),
                    Padding = new Thickness(12, 5, 12, 5),
                    MinHeight = 34,
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(0),
                };
                AutomationProperties.SetName(button, Texts.Get(list.List[i].Key));
                AutomationProperties.SetAutomationId(button, id + "Tab" + i);
                button.Click += (_, _) => SelectTab(index);
                tabButtons.Add(button);
                strip.Children.Add(button);
            }
            titleRow.Children.Add(strip);
        }
        header.Children.Add(titleRow);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
        expand = HeaderButton("", "TimerLarge", id + "Expand", ToggleLarge);
        buttons.Children.Add(expand);
        buttons.Children.Add(HeaderButton("", "CloseTool", id + "Close", Close));
        header.Children.Add(buttons);
        HookDrag(header);
        root.Children.Add(header);

        Content = root;
        ShowTool();
        TouchKeyboard.Attach(root, () => WinRT.Interop.WindowNative.GetWindowHandle(this));

        AppWindow.Resize(StartSize());
        DisplayPlacement.CenterOnTarget(AppWindow);
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "DBoard.ico"));
        Closed += (_, _) => this.tool.Closed();
    }

    /// <summary>The tool's design size in pixels, never taller or wider than most of the screen (a small classroom
    /// screen still shows the whole card, with room left for the "large" button to make it larger).</summary>
    private Windows.Graphics.SizeInt32 StartSize()
    {
        double scale = Native.GetDpiForWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id)) / 96.0;
        if (scale <= 0) scale = 1;
        double width = tool.DesignSize.Width + 16, height = tool.DesignSize.Height + 56;
        if (tabs is not null) width = Math.Max(width, 520);
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        double fit = Math.Min(1, Math.Min(area.Width * .9 / (width * scale), area.Height * .88 / (height * scale)));
        if (fit <= 0) fit = 1;
        return new Windows.Graphics.SizeInt32((int)(width * scale * fit), (int)(height * scale * fit));
    }

    /// <summary>Builds the tool's content under the title row; the tab buttons show which tab is chosen.</summary>
    private void ShowTool()
    {
        if (body is not null) root.Children.Remove(body);
        var content = tool.Build(this);
        body = tool.Scaled
            // Designed at a fixed size and scaled with the window; content wider than the design (a long time,
            // a long name) shrinks to fit instead of being cut off. No layout rounding: it cuts big text's edges.
            ? new Viewbox
            {
                Child = new Grid
                {
                    Width = tool.DesignSize.Width,
                    Height = tool.DesignSize.Height,
                    UseLayoutRounding = false,
                    Children = { new Viewbox { Child = content, StretchDirection = StretchDirection.DownOnly } },
                },
                Stretch = Stretch.Uniform,
                Margin = new Thickness(8, 0, 8, 8),
            }
            : content;
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        var accent = (Style)Application.Current.Resources["AccentButtonStyle"];
        for (int i = 0; i < tabButtons.Count; i++)
        {
            tabButtons[i].Style = i == tab ? accent : null;
            tabButtons[i].Background = i == tab ? null : new SolidColorBrush(Colors.Transparent);
            AutomationProperties.SetItemStatus(tabButtons[i], i == tab ? "selected" : "");
        }
    }

    /// <summary>Another tab of a tabbed window: its tool replaces the shown one, the window keeps its middle.</summary>
    internal void SelectTab(int index)
    {
        if (tabs is not { } list || index < 0 || index >= list.List.Length || index == tab) return;
        tool.Closed();
        tab = index;
        ToolSettings.Set(id + "Tab", index);
        tool = list.List[index].Create();
        ShowTool();
        if (smallBounds is not null) return; // large: stays filling the screen
        var size = StartSize();
        var position = AppWindow.Position;
        int x = position.X + (AppWindow.Size.Width - size.Width) / 2, y = position.Y + (AppWindow.Size.Height - size.Height) / 2;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        x = Math.Clamp(x, area.X, Math.Max(area.X, area.X + area.Width - size.Width));
        y = Math.Clamp(y, area.Y, Math.Max(area.Y, area.Y + area.Height - size.Height));
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, y, size.Width, size.Height));
    }

    private static Button HeaderButton(string glyph, string key, string id, Action click)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 16 },
            Padding = new Thickness(8),
            MinWidth = 40,
            MinHeight = 40,
            CornerRadius = new CornerRadius(8),
        };
        AutomationProperties.SetName(button, Texts.Get(key));
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, Texts.Get(key));
        button.Click += (_, _) => click();
        return button;
    }

    private Windows.Graphics.RectInt32? smallBounds;

    /// <summary>Large: the whole work area of the window's monitor; again: back where it was.
    /// (Maximize does nothing on a window without a title bar, so the size is set directly.)</summary>
    private void ToggleLarge()
    {
        bool large = smallBounds is null;
        if (large)
        {
            smallBounds = new Windows.Graphics.RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
            var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            AppWindow.MoveAndResize(work);
        }
        else
        {
            AppWindow.MoveAndResize(smallBounds!.Value);
            smallBounds = null;
        }
        ((FontIcon)expand.Content).Glyph = large ? "" : "";
        string label = Texts.Get(large ? "TimerSmall" : "TimerLarge");
        AutomationProperties.SetName(expand, label);
        ToolTipService.SetToolTip(expand, label);
    }

    private void HookDrag(FrameworkElement grip)
    {
        grip.PointerPressed += (_, e) =>
        {
            if (smallBounds is not null) return; // large: stays put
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
        grip.DoubleTapped += (_, _) => ToggleLarge();
    }

    /// <summary>A rounded button in the card's style.</summary>
    internal static Button CardButton(string text, string id, Action click, double fontSize = 18, bool accent = false)
    {
        var button = new Button
        {
            Content = text,
            FontSize = fontSize,
            Padding = new Thickness(14, 8, 14, 8),
            MinHeight = 44,
            CornerRadius = new CornerRadius(10),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        if (accent) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => click();
        return button;
    }
}

/// <summary>Every class tool, in the order the menus list them, with the tray command that opens each.</summary>
internal static class ClassTools
{
    /// <summary>Pipe commands FirstCommand + index open the tool over the screen ("from the board").</summary>
    public const byte FirstCommand = 0xE0;

    public static readonly (string Key, string Glyph, string Id, Action<bool> Open)[] All =
    [
        ("Timer", "", "Timer", TimerWindow.Open),
        ("NumberBoard", "", "NumberBoard", NumberBoardWindow.Open),
        ("GroupScoreboard", "\uE734", "Scoreboard", onTop => ToolWindow.Open("Scoreboard", () => new ScoreboardTool(), onTop)),
        ("Roulette", "", "Roulette", onTop => ToolWindow.Open("Roulette", () => new RouletteTool(), onTop)),
        ("Lottery", "", "Lottery", onTop => ToolWindow.Open("Lottery", () => new LotteryTool(), onTop)),
        ("Dice", "", "Dice", onTop => ToolWindow.Open("Dice", () => new DiceTool(), onTop)),
        ("Clock", "\uE823", "Clock", onTop => OpenClock(-1, onTop)),
        // The analog clock and world time are tabs of the clock now; their commands open it at that tab.
        ("AnalogClock", "\uE823", "AnalogClock", onTop => OpenClock(1, onTop)),
        ("WorldClock", "\uE909", "WorldClock", onTop => OpenClock(2, onTop)),
        ("DDay", "\uE787", "DDay", DDayWindow.OpenAll),
        ("StickyNotes", "\uE70B", "StickyNotes", StickyNoteWindow.OpenAll),
        ("Magnifier", "", "Magnifier", onTop => ToolWindow.Open("Magnifier", () => new MagnifierTool(), onTop)),
        ("QrCode", "", "Qr", QrWindow.Open),
        // New tools go at the end: the board's pipe commands count from the start of this list.
        ("NoiseMeter", "\uE720", "NoiseMeter", NoiseMeterTool.Open),
        ("Seats", "\uE902", "Seats", onTop => ToolWindow.Open("Seats", () => new SeatsTool(), onTop)),
        ("PointerHighlight", "\uE8B0", "PointerHighlight", onTop => ToolWindow.Open("PointerHighlight", () => new PointerHighlightTool(), onTop)),
        ("Vote", "\uE9D2", "Vote", onTop => ToolWindow.Open("Vote", () => new VoteTool(), onTop)),
        ("Sign", "\uE7E7", "Sign", onTop => ToolWindow.Open("Sign", () => new SignTool(), onTop)),
        ("Attention", "\uE7B3", "Attention", AttentionWindow.Open),
        ("Shade", "\uE8A0", "Shade", ShadeWindow.Open),
        ("MathTools", "\uE8EF", "MathTools", onTop => ToolWindow.Open("MathTools", () => new MathTool(), onTop)),
        ("ClockLearn", "\uE916", "ClockLearn", onTop => ToolWindow.Open("ClockLearn", () => new AnalogClockTool(practice: true), onTop)),
        ("WirelessMic", "\uE7F5", "WirelessMic", WirelessMicTool.Open),
    ];

    /// <summary>One clock window with three tabs: digital, analog, world time.</summary>
    internal static void OpenClock(int tab, bool onTop) => ToolWindow.OpenTabs("Clock", "Clock",
    [
        ("ClockTabDigital", () => new ClockTool()),
        ("ClockTabAnalog", () => new AnalogClockTool()),
        ("ClockTabWorld", () => new WorldClockTool()),
    ], tab, onTop);

    /// <summary>Kept only for their old commands: the menus show the clock instead.</summary>
    public static bool Hidden(string id) => id is "AnalogClock" or "WorldClock";

    /// <summary>Tools for the teacher's own day rather than for the lesson: D-days, sticky notes, the clock.</summary>
    public static bool IsWork(string id) => id is "DDay" or "StickyNotes" or "Clock";

    public static bool IsCommand(byte command) => command >= FirstCommand && command < FirstCommand + All.Length;

    public static void Run(byte command) => All[command - FirstCommand].Open(true);

    /// <summary>Opens a tool by its id, as from the start window or the tray: on top, so a board opened later does
    /// not hide it (D-days and sticky notes keep their own pin).</summary>
    public static void Open(string id)
    {
        foreach (var tool in All)
            if (tool.Id == id) { tool.Open(id is not ("DDay" or "StickyNotes")); return; }
    }
}
