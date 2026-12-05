using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace DBoard;

public partial class App : Application
{
    private readonly Guid logId = Guid.NewGuid();
    private TrayHost? tray;
    private Mutex? instanceMutex;
    private bool ownsMutex;
    private Process? parent;
    private bool worker;
    private Guid activeLogId;
    private string logContext = Texts.Get("Tray");
    private int handlingFatalError;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        System.Windows.Forms.Application.EnableVisualStyles();
        activeLogId = logId;
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            FatalError(args.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => FatalError(args.ExceptionObject);

        try
        {
            if (e.Args is ["--mode", var value, var owner, var runId] &&
                BoardModes.TryParse(value, out var mode) && int.TryParse(owner, out var parentId) &&
                Guid.TryParseExact(runId, "N", out var workerLog))
            {
                StartMode(mode, parentId, workerLog);
                return;
            }

            if (e.Args is ["--tray-error", var pid, var code, var log] && int.TryParse(pid, out var sourcePid) &&
                int.TryParse(code, out var exitCode) && Guid.TryParseExact(log, "N", out var sourceLog))
            {
                ShowTrayError(new CrashInfo(null, sourcePid, exitCode, sourceLog));
                return;
            }

            StartTray();
        }
        catch (Exception error)
        {
            FatalError(error);
        }
    }

    private async void StartTray()
    {
        instanceMutex = new Mutex(false, TrayCommands.MutexName);
        try
        {
            ownsMutex = instanceMutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            ownsMutex = true;
        }

        if (!ownsMutex)
        {
            await TrayCommands.SendAsync(null);
            Shutdown();
            return;
        }

        tray = new TrayHost(this);
        tray.Start();
    }

    private void StartMode(BoardMode mode, int parentId, Guid workerLog)
    {
        worker = true;
        activeLogId = workerLog;
        logContext = BoardModes.GetTitle(mode);
        try
        {
            parent = Process.GetProcessById(parentId);
            parent.Exited += (_, _) => _ = Dispatcher.InvokeAsync(() => Shutdown());
            parent.EnableRaisingEvents = true;
        }
        catch (ArgumentException)
        {
            Shutdown();
            return;
        }

        var window = new MainWindow(mode);
        MainWindow = window;
        window.Closed += (_, _) => Shutdown();
        var handle = new WindowInteropHelper(window).EnsureHandle();
        HwndSource.FromHwnd(handle).AddHook(window.HandleHostMessage);
    }

    private void ShowTrayError(CrashInfo crash)
    {
        worker = true;
        activeLogId = crash.LogId;
        if (CrashDialog.Show(crash))
            StartProcess()?.Dispose();
        Shutdown();
    }

    private void FatalError(object? error)
    {
        if (Interlocked.Exchange(ref handlingFatalError, 1) != 0)
            return;

        CrashLog.Append(activeLogId, $"{logContext} · PID {Environment.ProcessId}", error?.ToString() ?? Texts.Get("UnknownError"));
        if (!worker)
        {
            try
            {
                StartProcess("--tray-error", Environment.ProcessId.ToString(CultureInfo.InvariantCulture), "1",
                    activeLogId.ToString("N"))?.Dispose();
            }
            catch (Exception startError)
            {
                CrashLog.Append(activeLogId, Texts.Get("CannotShowError"), startError.ToString());
            }
        }

        Environment.Exit(1);
    }

    internal static Process? StartProcess(params string[] args)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException(Texts.Get("CannotFindExecutable"));
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        return Process.Start(start);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        tray?.Dispose();
        parent?.Dispose();
        if (ownsMutex)
            instanceMutex?.ReleaseMutex();
        instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
