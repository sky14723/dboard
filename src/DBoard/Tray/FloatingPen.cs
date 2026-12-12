using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Windowing;
using Windows.Graphics;
using Windows.UI;

namespace DBoard;

/// <summary>
/// The floating pen button: a small see-through round button that stays on top of everything while
/// the digital board is not shown. Tap it to draw over the screen (the board in transparent mode);
/// drag it to move it. It stays on the monitor chosen in the start window, where it was last put.
/// A plain layered Win32 window: it never takes focus from the lesson on screen.
/// </summary>
internal sealed unsafe partial class FloatingPen : IDisposable
{
    private const string ClassName = "DBoardPen";
    private const int SizeDip = 64;
    private const byte IdleAlpha = 170, HoverAlpha = 255;
    private const uint WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_MOUSELEAVE = 0x02A3, WM_CAPTURECHANGED = 0x0215;

    private static bool s_registered;
    private static FloatingPen? s_instance;

    private readonly nint _hwnd;
    private int _size;
    private byte[]? _pixels;
    private bool _down, _dragged, _hover, _shown;
    private POINT _downCursor;
    private PointInt32 _downWindow;

    /// <summary>Tapped (not dragged).</summary>
    public event Action? Clicked;

    /// <summary>Held down without moving (or right-clicked): the pen button's menu.</summary>
    public event Action? MenuRequested;

    private const uint WM_TIMER = 0x0113, WM_RBUTTONUP = 0x0205;
    private const nuint HoldTimer = 1;
    private const uint HoldMilliseconds = 600;
    private bool _held;

    public FloatingPen()
    {
        nint module = GetModuleHandleW(null);
        if (!s_registered)
        {
            fixed (char* name = ClassName)
            {
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = module, lpszClassName = name,
                    hCursor = LoadCursorW(0, 32649 /* IDC_HAND */),
                };
                RegisterClassExW(&wc);
            }
            s_registered = true;
        }

