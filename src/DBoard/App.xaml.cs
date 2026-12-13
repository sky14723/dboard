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
        ErrorDialog.UseTexts();
        UnhandledException += (_, args) => { args.Handled = true; FatalError(args.Exception); };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => FatalError(args.ExceptionObject);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var commandLine = Environment.GetCommandLineArgs().Skip(1).ToArray();
        try
        {
            if (commandLine is [Update.UpdateWindow.Argument])
            {
                OpenUpdateWindow();
                return;
            }
            if (commandLine is [QuitArgument])
            {
                QuitTray();
                return;
            }
            bool compact = commandLine is [.., CompactArgument];
            if (compact) commandLine = commandLine[..^1];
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
                modeWindow.HandleHostMessage((uint)(compact && mode == BoardMode.Camera ? ModeWindows.CompactMessage : ModeWindows.RevealMessage));
                return;
            }
            StartTray(waitForPrevious: commandLine is [RestartArgument], startup: commandLine is [AutoStart.Argument]);
        }
        catch (Exception error) { FatalError(error); }
    }

    /// <summary>Last argument of a camera process started from the board's camera button: start small, beside the board.</summary>
    internal const string CompactArgument = "--compact";

    /// <summary>"DBoard.exe --quit": asks a running tray to exit like its Exit menu (the installer uses it).</summary>
    internal const string QuitArgument = "--quit";

    /// <summary>A running tray opens the update window itself, so the updater can close every DBoard window.
    /// Without a tray this process shows the window.</summary>
    private async void OpenUpdateWindow()
    {
        try
        {
            if (await TrayCommands.SendAsync(TrayCommands.OpenUpdate)) { Exit(); return; }
            Update.UpdateWindow.Open();
        }
        catch (Exception error) { FatalError(error); }
    }

    private async void QuitTray()
    {
        try { await TrayCommands.SendAsync(TrayCommands.Quit); }
        catch (Exception error) { CrashLog.Append(logId, "Quit", error.ToString()); }
        Exit();
    }

    /// <summary>"DBoard.exe --restart": started by an error window while the old tray may still be closing.</summary>
    internal const string RestartArgument = "--restart";

    private async void StartTray(bool waitForPrevious, bool startup = false)
    {
        instanceMutex = new Mutex(false, TrayCommands.MutexName);
        try { ownsMutex = instanceMutex.WaitOne(waitForPrevious ? TimeSpan.FromSeconds(10) : TimeSpan.Zero); }
        catch (AbandonedMutexException) { ownsMutex = true; }
        if (!ownsMutex)
        {
            await TrayCommands.SendAsync(null);
            instanceMutex.Dispose();
            Exit();
            return;
        }
        // Only the tray is watched by the watchdog; the tray watches the board processes itself.
        CrashMonitor.Start(logId);
        Watchdog.EnsureRunning(logId);
        tray = new TrayHost(this);
        tray.Start(startup);
    }

    internal void Shutdown()
    {
        CrashMonitor.MarkCleanExit();
        tray?.Dispose();
        if (ownsMutex) { instanceMutex?.ReleaseMutex(); ownsMutex = false; }
        instanceMutex?.Dispose();
        Exit();
    }

    private void FatalError(object? error)
    {
        if (Interlocked.Exchange(ref handlingFatalError, 1) != 0) return;
        CrashLog.Append(activeLogId, worker ? "Board" : "Tray", error?.ToString() ?? Texts.Get("UnknownError"));
        // A board only logs and exits: the tray sees the exit code and shows one error window with "restart".
        if (worker) Environment.Exit(1);

        const int RestartId = 1, CloseId = 2;
        int choice = ErrorDialog.Show(Texts.Get("CrashCaption"), Texts.Get("TrayCrash"), Texts.Get("TrayCrashInfo"),
            [new ErrorDialog.Choice(RestartId, Texts.Get("Restart")), new ErrorDialog.Choice(CloseId, Texts.Get("Close"))],
            CloseId, details: error?.ToString(), logPath: CrashLog.PathFor(activeLogId));
        // The user has been told: the watchdog must not report this exit a second time.
        CrashMonitor.MarkCleanExit();
        if (choice == RestartId)
        {
            try { AppProcess.Start(RestartArgument)?.Dispose(); }
            catch (Exception startError) { CrashLog.Append(activeLogId, "Restart", startError.ToString()); }
        }
        Environment.Exit(1);
    }
}
