using System.Runtime.InteropServices;

namespace DBoard;

/// <summary>
/// Keeps the class tools above the board. The board runs in its own process and, over the screen, is an
/// always-on-top window itself: each time it (or anything else of another DBoard process) comes to the front,
/// the open tool windows that stay on top are lifted over it again, without taking the focus, so a clock or a
/// timer can still be seen and dragged while drawing.
/// </summary>
internal static unsafe partial class ToolLayer
{
    private static nint hook;
    private static string? ownPath;

    public static void Start()
    {
        if (hook != 0) return;
        ownPath = Environment.ProcessPath;
        // EVENT_SYSTEM_FOREGROUND, out of context: delivered on this (UI) thread's message loop.
        hook = SetWinEventHook(0x0003, 0x0003, 0, &OnForeground, 0, 0, 0 /* WINEVENT_OUTOFCONTEXT */);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static void OnForeground(nint hook, uint eventType, nint window, int objectId, int childId, uint thread, uint time)
    {
        try
        {
            if (window != 0 && IsOtherDBoard(window)) ToolWindow.LiftAll();
        }
        catch (Exception error) { CrashLog.Append(Guid.Empty, "Tool layer", error.ToString()); }
    }

    /// <summary>A window of another DBoard process: a board, the screen overlay, a camera.</summary>
    private static bool IsOtherDBoard(nint window)
    {
        GetWindowThreadProcessId(window, out uint processId);
        if (processId == 0 || processId == (uint)Environment.ProcessId || ownPath is null) return false;
        nint process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, 0, processId);
        if (process == 0) return false;
        try
        {
            char* path = stackalloc char[1024];
            uint length = 1024;
            if (!QueryFullProcessImageNameW(process, 0, path, &length)) return false;
            return string.Equals(new string(path, 0, (int)length), ownPath, StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseHandle(process); }
    }

    /// <summary>Puts <paramref name="window"/> above the always-on-top windows without activating it.</summary>
    public static void Lift(nint window) =>
        Native.SetWindowPos(window, -1 /* HWND_TOPMOST */, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 /* NOSIZE | NOMOVE | NOACTIVATE */);

    [LibraryImport("user32.dll")]
    private static partial nint SetWinEventHook(uint eventMin, uint eventMax, nint module,
        delegate* unmanaged[Stdcall]<nint, uint, nint, int, int, uint, uint, void> callback, uint processId, uint threadId, uint flags);
    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);
    [LibraryImport("kernel32.dll")]
    private static partial nint OpenProcess(uint access, int inherit, uint processId);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageNameW(nint process, uint flags, char* name, uint* size);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
