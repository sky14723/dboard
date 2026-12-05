using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.Devices;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace DBoard;

public partial class MainWindow
{
    private async Task<bool> TryStreamWithWindowsCamera(UsbCamera camera, CancellationToken token)
    {
        try
        {
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            token.ThrowIfCancellationRequested();
            var device = devices.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, camera.Path, StringComparison.OrdinalIgnoreCase));
            if (device is null)
            {
                var matches = devices.Where(candidate => string.Equals(DeviceInterface(candidate.Id),
                    DeviceInterface(camera.Path), StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if (matches.Length == 1)
                    device = matches[0];
            }
            if (device is null)
                return false;

            using var capture = new MediaCapture();
            await capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                VideoDeviceId = device.Id,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                SharingMode = MediaCaptureSharingMode.ExclusiveControl,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu
            });
            token.ThrowIfCancellationRequested();

            var source = capture.FrameSources.Values
                .Where(candidate => candidate.Info.SourceKind == MediaFrameSourceKind.Color)
                .OrderByDescending(candidate => candidate.Info.MediaStreamType == MediaStreamType.VideoPreview)
                .FirstOrDefault();
            if (source is null)
                return false;

            using var reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
            reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
            if (await reader.StartAsync() != MediaFrameReaderStartStatus.Success)
                return false;

            try
            {
                var controller = capture.VideoDeviceController;
                return await Task.Run(() => ReadWindowsCameraFrames(reader, controller, token), token);
            }
            finally
            {
                await reader.StopAsync();
            }
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            UpdateLedButton(null);
            lastFrame = null;
            CameraImage.Source = null;
            SetCameraControls(false);
            CameraStatus.Text = Texts.Get("ConnectingCamera");
            return false;
        }
    }

    private async Task<bool> ReadWindowsCameraFrames(MediaFrameReader reader, VideoDeviceController controller,
        CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(33));
        long lastFrameAt = Environment.TickCount64;
        long nextLedRefresh = 0;
        bool receivedFrame = false;
        byte[] pixels = [];
        Windows.Storage.Streams.Buffer? buffer = null;
        while (await timer.WaitForNextTickAsync(token))
        {
            long now = Environment.TickCount64;
            if (Interlocked.Exchange(ref focusRequested, 0) == 1)
            {
                bool focused;
                try
                {
                    focused = controller.Focus.TrySetAuto(true);
                    if (!focused && controller.FocusControl.Supported)
                    {
                        await controller.FocusControl.FocusAsync();
                        focused = true;
                    }
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    focused = false;
                }
                await ReportCamera(focused ? Texts.Get("AutoFocusDone")
                    : Texts.Get("AutoFocusUnsupported"), token);
            }

            bool toggleLed = Interlocked.Exchange(ref ledToggleRequested, 0) == 1;
            if (receivedFrame && (toggleLed || now >= nextLedRefresh))
            {
                bool? led = ReadOrToggleLed(controller, toggleLed);
                await Dispatcher.InvokeAsync(() => UpdateLedButton(led), DispatcherPriority.Background, token);
                if (toggleLed && !led.HasValue)
                    await ReportCamera(Texts.Get("CannotChangeLed"), token);
                nextLedRefresh = now + 500;
            }

            using var frame = reader.TryAcquireLatestFrame();
            using var bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (bitmap is null)
            {
                if (now - lastFrameAt >= 3500)
                    throw new IOException(Texts.Get("NoFrames"));
                continue;
            }

            // Keep the existing DirectShow preview for cameras without a Windows torch control.
            if (!receivedFrame)
            {
                if (ReadOrToggleLed(controller, toggle: false) is not bool led)
                    return false;
                await Dispatcher.InvokeAsync(() => UpdateLedButton(led), DispatcherPriority.Background, token);
                nextLedRefresh = now + 500;
            }

            int width = bitmap.PixelWidth;
            int height = bitmap.PixelHeight;
            int stride = checked(width * 4);
            int length = checked(stride * height);
            if (pixels.Length != length)
            {
                pixels = new byte[length];
                buffer = new Windows.Storage.Streams.Buffer((uint)length);
            }
            buffer!.Length = (uint)length;
            bitmap.CopyToBuffer(buffer);
            using (var data = DataReader.FromBuffer(buffer))
                data.ReadBytes(pixels);

            var preview = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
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
            }, DispatcherPriority.Background, token);
            receivedFrame = true;
            lastFrameAt = now;
        }
        return true;
    }

    private static string DeviceInterface(string path)
    {
        int separator = path.IndexOf("#{", StringComparison.Ordinal);
        return separator < 0 ? path : path[..separator];
    }

    private static bool? ReadOrToggleLed(VideoDeviceController controller, bool toggle)
    {
        try
        {
            var torch = controller.TorchControl;
            if (!torch.Supported)
                return null;
            if (toggle)
                torch.Enabled = !torch.Enabled;
            return torch.Enabled;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException
            or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    private void UpdateLedButton(bool? enabled)
    {
        LedButton.Visibility = VisibilityFor(enabled.HasValue);
        LedButton.IsEnabled = enabled.HasValue;
        LedButton.Content = enabled == true ? Texts.Get("LedOff") : Texts.Get("LedOn");
    }

    private void ToggleCameraLed(object sender, RoutedEventArgs e)
    {
        LedButton.IsEnabled = false;
        Interlocked.Exchange(ref ledToggleRequested, 1);
    }
}
