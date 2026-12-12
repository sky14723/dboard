using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;

namespace DBoard;

/// <summary>
/// The document camera as a small always-on-top window docked in the corner of the board's screen,
/// opened from the board's camera button. It stays a separate process, so a camera driver crash
/// still cannot take the board down. "Full camera" turns it back into the normal camera window.
/// </summary>
public sealed partial class MainWindow
{
    private bool cameraCompact;
    private bool windowActivated;
    private Border? cameraCompactBar;
    private ToggleButton? compactFreeze;
    private Grid? cameraCompactHeader;
    private Brush? cameraNormalBackground;
    private bool draggingCompact;
    private PointInt32 compactDragCursor, compactDragWindow;

    /// <summary>Tray: show the camera small beside the board. Repeated requests only bring it back.</summary>
    private void ShowCameraBeside()
    {
        if (!cameraCompact)
        {
            cameraCompact = true;
            Toolbar.Visibility = Visibility.Collapsed;
            Body.Padding = new Thickness(0);
            cameraCompactBar ??= CreateCameraCompactBar();
            cameraCompactBar.Visibility = Visibility.Visible;
            compactFreeze!.IsChecked = freezeButton?.IsChecked == true;
            UseCardFrame(true);
            AppWindow.MoveAndResize(BesideBoardBounds());
        }

        Appearance.ApplyCurrent(this);
        SetTopMost(true);
        if (!windowActivated)
        {
            // A WinUI window draws its content only after its first activation.
            windowActivated = true;
            Activate();
        }
        else AppWindow.Show(false); // don't take the pen away from the board
        // Set after showing: a hidden window can lose the topmost flag when it is shown again.
        SetTopMost(true);
        if (!revealed)
        {
            revealed = true;
            StartCameraMode();
        }
    }

    /// <summary>"Full camera" (the tray reveals the camera mode): the same window grows back, the camera keeps running.</summary>
    private void LeaveCameraCompact()
    {
        EndCameraCompact();
        Appearance.ApplyCurrent(this);
        AppWindow.Show();
        windowActivated = true;
        Activate();
    }

