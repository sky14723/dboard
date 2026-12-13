using Microsoft.Graphics.Canvas;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.Win32;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Enumeration;
using Windows.Media.Devices;
using Windows.Storage.Streams;

namespace DBoard;

/// <summary>Digital document camera: toolbar, camera list, resolution, adjustments and captures.</summary>
public sealed partial class MainWindow
{
    private const string CameraPreferenceKey = @"Software\DBoard\Camera";

    private ComboBox? cameraPicker, formatPicker;
    private TextBlock? cameraStatus;
    private CameraView? cameraView;
    private AppBarButton? focusButton, ledButton, rotateButton, captureButton, copyButton, sendButton, zoomIn, zoomOut, adjustButton;
    private AppBarToggleButton? freezeButton, keystoneButton;
    private TextBlock? zoomLabel;
    private StackPanel? cameraAdjustments;
    private DeviceWatcher? cameraWatcher;
    private readonly SemaphoreSlim cameraGate = new(1);
    private UsbCamera[] cameras = [];
    private bool updatingCameraPicker, updatingFormatPicker;
    private bool refreshingCameras;
    private CancellationTokenSource? cameraCancellation;
    private Task? cameraTask;
    private string? cameraFormatKey;
    private AppBarButton? switchButton;

    private bool CameraRunning => cameraTask is { IsCompleted: false };

    /// <summary>After "send to board": open the board (with the camera small beside it), or stay on the camera.
    /// Kept for every DBoard window (the settings window shows it too).</summary>
    internal static bool SendOpensBoard
    {
        get => ToolSettings.Int("CameraSendOpensBoard", 1) != 0;
        set => ToolSettings.Set("CameraSendOpensBoard", value ? 1 : 0);
    }

