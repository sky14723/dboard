using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Windows.UI;

namespace DBoard;

/// <summary>
/// Makes the mouse pointer easy to see on a classroom screen: a see-through highlighter circle around it,
/// a ring, or a spotlight (the rest of the screen dimmed). Click-through layered windows that follow the
/// pointer and never take focus; color and size as set in the "pointer highlight" tool.
/// </summary>
internal static unsafe partial class PointerHighlight
{
    private const string ClassName = "DBoardPointer";
    private const uint WM_TIMER = 0x0113, WM_NCHITTEST = 0x0084;
    private const nuint FollowTimer = 1;

    /// <summary>The colors to choose from: yellow highlighter, pink, green, blue, red, white.</summary>
    internal static readonly Color[] Colors =
    [
        Color.FromArgb(255, 255, 230, 0), Color.FromArgb(255, 255, 64, 160), Color.FromArgb(255, 60, 220, 90),
        Color.FromArgb(255, 40, 150, 255), Color.FromArgb(255, 240, 50, 40), Color.FromArgb(255, 255, 255, 255),
    ];

    private static bool registered;
    private static nint halo, shade;
    private static int haloSize, renderedSize = -1, renderedShape = -1, renderedColor = -1;
    private static int lastX = int.MinValue, lastY = int.MinValue, ticks;
    private static RECT shadeBounds;

    public static event Action? Changed;

    public static bool IsOn { get; private set; }

    /// <summary>0 highlighter circle, 1 ring, 2 spotlight.</summary>
    public static int Shape => Math.Clamp(ToolSettings.Int("PointerShape", 0), 0, 2);
    public static int ColorIndex => Math.Clamp(ToolSettings.Int("PointerColor", 0), 0, Colors.Length - 1);
    /// <summary>The radius, in device-independent pixels.</summary>
    public static int Radius => Math.Clamp(ToolSettings.Int("PointerSize", 50), 20, 200);

    public static void Toggle() => Set(!IsOn);

    public static void Set(bool on)
    {
        if (on == IsOn) { Refresh(); return; }
        IsOn = on;
        if (on)
        {
            Create();
            Refresh();
            SetTimer(halo, FollowTimer, 15, 0);
        }
        else
        {
            if (halo != 0) { KillTimer(halo, FollowTimer); ShowWindow(halo, 0); }
            if (shade != 0) ShowWindow(shade, 0);
        }
        Changed?.Invoke();
    }

    /// <summary>The settings changed: draw it again.</summary>
    public static void Refresh()
    {
        renderedSize = -1;
        lastX = int.MinValue;
        if (IsOn) Follow();
    }

