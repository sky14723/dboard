using System.Diagnostics;
using System.Drawing;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace DBoard;

internal sealed class TrayHost : IDisposable
{
    private sealed record Worker(Process Process, Guid LogId);

    private readonly App app;
    private readonly Dictionary<BoardMode, Worker> workers = [];
    private readonly Queue<CrashInfo> crashes = new();
    private readonly CancellationTokenSource stop = new();
    private readonly TrayMenu menu = new();
    private readonly Forms.Timer leftClick = new() { Interval = Forms.SystemInformation.DoubleClickTime };
    private readonly DispatcherTimer revealTimer = new() { Interval = TimeSpan.FromMilliseconds(70) };
    private readonly Icon? icon;
    private readonly Forms.NotifyIcon notifyIcon;
    private LauncherWindow? launcher;
    private BoardMode? activeMode;
    private bool showingCrash;
    private bool closing;

    public TrayHost(App app)
    {
        this.app = app;
        icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        notifyIcon = new Forms.NotifyIcon { Text = "DBoard", Icon = icon ?? SystemIcons.Application };
        notifyIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Right)
            {
                leftClick.Stop();
                ShowMenu();
            }
            else if (args.Button == Forms.MouseButtons.Left && args.Clicks == 1)
            {
                leftClick.Start();
            }
        };
        notifyIcon.MouseDoubleClick += (_, args) =>
        {
            if (args.Button != Forms.MouseButtons.Left)
                return;
            leftClick.Stop();
            ShowLauncher();
        };
        leftClick.Tick += (_, _) =>
        {
            leftClick.Stop();
            ShowMenu();
        };
        revealTimer.Tick += (_, _) => RevealActiveMode();
    }

    public void Start()
    {
        notifyIcon.Visible = true;
        Listen();
        ShowLauncher();
    }

    private async void Listen()
    {
        try
        {
            await TrayCommands.ListenAsync(mode => app.Dispatcher.InvokeAsync(() =>
            {
                if (mode is BoardMode selected)
                    OpenMode(selected);
                else
                    BringCurrentScreen();
            }).Task, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
    }

    private async void ShowMenu()
    {
        if (closing)
            return;

        int item = menu.Show();
        if (item == TrayMenu.Open)
            ShowLauncher();
        else if (item == TrayMenu.Exit)
            await ExitAsync();
        else if (item > 0 && item <= byte.MaxValue && Enum.IsDefined((BoardMode)item))
            OpenMode((BoardMode)item);
    }

    private void ShowLauncher()
    {
        if (closing || ActivateCrash() || !ConcealActiveMode())
            return;

        if (launcher is null)
        {
            var window = new LauncherWindow();
            launcher = window;
            window.ModeSelected += OpenMode;
            window.Closed += (_, _) => launcher = null;
            window.Show();
        }
        if (launcher.WindowState == WindowState.Minimized)
            launcher.WindowState = WindowState.Normal;
        launcher.Activate();
    }

    private void BringCurrentScreen()
    {
        if (closing || ActivateCrash())
            return;
        if (activeMode.HasValue)
            RevealActiveMode();
        else
            ShowLauncher();
    }

    private bool ConcealActiveMode()
    {
        if (activeMode is BoardMode mode && workers.TryGetValue(mode, out var worker) && !worker.Process.HasExited)
        {
            var window = ModeWindows.Find(mode, worker.Process.Id);
            if (window != 0 && !ModeWindows.Conceal(window))
                return false;
        }

        activeMode = null;
        revealTimer.Stop();
        return true;
    }

    private void RevealActiveMode()
    {
        if (activeMode is not BoardMode mode || !workers.TryGetValue(mode, out var worker) || worker.Process.HasExited)
        {
            revealTimer.Stop();
            return;
        }

        var window = ModeWindows.Find(mode, worker.Process.Id);
        if (window != 0 && ModeWindows.Reveal(window))
            revealTimer.Stop();
        else
            revealTimer.Start();
    }

    private void OpenMode(BoardMode mode)
    {
        if (closing || ActivateCrash())
            return;

        if (activeMode == mode)
        {
            RevealActiveMode();
            return;
        }

        if (!ConcealActiveMode())
            return;

        launcher?.Close();
        if (workers.TryGetValue(mode, out var current) && current.Process.HasExited)
        {
            HandleExit(mode, current);
            if (crashes.Count > 0)
                return;
        }

        if (!workers.ContainsKey(mode) && !StartWorker(mode))
            return;

        activeMode = mode;
        RevealActiveMode();
    }

    private bool StartWorker(BoardMode mode)
    {
        var logId = Guid.NewGuid();
        Process process;
        try
        {
            process = App.StartProcess("--mode", mode.ToString(),
                Environment.ProcessId.ToString(CultureInfo.InvariantCulture), logId.ToString("N"))
                ?? throw new InvalidOperationException(Texts.Get("CannotStartProcess"));
        }
        catch (Exception error)
        {
            CrashLog.Append(logId, BoardModes.GetTitle(mode), error.ToString());
            QueueCrash(new CrashInfo(mode, null, 1, logId));
            return false;
        }

        var worker = new Worker(process, logId);
        workers.Add(mode, worker);
        process.Exited += (_, _) => _ = app.Dispatcher.InvokeAsync(() => HandleExit(mode, worker));
        process.EnableRaisingEvents = true;
        return true;
    }

    private void HandleExit(BoardMode mode, Worker worker)
    {
        if (closing || !workers.TryGetValue(mode, out var current) || current != worker)
            return;

        if (activeMode == mode)
        {
            activeMode = null;
            revealTimer.Stop();
        }
        workers.Remove(mode);
        var process = worker.Process;
        var crash = new CrashInfo(mode, process.Id, process.ExitCode, worker.LogId);
        process.Dispose();
        if (crash.ExitCode == 0)
            return;

        CrashLog.Append(crash.LogId, Texts.Format("UnexpectedExit", crash.Title),
            $"{Texts.Get("ExitCode")} {crash.Code}{Environment.NewLine}{Texts.Get("Pid")} {crash.Pid}");
        QueueCrash(crash);
    }

    private void QueueCrash(CrashInfo crash)
    {
        crashes.Enqueue(crash);
        _ = app.Dispatcher.InvokeAsync(ShowCrashes, DispatcherPriority.Background);
    }

    private void ShowCrashes()
    {
        if (closing || showingCrash || crashes.Count == 0)
            return;

        var resumeMode = activeMode;
        bool resumeLauncher = launcher is not null;
        if (!ConcealActiveMode())
            return;
        launcher?.Close();

        showingCrash = true;
        try
        {
            while (!closing && crashes.TryDequeue(out var crash))
                if (CrashDialog.Show(crash))
                    resumeMode = crash.Mode;
        }
        finally
        {
            showingCrash = false;
        }

        if (closing)
            return;
        if (resumeMode is BoardMode mode)
            OpenMode(mode);
        else if (resumeLauncher)
            ShowLauncher();
    }

    private bool ActivateCrash()
    {
        if (!showingCrash)
            return false;

        var window = ModeWindows.Find(CrashDialog.Caption, Environment.ProcessId);
        if (window != 0)
            ModeWindows.Activate(window);
        return true;
    }

    private async Task ExitAsync()
    {
        if (closing)
            return;

        closing = true;
        notifyIcon.Visible = false;
        revealTimer.Stop();
        stop.Cancel();
        if (showingCrash)
        {
            var window = ModeWindows.Find(CrashDialog.Caption, Environment.ProcessId);
            if (window != 0)
                ModeWindows.Close(window);
        }
        await Task.WhenAll(workers.Select(entry => CloseWorkerAsync(entry.Key, entry.Value.Process)));
        app.Shutdown();
    }

    private static async Task CloseWorkerAsync(BoardMode mode, Process process)
    {
        try
        {
            if (process.HasExited)
                return;
            var window = ModeWindows.Find(mode, process.Id);
            if (window != 0)
                ModeWindows.Close(window);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (TimeoutException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or TimeoutException)
            {
            }
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        revealTimer.Stop();
        leftClick.Dispose();
        notifyIcon.Dispose();
        menu.Dispose();
        icon?.Dispose();
        foreach (var worker in workers.Values)
            worker.Process.Dispose();
        stop.Dispose();
    }
}
