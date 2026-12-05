using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace DBoard;

internal sealed record UsbCamera(int CaptureIndex, string Path, string Name);

internal static class CameraDevices
{
    private static readonly Guid SystemDeviceEnumerator = new("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");
    private static readonly Guid VideoInputs = new("860BB310-5D01-11D0-BD3B-00A0C911CE86");
    private static readonly Guid PropertyBag = new("55272A00-42CB-11CE-8135-00AA004BB851");

    public static UsbCamera[] FindUsbCameras()
    {
        var devices = new List<UsbCamera>();
        object enumerator = Activator.CreateInstance(Type.GetTypeFromCLSID(SystemDeviceEnumerator)!)!;
        try
        {
            int result = ((ICreateDevEnum)enumerator).CreateClassEnumerator(VideoInputs, out var monikers, 0);
            Marshal.ThrowExceptionForHR(result);
            if (result != 0 || monikers is null)
                return [];

            try
            {
                var entry = new IMoniker[1];
                int captureIndex = 0;
                // DirectShow uses the index in the full video-input enumeration.
                while ((result = monikers.Next(1, entry, IntPtr.Zero)) == 0)
                {
                    try
                    {
                        if (ReadUsbCamera(entry[0], captureIndex) is { } camera)
                            devices.Add(camera);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(entry[0]);
                    }
                    captureIndex++;
                }
                Marshal.ThrowExceptionForHR(result);
            }
            finally
            {
                Marshal.ReleaseComObject(monikers);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }

        return devices.ToArray();
    }

    private static UsbCamera? ReadUsbCamera(IMoniker moniker, int index)
    {
        object? storage = null;
        try
        {
            var propertyBagId = PropertyBag;
            moniker.BindToStorage(null!, null!, ref propertyBagId, out storage);
            var bag = (IPropertyBag)storage;
            if (bag.Read("DevicePath", out var value, IntPtr.Zero) != 0 ||
                value is not string path || !path.Contains(@"\\?\usb#", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var name = bag.Read("FriendlyName", out var label, IntPtr.Zero) == 0 &&
                label is string friendlyName && !string.IsNullOrWhiteSpace(friendlyName)
                ? friendlyName : Texts.Format("UsbCamera", index + 1);
            return new UsbCamera(index, path, name);
        }
        catch (COMException)
        {
            // Devices can disappear while Windows is enumerating them.
            return null;
        }
        finally
        {
            if (storage is not null)
                Marshal.ReleaseComObject(storage);
        }
    }

    [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICreateDevEnum
    {
        [PreserveSig]
        int CreateClassEnumerator(in Guid category, out IEnumMoniker? monikers, int flags);
    }

    [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyBag
    {
        [PreserveSig]
        int Read([MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.Struct)] out object? value, IntPtr errorLog);
    }
}
