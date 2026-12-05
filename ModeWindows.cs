using System.Runtime.InteropServices;

namespace DBoard;

internal static class ModeWindows
{
    public static readonly int RevealMessage = RegisterWindowMessage("DBoard.RevealMode.v1");
    public static readonly int ConcealMessage = RegisterWindowMessage("DBoard.ConcealMode.v1");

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

    public static void Close(nint window) => PostMessage(window, 0x0010, 0, 0); // WM_CLOSE

    public static void Activate(nint window) => SetForegroundWindow(window);

    public static void GrantActivation(uint processId) => AllowSetForegroundWindow(processId);

    private static bool Send(nint window, int message) =>
        SendMessageTimeout(window, message, 0, 0, 0x23, 650, out var handled) != 0 && handled == 1;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string? className, string title);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint window, int message, nint wParam, nint lParam,
        uint flags, uint timeout, out nint result);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint window, int message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
