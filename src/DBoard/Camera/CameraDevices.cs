using Windows.Devices.Enumeration;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace DBoard;

internal sealed record UsbCamera(string Path, string Name)
{
    // The picker shows ToString: DisplayMemberPath needs reflection, which Native AOT leaves out (the box was empty).
    public override string ToString() => Name;
}

/// <summary>One picture size and frame rate the camera offers.</summary>
internal sealed record CameraFormat(uint Width, uint Height, double Fps, string Subtype, MediaFrameFormat Format)
{
    /// <summary>Remembered between runs, e.g. "1920x1080@30".</summary>
    public string Key => $"{Width}x{Height}@{Math.Round(Fps)}";
    public override string ToString() => $"{Width} × {Height} · {Math.Round(Fps)} fps";
}

internal static class CameraDevices
{
    public static async Task<UsbCamera[]> FindUsbCamerasAsync()
    {
        var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
        return devices.Where(IsUsb).Select(device => new UsbCamera(device.Id, device.Name)).ToArray();
    }

    private static bool IsUsb(DeviceInformation device) => device.Id.Contains("usb#", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Watches cameras being plugged in and out (instead of asking Windows every few seconds).
    /// <paramref name="changed"/> runs on a background thread.
    /// </summary>
    public static DeviceWatcher Watch(Action changed)
    {
        var watcher = DeviceInformation.CreateWatcher(DeviceClass.VideoCapture);
        bool ready = false;
        watcher.Added += (_, device) => { if (ready && IsUsb(device)) changed(); };
        watcher.Removed += (_, _) => { if (ready) changed(); };
        watcher.Updated += (_, _) => { if (ready) changed(); };
        watcher.EnumerationCompleted += (_, _) => ready = true;
        watcher.Start();
        return watcher;
    }

    /// <summary>
    /// The sizes and frame rates a camera source offers, one entry each (the best pixel format kept),
    /// largest first.
    /// </summary>
    public static List<CameraFormat> Formats(MediaFrameSource source)
    {
        static int Rank(string subtype) => subtype.ToUpperInvariant() switch
        {
            "NV12" => 0, "YUY2" => 1, "MJPG" => 2, _ => 3,
        };

        return source.SupportedFormats
            .Where(f => f.VideoFormat is not null && f.VideoFormat.Width > 0 && f.VideoFormat.Height > 0 && f.FrameRate is { Denominator: > 0 })
            .Select(f => new CameraFormat(f.VideoFormat.Width, f.VideoFormat.Height, (double)f.FrameRate.Numerator / f.FrameRate.Denominator, f.Subtype ?? "", f))
            .GroupBy(f => f.Key)
            .Select(g => g.OrderBy(f => Rank(f.Subtype)).First())
            .OrderByDescending(f => (long)f.Width * f.Height)
            .ThenByDescending(f => f.Fps)
            .ToList();
    }

    /// <summary>The remembered format, or a sensible default: Full HD at 24 fps or more if offered.</summary>
    public static CameraFormat? Choose(List<CameraFormat> formats, string? remembered)
    {
        if (formats.Count == 0) return null;
        if (remembered is not null && formats.FirstOrDefault(f => f.Key == remembered) is { } saved) return saved;
        return formats.FirstOrDefault(f => f.Width <= 1920 && f.Height <= 1080 && f.Fps >= 24)
            ?? formats.FirstOrDefault(f => f.Fps >= 24)
            ?? formats[0];
    }

    /// <summary>For subtype checks in tests and logs.</summary>
    public static string Describe(CameraFormat format) => $"{format.Key} {format.Subtype}";

    internal static bool IsColorVideo(MediaFrameSource source) => source.Info.SourceKind == MediaFrameSourceKind.Color;
    internal static bool IsPreview(MediaFrameSource source) => source.Info.MediaStreamType == Windows.Media.Capture.MediaStreamType.VideoPreview;
    internal static bool IsMjpeg(CameraFormat format) => format.Subtype.Equals("MJPG", StringComparison.OrdinalIgnoreCase);
    internal static string Bgra8 => MediaEncodingSubtypes.Bgra8;
}
