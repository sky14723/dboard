using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace DBoard;

/// <summary>
/// The Windows touch keyboard for text boxes touched with a finger or pen. Windows only shows it by itself
/// when no hardware keyboard is attached (and not always then); electronic boards usually have one plugged in,
/// so touching a text box often showed nothing. Here: ask Windows (InputPane), and if it says no, start the
/// touch keyboard ourselves (TabTip), then the on-screen keyboard as a last resort.
/// </summary>
internal static unsafe partial class TouchKeyboard
{
    [ThreadStatic] private static bool t_hooked;

    /// <summary>Text boxes of this window (flyouts included) bring up the keyboard when touched or tapped with a pen.</summary>
    public static void Attach(UIElement root, Func<nint> window)
    {
        if (t_hooked) return;
        t_hooked = true;
        // Flyout and popup contents are outside the window's tree: listen for focus on the whole UI thread.
        FocusManager.GotFocus += (_, e) =>
        {
            if (e.NewFocusedElement is not (TextBox or PasswordBox or NumberBox)) return;
            if (!FromTouchOrPen()) return;
            automatic = true;
            if (e.NewFocusedElement is UIElement { XamlRoot.ContentIslandEnvironment.AppWindowId: var id })
                Show(Microsoft.UI.Win32Interop.GetWindowFromWindowId(id));
            else Show(window());
        };
    }

    /// <summary>Was the input that moved the focus a finger or a pen? (The message being handled says so.)</summary>
    private static bool FromTouchOrPen()
    {
        try
        {
            // A real finger or pen on the screen (not injected input, not focus moved by a program).
            return GetCurrentInputMessageSource(out var source) && source.deviceType is 4 /* touch */ or 8 /* pen */ && source.originId == 1 /* hardware */;
        }
        catch (EntryPointNotFoundException) { return false; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct INPUT_MESSAGE_SOURCE { public int deviceType, originId; }
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCurrentInputMessageSource(out INPUT_MESSAGE_SOURCE source);

    /// <summary>Shows the touch keyboard for the focused text box of <paramref name="window"/>.</summary>
    [ThreadStatic] private static bool automatic;

    public static void Show(nint window)
    {
        bool asked = !automatic;
        automatic = false;
        // The keys go to the window in front: make sure that is the one with the text box (the board over the
        // screen or a tool window may have been in front).
        if (window != 0) SetForegroundWindow(window);
        try
        {
            if (Windows.UI.ViewManagement.InputPaneInterop.GetForWindow(window).TryShow()) return;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException) { }
        if (ToggleTabTip() || !asked) return;
        // The on-screen keyboard is a big window of its own: only when the "touch keyboard" button asked for it.
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "osk.exe")) { UseShellExecute = true }); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { CrashLog.Append(Guid.Empty, "Touch keyboard", error.Message); }
    }

    /// <summary>Starts the touch keyboard (TabTip.exe) if needed, then asks it to show through its COM interface.</summary>
    private static bool ToggleTabTip()
    {
        try
        {
            if (FindWindowW("IPTip_Main_Window", null) == 0)
            {
                string tabTip = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "microsoft shared", "ink", "TabTip.exe");
                if (!File.Exists(tabTip)) return false;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(tabTip) { UseShellExecute = true });
                // Started fresh it shows itself; give it a moment and do not toggle it closed again.
                for (int i = 0; i < 20 && FindWindowW("IPTip_Main_Window", null) == 0; i++) Thread.Sleep(50);
                return true;
            }
            var clsid = new Guid("4ce576fa-83dc-4f88-951c-9d0782b4e376");
            var iid = new Guid("37c994e7-432b-4834-a2f7-dce1f13b834b");
            if (CoCreateInstance(&clsid, 0, 4 /* CLSCTX_LOCAL_SERVER */, &iid, out nint tip) != 0 || tip == 0) return false;
            try
            {
                // ITipInvocation::Toggle(HWND) is the first method after IUnknown's three.
                var vtable = *(nint**)tip;
                var toggle = (delegate* unmanaged[Stdcall]<nint, nint, int>)vtable[3];
                return toggle(tip, GetDesktopWindow()) >= 0;
            }
            finally { Marshal.Release(tip); }
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or COMException)
        {
            CrashLog.Append(Guid.Empty, "Touch keyboard", error.Message);
            return false;
        }
    }

    [LibraryImport("ole32.dll")] private static partial int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, out nint instance);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindowW(string? className, string? windowName);
    [LibraryImport("user32.dll")] private static partial nint GetDesktopWindow();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint window);
}
