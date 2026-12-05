using Windows.Devices.Enumeration;
namespace DBoard;

internal sealed record UsbCamera(string Path,string Name);
internal static class CameraDevices
{
    public static async Task<UsbCamera[]> FindUsbCamerasAsync()
    {
        var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
        return devices.Where(device => device.Id.Contains("usb#",StringComparison.OrdinalIgnoreCase))
            .Select(device => new UsbCamera(device.Id,device.Name)).ToArray();
    }
}
