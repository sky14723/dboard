using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.Devices;
using Windows.Media.MediaProperties;

namespace DBoard;

public sealed partial class MainWindow
{
    private async Task StreamCameraAsync(UsbCamera device,CancellationToken token)
    {
        try
        {
            await cameraGate.WaitAsync(token);
            try
            {
                using var capture = new MediaCapture();
                await capture.InitializeAsync(new MediaCaptureInitializationSettings
                {
                    VideoDeviceId=device.Path,StreamingCaptureMode=StreamingCaptureMode.Video,
                    SharingMode=MediaCaptureSharingMode.ExclusiveControl,MemoryPreference=MediaCaptureMemoryPreference.Cpu
                });
                token.ThrowIfCancellationRequested();
                var source = capture.FrameSources.Values
                    .Where(s => s.Info.SourceKind == MediaFrameSourceKind.Color)
                    .OrderByDescending(s => s.Info.MediaStreamType == MediaStreamType.VideoPreview).FirstOrDefault()
                    ?? throw new IOException(Texts.Get("NoFrames"));
                using var reader = await capture.CreateFrameReaderAsync(source,MediaEncodingSubtypes.Bgra8);
                reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
                if (await reader.StartAsync() != MediaFrameReaderStartStatus.Success) throw new IOException(Texts.Get("CannotOpenCamera"));
                try { await ReadCameraFramesAsync(reader,capture.VideoDeviceController,token); }
                finally { await reader.StopAsync(); }
            }
            finally { cameraGate.Release(); }
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (token.IsCancellationRequested) return;
            StopCamera();
            cameraStatus!.Text = error is IOException ? error.Message : Texts.Get("CameraStartError");
            CrashLog.Append(Guid.Empty,"Camera",error.ToString());
        }
    }

    private async Task ReadCameraFramesAsync(MediaFrameReader reader,VideoDeviceController controller,CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(33));
        long lastFrameAt = Environment.TickCount64;
        long nextLedRefresh = 0;
        bool received = false;
        while (await timer.WaitForNextTickAsync(token))
        {
            long now = Environment.TickCount64;
            if (Interlocked.Exchange(ref focusRequested,0) == 1)
            {
                bool focused = false;
                try
                {
                    focused = controller.Focus.TrySetAuto(true);
                    if (!focused && controller.FocusControl.Supported) { await controller.FocusControl.FocusAsync(); focused = true; }
                }
                catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException) { }
                token.ThrowIfCancellationRequested();
                cameraStatus!.Text = Texts.Get(focused ? "AutoFocusDone" : "AutoFocusUnsupported");
            }
            bool toggle = Interlocked.Exchange(ref ledToggleRequested,0) == 1;
            if (toggle || now >= nextLedRefresh)
            {
                var led = ReadOrToggleLed(controller,toggle);
                UpdateLedButton(led);
                if (toggle && !led.HasValue) cameraStatus!.Text = Texts.Get("CannotChangeLed");
                nextLedRefresh = now+500;
            }
            using var frame = reader.TryAcquireLatestFrame();
            using var bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (bitmap is null)
            {
                if (now-lastFrameAt > 3500) throw new IOException(Texts.Get("CameraDisconnected"));
                continue;
            }
            // Reuse one native image source; only retain the latest frame for PNG capture.
            var preview = SoftwareBitmap.Convert(bitmap,BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied);
            try
            {
                previewSource ??= new SoftwareBitmapSource();
                await previewSource.SetBitmapAsync(preview);
                token.ThrowIfCancellationRequested();
                lastFrame?.Dispose();
                lastFrame = preview;
                preview = null;
                cameraImage!.Source = previewSource;
                RenderCameraFrame();
                if (!received)
                {
                    SetCameraControls(true);
                    cameraStatus!.Text = Texts.Get("CameraConnected");
                    received = true;
                }
                lastFrameAt = now;
            }
            finally { preview?.Dispose(); }
        }
    }

    private static bool? ReadOrToggleLed(VideoDeviceController controller,bool toggle)
    {
        try
        {
            var torch = controller.TorchControl;
            if (!torch.Supported) return null;
            if (toggle) torch.Enabled = !torch.Enabled;
            return torch.Enabled;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        { return null; }
    }
}
