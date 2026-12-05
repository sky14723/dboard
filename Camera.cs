using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using OpenCvSharp;

namespace DBoard;

public partial class MainWindow
{
    private readonly SemaphoreSlim cameraGate = new(1);
    private readonly DispatcherTimer cameraDeviceTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private UsbCamera[] cameras = [];
    private bool updatingCameraPicker;
    private CancellationTokenSource? cameraCancellation;
    private Task? cameraTask;
    private int focusRequested;
    private int ledToggleRequested;
    private int zoom = 100;
    private int rotation;
    private BitmapSource? lastFrame;

    private void SelectCamera(object sender, SelectionChangedEventArgs e)
    {
        if (ready && mode == BoardMode.Camera && !updatingCameraPicker && CameraPicker.SelectedItem is UsbCamera camera)
            StartCamera(camera);
    }

    private void ReconnectCamera(object sender, RoutedEventArgs e) => RefreshCameras(reconnect: true);

    private void RefreshCameras(bool reconnect = false)
    {
        UsbCamera[] connected;
        try
        {
            connected = CameraDevices.FindUsbCameras();
        }
        catch (COMException)
        {
            if (reconnect || cameras.Length == 0)
                CameraStatus.Text = Texts.Get("CannotListCameras");
            return;
        }

        var previous = CameraPicker.SelectedItem as UsbCamera;
        if (!cameras.SequenceEqual(connected))
        {
            cameras = connected;
            updatingCameraPicker = true;
            try
            {
                CameraPicker.ItemsSource = cameras;
                CameraPicker.SelectedItem = cameras.FirstOrDefault(camera =>
                    string.Equals(camera.Path, previous?.Path, StringComparison.OrdinalIgnoreCase))
                    ?? cameras.FirstOrDefault();
                CameraPicker.IsEnabled = cameras.Length > 0;
            }
            finally
            {
                updatingCameraPicker = false;
            }
        }

        if (CameraPicker.SelectedItem is not UsbCamera selected)
        {
            if (previous is not null || reconnect)
                StopCamera();
            CameraStatus.Text = Texts.Get("NoCameras");
        }
        else if (reconnect || selected != previous)
        {
            StartCamera(selected);
        }
    }

    private void LeaveCameraMode()
    {
        cameraDeviceTimer.Stop();
        StopCamera();
    }

    private void StartCamera(UsbCamera camera)
    {
        StopCamera();
        CameraStatus.Text = Texts.Get("ConnectingCamera");
        var cancellation = new CancellationTokenSource();
        cameraCancellation = cancellation;
        cameraTask = StreamCamera(camera, cancellation.Token);
    }

    private void StopCamera()
    {
        if (cameraCancellation is { } cancellation)
        {
            cancellation.Cancel();
            if (cameraTask is { } task)
                _ = task.ContinueWith(_ => cancellation.Dispose(), TaskScheduler.Default);
            else
                cancellation.Dispose();
        }

        cameraCancellation = null;
        cameraTask = null;
        Interlocked.Exchange(ref focusRequested, 0);
        Interlocked.Exchange(ref ledToggleRequested, 0);
        UpdateLedButton(null);
        lastFrame = null;
        CameraImage.Source = null;
        SetCameraControls(false);
    }