        const uint WS_EX_LAYERED = 0x80000, WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x8000000, WS_POPUP = 0x80000000;
        _hwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, ClassName, Texts.Get("PenButton"), WS_POPUP,
            0, 0, 1, 1, 0, 0, module, 0);
        s_instance = this;
    }

    /// <summary>Shows or hides the button; showing puts it back at its place on the chosen monitor.</summary>
    public void SetVisible(bool visible)
    {
        if (_hwnd == 0 || visible == _shown) return;
        _shown = visible;
        if (visible)
        {
            Place();
            Render();
            ShowWindow(_hwnd, 4 /* SW_SHOWNOACTIVATE */);
            return;
        }
        else ShowWindow(_hwnd, 0);
    }

    /// <summary>Where the button is on the screen, in physical pixels.</summary>
    public RectInt32? Bounds => _hwnd != 0 && GetWindowRect(_hwnd, out var r) ? new RectInt32(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : null;

    /// <summary>The chosen monitor changed or was plugged in: move there.</summary>
    public void Refresh()
    {
        if (!_shown || _down) return;
        int size = _size;
        Place();
        if (size != _size || _pixels is null) Render(); // the monitor's scale changed: draw it again
        // Other programs (a slide show, a browser in full screen, another "on top" app) can cover it:
        // put it back at the very top each second. Turned off, it is an ordinary window.
        SetWindowPos(_hwnd, DisplayPlacement.PenOnTop ? -1 /* HWND_TOPMOST */ : -2 /* HWND_NOTOPMOST */, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 /* NOSIZE | NOMOVE | NOACTIVATE */);
    }

    private static DisplayArea Display() => DisplayPlacement.Target(DisplayArea.Primary.OuterBounds);

    private void Place()
    {
        var display = Display();
        var work = display.WorkArea;
        _size = (int)Math.Round(SizeDip * ScaleOf(display));
        // Remembered as an offset from the monitor's top-left; first time: lower right.
        var offset = DisplayPlacement.PenOffset() ?? new PointInt32(work.Width - _size - 40, work.Height - _size - 40);
        var at = Clamp(new PointInt32(work.X + offset.X, work.Y + offset.Y), work);
        // Only touch the window when something changed; this runs every second.
        if (GetWindowRect(_hwnd, out var now) && now.Left == at.X && now.Top == at.Y && now.Right - now.Left == _size && now.Bottom - now.Top == _size) return;
        SetWindowPos(_hwnd, DisplayPlacement.PenOnTop ? -1 /* HWND_TOPMOST */ : -2 /* HWND_NOTOPMOST */, at.X, at.Y, _size, _size, 0x10 /* SWP_NOACTIVATE */);
    }

    private PointInt32 Clamp(PointInt32 at, RectInt32 work) =>
        new(Math.Clamp(at.X, work.X, work.X + work.Width - _size), Math.Clamp(at.Y, work.Y, work.Y + work.Height - _size));

    private static double ScaleOf(DisplayArea display)
    {
        try
        {
            var monitor = MonitorFromPoint(new POINT { X = display.OuterBounds.X + 1, Y = display.OuterBounds.Y + 1 }, 2);
            if (monitor != 0 && Native.GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi >= 48) return dpi / 96.0;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
        return 1;
    }

    /// <summary>Draws the button (a pen over a signed line) with Win2D and hands the pixels to the layered window.</summary>
    private void Render()
    {
        if (_size <= 0) return;
        var device = CanvasDevice.GetSharedDevice();
        using var target = new CanvasRenderTarget(device, _size, _size, 96);
        using (var drawing = target.CreateDrawingSession())
        {
            drawing.Clear(Color.FromArgb(0, 0, 0, 0));
            float s = _size, c = s / 2, k = s / 64f;
            drawing.FillCircle(c, c, c - 1, Color.FromArgb(235, 32, 38, 46));
            drawing.DrawCircle(c, c, c - 1.5f, Color.FromArgb(90, 255, 255, 255), 1.5f * k);
            // A quick signature stroke…
            using (var path = new CanvasPathBuilder(drawing))
            {
                path.BeginFigure(14 * k, 44 * k);
                path.AddCubicBezier(new Vector2(20 * k, 34 * k), new Vector2(24 * k, 50 * k), new Vector2(30 * k, 42 * k));
                path.AddCubicBezier(new Vector2(35 * k, 35 * k), new Vector2(38 * k, 48 * k), new Vector2(46 * k, 44 * k));
                path.EndFigure(CanvasFigureLoop.Open);
                using var line = CanvasGeometry.CreatePath(path);
                using var round = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round, LineJoin = CanvasLineJoin.Round };
                drawing.DrawGeometry(line, Color.FromArgb(255, 255, 214, 64), 3 * k, round);
            }
            // …and the pencil that drew it, tip at the stroke's end.
            var tip = new Vector2(46 * k, 40 * k);
            var axis = Vector2.Normalize(new Vector2(1, -1));
            var side = new Vector2(axis.Y, -axis.X) * 4.5f * k;
            var cone = tip + axis * 7 * k;
            var end = tip + axis * 22 * k;
            using (var path = new CanvasPathBuilder(drawing))
            {
                path.BeginFigure(cone + side);
                path.AddLine(end + side);
                path.AddLine(end - side);
                path.AddLine(cone - side);
                path.EndFigure(CanvasFigureLoop.Closed);
                using var body = CanvasGeometry.CreatePath(path);
                drawing.FillGeometry(body, Color.FromArgb(255, 255, 255, 255));
            }
            using (var path = new CanvasPathBuilder(drawing))
            {
                path.BeginFigure(tip);
                path.AddLine(cone + side);
                path.AddLine(cone - side);
                path.EndFigure(CanvasFigureLoop.Closed);
                using var point = CanvasGeometry.CreatePath(path);
                drawing.FillGeometry(point, Color.FromArgb(255, 255, 214, 64));
            }
        }
        _pixels = target.GetPixelBytes(); // premultiplied BGRA, what UpdateLayeredWindow wants
        Present();
    }

    private void Present()
    {
        if (_pixels is null) return;
        var info = new BITMAPINFOHEADER { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = _size, biHeight = -_size, biPlanes = 1, biBitCount = 32 };
        nint screen = GetDC(0), memory = CreateCompatibleDC(screen);
        nint bits;
        nint bitmap = CreateDIBSection(memory, &info, 0, &bits, 0, 0);
        try
        {
            if (bitmap == 0 || bits == 0) return;
            Marshal.Copy(_pixels, 0, bits, Math.Min(_pixels.Length, _size * _size * 4));
            nint old = SelectObject(memory, bitmap);
            var size = new SIZE { cx = _size, cy = _size };
            var source = new POINT();
            var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = _hover || _down ? HoverAlpha : IdleAlpha, AlphaFormat = 1 /* AC_SRC_ALPHA */ };
            UpdateLayeredWindow(_hwnd, screen, null, &size, memory, &source, 0, &blend, 2 /* ULW_ALPHA */);
            SelectObject(memory, old);
        }
        finally
        {
            if (bitmap != 0) DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    private void OnMessage(uint msg)
    {
        GetCursorPos(out var cursor);
        switch (msg)
        {
            case WM_LBUTTONDOWN:
                _down = true;
                _dragged = false;
                _held = false;
                SetTimer(_hwnd, HoldTimer, HoldMilliseconds, 0);
                _downCursor = cursor;
                GetWindowRect(_hwnd, out var rect);
                _downWindow = new PointInt32(rect.Left, rect.Top);
                SetCapture(_hwnd);
                Present();
                break;
            case WM_MOUSEMOVE:
                if (!_hover)
                {
                    _hover = true;
                    var track = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = 2 /* TME_LEAVE */, hwndTrack = _hwnd };
                    TrackMouseEvent(&track);
                    Present();
                }
                if (!_down) break;
                int dx = cursor.X - _downCursor.X, dy = cursor.Y - _downCursor.Y;
                if (!_dragged && dx * dx + dy * dy < 36) break;
                _dragged = true;
                KillTimer(_hwnd, HoldTimer);
                var at = Clamp(new PointInt32(_downWindow.X + dx, _downWindow.Y + dy), Display().WorkArea);
                SetWindowPos(_hwnd, -1, at.X, at.Y, 0, 0, 0x1 /* SWP_NOSIZE */ | 0x10);
                break;
            case WM_LBUTTONUP:
                KillTimer(_hwnd, HoldTimer);
                if (!_down) break;
                _down = false;
                ReleaseCapture();
                if (_held) { }
                else if (_dragged)
                {
                    var work = Display().WorkArea;
                    GetWindowRect(_hwnd, out var placed);
                    DisplayPlacement.SavePenOffset(new PointInt32(placed.Left - work.X, placed.Top - work.Y));
                }
                else Clicked?.Invoke();
                Present();
                break;
            case WM_MOUSELEAVE:
                _hover = false;
                Present();
                break;
            case WM_CAPTURECHANGED:
                _down = false;
                KillTimer(_hwnd, HoldTimer);
                break;
            case WM_TIMER:
                KillTimer(_hwnd, HoldTimer);
                if (!_down || _dragged) break;
                // Held: the menu instead of a tap.
                _held = true;
                _down = false;
                ReleaseCapture();
                Present();
                MenuRequested?.Invoke();
                break;
            case WM_RBUTTONUP:
                MenuRequested?.Invoke();
                break;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            if (s_instance is { } self && hwnd == self._hwnd && msg is WM_MOUSEMOVE or WM_LBUTTONDOWN or WM_LBUTTONUP or WM_MOUSELEAVE or WM_CAPTURECHANGED or WM_TIMER or WM_RBUTTONUP)
            {
                self.OnMessage(msg);
                if (msg != WM_CAPTURECHANGED) return 0;
            }
            if (msg == 0x0021 /* WM_MOUSEACTIVATE */) return 3; // MA_NOACTIVATE: never take focus
        }
        catch (Exception error)
        {
            CrashLog.Append(Guid.Empty, "Pen button", error.ToString());
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hwnd != 0) DestroyWindow(_hwnd);
        if (ReferenceEquals(s_instance, this)) s_instance = null;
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
    [StructLayout(LayoutKind.Sequential)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)] private struct TRACKMOUSEEVENT { public uint cbSize, dwFlags; public nint hwndTrack; public uint dwHoverTime; }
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
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] private static partial nint LoadCursorW(nint instance, nint name);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint hwnd, int command);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint hwnd, out RECT rect);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out POINT point);
    [LibraryImport("user32.dll")] private static partial nint SetCapture(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nuint SetTimer(nint hwnd, nuint id, uint elapse, nint proc);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool KillTimer(nint hwnd, nuint id);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ReleaseCapture();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TrackMouseEvent(TRACKMOUSEEVENT* track);
    [LibraryImport("user32.dll")] private static partial nint MonitorFromPoint(POINT point, uint flags);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hwnd, nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateDIBSection(nint dc, BITMAPINFOHEADER* info, uint usage, nint* bits, nint section, uint offset);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateLayeredWindow(nint hwnd, nint screen, POINT* destination, SIZE* size, nint source, POINT* sourcePoint, uint key, BLENDFUNCTION* blend, uint flags);
}