    private static void Create()
    {
        if (halo != 0) return;
        nint module = GetModuleHandleW(null);
        if (!registered)
        {
            fixed (char* name = ClassName)
            {
                var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = module, lpszClassName = name, hbrBackground = GetStockObject(4 /* BLACK_BRUSH */) };
                RegisterClassExW(&wc);
            }
            registered = true;
        }
        const uint WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x8000000, WS_POPUP = 0x80000000;
        const uint ex = WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        shade = CreateWindowExW(ex, ClassName, "DBoard spotlight", WS_POPUP, 0, 0, 1, 1, 0, 0, module, 0);
        halo = CreateWindowExW(ex, ClassName, "DBoard pointer", WS_POPUP, 0, 0, 1, 1, 0, 0, module, 0);
        if (shade != 0) SetLayeredWindowAttributes(shade, 0, 150, 2 /* LWA_ALPHA */);
    }

    private static double ScaleAt(POINT point)
    {
        try
        {
            var monitor = MonitorFromPoint(point, 2);
            if (monitor != 0 && Native.GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi >= 48) return dpi / 96.0;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
        return 1;
    }

    private static void Follow()
    {
        if (!IsOn || halo == 0 || !GetCursorPos(out var cursor)) return;
        // Other "on top" windows (a slide show) can come over it: back on top now and then.
        bool reassert = ++ticks % 60 == 0;
        if (cursor.X == lastX && cursor.Y == lastY && renderedSize >= 0 && !reassert) return;
        lastX = cursor.X;
        lastY = cursor.Y;
        int shape = Shape;
        int radius = (int)Math.Round(Radius * ScaleAt(cursor));
        if (shape == 2)
        {
            ShowWindow(halo, 0);
            Spotlight(cursor, radius * 2, reassert);
            renderedSize = radius;
            return;
        }
        if (shade != 0) ShowWindow(shade, 0);
        haloSize = radius * 2 + 4;
        if (renderedSize != haloSize || renderedShape != shape || renderedColor != ColorIndex) Render(shape, radius);
        SetWindowPos(halo, -1 /* HWND_TOPMOST */, cursor.X - haloSize / 2, cursor.Y - haloSize / 2, haloSize, haloSize, 0x10 /* NOACTIVATE */ | 0x40 /* SHOWWINDOW */);
    }

    /// <summary>The screen under the pointer dimmed, with a round hole where the pointer is.</summary>
    private static void Spotlight(POINT cursor, int radius, bool reassert)
    {
        if (shade == 0) return;
        var monitor = MonitorFromPoint(cursor, 2);
        var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        if (monitor == 0 || !GetMonitorInfoW(monitor, &info)) return;
        var b = info.rcMonitor;
        if (b.Left != shadeBounds.Left || b.Top != shadeBounds.Top || b.Right != shadeBounds.Right || b.Bottom != shadeBounds.Bottom || reassert)
        {
            shadeBounds = b;
            SetWindowPos(shade, -1, b.Left, b.Top, b.Right - b.Left, b.Bottom - b.Top, 0x10 | 0x40);
        }
        nint all = CreateRectRgn(0, 0, b.Right - b.Left, b.Bottom - b.Top);
        int x = cursor.X - b.Left, y = cursor.Y - b.Top;
        nint hole = CreateEllipticRgn(x - radius, y - radius, x + radius, y + radius);
        CombineRgn(all, all, hole, 4 /* RGN_DIFF */);
        DeleteObject(hole);
        SetWindowRgn(shade, all, true); // the window owns the region now
    }

    private static void Render(int shape, int radius)
    {
        renderedSize = haloSize;
        renderedShape = shape;
        renderedColor = ColorIndex;
        var color = Colors[ColorIndex];
        var device = CanvasDevice.GetSharedDevice();
        using var target = new CanvasRenderTarget(device, haloSize, haloSize, 96);
        using (var drawing = target.CreateDrawingSession())
        {
            drawing.Clear(Color.FromArgb(0, 0, 0, 0));
            float c = haloSize / 2f;
            if (shape == 0)
            {
                // A highlighter dab: see-through color, soft at the edge.
                var stops = new[]
                {
                    new CanvasGradientStop { Position = 0, Color = Color.FromArgb(110, color.R, color.G, color.B) },
                    new CanvasGradientStop { Position = .8f, Color = Color.FromArgb(100, color.R, color.G, color.B) },
                    new CanvasGradientStop { Position = 1, Color = Color.FromArgb(0, color.R, color.G, color.B) },
                };
                using var brush = new CanvasRadialGradientBrush(device, stops) { Center = new System.Numerics.Vector2(c, c), RadiusX = radius, RadiusY = radius };
                drawing.FillCircle(c, c, radius, brush);
            }
            else
            {
                float width = Math.Max(3, radius * .14f);
                drawing.FillCircle(c, c, radius - width / 2, Color.FromArgb(25, color.R, color.G, color.B));
                drawing.DrawCircle(c, c, radius - width / 2 - 1, Color.FromArgb(230, color.R, color.G, color.B), width);
            }
        }
        Present(target.GetPixelBytes());
    }

    private static void Present(byte[] pixels)
    {
        var info = new BITMAPINFOHEADER { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = haloSize, biHeight = -haloSize, biPlanes = 1, biBitCount = 32 };
        nint screen = GetDC(0), memory = CreateCompatibleDC(screen);
        nint bits;
        nint bitmap = CreateDIBSection(memory, &info, 0, &bits, 0, 0);
        try
        {
            if (bitmap == 0 || bits == 0) return;
            Marshal.Copy(pixels, 0, bits, Math.Min(pixels.Length, haloSize * haloSize * 4));
            nint old = SelectObject(memory, bitmap);
            var size = new SIZE { cx = haloSize, cy = haloSize };
            var source = new POINT();
            var blend = new BLENDFUNCTION { SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(halo, screen, null, &size, memory, &source, 0, &blend, 2);
            SelectObject(memory, old);
        }
        finally
        {
            if (bitmap != 0) DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            if (msg == WM_TIMER && hwnd == halo) { Follow(); return 0; }
            if (msg == WM_NCHITTEST) return -1; // HTTRANSPARENT: clicks go to what is underneath
            if (msg == 0x0021 /* WM_MOUSEACTIVATE */) return 3;
        }
        catch (Exception error)
        {
            CrashLog.Append(Guid.Empty, "Pointer highlight", error.ToString());
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint> lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public char* lpszMenuName;
        public char* lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public uint cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint GetModuleHandleW(string? name);
    [LibraryImport("user32.dll")] private static partial ushort RegisterClassExW(WNDCLASSEXW* wc);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [LibraryImport("user32.dll")] private static partial nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint hwnd, int command);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out POINT point);
    [LibraryImport("user32.dll")] private static partial nuint SetTimer(nint hwnd, nuint id, uint elapse, nint proc);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool KillTimer(nint hwnd, nuint id);
    [LibraryImport("user32.dll")] private static partial nint MonitorFromPoint(POINT point, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfoW(nint monitor, MONITORINFO* info);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    [LibraryImport("user32.dll")] private static partial int SetWindowRgn(nint hwnd, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hwnd, nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint GetStockObject(int index);
    [LibraryImport("gdi32.dll")] private static partial nint CreateRectRgn(int left, int top, int right, int bottom);
    [LibraryImport("gdi32.dll")] private static partial nint CreateEllipticRgn(int left, int top, int right, int bottom);
    [LibraryImport("gdi32.dll")] private static partial int CombineRgn(nint destination, nint a, nint b, int mode);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateDIBSection(nint dc, BITMAPINFOHEADER* info, uint usage, nint* bits, nint section, uint offset);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateLayeredWindow(nint hwnd, nint screen, POINT* destination, SIZE* size, nint source, POINT* sourcePoint, uint key, BLENDFUNCTION* blend, uint flags);
}
