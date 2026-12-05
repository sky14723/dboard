using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DBoard;

public partial class App : Application
{
    private static readonly List<Window> extraWindows = [];
    internal static void Track(Window window)
    {
        extraWindows.Add(window);
        window.Closed += (_, _) =>
        {
            extraWindows.Remove(window);
        };
    }
    private readonly Guid logId = Guid.NewGuid();
    private TrayHost? tray;
    private Mutex? instanceMutex;
    private bool ownsMutex;
    private Process? parent;
    private MainWindow? modeWindow;
    private bool worker;
    private Guid activeLogId;
    private int handlingFatalError;
    internal DispatcherQueue Queue { get; } = DispatcherQueue.GetForCurrentThread();
    internal void LogOperation(string name,string message) => CrashLog.Append(activeLogId,name,message);

    public App()
    {
        InitializeComponent();
        activeLogId = logId;
        UnhandledException += (_, args) => { args.Handled = true; FatalError(args.Exception); };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => FatalError(args.ExceptionObject);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var commandLine = Environment.GetCommandLineArgs().Skip(1).ToArray();
        try
        {
            if (commandLine is ["--update"])
            {
                Update.UpdateWindow.Open();
                return;
            }
            if (commandLine is ["--mode", var value, var owner, var runId] &&
                BoardModes.TryParse(value, out var mode) && int.TryParse(owner, out var parentId) &&
                Guid.TryParseExact(runId, "N", out var workerLog))
            {
                worker = true;
                activeLogId = workerLog;
                try
                {
                    parent = Process.GetProcessById(parentId);
                    parent.Exited += (_, _) => Queue.TryEnqueue(() => Exit());
                    parent.EnableRaisingEvents = true;
                }
                catch (ArgumentException) { Exit(); return; }
                modeWindow = new MainWindow(mode);
                // WinUI exits naturally when this process's last XAML window closes.
                modeWindow.Closed += (_, _) => parent?.Dispose();
                ModeWindows.Attach(modeWindow);
                // Activate the first WinUI window before accepting subsequent tray messages.
                modeWindow.HandleHostMessage((uint)ModeWindows.RevealMessage);
                return;
            }
            StartTray();
        }
        catch (Exception error) { FatalError(error); }
    }

    private async void StartTray()
    {
        instanceMutex = new Mutex(false, TrayCommands.MutexName);
        try { ownsMutex = instanceMutex.WaitOne(0); }
        catch (AbandonedMutexException) { ownsMutex = true; }
        if (!ownsMutex)
        {
            await TrayCommands.SendAsync(null);
            instanceMutex.Dispose();
            Exit();
            return;
        }
        tray = new TrayHost(this);
        tray.Start();
    }

    internal void Shutdown()
    {
        tray?.Dispose();
        if (ownsMutex) { instanceMutex?.ReleaseMutex(); ownsMutex = false; }
        instanceMutex?.Dispose();
        Exit();
    }

    private void FatalError(object? error)
    {
        if (Interlocked.Exchange(ref handlingFatalError, 1) != 0) return;
        CrashLog.Append(activeLogId, worker ? "Board" : "Tray", error?.ToString() ?? Texts.Get("UnknownError"));
        ErrorDialog.Show("DBoard",Texts.Get("FatalError"),Texts.Get("UnknownError"),
            [new ErrorDialog.Choice(1,Texts.Get("Close"))],1,
            details:error?.ToString(),logPath:CrashLog.PathFor(activeLogId));
        Environment.Exit(1);
    }

    internal static Process? StartProcess(params string[] args)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException(Texts.Get("CannotFindExecutable"));
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return Process.Start(start);
    }
}