    private void EndCameraCompact()
    {
        if (!cameraCompact) return;
        cameraCompact = false;
        Toolbar.Visibility = Visibility.Visible;
        if (cameraCompactBar is not null) cameraCompactBar.Visibility = Visibility.Collapsed;
        UseCardFrame(false);
        SetTopMost(false);
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Min(1180, work.Width), height = Math.Min(760, work.Height);
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height));
    }

    /// <summary>Lower right corner of the screen the board is on, about a quarter of its width.</summary>
    private RectInt32 BesideBoardBounds()
    {
        var board = ModeWindows.FindAny(BoardMode.Touch);
        var area = board != 0
            ? DisplayArea.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(board), DisplayAreaFallback.Primary)
            : DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var work = area.WorkArea;
        int margin = Math.Max(16, work.Width / 80);
        int width = Math.Clamp(work.Width * 30 / 100, Math.Min(480, work.Width - 2 * margin), 760); // room for the camera buttons
        int height = Math.Min(work.Height - 2 * margin, width * 3 / 4 + 120); // 4:3 picture, title row and buttons
        return new RectInt32(work.X + work.Width - width - margin, work.Y + work.Height - height - margin, width, height);
    }

    private Border CreateCameraCompactBar()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        Button Action(string glyph, string key, string id, Action click)
        {
            var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 18 }, Padding = new Thickness(8, 6, 8, 6), MinHeight = 40 };
            AutomationProperties.SetName(button, Texts.Get(key));
            AutomationProperties.SetAutomationId(button, id);
            ToolTipService.SetToolTip(button, Texts.Get(key));
            button.Click += (_, _) => click();
            return button;
        }

        compactFreeze = new ToggleButton { Content = new FontIcon { Glyph = "", FontSize = 18 }, Padding = new Thickness(8, 6, 8, 6), MinHeight = 40 };
        AutomationProperties.SetName(compactFreeze, Texts.Get("Freeze"));
        AutomationProperties.SetAutomationId(compactFreeze, "CameraCompactFreeze");
        ToolTipService.SetToolTip(compactFreeze, Texts.Get("Freeze"));
        compactFreeze.Click += (_, _) =>
        {
            bool on = compactFreeze.IsChecked == true;
            if (cameraView is not null) cameraView.Frozen = on;
            if (freezeButton is not null) freezeButton.IsChecked = on;
        };
        row.Children.Add(compactFreeze);
        row.Children.Add(Action("", "SendToBoard", "CameraCompactSend", () => _ = SendCaptureToBoardAsync()));
        // The same camera controls as the full camera window, in small: switch camera, zoom, picture, draw.
        row.Children.Add(Action("\uE89E", "SwitchCamera", "CameraCompactSwitch", SwitchCamera));
        row.Children.Add(Action("\uE71F", "ZoomOut", "CameraCompactZoomOut", () => ChangeZoom(-1)));
        row.Children.Add(Action("\uE8A3", "ZoomIn", "CameraCompactZoomIn", () => ChangeZoom(1)));
        var adjust = Action("\uE793", "Adjust", "CameraCompactAdjust", () => { });
        if (adjustButton?.Flyout is { } adjustFlyout) adjust.Flyout = adjustFlyout;
        row.Children.Add(adjust);
        var draw = new ToggleButton { Content = new FontIcon { Glyph = "\uE70F", FontSize = 18 }, Padding = new Thickness(8, 6, 8, 6), MinHeight = 40, IsChecked = cameraDrawButton?.IsChecked == true };
        AutomationProperties.SetName(draw, Texts.Get("CameraDraw"));
        AutomationProperties.SetAutomationId(draw, "CameraCompactDraw");
        ToolTipService.SetToolTip(draw, Texts.Get("CameraDraw"));
        draw.Click += (_, _) => { if (cameraDrawButton is not null) cameraDrawButton.IsChecked = draw.IsChecked == true; };
        if (cameraDrawButton is not null)
        {
            cameraDrawButton.Checked += (_, _) => draw.IsChecked = true;
            cameraDrawButton.Unchecked += (_, _) => draw.IsChecked = false;
        }
        row.Children.Add(draw);

        var bar = new Border
        {
            Child = row, Padding = new Thickness(6), CornerRadius = new CornerRadius(10), RequestedTheme = ElementTheme.Dark,
            Background = new SolidColorBrush(Color.FromArgb(200, 32, 32, 32)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8)
        };
        AutomationProperties.SetAutomationId(bar, "CameraCompactBar");
        Grid.SetRow(bar, 2);
        Root.Children.Add(bar);
        return bar;
    }

    /// <summary>The small camera looks like the class tools (timer, roulette…): a dark green card with its own
    /// title row (drag it to move, double-tap for the full camera) holding the expand and close buttons.</summary>
    private void UseCardFrame(bool on)
    {
        cameraCompactHeader ??= CreateCameraCompactHeader();
        cameraCompactHeader.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        // The small window's button bar sits at the bottom: the pen bar goes to the top and the status above the buttons, so nothing overlaps.
        if (cameraPenBar is not null) cameraPenBar.VerticalAlignment = on ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        if (cameraStatus?.Parent is Border status) status.Margin = on ? new Thickness(12, 12, 12, 72) : new Thickness(12); // above the button bar
        TitleBar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        Root.RowDefinitions[0].Height = on ? GridLength.Auto : new GridLength(40);
        if (on)
        {
            cameraNormalBackground ??= Root.Background;
            Root.Background = new SolidColorBrush(ToolWindow.CardColor);
            Body.Margin = new Thickness(8, 0, 8, 8);
        }
        else
        {
            if (cameraNormalBackground is not null) Root.Background = cameraNormalBackground;
            Body.Margin = new Thickness(0);
        }
        try
        {
            AppWindow.TitleBar.PreferredHeightOption = on ? TitleBarHeightOption.Collapsed : TitleBarHeightOption.Standard;
            if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.SetBorderAndTitleBar(true, !on);
        }
        catch (Exception error) when (error is ArgumentException or System.Runtime.InteropServices.COMException) { }
    }

    private Grid CreateCameraCompactHeader()
    {
        var header = new Grid { Padding = new Thickness(16, 8, 8, 4), Background = new SolidColorBrush(Colors.Transparent), RequestedTheme = ElementTheme.Dark };
        header.Children.Add(new TextBlock
        {
            Text = Texts.Get("Camera"), Foreground = new SolidColorBrush(Colors.White), Opacity = .8,
            VerticalAlignment = VerticalAlignment.Center, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });
        Button HeaderButton(string glyph, string key, string id, Action click)
        {
            var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 16 }, Padding = new Thickness(8), MinWidth = 40, MinHeight = 40, CornerRadius = new CornerRadius(8) };
            AutomationProperties.SetName(button, Texts.Get(key));
            AutomationProperties.SetAutomationId(button, id);
            ToolTipService.SetToolTip(button, Texts.Get(key));
            button.Click += (_, _) => click();
            return button;
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(HeaderButton("", "CameraExpand", "CameraCompactExpand", () => _ = ExpandCameraAsync()));
        buttons.Children.Add(HeaderButton("", "CloseCamera", "CameraCompactClose", HideCameraBeside));
        header.Children.Add(buttons);
        header.PointerPressed += (_, e) =>
        {
            if (!Native.GetCursorPos(out var cursor)) return;
            draggingCompact = header.CapturePointer(e.Pointer);
            compactDragCursor = new PointInt32(cursor.X, cursor.Y);
            compactDragWindow = AppWindow.Position;
            e.Handled = true;
        };
        header.PointerMoved += (_, e) =>
        {
            if (!draggingCompact || !Native.GetCursorPos(out var cursor)) return;
            AppWindow.Move(new PointInt32(compactDragWindow.X + cursor.X - compactDragCursor.X, compactDragWindow.Y + cursor.Y - compactDragCursor.Y));
            e.Handled = true;
        };
        void End(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (!draggingCompact) return;
            draggingCompact = false;
            header.ReleasePointerCapture(e.Pointer);
        }
        header.PointerReleased += End;
        header.PointerCanceled += End;
        header.PointerCaptureLost += (_, _) => draggingCompact = false;
        header.DoubleTapped += (_, _) => _ = ExpandCameraAsync();
        Root.Children.Add(header);
        return header;
    }

    /// <summary>The next connected camera (the full window's camera list follows).</summary>
    private void SwitchCamera()
    {
        if (cameraPicker is null || cameraPicker.Items.Count < 2) return;
        cameraPicker.SelectedIndex = (Math.Max(0, cameraPicker.SelectedIndex) + 1) % cameraPicker.Items.Count;
    }

    private void SetTopMost(bool topMost) =>
        SetWindowPos(WinRT.Interop.WindowNative.GetWindowHandle(this), topMost ? -1 : -2, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // NOSIZE | NOMOVE | NOACTIVATE

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    private async Task ExpandCameraAsync()
    {
        if (!await TrayCommands.SendAsync(BoardMode.Camera)) await ShowErrorAsync(Texts.Get("CannotContactTray"));
    }

    /// <summary>Closing the small window only hides it and stops the camera; the board's button brings it back.</summary>
    private void HideCameraBeside()
    {
        EndCameraCompact();
        LeaveCameraMode();
        AppWindow.Hide();
        revealed = false;
    }
}
