using System.Runtime.InteropServices;

namespace DBoard;

internal static unsafe partial class ModeWindows
{
    private static readonly Dictionary<nint, MainWindow> Windows = [];
    public static void Attach(MainWindow window)
    {
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        Windows.Add(handle, window);
        if (!SetWindowSubclass(handle, &WindowProcedure, 1, 0))
            throw new InvalidOperationException("Could not attach board window message handler.");
        window.Closed += (_, _) =>
        {
            RemoveWindowSubclass(handle, &WindowProcedure, 1);
            Windows.Remove(handle);
        };
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static nint WindowProcedure(nint handle, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        try
        {
            if (Windows.TryGetValue(handle, out var window) && window.HandleHostMessage(message))
                return 1;
        }
        catch (Exception error) { CrashLog.Append(Guid.Empty, "Window message", error.ToString()); }
        return DefSubclassProc(handle, message, wParam, lParam);
    }

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowSubclass(nint window, delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nuint, nuint, nint> callback, nuint id, nuint data);
    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveWindowSubclass(nint window, delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nuint, nuint, nint> callback, nuint id);
    [LibraryImport("comctl32.dll")]
    private static partial nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);

    public static readonly int RevealMessage = RegisterWindowMessage("DBoard.RevealMode.v1");
    public static readonly int ConcealMessage = RegisterWindowMessage("DBoard.ConcealMode.v1");
    /// <summary>Shows the camera as a small always-on-top window beside the board, without taking focus.</summary>
    public static readonly int CompactMessage = RegisterWindowMessage("DBoard.CompactMode.v1");

    public static nint Find(BoardMode mode, int processId) => Find(BoardModes.GetWindowTitle(mode), processId);

    public static nint Find(string title, int processId)
    {
        var window = FindWindow(null, title);
        if (window == 0)
            return 0;

        GetWindowThreadProcessId(window, out uint owner);
        return owner == processId ? window : 0;
    }

    public static bool Reveal(nint window)
    {
        if (!Send(window, RevealMessage))
            return false;
        Activate(window);
        return true;
    }

    public static bool Conceal(nint window) => Send(window, ConcealMessage);

    public static bool Compact(nint window) => Send(window, CompactMessage);

    /// <summary>A visible mode window of any DBoard process (the camera docks beside the board's window).</summary>
    public static nint FindAny(BoardMode mode) => FindWindow(null, BoardModes.GetWindowTitle(mode));

    public static void Close(nint window) => PostMessage(window, 0x0010, 0, 0); // WM_CLOSE

    public static void Activate(nint window) => SetForegroundWindow(window);

    public static void GrantActivation(uint processId) => AllowSetForegroundWindow(processId);

    private static bool Send(nint window, int message) =>
        SendMessageTimeout(window, message, 0, 0, 0x23, 650, out var handled) != 0 && handled == 1;

    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegisterWindowMessage(string message);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindow(string? className, string title);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static partial nint SendMessageTimeout(nint window, int message, nint wParam, nint lParam,
        uint flags, uint timeout, out nint result);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint window, int message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);
}
