using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DBoard;

/// <summary>
/// Our own entry point (instead of the XAML-generated one) so the same exe can also run as the
/// small crash watchdog without starting any UI framework.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is [Watchdog.Argument]) return Watchdog.Run();

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
        return 0;
    }
}

/// <summary>Starts another copy of DBoard.exe (a board, the watchdog, or a restart).</summary>
internal static class AppProcess
{
    public static Process? Start(params string[] args)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException(Texts.Get("CannotFindExecutable"));
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return Process.Start(start);
    }
}
