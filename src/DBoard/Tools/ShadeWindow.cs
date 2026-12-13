using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

/// <summary>
/// The screen shade: a blind over the screen, pulled down by its handle to show what is under it bit by bit
/// (answers, one line at a time). Pulled from the top, or from the bottom upwards. Stays on top of the board
/// and of other programs.
/// </summary>
public sealed partial class ShadeWindow : Window
{
    private const int HandleDip = 56;
    private static ShadeWindow? open;

    private readonly Grid handle;
    private readonly TextBlock hint;
    private bool fromBottom, dragging;
    private int grabOffset;
    private Windows.Graphics.RectInt32 screen;

    internal static void Open(bool onTop)
    {
        if (open is { } existing) { existing.Activate(); return; }
        var window = new ShadeWindow();
        open = window;
        App.Track(window);
        window.AppWindow.Show();
        window.Activate();
    }

    private double Scale => Native.GetDpiForWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id)) is var dpi and > 0 ? dpi / 96.0 : 1;

    private ShadeWindow()
    {
        Title = $"DBoard · {Texts.Get("Shade")}";
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsAlwaysOnTop = true;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsResizable = false;
        }
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DBoard.ico"));
        fromBottom = ToolSettings.Int("ShadeFromBottom", 0) != 0;

        var root = new Grid { Background = new SolidColorBrush(Color.FromArgb(255, 46, 50, 54)), RequestedTheme = ElementTheme.Dark };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // Faint stripes, like a blind.
        var stripes = new StackPanel { Opacity = .08 };
        for (int i = 0; i < 80; i++) stripes.Children.Add(new Border { Height = 24, Background = new SolidColorBrush(i % 2 == 0 ? Colors.White : Colors.Transparent) });
        Grid.SetRowSpan(stripes, 3);
        root.Children.Add(stripes);

        handle = new Grid { Height = HandleDip, Background = new SolidColorBrush(Color.FromArgb(255, 255, 196, 0)) };
        hint = new TextBlock { Foreground = new SolidColorBrush(Color.FromArgb(255, 40, 40, 40)), FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        handle.Children.Add(hint);
        AutomationProperties.SetAutomationId(hint, "ShadeHint");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var flip = HandleButton("", "ShadeFlip", "ShadeFlip");
        flip.Click += (_, _) => { fromBottom = !fromBottom; ToolSettings.Set("ShadeFromBottom", fromBottom ? 1 : 0); Layout(root); Cover(); };
        buttons.Children.Add(flip);
        var down = HandleButton("", "ShadeStep", "ShadeStep");
        down.Click += (_, _) => Step();
        buttons.Children.Add(down);
        var close = HandleButton("", "CloseTool", "ShadeClose");
        close.Click += (_, _) => Close();
        buttons.Children.Add(close);
        handle.Children.Add(buttons);
        HookDrag(handle);
        root.Children.Add(handle);
        Layout(root);
        Content = root;

        var area = DisplayArea.GetFromPoint(Native.GetCursorPos(out var cursor) ? new Windows.Graphics.PointInt32(cursor.X, cursor.Y) : new Windows.Graphics.PointInt32(0, 0), DisplayAreaFallback.Primary);
        screen = area.OuterBounds;
        Cover();
        Closed += (_, _) => open = null;
    }

    private static Button HandleButton(string glyph, string key, string id)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 16, Foreground = new SolidColorBrush(Color.FromArgb(255, 40, 40, 40)) },
            Width = 44, Height = 40, Padding = new Thickness(0), CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)), BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, Texts.Get(key));
        ToolTipService.SetToolTip(button, Texts.Get(key));
        return button;
    }

    /// <summary>The handle sits on the open edge: on top when pulled down, at the bottom when pushed up.</summary>
    private void Layout(Grid root)
    {
        Grid.SetRow(handle, fromBottom ? 2 : 0);
        hint.Text = Texts.Get(fromBottom ? "ShadeHintUp" : "ShadeHintDown");
    }

    /// <summary>Back to covering the whole screen.</summary>
    private void Cover() => AppWindow.MoveAndResize(screen);

    /// <summary>Shows one more step (a tenth of the screen) without dragging.</summary>
    private void Step()
    {
        var at = AppWindow.Position;
        var size = AppWindow.Size;
        int step = screen.Height / 10;
        if (fromBottom) Place(at.Y + size.Height - step);
        else Place(at.Y + step);
    }

    /// <summary>Puts the shade's open edge at <paramref name="edge"/> (screen pixels).</summary>
    private void Place(int edge)
    {
        int handleHeight = (int)(HandleDip * Scale);
        int top = screen.Y, bottom = screen.Y + screen.Height;
        if (fromBottom)
        {
            int end = Math.Clamp(edge, top + handleHeight, bottom);
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(screen.X, top, screen.Width, end - top));
        }
        else
        {
            int start = Math.Clamp(edge, top, bottom - handleHeight);
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(screen.X, start, screen.Width, bottom - start));
        }
    }

    private void HookDrag(FrameworkElement grip)
    {
        grip.PointerPressed += (_, e) =>
        {
            if (!Native.GetCursorPos(out var cursor)) return;
            dragging = grip.CapturePointer(e.Pointer);
            var at = AppWindow.Position;
            grabOffset = fromBottom ? at.Y + AppWindow.Size.Height - cursor.Y : cursor.Y - at.Y;
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (!dragging || !Native.GetCursorPos(out var cursor)) return;
            Place(fromBottom ? cursor.Y + grabOffset : cursor.Y - grabOffset);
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
