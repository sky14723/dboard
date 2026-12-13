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

    internal static void Open(string id, Func<ClassTool> create, bool onTop)
    {
        if (!open.TryGetValue(id, out var window))
        {
            window = new ToolWindow(id, create());
            open[id] = window;
            App.Track(window);
            window.Closed += (_, _) => open.Remove(id);
        }
        if (window.AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = onTop;
        window.AppWindow.Show();
        window.Activate();
    }

    private readonly ClassTool tool;
    private readonly Button expand;
    private bool dragging;
    private Windows.Graphics.PointInt32 dragCursor, dragWindow;

    internal DispatcherQueue Queue => DispatcherQueue;

    private ToolWindow(string id, ClassTool tool)
    {
        this.tool = tool;
        string title = Texts.Get(tool.TitleKey);
        Title = $"DBoard · {title}";
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        if (AppWindow.Presenter is OverlappedPresenter overlapped) overlapped.SetBorderAndTitleBar(true, false);

        var white = new SolidColorBrush(Colors.White);
        var root = new Grid { Background = new SolidColorBrush(CardColor), RequestedTheme = ElementTheme.Dark };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());

        // The title row moves the window.
        var header = new Grid { Padding = new Thickness(16, 8, 8, 4), Background = new SolidColorBrush(Colors.Transparent) };
        header.Children.Add(new TextBlock { Text = title, Foreground = white, Opacity = .8, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
        expand = HeaderButton("", "TimerLarge", id + "Expand", ToggleLarge);
        buttons.Children.Add(expand);
        buttons.Children.Add(HeaderButton("", "CloseTool", id + "Close", Close));
        header.Children.Add(buttons);
        HookDrag(header);
        root.Children.Add(header);

        var content = tool.Build(this);
        FrameworkElement body = tool.Scaled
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
        Content = root;
        TouchKeyboard.Attach(root, () => WinRT.Interop.WindowNative.GetWindowHandle(this));

        double scale = Native.GetDpiForWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id)) / 96.0;
        if (scale <= 0) scale = 1;
        // Never taller or wider than most of the screen (a small classroom screen still shows the whole card,
        // with room left for the "large" button to make it larger).
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        double fit = Math.Min(1, Math.Min(area.Width * .9 / ((tool.DesignSize.Width + 16) * scale), area.Height * .88 / ((tool.DesignSize.Height + 56) * scale)));
        if (fit <= 0) fit = 1;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)((tool.DesignSize.Width + 16) * scale * fit), (int)((tool.DesignSize.Height + 56) * scale * fit)));
        DisplayPlacement.CenterOnTarget(AppWindow);
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "DBoard.ico"));
        Closed += (_, _) => tool.Closed();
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
        ("DigitalClock", "", "Clock", onTop => ToolWindow.Open("Clock", () => new ClockTool(), onTop)),
        ("AnalogClock", "\uE823", "AnalogClock", onTop => ToolWindow.Open("AnalogClock", () => new AnalogClockTool(), onTop)),
        ("WorldClock", "\uE909", "WorldClock", onTop => ToolWindow.Open("WorldClock", () => new WorldClockTool(), onTop)),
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
    ];

    public static bool IsCommand(byte command) => command >= FirstCommand && command < FirstCommand + All.Length;

    public static void Run(byte command) => All[command - FirstCommand].Open(true);

    /// <summary>Opens a tool by its id, as from the start window or the tray (not on top).</summary>
    public static void Open(string id)
    {
        foreach (var tool in All)
            if (tool.Id == id) { tool.Open(false); return; }
    }
}
