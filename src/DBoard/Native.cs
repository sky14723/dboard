using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DBoard;

internal static partial class Native
{
    [LibraryImport("user32.dll")]
    internal static partial uint GetDpiForWindow(nint window);
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool AllowSetForegroundWindow(int processId);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int MessageBoxW(nint owner, string text, string caption, uint type);
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetCursorPos(out Point point);
    [StructLayout(LayoutKind.Sequential)]
    internal struct Point { public int X, Y; }
    [LibraryImport("user32.dll")]
    internal static partial int GetWindowLongW(nint window, int index);
    [LibraryImport("user32.dll")]
    internal static partial int SetWindowLongW(nint window, int index, int value);
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