    private async Task StreamCamera(UsbCamera camera, CancellationToken token)
    {
        try
        {
            await cameraGate.WaitAsync(token);
            try
            {
                if (await TryStreamWithWindowsCamera(camera, token))
                    return;
                token.ThrowIfCancellationRequested();
                await Task.Run(() => StreamWithDirectShow(camera.CaptureIndex, token), token);
            }
            finally
            {
                cameraGate.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            try
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested)
                        return;

                    lastFrame = null;
                    CameraImage.Source = null;
                    SetCameraControls(false);
                    UpdateLedButton(null);
                    CameraStatus.Text = error is IOException
                        ? error.Message : Texts.Get("CameraStartError");
                }, cancellationToken: token, priority: DispatcherPriority.Background);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
        }
    }

    private async Task StreamWithDirectShow(int index, CancellationToken token)
    {
        using var capture = new VideoCapture(index, VideoCaptureAPIs.DSHOW);
        using var frame = new Mat();
        using var converted = new Mat();
        int missingFrames = 0;
        bool receivedFrame = false;

        if (!capture.IsOpened())
        {
            await ReportCamera(Texts.Get("CannotOpenCamera"), token);
            return;
        }

        while (!token.IsCancellationRequested)
        {
            if (Interlocked.Exchange(ref focusRequested, 0) == 1)
            {
                bool supported = capture.Set(VideoCaptureProperties.AutoFocus, 1);
                await ReportCamera(supported ? Texts.Get("AutoFocusOn") : Texts.Get("AutoFocusUnsupported"), token);
            }

            if (!capture.Read(frame) || frame.Empty())
            {
                if (++missingFrames >= 30)
                    throw new IOException(Texts.Get("CameraDisconnected"));
                await Task.Delay(50, token);
                continue;
            }

            missingFrames = 0;
            Mat image = frame;
            if (frame.Channels() != 3)
            {
                Cv2.CvtColor(frame, converted, frame.Channels() == 4
                    ? ColorConversionCodes.BGRA2BGR : ColorConversionCodes.GRAY2BGR);
                image = converted;
            }

            int stride = checked((int)image.Step());
            var preview = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Bgr24,
                null, image.Data, checked(stride * image.Height), stride);
            preview.Freeze();

            await Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested)
                    return;

                lastFrame = preview;
                RenderCameraFrame();
                SetCameraControls(true);
                if (!receivedFrame)
                    CameraStatus.Text = Texts.Get("CameraConnected");
            }, cancellationToken: token, priority: System.Windows.Threading.DispatcherPriority.Background);
            receivedFrame = true;
        }
    }

    private async Task ReportCamera(string status, CancellationToken token)
    {
        await Dispatcher.InvokeAsync(() =>
        {
            if (!token.IsCancellationRequested)
                CameraStatus.Text = status;
        }, cancellationToken: token, priority: System.Windows.Threading.DispatcherPriority.Background);
    }

    private void SetCameraControls(bool connected)
    {
        FocusButton.IsEnabled = RotateButton.IsEnabled = CaptureButton.IsEnabled = connected;
        ZoomIn.IsEnabled = connected && zoom < 400;
        ZoomOut.IsEnabled = connected && zoom > 100;
    }

    private void ChangeZoom(object sender, RoutedEventArgs e)
    {
        int direction = int.Parse((string)((Button)sender).Tag);
        zoom = Math.Clamp(zoom + 25 * direction, 100, 400);
        ZoomValue.Text = $"{zoom}%";
        RenderCameraFrame();
        SetCameraControls(lastFrame is not null);
    }

    private void AutoFocus(object sender, RoutedEventArgs e) => Interlocked.Exchange(ref focusRequested, 1);

    private void RotateCamera(object sender, RoutedEventArgs e)
    {
        rotation = (rotation + 90) % 360;
        RenderCameraFrame();
    }

    private void RenderCameraFrame()
    {
        if (lastFrame is not { } frame)
            return;

        if (zoom > 100)
        {
            int width = Math.Max(1, frame.PixelWidth * 100 / zoom);
            int height = Math.Max(1, frame.PixelHeight * 100 / zoom);
            frame = new CroppedBitmap(frame, new Int32Rect((frame.PixelWidth - width) / 2,
                (frame.PixelHeight - height) / 2, width, height));
        }

        if (rotation != 0)
            frame = new TransformedBitmap(frame, new RotateTransform(rotation));
        CameraImage.Source = frame;
    }

    private void CaptureCamera(object sender, RoutedEventArgs e)
    {
        if (CameraImage.Source is not BitmapSource source)
            return;

        var dialog = new SaveFileDialog
        {
            Title = Texts.Get("SaveCaptureTitle"),
            Filter = Texts.Get("PngFilter"),
            DefaultExt = ".png",
            FileName = $"DBoard-{DateTime.Now:yyyyMMdd-HHmmss}.png"
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var file = File.Create(dialog.FileName);
            encoder.Save(file);
            CameraStatus.Text = Texts.Get("CaptureSaved");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            CameraStatus.Text = Texts.Format("CaptureFailed", error.Message);
        }
    }
}
