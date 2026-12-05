using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.UI;

namespace DBoard;

public sealed partial class MainWindow
{
    private ComboBox? cameraPicker;
    private TextBlock? cameraStatus;
    private Image? cameraImage;
    private Grid? cameraFrameHost;
    private AppBarButton? focusButton, ledButton, rotateButton, captureButton, zoomIn, zoomOut;
    private TextBlock? zoomLabel;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? cameraDeviceTimer;
    private readonly SemaphoreSlim cameraGate = new(1);
    private UsbCamera[] cameras = [];
    private bool updatingCameraPicker;
    private bool refreshingCameras;
    private CancellationTokenSource? cameraCancellation;
    private Task? cameraTask;
    private int focusRequested, ledToggleRequested;
    private int zoom = 100, rotation;
    private SoftwareBitmap? lastFrame;
    private SoftwareBitmapSource? previewSource;

    private void BuildCamera()
    {
        cameraPicker = AddPicker("ConnectedCameras",Array.Empty<UsbCamera>(),-1,picker =>
        {
            if (!updatingCameraPicker && picker.SelectedItem is UsbCamera device) StartCamera(device);
        },240);
        cameraPicker.DisplayMemberPath = "Name";
        AddButton("Reconnect","\uE72C",() => _ = RefreshCamerasAsync(true));
        zoomOut = AddButton("ZoomOut","\uE71F",() => ChangeZoom(-1));
        zoomLabel = new TextBlock {Text="100%",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,8,0)};
        Toolbar.PrimaryCommands.Add(new AppBarElementContainer {Content=zoomLabel});
        zoomIn = AddButton("ZoomIn","\uE8A3",() => ChangeZoom(1));
        focusButton = AddButton("AutoFocus","\uE722",() => Interlocked.Exchange(ref focusRequested,1));
        ledButton = AddButton("LedOn","\uE706",() =>
        {
            ledButton!.IsEnabled = false;
            Interlocked.Exchange(ref ledToggleRequested,1);
        });
        ledButton.Visibility = Visibility.Collapsed;
        rotateButton = AddButton("Rotate","\uE7AD",() => { rotation = (rotation+90)%360; RenderCameraFrame(); });
        captureButton = AddButton("Capture","\uE722",() => _ = CaptureCameraAsync());
        var panel = new Grid();
        panel.RowDefinitions.Add(new RowDefinition());
        panel.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
        cameraFrameHost = new Grid { Background=new SolidColorBrush(Color.FromArgb(255,20,20,20)),RequestedTheme=ElementTheme.Dark };
        cameraFrameHost.SizeChanged += (_, _) =>
        {
            cameraFrameHost.Clip = new RectangleGeometry {Rect=new Rect(0,0,cameraFrameHost.ActualWidth,cameraFrameHost.ActualHeight)};
        };
        cameraImage = new Image {Stretch=Stretch.Uniform,RenderTransformOrigin=new Windows.Foundation.Point(.5,.5)};
        cameraFrameHost.Children.Add(cameraImage);
        panel.Children.Add(cameraFrameHost);
        cameraStatus = new TextBlock {Text=Texts.Get("NoCameras"),Margin=new Thickness(0,10,0,0),TextWrapping=TextWrapping.Wrap};
        Grid.SetRow(cameraStatus,1);
        panel.Children.Add(cameraStatus);
        Body.Children.Add(panel);
        cameraDeviceTimer = DispatcherQueue.CreateTimer();
        cameraDeviceTimer.Interval = TimeSpan.FromSeconds(2);
        cameraDeviceTimer.Tick += (_, _) => _ = RefreshCamerasAsync();
        SetCameraControls(false);
    }

    private void StartCameraMode()
    {
        cameraDeviceTimer!.Start();
        _ = RefreshCamerasAsync(true);
    }

    private async Task RefreshCamerasAsync(bool reconnect=false)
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
                }
                finally { updatingCameraPicker = false; }
            }
            if (cameraPicker.SelectedItem is not UsbCamera selected)
            {
                StopCamera();
                cameraStatus!.Text = Texts.Get("NoCameras");
            }
            else if (reconnect || selected != previous) StartCamera(selected);
        }
        catch (Exception error)
        {
            cameraStatus!.Text = Texts.Get("CannotListCameras");
            CrashLog.Append(Guid.Empty,"Camera enumeration",error.ToString());
        }
        finally { refreshingCameras = false; }
    }

    private void LeaveCameraMode()
    {
        cameraDeviceTimer?.Stop();
        if (mode == BoardMode.Camera) StopCamera();
    }

    private void StartCamera(UsbCamera device)
    {
        StopCamera();
        cameraStatus!.Text = Texts.Get("ConnectingCamera");
        var cancellation = new CancellationTokenSource();
        cameraCancellation = cancellation;
        cameraTask = StreamCameraAsync(device,cancellation.Token);
    }

    private void StopCamera()
    {
        if (cameraCancellation is {} cancellation)
        {
            cancellation.Cancel();
            if (cameraTask is {} task) _ = task.ContinueWith(_ => cancellation.Dispose(),TaskScheduler.Default);
            else cancellation.Dispose();
        }
        cameraCancellation = null;
        cameraTask = null;
        lastFrame?.Dispose();
        lastFrame = null;
        if (cameraImage is not null) cameraImage.Source = null;
        previewSource?.Dispose();
        previewSource = null;
        Interlocked.Exchange(ref focusRequested,0);
        Interlocked.Exchange(ref ledToggleRequested,0);
        SetCameraControls(false);
        UpdateLedButton(null);
    }

    private void SetCameraControls(bool enabled)
    {
        if (focusButton is null) return;
        focusButton.IsEnabled = rotateButton!.IsEnabled = captureButton!.IsEnabled = enabled;
        zoomIn!.IsEnabled = enabled && zoom < 400;
        zoomOut!.IsEnabled = enabled && zoom > 100;
    }

    private void ChangeZoom(int direction)
    {
        zoom = Math.Clamp(zoom+25*direction,100,400);
        zoomLabel!.Text = zoom+"%";
        RenderCameraFrame();
        SetCameraControls(lastFrame is not null);
    }

    private void RenderCameraFrame()
    {
        if (cameraImage is null) return;
        cameraImage.RenderTransform = new CompositeTransform {Rotation=rotation,ScaleX=zoom/100d,ScaleY=zoom/100d};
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
        if (lastFrame is null) return;
        // Snapshot before the picker awaits: camera streaming continues while it is open.
        using var snapshot = SoftwareBitmap.Copy(lastFrame);
        int capturedZoom = zoom, capturedRotation = rotation;
        try
        {
            var picker = new FileSavePicker(AppWindow.Id) {SuggestedFileName=$"DBoard-{DateTime.Now:yyyyMMdd-HHmmss}"};
            picker.FileTypeChoices.Add("PNG",new List<string> {".png"});
            var result = await picker.PickSaveFileAsync();
            if (result is null) return;
            await AtomicSaveAsync(result.Path, async temp =>
            {
                using var image = CanvasBitmap.CreateFromSoftwareBitmap(CanvasDevice.GetSharedDevice(),snapshot);
                float w = image.SizeInPixels.Width*100f/capturedZoom, h = image.SizeInPixels.Height*100f/capturedZoom;
                bool sideways = capturedRotation is 90 or 270;
                using var target = new CanvasRenderTarget(image.Device,sideways?h:w,sideways?w:h,96);
                using (var drawing = target.CreateDrawingSession())
                {
                    drawing.Transform = Matrix3x2.CreateTranslation(-w/2,-h/2) *
                        Matrix3x2.CreateRotation(capturedRotation*MathF.PI/180) *
                        Matrix3x2.CreateTranslation((float)target.Size.Width/2,(float)target.Size.Height/2);
                    drawing.DrawImage(image,new Rect(0,0,w,h),new Rect((image.Size.Width-w)/2,(image.Size.Height-h)/2,w,h));
                }
                await target.SaveAsync(temp,CanvasBitmapFileFormat.Png);
            });
            cameraStatus!.Text = Texts.Get("CaptureSaved");
        }
        catch (Exception error) { await ShowErrorAsync(Texts.Format("CaptureFailed",error.Message)); }
    }
}
