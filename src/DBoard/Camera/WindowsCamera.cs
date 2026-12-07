using Microsoft.Graphics.Canvas;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.Devices;

namespace DBoard;

/// <summary>
/// The camera stream (Windows MediaCapture). Frames are asked for on the GPU and drawn by Win2D
/// without a trip through main memory; if the GPU frames can't be used on this PC, the stream
/// restarts once with frames in main memory.
/// </summary>
public sealed partial class MainWindow
{
    private sealed class UseCpuFramesException : Exception { }
    /// <summary>The picked size is MJPEG: decode it in software instead of on the graphics chip.</summary>
    private sealed class DecodeMjpegOnCpuException : Exception { }

    private static bool cpuFramesOnly;
    private VideoDeviceController? cameraController;

    private async Task StreamCameraAsync(UsbCamera device, CancellationToken token)
    {
        try
        {
            await cameraGate.WaitAsync(token);
            try
            {
                bool mjpegOnCpu = false;
                while (true)
                {
                    try
                    {
                        await RunCameraAsync(device, mjpegOnCpu, token);
                        return;
                    }
                    catch (UseCpuFramesException) when (!cpuFramesOnly)
                    {
                        cpuFramesOnly = true;
                    }
                    catch (DecodeMjpegOnCpuException) when (!mjpegOnCpu)
                    {
                        mjpegOnCpu = true;
                    }
                }
            }
            finally
            {
                cameraController = null;
                cameraGate.Release();
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (token.IsCancellationRequested) return;
            StopCamera();
            cameraStatus!.Text = error is IOException ? error.Message : Texts.Get("CameraStartError");
            CrashLog.Append(Guid.Empty, "Camera", error.ToString());
        }
    }

    private async Task RunCameraAsync(UsbCamera device, bool mjpegOnCpu, CancellationToken token)
    {
        bool cpuFrames = cpuFramesOnly || mjpegOnCpu;
        using var capture = new MediaCapture();
        await capture.InitializeAsync(new MediaCaptureInitializationSettings
        {
            VideoDeviceId = device.Path,
            StreamingCaptureMode = StreamingCaptureMode.Video,
            SharingMode = MediaCaptureSharingMode.ExclusiveControl,
            MemoryPreference = cpuFrames ? MediaCaptureMemoryPreference.Cpu : MediaCaptureMemoryPreference.Auto,
        });
        token.ThrowIfCancellationRequested();
        var source = capture.FrameSources.Values
            .Where(CameraDevices.IsColorVideo)
            .OrderByDescending(CameraDevices.IsPreview)
            .FirstOrDefault()
            ?? throw new IOException(Texts.Get("NoFrames"));

        // Resolution: the one picked (or remembered), else Full HD if the camera has it.
        var formats = CameraDevices.Formats(source);
        var format = CameraDevices.Choose(formats, cameraFormatKey);
        ShowCameraFormats(formats, format);
        // Big sizes usually come only as MJPEG. Some graphics chips' MJPEG decoders leave grey stripes
        // across the picture, so MJPEG is decoded in software (frames in main memory) instead.
        if (format is not null && !cpuFrames && CameraDevices.IsMjpeg(format)) throw new DecodeMjpegOnCpuException();
        if (format is not null)
        {
            try { await source.SetFormatAsync(format.Format); }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or ArgumentException)
            {
                CrashLog.Append(Guid.Empty, "Camera format", CameraDevices.Describe(format) + "\n" + error);
            }
        }

        token.ThrowIfCancellationRequested();
        cameraController = capture.VideoDeviceController;
        ShowCameraAdjustments(cameraController);

        using var reader = await capture.CreateFrameReaderAsync(source, CameraDevices.Bgra8);
        reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
        int queued = 0;
        Exception? frameError = null;
        bool received = false;
        long lastFrameAt = Environment.TickCount64;

        // Frames arrive on a background thread; only the newest one is shown, on the UI thread.
        reader.FrameArrived += (_, _) =>
        {
            if (Interlocked.Exchange(ref queued, 1) == 1) return;
            if (!DispatcherQueue.TryEnqueue(() =>
            {
                Volatile.Write(ref queued, 0);
                if (token.IsCancellationRequested) return;
                try
                {
                    using var frame = reader.TryAcquireLatestFrame();
                    if (frame?.VideoMediaFrame is not { } video || !ShowFrame(video, cpuFrames)) return;
                    lastFrameAt = Environment.TickCount64;
                    if (received) return;
                    received = true;
                    SetCameraControls(true);
                    cameraStatus!.Text = Texts.Get("CameraConnected");
                }
                catch (Exception error)
                {
                    frameError ??= error;
                }
            }))
            {
                Volatile.Write(ref queued, 0);
            }
        };

        if (await reader.StartAsync() != MediaFrameReaderStartStatus.Success) throw new IOException(Texts.Get("CannotOpenCamera"));
        try
        {
            while (true)
            {
                await Task.Delay(500, token);
                if (frameError is { } error) throw error;
                RefreshLed(toggle: false);
                if (Environment.TickCount64 - lastFrameAt > 3500 && !cameraView!.Frozen) throw new IOException(Texts.Get("CameraDisconnected"));
            }
        }
        finally
        {
            cameraController = null;
            await reader.StopAsync();
        }
    }

