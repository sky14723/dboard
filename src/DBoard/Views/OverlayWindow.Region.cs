using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DBoard;

internal sealed unsafe partial class OverlayWindow
{
    private readonly List<WindowRect> protectedWindows = [];
    private readonly List<WindowRect> appliedWindows = [];
    private bool regionApplied;

    private void CancelInput()
    {
        drawing = pendingTouch = longPressReady = false;
        holdTimer?.Stop();
        ink.End();
        ink.StopPalm();
    }

    private bool IsProtected(int x,int y) =>
        protectedWindows.Any(rect => x>=rect.Left && x<rect.Right && y>=rect.Top && y<rect.Bottom);

    private void RefreshInputRegion()
    {
        if (disposed) return;
        protectedWindows.Clear();
        EnumThreadWindows(GetCurrentThreadId(),&CollectProtectedWindow,0);
        if (regionApplied && protectedWindows.SequenceEqual(appliedWindows)) return;

        // A real hole removes BOTH pixels and input. HTTRANSPARENT alone does not
        // reliably forward to a different XAML input window/thread.
        nint region = CreateRectRgn(0,0,bounds.Width,bounds.Height);
        if (region == 0) throw new System.ComponentModel.Win32Exception();
        try
        {
            foreach (var rect in protectedWindows)
            {
                nint hole = CreateRectRgn(rect.Left-bounds.X,rect.Top-bounds.Y,rect.Right-bounds.X,rect.Bottom-bounds.Y);
                if (hole == 0) throw new System.ComponentModel.Win32Exception();
                try
                {
                    if (CombineRgn(region,region,hole,4)==0) throw new System.ComponentModel.Win32Exception();
                }
                finally { DeleteObject(hole); }
            }
            if (SetWindowRgn(window,region,true)==0) throw new System.ComponentModel.Win32Exception();
            region = 0; // Windows owns the region after a successful SetWindowRgn.
            appliedWindows.Clear();
            appliedWindows.AddRange(protectedWindows);
            regionApplied = true;
        }
        finally { if (region!=0) DeleteObject(region); }
    }

    [UnmanagedCallersOnly(CallConvs=[typeof(CallConvStdcall)])]
    private static int CollectProtectedWindow(nint hwnd,nint data)
    {
        try
        {
            var self=instance;
            if(self is null || hwnd==self.window || !IsWindowVisible(hwnd)) return 1;
            if(GetWindowRect(hwnd,out var rect) &&
                rect.Left<self.bounds.X+self.bounds.Width && rect.Right>self.bounds.X &&
                rect.Top<self.bounds.Y+self.bounds.Height && rect.Bottom>self.bounds.Y)
                self.protectedWindows.Add(rect);
        }
        catch { return 0; }
        return 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect : IEquatable<WindowRect>
    {
        public int Left,Top,Right,Bottom;
        public readonly bool Equals(WindowRect other) => Left==other.Left && Top==other.Top && Right==other.Right && Bottom==other.Bottom;
        public override readonly bool Equals(object? other) => other is WindowRect rect && Equals(rect);
        public override readonly int GetHashCode() => HashCode.Combine(Left,Top,Right,Bottom);
    }

    [LibraryImport("kernel32.dll")] private static partial uint GetCurrentThreadId();
    [LibraryImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumThreadWindows(uint thread,delegate* unmanaged[Stdcall]<nint,nint,int> callback,nint data);
    [LibraryImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint hwnd);
    [LibraryImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint hwnd,out WindowRect rect);
    [LibraryImport("gdi32.dll")] private static partial nint CreateRectRgn(int left,int top,int right,int bottom);
    [LibraryImport("gdi32.dll")] private static partial int CombineRgn(nint destination,nint first,nint second,int mode);
    [LibraryImport("user32.dll")] private static partial int SetWindowRgn(nint hwnd,nint region,[MarshalAs(UnmanagedType.Bool)]bool redraw);
}
