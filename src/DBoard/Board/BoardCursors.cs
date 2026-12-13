using System.Runtime.InteropServices;
using Microsoft.UI.Input;

namespace DBoard;

/// <summary>
/// The pointer over the board: a small ring ("ㅇ") the size of the pen's line for the pen and the
/// marker, and a square ("ㅁ") the size of what the eraser removes for the eraser. Other tools keep
/// the normal arrow. Made as Win32 cursors, so the transparent board (a plain Win32 window) and the
/// XAML board (through InputCursor) show the same thing.
/// </summary>
internal static unsafe partial class BoardCursors
{
    private enum Shape { Ring, Square }
    private const int MaxSize = 240;
    private sealed record Entry(nint Handle, InputCursor? Xaml);
    private static readonly Dictionary<(Shape, int), Entry> cache = [];
    private static readonly List<(Shape, int)> order = [];
    private static (Shape, int)? current;
    private static bool xamlFailed;

    /// <summary>What the board's tool needs, in physical pixels; null for the arrow.</summary>
    private static (Shape, int)? Want(BoardInk ink, double scale)
    {
        double size = ink.Tool switch
        {
            BoardInk.PenTool or BoardInk.MarkerTool => ink.Width * ink.Zoom * scale,
            BoardInk.EraserTool => ink.EraserSize * scale,
            _ => -1,
        };
        if (size < 0) return null;
        var shape = ink.Tool == BoardInk.EraserTool ? Shape.Square : Shape.Ring;
        // Even sizes only: fewer cursors to make while zooming. A ring stays big enough to see.
        int pixels = Math.Clamp((int)Math.Round(size / 2) * 2, shape == Shape.Ring ? 10 : 8, MaxSize);
        return (shape, pixels);
    }

    /// <summary>The Win32 cursor for the transparent board, or 0 for the arrow.</summary>
    public static nint Handle(BoardInk ink, double scale) => Want(ink, scale) is { } key ? Get(key).Handle : 0;

    /// <summary>The XAML cursor for the board, or null for the arrow.</summary>
    public static InputCursor? Xaml(BoardInk ink, double scale) => Want(ink, scale) is { } key ? Get(key).Xaml : null;

    private static Entry Get((Shape, int) key)
    {
        if (cache.TryGetValue(key, out var found)) { current = key; return found; }
        nint handle = Create(key.Item1, key.Item2);
        var entry = new Entry(handle, handle != 0 ? Wrap(handle) : null);
        cache[key] = entry;
        order.Add(key);
        // Keep a few: zooming makes many sizes. Never drop the one on screen now.
        while (order.Count > 12)
        {
            var old = order.Find(k => k != key && k != current);
            if (!cache.Remove(old, out var dropped)) { order.RemoveAt(0); continue; }
            order.Remove(old);
            dropped.Xaml?.Dispose();
            if (dropped.Handle != 0) DestroyIcon(dropped.Handle);
        }
        current = key;
        return entry;
    }

    /// <summary>A 32-bit cursor with soft edges: a white line with a dark rim, seen on any background.</summary>
    private static nint Create(Shape shape, int size)
    {
        int n = size + 6;
        float c = (n - 1) / 2f, r = size / 2f;
        var info = new BITMAPV5HEADER
        {
            bV5Size = (uint)sizeof(BITMAPV5HEADER), bV5Width = n, bV5Height = -n, bV5Planes = 1, bV5BitCount = 32,
            bV5Compression = 3 /* BI_BITFIELDS */, bV5RedMask = 0x00FF0000, bV5GreenMask = 0x0000FF00, bV5BlueMask = 0x000000FF, bV5AlphaMask = 0xFF000000,
        };
        nint screen = GetDC(0);
        nint bits;
        nint color = CreateDIBSection(screen, &info, 0, &bits, 0, 0);
        ReleaseDC(0, screen);
        if (color == 0 || bits == 0) return 0;
        nint mask = CreateBitmap(n, n, 1, 1, null);
        try
        {
            uint* pixel = (uint*)bits;
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = x - c, dy = y - c;
                float edge = shape == Shape.Ring ? MathF.Sqrt(dx * dx + dy * dy) : Math.Max(MathF.Abs(dx), MathF.Abs(dy));
                float d = MathF.Abs(edge - r);
                float white = Math.Clamp(1.25f - d, 0, 1);    // the line, 1.5 px
                float alpha = Math.Clamp(2.25f - d, 0, 1);    // with a 1 px dark rim on both sides
                byte a = (byte)(alpha * 255), v = (byte)(white * 255);
                // Premultiplied: grey level never above alpha.
                pixel[y * n + x] = (uint)a << 24 | (uint)Math.Min(v, a) << 16 | (uint)Math.Min(v, a) << 8 | Math.Min(v, a);
            }
            var icon = new ICONINFO { fIcon = 0, xHotspot = (uint)(n / 2), yHotspot = (uint)(n / 2), hbmMask = mask, hbmColor = color };
            return CreateIconIndirect(&icon);
        }
        finally
        {
            DeleteObject(color);
            if (mask != 0) DeleteObject(mask);
        }
    }

    /// <summary>Wraps the Win32 cursor for XAML (IInputCursorStaticsInterop::CreateFromHCursor).</summary>
    private static InputCursor? Wrap(nint handle)
    {
        if (xamlFailed) return null;
        try
        {
            var iid = new Guid("ac6f5065-90c4-46ce-beb7-05e138e54117");
            var factory = WinRT.ActivationFactory.Get("Microsoft.UI.Input.InputCursor", iid);
            nint statics = factory.ThisPtr, result = 0;
            // IUnknown (3) and IInspectable (3) come first: CreateFromHCursor is slot 6.
            var create = (delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)(*(nint**)statics)[6];
            Marshal.ThrowExceptionForHR(create(statics, handle, &result));
            try { return InputCursor.FromAbi(result); }
            finally { Marshal.Release(result); }
        }
        catch (Exception error)
        {
            // Older Windows App SDK runtimes: keep the arrow rather than fail the board.
            xamlFailed = true;
            CrashLog.Append(Guid.Empty, "Board cursor", error.ToString());
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO { public int fIcon; public uint xHotspot, yHotspot; public nint hbmMask, hbmColor; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPV5HEADER
    {
        public uint bV5Size; public int bV5Width, bV5Height; public ushort bV5Planes, bV5BitCount;
        public uint bV5Compression, bV5SizeImage; public int bV5XPelsPerMeter, bV5YPelsPerMeter;
        public uint bV5ClrUsed, bV5ClrImportant, bV5RedMask, bV5GreenMask, bV5BlueMask, bV5AlphaMask, bV5CSType;
        public fixed byte bV5Endpoints[36];
        public uint bV5GammaRed, bV5GammaGreen, bV5GammaBlue, bV5Intent, bV5ProfileData, bV5ProfileSize, bV5Reserved;
    }

    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hwnd, nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateDIBSection(nint dc, BITMAPV5HEADER* info, uint usage, nint* bits, nint section, uint offset);
    [LibraryImport("gdi32.dll")] private static partial nint CreateBitmap(int width, int height, uint planes, uint bitCount, void* bits);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("user32.dll")] private static partial nint CreateIconIndirect(ICONINFO* info);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyIcon(nint icon);
}