    /// <summary>Hands a frame to the view. False when there was no picture in it.</summary>
    private bool ShowFrame(VideoMediaFrame video, bool cpuFrames)
    {
        var device = CanvasDevice.GetSharedDevice();
        if (video.Direct3DSurface is { } surface && !cpuFrames)
        {
            try
            {
                // The reader reuses its surfaces: copy into a texture of our own on the GPU.
                using var wrapped = CanvasBitmap.CreateFromDirect3D11Surface(device, surface);
                var size = wrapped.SizeInPixels;
                var copy = new CanvasRenderTarget(device, size.Width, size.Height, 96);
                using (var drawing = copy.CreateDrawingSession()) drawing.DrawImage(wrapped);
                cameraView!.SetFrame(copy);
                return true;
            }
            catch (Exception error)
            {
                // E.g. the frame lives on another graphics adapter: use frames in main memory from now on.
                CrashLog.Append(Guid.Empty, "Camera GPU frames", error.ToString());
                throw new UseCpuFramesException();
            }
        }

        if (video.SoftwareBitmap is not { } bitmap) return false;
        using var premultiplied = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        if (HasBrokenStripe(premultiplied))
        {
            // A damaged MJPEG frame: keep showing the last good one. If every frame looks damaged the
            // picture itself is probably a flat grey scene, so it is shown after a few tries.
            if (++brokenFrames <= 6) return true;
        }
        brokenFrames = 0;
        cameraView!.SetFrame(CanvasBitmap.CreateFromSoftwareBitmap(device, premultiplied));
        return true;
    }

    private int brokenFrames;
    private byte[]? framePixels;

    /// <summary>
    /// True when the frame has a full-width band of flat mid-grey: what a decoder leaves where a
    /// damaged MJPEG frame lost data (it fills missing 8 or 16 pixel tall block rows with grey).
    /// </summary>
    private bool HasBrokenStripe(SoftwareBitmap bitmap)
    {
        int width = bitmap.PixelWidth, height = bitmap.PixelHeight, length = width * height * 4;
        if (width < 64 || height < 64) return false;
        if (framePixels?.Length != length) framePixels = new byte[length];
        bitmap.CopyToBuffer(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(framePixels));
        const int samples = 24;
        int run = 0;
        for (int y = 0; y < height; y++)
        {
            // Most of the row (a damaged band can start part-way across) is one flat grey.
            int row = y * width * 4, low = 255, high = 0, grey = 0;
            for (int i = 0; i < samples; i++)
            {
                int x = Math.Min(width * (2 + i * 96 / (samples - 1)) / 100, width - 1);
                int at = row + x * 4;
                int b = framePixels[at], g = framePixels[at + 1], r = framePixels[at + 2];
                if (Math.Abs(b - g) > 3 || Math.Abs(r - g) > 3 || g is < 96 or > 160) continue;
                grey++;
                low = Math.Min(low, g);
                high = Math.Max(high, g);
            }
            run = grey >= samples * 3 / 4 && high - low <= 3 ? run + 1 : 0;
            if (run >= 4) return true;
        }
        return false;
    }

    private void RefreshLed(bool toggle)
    {
        if (cameraController is not { } controller) return;
        var led = ReadOrToggleLed(controller, toggle);
        UpdateLedButton(led);
        if (toggle && !led.HasValue) cameraStatus!.Text = Texts.Get("CannotChangeLed");
    }

    private async Task FocusCameraAsync()
    {
        if (cameraController is not { } controller) return;
        bool focused = false;
        try
        {
            focused = controller.Focus.TrySetAuto(true);
            if (!focused && controller.FocusControl.Supported)
            {
                await controller.FocusControl.FocusAsync();
                focused = true;
            }
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
        {
        }

        cameraStatus!.Text = Texts.Get(focused ? "AutoFocusDone" : "AutoFocusUnsupported");
    }

    private static bool? ReadOrToggleLed(VideoDeviceController controller, bool toggle)
    {
        try
        {
            var torch = controller.TorchControl;
            if (!torch.Supported) return null;
            if (toggle) torch.Enabled = !torch.Enabled;
            return torch.Enabled;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }
}
