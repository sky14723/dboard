using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace DBoard;

/// <summary>
/// Keeps a window on the desktop like a widget: just above the desktop icons and below every other window,
/// out of the taskbar and Alt+Tab. Where a desktop icon lies under it the window has a hole, so the icon shows
/// and a click there reaches the icon. "Show desktop" (Win+D) brings it up with the desktop.
/// </summary>
internal sealed unsafe partial class DesktopWidget : IDisposable
{
    private static readonly Dictionary<nint, DesktopWidget> widgets = [];

    private readonly nint window;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer timer;
    private bool desktopInFront, disposed;
    private string holes = "";
    private int ticks;

    public DesktopWidget(Window owner)
    {
        window = WinRT.Interop.WindowNative.GetWindowHandle(owner);
        // A tool window: not in the taskbar or Alt+Tab.
        int ex = Native.GetWindowLongW(window, GWL_EXSTYLE);
        Native.SetWindowLongW(window, GWL_EXSTYLE, (ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW);
        widgets[window] = this;
        SetWindowSubclass(window, &Procedure, 7, 0);
        timer = owner.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(400);
        timer.Tick += (_, _) => Tick();
        timer.Start();
        SendToDesktop();
    }

    /// <summary>After the window moved or changed size: the holes for the icons follow at once.</summary>
    public void Refresh()
    {
        holes = "";
        CutIconHoles();
    }

    private void Tick()
    {
        // "Show desktop" and clicks on the desktop make the desktop the foreground window: then the widget sits on it.
        nint foreground = GetForegroundWindow();
        bool desktop = foreground != 0 && IsDesktop(foreground);
        if (desktop != desktopInFront && foreground != window)
        {
            desktopInFront = desktop;
            if (desktop) SetWindowPos(window, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            else SendToDesktop();
        }
        // Icons are moved, added and arranged now and then: look again every two seconds.
        if (++ticks % 5 == 0) CutIconHoles();
    }

    private void SendToDesktop()
    {
        if (DesktopHost() is var host && host != 0 && GetWindow(host, GW_HWNDPREV) is var above && above != window)
            SetWindowPos(window, above == 0 ? HWND_TOP : above, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static nint Procedure(nint handle, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        try
        {
            // Clicked or activated: it stays down on the desktop instead of coming over other windows.
            if (message == WM_WINDOWPOSCHANGING && widgets.TryGetValue(handle, out var widget) && !widget.desktopInFront)
            {
                var pos = (WindowPos*)lParam;
                if ((pos->Flags & SWP_NOZORDER) == 0)
                {
                    nint host = DesktopHost();
                    nint above = host == 0 ? 0 : GetWindow(host, GW_HWNDPREV);
                    if (above == handle || above == 0) pos->Flags |= SWP_NOZORDER;
                    else pos->InsertAfter = above;
                }
            }
        }
        catch (Exception error) { CrashLog.Append(Guid.Empty, "Desktop widget", error.ToString()); }
        return DefSubclassProc(handle, message, wParam, lParam);
    }

    /// <summary>The window region: the whole window less every desktop icon under it.</summary>
    private void CutIconHoles()
    {
        if (disposed || !GetWindowRect(window, out var bounds)) return;
        var icons = IconRectangles();
        var inside = icons.Where(r => r.Left < bounds.Right && r.Right > bounds.Left && r.Top < bounds.Bottom && r.Bottom > bounds.Top)
            .Select(r => new Rect { Left = r.Left - bounds.Left, Top = r.Top - bounds.Top, Right = r.Right - bounds.Left, Bottom = r.Bottom - bounds.Top })
            .ToList();
        string key = $"{bounds.Right - bounds.Left}x{bounds.Bottom - bounds.Top}:" + string.Join(';', inside.Select(r => $"{r.Left},{r.Top},{r.Right},{r.Bottom}"));
        if (key == holes) return;
        holes = key;
        if (inside.Count == 0) { SetWindowRgn(window, 0, true); return; }
        nint region = CreateRectRgn(0, 0, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
        foreach (var r in inside)
        {
            nint hole = CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom);
            CombineRgn(region, region, hole, RGN_DIFF);
            DeleteObject(hole);
        }
        if (SetWindowRgn(window, region, true) == 0) DeleteObject(region); // Windows owns it when set
    }

    /// <summary>Where the desktop icons are, in screen pixels (none when the icons are hidden).</summary>
    private static List<Rect> IconRectangles()
    {
        var found = new List<Rect>();
        nint view = DesktopListView();
        if (view == 0 || !IsWindowVisible(view)) return found;
        GetWindowThreadProcessId(view, out uint processId);
        nint process = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE, false, processId);
        if (process == 0) return found;
        nint memory = 0;
        try
        {
            if (SendMessageTimeoutW(view, LVM_GETITEMCOUNT, 0, 0, SMTO_ABORTIFHUNG, 300, out nint countResult) == 0) return found;
            int count = (int)Math.Min(countResult, 2000);
            memory = VirtualAllocEx(process, 0, (nuint)sizeof(Rect), MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (memory == 0) return found;
            for (int i = 0; i < count; i++)
            {
                var rect = new Rect { Left = LVIR_BOUNDS };
                if (!WriteProcessMemory(process, memory, &rect, (nuint)sizeof(Rect), out _)) break;
                if (SendMessageTimeoutW(view, LVM_GETITEMRECT, i, memory, SMTO_ABORTIFHUNG, 300, out nint ok) == 0 || ok == 0) continue;
                if (!ReadProcessMemory(process, memory, &rect, (nuint)sizeof(Rect), out _)) break;
                var corner = new Native.Point { X = rect.Left, Y = rect.Top };
                ClientToScreen(view, ref corner);
                int dx = corner.X - rect.Left, dy = corner.Y - rect.Top;
                found.Add(new Rect { Left = rect.Left + dx, Top = rect.Top + dy, Right = rect.Right + dx, Bottom = rect.Bottom + dy });
            }
        }
        finally
        {
            if (memory != 0) VirtualFreeEx(process, memory, 0, MEM_RELEASE);
            CloseHandle(process);
        }
        return found;
    }

    /// <summary>The top-level window that holds the desktop icons: Progman, or a WorkerW after a wallpaper change.</summary>
    private static nint DesktopHost()
    {
        nint progman = FindWindowW("Progman", null);
        if (progman != 0 && FindWindowExW(progman, 0, "SHELLDLL_DefView", null) != 0) return progman;
        for (nint worker = FindWindowExW(0, 0, "WorkerW", null); worker != 0; worker = FindWindowExW(0, worker, "WorkerW", null))
            if (FindWindowExW(worker, 0, "SHELLDLL_DefView", null) != 0) return worker;
        return progman;
    }

    private static nint DesktopListView()
    {
        nint host = DesktopHost();
        nint defView = host == 0 ? 0 : FindWindowExW(host, 0, "SHELLDLL_DefView", null);
        return defView == 0 ? 0 : FindWindowExW(defView, 0, "SysListView32", null);
    }

    private static bool IsDesktop(nint window)
    {
        Span<char> name = stackalloc char[32];
        int length;
        fixed (char* p = name) length = GetClassNameW(window, p, name.Length);
        var cls = name[..Math.Max(0, length)];
        return cls.SequenceEqual("Progman".AsSpan()) || cls.SequenceEqual("WorkerW".AsSpan());
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        RemoveWindowSubclass(window, &Procedure, 7);
        widgets.Remove(window);
    }

    /// <summary>
    /// Lets the desktop show through the window wherever its content is not opaque: the widget's own background
    /// colour (with its alpha) is then the only thing behind the text.
    /// </summary>
    internal static void MakeSeeThrough(Window owner)
    {
        nint handle = WinRT.Interop.WindowNative.GetWindowHandle(owner);
        var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(handle, ref margins);
        // Blur behind an empty region: DWM composes the window with per-pixel alpha but blurs nothing.
        nint empty = CreateRectRgn(-2, -2, -1, -1);
        var blur = new BlurBehind { Flags = DWM_BB_ENABLE | DWM_BB_BLURREGION, Enable = 1, Region = empty };
        DwmEnableBlurBehindWindow(handle, ref blur);
        DeleteObject(empty);
        owner.SystemBackdrop = new ClearBackdrop();
    }

    /// <summary>A system backdrop that is fully transparent.</summary>
    private sealed partial class ClearBackdrop : SystemBackdrop
    {
        private static Windows.UI.Composition.Compositor? compositor;

        protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
        {
            base.OnTargetConnected(connectedTarget, xamlRoot);
            if (compositor is null)
            {
                // The system compositor needs the system dispatcher queue on this thread.
                Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()?.EnsureSystemDispatcherQueue();
                compositor = new Windows.UI.Composition.Compositor();
            }
            connectedTarget.SystemBackdrop = compositor.CreateColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        }

        protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
        {
            disconnectedTarget.SystemBackdrop = null;
            base.OnTargetDisconnected(disconnectedTarget);
        }
    }

    private const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;
    private const uint WM_WINDOWPOSCHANGING = 0x46, SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, GW_HWNDPREV = 3;
    private static readonly nint HWND_TOP = 0;
    private const uint LVM_GETITEMCOUNT = 0x1004, LVM_GETITEMRECT = 0x100E, SMTO_ABORTIFHUNG = 0x2;
    private const int LVIR_BOUNDS = 0, RGN_DIFF = 4;
    private const uint PROCESS_VM_OPERATION = 0x8, PROCESS_VM_READ = 0x10, PROCESS_VM_WRITE = 0x20;
    private const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000, PAGE_READWRITE = 0x4;
    private const uint DWM_BB_ENABLE = 0x1, DWM_BB_BLURREGION = 0x2;

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct WindowPos { public nint Window, InsertAfter; public int X, Y, Width, Height; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct Margins { public int Left, Right, Top, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct BlurBehind { public uint Flags; public int Enable; public nint Region; public int TransitionOnMaximized; }

    [LibraryImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowSubclass(nint window, delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nuint, nuint, nint> callback, nuint id, nuint data);
    [LibraryImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveWindowSubclass(nint window, delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nuint, nuint, nint> callback, nuint id);
    [LibraryImport("comctl32.dll")] private static partial nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] private static partial nint GetWindow(nint window, uint command);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint window, out Rect rect);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint window);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ClientToScreen(nint window, ref Native.Point point);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindowW(string? className, string? title);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindowExW(nint parent, nint after, string? className, string? title);
    [LibraryImport("user32.dll")] private static partial int GetClassNameW(nint window, char* name, int length);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint window, out uint processId);
    [LibraryImport("user32.dll")] private static partial nint SendMessageTimeoutW(nint window, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
    [LibraryImport("user32.dll")] private static partial int SetWindowRgn(nint window, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
    [LibraryImport("gdi32.dll")] private static partial nint CreateRectRgn(int left, int top, int right, int bottom);
    [LibraryImport("gdi32.dll")] private static partial int CombineRgn(nint destination, nint a, nint b, int mode);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint handle);
    [LibraryImport("kernel32.dll")] private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint handle);
    [LibraryImport("kernel32.dll")] private static partial nint VirtualAllocEx(nint process, nint address, nuint size, uint type, uint protect);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool VirtualFreeEx(nint process, nint address, nuint size, uint type);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WriteProcessMemory(nint process, nint address, void* buffer, nuint size, out nuint written);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ReadProcessMemory(nint process, nint address, void* buffer, nuint size, out nuint read);
    [LibraryImport("dwmapi.dll")] private static partial int DwmExtendFrameIntoClientArea(nint window, ref Margins margins);
    [LibraryImport("dwmapi.dll")] private static partial int DwmEnableBlurBehindWindow(nint window, ref BlurBehind blur);
}