    private static ComboBox OptionPicker(string key, string id)
    {
        var picker = new ComboBox { Header = Texts.Get(key), PlaceholderText = Texts.Get(key), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(picker, Texts.Get(key));
        AutomationProperties.SetAutomationId(picker, id);
        return picker;
    }

    private void BuildCamera()
    {
        cameraFormatKey = ReadCameraPreference("Format");
        // Which camera and how sharp: set once, so they live in the camera settings, not on the bar.
        // The bar keeps a "switch camera" button when more than one is plugged in.
        cameraPicker = OptionPicker("ConnectedCameras", "CameraPicker");
        cameraPicker.SelectionChanged += (_, _) =>
        {
            if (ready && !updatingCameraPicker && cameraPicker.SelectedItem is UsbCamera device) StartCamera(device);
        };
        formatPicker = OptionPicker("Resolution", "CameraResolution");
        formatPicker.SelectionChanged += (_, _) =>
        {
            if (!ready || updatingFormatPicker || formatPicker.SelectedItem is not CameraFormat format || cameraPicker.SelectedItem is not UsbCamera device) return;
            cameraFormatKey = format.Key;
            WriteCameraPreference("Format", format.Key);
            StartCamera(device);
        };
        var reconnect = new Button { Content = Texts.Get("Reconnect"), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(reconnect, "CameraReconnect");
        reconnect.Click += (_, _) => _ = RefreshCamerasAsync(true);
        var opensBoard = new CheckBox { Content = Texts.Get("CameraSendOpensBoard"), IsChecked = SendOpensBoard };
        AutomationProperties.SetAutomationId(opensBoard, "CameraSendOpensBoard");
        opensBoard.Checked += (_, _) => SendOpensBoard = true;
        opensBoard.Unchecked += (_, _) => SendOpensBoard = false;
        var optionsButton = AddButton("CameraOptions", "\uE713", () => { });
        AutomationProperties.SetAutomationId(optionsButton, "CameraOptions");
        var optionsFlyout = new Flyout { ShouldConstrainToRootBounds = false };
        optionsFlyout.Opening += (_, _) => opensBoard.IsChecked = SendOpensBoard;
        optionsFlyout.Content = new StackPanel { Spacing = 12, Width = 300, Children = { cameraPicker, formatPicker, reconnect, opensBoard } };
        optionsButton.Flyout = optionsFlyout;
        switchButton = AddButton("SwitchCamera", "\uE89E", SwitchCamera);
        AutomationProperties.SetAutomationId(switchButton, "CameraSwitch");
        switchButton.Visibility = Visibility.Collapsed;
        zoomOut = AddButton("ZoomOut", "", () => ChangeZoom(-1));
        zoomLabel = new TextBlock { Text = "100%", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        Toolbar.PrimaryCommands.Add(Centered(zoomLabel));
        zoomIn = AddButton("ZoomIn", "", () => ChangeZoom(1));
        rotateButton = AddButton("Rotate", "", () =>
        {
            cameraView!.Rotation = (cameraView.Rotation + 90) % 360;
            cameraView.Invalidate();
        });
        focusButton = AddButton("AutoFocus", "", () => _ = FocusCameraAsync());
        ledButton = AddButton("LedOn", "", () => RefreshLed(toggle: true));
        ledButton.Visibility = Visibility.Collapsed;
        adjustButton = AddButton("Adjust", "", () => { });
        adjustButton.Flyout = new Flyout { Content = CreateAdjustPanel(), ShouldConstrainToRootBounds = false };
        AutomationProperties.SetAutomationId(adjustButton, "CameraAdjust");
        keystoneButton = AddToggle("Keystone", "", on =>
        {
            // The corners are dragged on the picture: put the pen away meanwhile.
            if (on && cameraDrawButton?.IsChecked == true) cameraDrawButton.IsChecked = false;
            cameraView!.EditingCorners = on;
            cameraStatus!.Text = Texts.Get(on ? "KeystoneHint" : "CameraConnected");
        });
        Toolbar.PrimaryCommands.Add(new AppBarSeparator());
        // First on the bar, so a narrow window never hides it in the "more" menu.
        cameraDrawButton = AddToggle("CameraDraw", "\uE70F", _ => { });
        Toolbar.PrimaryCommands.Remove(cameraDrawButton);
        Toolbar.PrimaryCommands.Insert(0, cameraDrawButton);
        cameraDrawButton.Checked += (_, _) => ShowCameraDrawing(true);
        cameraDrawButton.Unchecked += (_, _) => ShowCameraDrawing(false);
        AutomationProperties.SetAutomationId(cameraDrawButton, "CameraDraw");
        freezeButton = AddToggle("Freeze", "", on => cameraView!.Frozen = on);
        captureButton = AddButton("Capture", "", () => _ = CaptureCameraAsync());
        copyButton = AddButton("CopyCapture", "", () => _ = CopyCaptureAsync());
        sendButton = AddButton("SendToBoard", "", () => _ = SendCaptureToBoardAsync());

        // Like the digital board: the picture fills the whole window under the title bar and the
        // toolbar floats over it, centred, on a see-through panel.
        Body.Padding = new Thickness(0);
        Grid.SetRow(Body, 1);
        Grid.SetRowSpan(Body, 2);
        Root.Children.Remove(Body);
        Root.Children.Insert(0, Body);
        Toolbar.HorizontalAlignment = HorizontalAlignment.Center;
        Toolbar.VerticalAlignment = VerticalAlignment.Top;
        Toolbar.Margin = new Thickness(12, 8, 12, 0);
        Toolbar.CornerRadius = new CornerRadius(10);
        Toolbar.Background = floatingBarBrush;
        ApplyFloatingBarTheme();
        Root.ActualThemeChanged += (_, _) => ApplyFloatingBarTheme();

        var panel = new Grid();
        cameraView = new CameraView();
        panel.Children.Add(cameraView.View);
        panel.Children.Add(BuildCameraDrawing());
        cameraStatus = new TextBlock { Text = Texts.Get("NoCameras"), TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
        panel.Children.Add(new Border
        {
            Child = cameraStatus, Background = floatingBarBrush, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 6, 12, 6),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12),
            IsHitTestVisible = false,
        });
        Body.Children.Add(panel);
        SetCameraControls(false);
    }

    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush floatingBarBrush = new();

    /// <summary>See-through panel colour for the floating toolbar and status, readable over any picture.</summary>
    private void ApplyFloatingBarTheme() => floatingBarBrush.Color = Root.ActualTheme == ElementTheme.Dark
        ? Windows.UI.Color.FromArgb(214, 32, 32, 32)
        : Windows.UI.Color.FromArgb(224, 249, 249, 249);

    private AppBarToggleButton AddToggle(string key, string glyph, Action<bool> changed)
    {
        var button = new AppBarToggleButton { Label = Texts.Get(key), Icon = new FontIcon { Glyph = glyph } };
        button.Click += (_, _) => changed(button.IsChecked == true);
        Toolbar.PrimaryCommands.Add(button);
        return button;
    }

    private UIElement CreateAdjustPanel()
    {
        var panel = new StackPanel { Spacing = 10, Width = 300 };
        panel.Children.Add(new TextBlock { Text = Texts.Get("Adjust"), FontSize = 18 });
        // Filled in by ShowCameraAdjustments with what the connected camera can do itself.
        cameraAdjustments = new StackPanel { Spacing = 6 };
        panel.Children.Add(cameraAdjustments);
        panel.Children.Add(new TextBlock { Text = Texts.Get("PictureAdjust"), Margin = new Thickness(0, 6, 0, 0), Opacity = .8 });

        Slider PictureSlider(string key, Action<float> set)
        {
            var slider = new Slider { Header = Texts.Get(key), Minimum = -100, Maximum = 100, Value = 0, StepFrequency = 5 };
            slider.ValueChanged += (_, e) => { set((float)e.NewValue / 100); cameraView?.Invalidate(); };
            panel.Children.Add(slider);
            return slider;
        }

        var brightness = PictureSlider("Brightness", v => cameraView!.Brightness = v);
        var contrast = PictureSlider("Contrast", v => cameraView!.Contrast = v);
        ToggleSwitch Switch(string key, Action<bool> set)
        {
            var toggle = new ToggleSwitch { Header = Texts.Get(key) };
            toggle.Toggled += (_, _) => { set(toggle.IsOn); cameraView?.Invalidate(); };
            panel.Children.Add(toggle);
            return toggle;
        }

        var sharpen = Switch("Sharpen", on => cameraView!.Sharpen = on);
        var document = Switch("DocumentMode", on => cameraView!.DocumentMode = on);
        var mirrorH = Switch("MirrorHorizontal", on => cameraView!.MirrorHorizontal = on);
        var mirrorV = Switch("MirrorVertical", on => cameraView!.MirrorVertical = on);
        var reset = new Button { Content = Texts.Get("ResetAdjust") };
        reset.Click += (_, _) =>
        {
            brightness.Value = contrast.Value = 0;
            sharpen.IsOn = document.IsOn = mirrorH.IsOn = mirrorV.IsOn = false;
            cameraView?.ResetCorners();
            if (keystoneButton is not null) keystoneButton.IsChecked = false;
        };
        panel.Children.Add(reset);
        return new ScrollViewer { Content = panel, MaxHeight = 620 };
    }

    /// <summary>Sliders for the camera's own controls (brightness, contrast, exposure, focus) that it supports.</summary>
    private void ShowCameraAdjustments(VideoDeviceController controller)
    {
        if (cameraAdjustments is null) return;
        cameraAdjustments.Children.Clear();
        void Add(string key, MediaDeviceControl control)
        {
            try
            {
                var caps = control.Capabilities;
                if (!caps.Supported || caps.Max <= caps.Min) return;
                double value = control.TryGetValue(out double current) ? current : caps.Default;
                var slider = new Slider
                {
                    Header = Texts.Get(key), Minimum = caps.Min, Maximum = caps.Max, Value = value,
                    StepFrequency = caps.Step > 0 ? caps.Step : (caps.Max - caps.Min) / 100,
                };
                slider.ValueChanged += (_, e) =>
                {
                    try
                    {
                        if (caps.AutoModeSupported) control.TrySetAuto(false);
                        control.TrySetValue(e.NewValue);
                    }
                    catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
                };
                cameraAdjustments.Children.Add(slider);
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
            {
            }
        }

        Add("CameraBrightness", controller.Brightness);
        Add("CameraContrast", controller.Contrast);
        Add("CameraExposure", controller.Exposure);
        Add("CameraFocus", controller.Focus);
        Add("CameraLensZoom", controller.Zoom);
        if (cameraAdjustments.Children.Count == 0)
            cameraAdjustments.Children.Add(new TextBlock { Text = Texts.Get("NoCameraAdjust"), TextWrapping = TextWrapping.Wrap, Opacity = .7 });
    }

    private void ShowCameraFormats(List<CameraFormat> formats, CameraFormat? selected)
    {
        if (formatPicker is null) return;
        updatingFormatPicker = true;
        try
        {
            formatPicker.ItemsSource = formats;
            formatPicker.SelectedItem = selected;
            formatPicker.IsEnabled = formats.Count > 1;
        }
        finally
        {
            updatingFormatPicker = false;
        }
    }

    /// <summary>The camera window is showing: only then may the camera run (a late device event must not turn it back on).</summary>
    private bool cameraWanted;

    private void StartCameraMode()
    {
        cameraWanted = true;
        cameraWatcher ??= CameraDevices.Watch(() => DispatcherQueue.TryEnqueue(() => _ = RefreshCamerasAsync()));
        _ = RefreshCamerasAsync(true);
    }

    private async Task RefreshCamerasAsync(bool reconnect = false)
    {
        if (refreshingCameras || mode != BoardMode.Camera) return;
        refreshingCameras = true;
        try
        {
            var connected = await CameraDevices.FindUsbCamerasAsync();
            if (!revealed) return;
            var previous = cameraPicker!.SelectedItem as UsbCamera;
            if (!cameras.SequenceEqual(connected))
            {
                cameras = connected;
                updatingCameraPicker = true;
                try
                {
                    cameraPicker.ItemsSource = cameras;
                    cameraPicker.SelectedItem = cameras.FirstOrDefault(d => d.Path == previous?.Path) ?? cameras.FirstOrDefault();
                    cameraPicker.IsEnabled = cameras.Length > 0;
                    if (switchButton is not null) switchButton.Visibility = cameras.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
                }
                finally
                {
                    updatingCameraPicker = false;
                }
            }

            if (cameraPicker.SelectedItem is not UsbCamera selected)
            {
                StopCamera();
                cameraStatus!.Text = Texts.Get("NoCameras");
            }
            else if (reconnect || selected != previous || cameraTask is null)
            {
                StartCamera(selected);
            }
        }
        catch (Exception error)
        {
            cameraStatus!.Text = Texts.Get("CannotListCameras");
            CrashLog.Append(Guid.Empty, "Camera enumeration", error.ToString());
        }
        finally
        {
            refreshingCameras = false;
        }
    }

    private void LeaveCameraMode()
    {
        cameraWanted = false;
        if (cameraWatcher is { } watcher)
        {
            try { watcher.Stop(); }
            catch (InvalidOperationException) { }
            cameraWatcher = null;
        }

        if (mode == BoardMode.Camera) StopCamera();
    }

    private void StartCamera(UsbCamera device)
    {
        StopCamera();
        if (!cameraWanted) return; // closed or hidden meanwhile: the camera stays off
        cameraStatus!.Text = Texts.Get("ConnectingCamera");
        var cancellation = new CancellationTokenSource();
        cameraCancellation = cancellation;
        cameraTask = StreamCameraAsync(device, cancellation.Token);
    }

    private void StopCamera()
    {
        if (cameraCancellation is { } cancellation)
        {
            cancellation.Cancel();
            if (cameraTask is { } task) _ = task.ContinueWith(_ => cancellation.Dispose(), TaskScheduler.Default);
            else cancellation.Dispose();
        }

        cameraCancellation = null;
        cameraTask = null;
        cameraView?.Clear();
        if (freezeButton is not null) freezeButton.IsChecked = false;
        if (keystoneButton is not null) keystoneButton.IsChecked = false;
        SetCameraControls(false);
        UpdateLedButton(null);
    }

    private void SetCameraControls(bool enabled)
    {
        if (focusButton is null) return;
        foreach (var button in new Control?[] { focusButton, rotateButton, captureButton, copyButton, sendButton, adjustButton, freezeButton, keystoneButton })
            if (button is not null) button.IsEnabled = enabled;
        int zoom = cameraView?.Zoom ?? 100;
        var lens = LensZoom();
        zoomIn!.IsEnabled = enabled && (zoom < 400 || lens is { Level: < 1 });
        zoomOut!.IsEnabled = enabled && (zoom > 100 || lens is { Level: > 0 });
        if (zoomLabel is not null)
            zoomLabel.Text = lens is { Level: > 0 } l ? Texts.Format("LensZoomLabel", Math.Round(l.Level * 10), zoom) : zoom + "%";
    }

    /// <summary>
    /// Zoom in: the camera's own (optical) zoom first, if it has one, then the picture is enlarged.
    /// Zoom out: the enlargement goes first, then the lens.
    /// </summary>
    private void ChangeZoom(int direction)
    {
        if (cameraView is null) return;
        bool lensMoved = false;
        if (direction > 0) lensMoved = StepLensZoom(1);
        else if (cameraView.Zoom <= 100) lensMoved = StepLensZoom(-1);
        if (!lensMoved) cameraView.Zoom = Math.Clamp(cameraView.Zoom + 25 * direction, 100, 400);
        cameraView.Invalidate();
        SetCameraControls(cameraView.HasFrame);
    }

    /// <summary>The camera's zoom position from 0 (widest) to 1, or null when it has no zoom of its own.</summary>
    private (MediaDeviceControl Control, double Level)? LensZoom()
    {
        if (cameraController?.Zoom is not { } control) return null;
        try
        {
            var caps = control.Capabilities;
            if (!caps.Supported || caps.Max <= caps.Min) return null;
            double value = control.TryGetValue(out double current) ? current : caps.Min;
            return (control, Math.Clamp((value - caps.Min) / (caps.Max - caps.Min), 0, 1));
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Moves the camera's own zoom a tenth of its range. False when it has none or is at the end.</summary>
    private bool StepLensZoom(int direction)
    {
        if (LensZoom() is not { } lens || (direction > 0 ? lens.Level >= 1 : lens.Level <= 0)) return false;
        try
        {
            var caps = lens.Control.Capabilities;
            double step = Math.Max((caps.Max - caps.Min) / 10, caps.Step > 0 ? caps.Step : 1);
            if (caps.Step > 0) step = Math.Ceiling(step / caps.Step) * caps.Step;
            double current = caps.Min + lens.Level * (caps.Max - caps.Min);
            if (caps.AutoModeSupported) lens.Control.TrySetAuto(false);
            return lens.Control.TrySetValue(Math.Clamp(current + direction * step, caps.Min, caps.Max));
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void UpdateLedButton(bool? enabled)
    {
        if (ledButton is null) return;
        ledButton.Visibility = enabled.HasValue ? Visibility.Visible : Visibility.Collapsed;
        ledButton.IsEnabled = enabled.HasValue;
        ledButton.Label = Texts.Get(enabled == true ? "LedOff" : "LedOn");
    }

    private async Task CaptureCameraAsync()
    {
        // Render right away: the camera keeps streaming while the picker is open.
        using var image = RenderCameraCapture();
        if (image is null) return;
        try
        {
            var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = $"DBoard-{DateTime.Now:yyyyMMdd-HHmmss}" };
            picker.FileTypeChoices.Add("PNG", new List<string> { ".png" });
            picker.FileTypeChoices.Add("JPEG", new List<string> { ".jpg", ".jpeg" });
            var result = await picker.PickSaveFileAsync();
            if (result is null) return;
            bool jpeg = Path.GetExtension(result.Path).ToLowerInvariant() is ".jpg" or ".jpeg";
            await AtomicSaveAsync(result.Path, async temp =>
                await image.SaveAsync(temp, jpeg ? CanvasBitmapFileFormat.Jpeg : CanvasBitmapFileFormat.Png, jpeg ? .92f : 1f));
            cameraStatus!.Text = Texts.Get("CaptureSaved");
        }
        catch (Exception error)
        {
            await ShowErrorAsync(Texts.Format("CaptureFailed", error.Message));
        }
    }

    private async Task CopyCaptureAsync()
    {
        using var image = RenderCameraCapture();
        if (image is null) return;
        try
        {
            var stream = new InMemoryRandomAccessStream();
            await image.SaveAsync(stream, CanvasBitmapFileFormat.Png);
            var package = new DataPackage();
            package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
            Clipboard.SetContent(package);
            Clipboard.Flush(); // keep it after DBoard closes
            cameraStatus!.Text = Texts.Get("CaptureCopied");
        }
        catch (Exception error)
        {
            await ShowErrorAsync(Texts.Format("CaptureFailed", error.Message));
        }
    }

    /// <summary>Puts the capture on the digital board (opening it if needed) as a picture.</summary>
    private async Task SendCaptureToBoardAsync()
    {
        using var image = RenderCameraCapture();
        if (image is null) return;
        try
        {
            await BoardInbox.SendAsync(image);
            // Beside the board already, or asked to stay here: the board picks the picture up by itself
            // (now if it is open, else when it opens).
            if (cameraCompact || !SendOpensBoard)
            {
                cameraStatus!.Text = Texts.Get(cameraCompact ? "SentToBoardOpen" : "SentToBoard");
                return;
            }
            // The board opens, and the camera stays in sight as the small window beside it (it used to vanish).
            if (!await TrayCommands.SendAsync(BoardMode.Touch)) { await ShowErrorAsync(Texts.Get("CannotContactTray")); return; }
            await TrayCommands.SendAsync(TrayCommands.CameraBeside);
        }
        catch (Exception error)
        {
            await ShowErrorAsync(Texts.Format("CaptureFailed", error.Message));
        }
    }

    private static string? ReadCameraPreference(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(CameraPreferenceKey);
            return key?.GetValue(name) as string;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private static void WriteCameraPreference(string name, string value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(CameraPreferenceKey);
            key.SetValue(name, value);
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }
    }
}
