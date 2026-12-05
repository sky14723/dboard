using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace DBoard;

internal sealed class TrayMenu : IDisposable
{
    public const int Open = 10;
    public const int Exit = 11;
    private const uint Separator = 0x0800;
    private const uint ReturnCommand = 0x0100;
    private const uint RightButton = 0x0002;
    private const uint BottomAlign = 0x0020;
    private readonly Forms.Form owner = new() { ShowInTaskbar = false };
    private bool showing;

    public int Show()
    {
        if (showing)
            return 0;

        var menu = CreatePopupMenu();
        if (menu == 0)
            return 0;

        showing = true;
        try
        {
            AppendMenu(menu, 0, Open, Texts.Get("Open"));
            AppendMenu(menu, Separator, 0, null);
            foreach (var mode in Enum.GetValues<BoardMode>())
                AppendMenu(menu, 0, (nuint)mode, BoardModes.GetTitle(mode));
            AppendMenu(menu, Separator, 0, null);
            AppendMenu(menu, 0, Exit, Texts.Get("Exit"));

            var handle = owner.Handle;
            var cursor = Forms.Cursor.Position;
            ModeWindows.Activate(handle);
            return TrackPopupMenuEx(menu, ReturnCommand | RightButton | BottomAlign, cursor.X, cursor.Y, handle, 0);
        }
        finally
        {
            DestroyMenu(menu);
            PostMessage(owner.Handle, 0, 0, 0); // Let the notification-area popup dismiss cleanly.
            showing = false;
        }
    }

    public void Dispose() => owner.Dispose();

    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(nint menu, uint flags, nuint item, string? text);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint owner, nint parameters);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(nint menu);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(nint window, int message, nint wParam, nint lParam);
}
