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
        Body.Padding = new Thickness(16);
        if (cameraCompactBar is not null) cameraCompactBar.Visibility = Visibility.Collapsed;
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
        int width = Math.Clamp(work.Width * 28 / 100, 320, 760);
        int height = Math.Min(work.Height - 2 * margin, width * 3 / 4 + 96); // 4:3 picture, title bar and buttons
        return new RectInt32(work.X + work.Width - width - margin, work.Y + work.Height - height - margin, width, height);
    }

    private Border CreateCameraCompactBar()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        Button Action(string glyph, string key, string id, Action click)
        {
            var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 18 }, Padding = new Thickness(10, 6, 10, 6), MinHeight = 40 };
            AutomationProperties.SetName(button, Texts.Get(key));
            AutomationProperties.SetAutomationId(button, id);
            ToolTipService.SetToolTip(button, Texts.Get(key));
            button.Click += (_, _) => click();
            return button;
        }

        compactFreeze = new ToggleButton { Content = new FontIcon { Glyph = "", FontSize = 18 }, Padding = new Thickness(10, 6, 10, 6), MinHeight = 40 };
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
        row.Children.Add(Action("", "CameraExpand", "CameraCompactExpand", () => _ = ExpandCameraAsync()));
        row.Children.Add(Action("", "CloseCamera", "CameraCompactClose", HideCameraBeside));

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
