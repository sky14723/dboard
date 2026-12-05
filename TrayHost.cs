using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace DBoard;

internal sealed class TrayHost : IDisposable
{
    private sealed record Worker(Process Process, Guid LogId);

    private readonly App app;
    private readonly Dictionary<BoardMode, Worker> workers = [];
    private readonly CancellationTokenSource stop = new();
    private readonly Forms.ContextMenuStrip menu = new();
    private readonly Icon? icon;
    private readonly Forms.NotifyIcon notifyIcon;
    private bool closing;

    public TrayHost(App app)
    {
        this.app = app;
        icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        foreach (var mode in Enum.GetValues<BoardMode>())
        {
            var item = new Forms.ToolStripMenuItem(BoardModes.GetTitle(mode));
            item.Click += (_, _) => OpenMode(mode);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("DBoard 종료", null, async (_, _) => await ExitAsync());
        notifyIcon = new Forms.NotifyIcon
        {
            Text = "DBoard",
            Icon = icon ?? SystemIcons.Application,
            ContextMenuStrip = menu
        };
        notifyIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
                ShowMenu();
        };
    }

    public void Start()
    {
        notifyIcon.Visible = true;
        Listen();
    }

    private async void Listen()
    {
        try
        {
            await TrayCommands.ListenAsync(mode => app.Dispatcher.InvokeAsync(() =>
            {
                if (closing)
                    return;
                if (mode is BoardMode selected)
                    OpenMode(selected);
                else
                    ShowMenu();
            }).Task, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
    }

    private void ShowMenu()
    {
        if (closing)
            return;

        if (menu.Visible)
        {
            menu.Close();
            return;
        }

        SetForegroundWindow(menu.Handle);
        menu.Show(Forms.Cursor.Position);
    }

    private void OpenMode(BoardMode mode)
    {
        if (closing)
            return;

        if (mode != BoardMode.Touch && workers.TryGetValue(BoardMode.Touch, out var touch) && !touch.Process.HasExited)
        {
            touch.Process.Refresh();
            var touchWindow = touch.Process.MainWindowHandle;
            if (touchWindow != IntPtr.Zero && (GetWindowLong(touchWindow, -20) & 0x8) != 0)
                ShowWindowAsync(touchWindow, 6);
        }

        if (workers.TryGetValue(mode, out var current))
        {
            if (current.Process.HasExited)
            {
                HandleExit(mode, current);
                return;
            }

            current.Process.Refresh();
            var window = current.Process.MainWindowHandle;
            if (window != IntPtr.Zero)
            {
                if (IsIconic(window))
                    ShowWindowAsync(window, 9);
                SetForegroundWindow(window);
            }
            return;
        }

        var logId = Guid.NewGuid();
        Process process;
        try
        {
            process = App.StartProcess("--mode", mode.ToString(),
                Environment.ProcessId.ToString(CultureInfo.InvariantCulture), logId.ToString("N"))
                ?? throw new InvalidOperationException("Windows에서 프로세스를 시작할 수 없습니다.");
        }
        catch (Exception error)
        {
            CrashLog.Append(logId, BoardModes.GetTitle(mode), error.ToString());
            ShowCrash(new CrashInfo(mode, null, 1, logId));
            return;
        }

        var worker = new Worker(process, logId);
        workers.Add(mode, worker);
        process.Exited += (_, _) => _ = app.Dispatcher.InvokeAsync(() => HandleExit(mode, worker));
        process.EnableRaisingEvents = true;
    }

    private void HandleExit(BoardMode mode, Worker worker)
    {
        if (closing || !workers.TryGetValue(mode, out var current) || current != worker)
            return;

        workers.Remove(mode);
        var process = worker.Process;
        var crash = new CrashInfo(mode, process.Id, process.ExitCode, worker.LogId);
        process.Dispose();
        if (crash.ExitCode == 0)
            return;

        CrashLog.Append(crash.LogId, $"{crash.Title} 비정상 종료", $"종료 코드 {crash.Code}{Environment.NewLine}프로세스 ID {crash.Pid}");
        ShowCrash(crash);
    }

    private void ShowCrash(CrashInfo crash)
    {
        var window = new CrashWindow(crash) { Topmost = true };
        window.Closed += (_, _) =>
        {
            if (window.RestartRequested && crash.Mode is BoardMode mode)
                OpenMode(mode);
        };
        window.Show();
        window.Activate();
        window.Topmost = false;
    }

    private async Task ExitAsync()
    {
        if (closing)
            return;

        closing = true;
        notifyIcon.Visible = false;
        stop.Cancel();
        await Task.WhenAll(workers.Values.Select(worker => CloseWorkerAsync(worker.Process)));
        app.Shutdown();
    }

    private static async Task CloseWorkerAsync(Process process)
    {
        try
        {
            if (process.HasExited)
                return;
            process.CloseMainWindow();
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
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
            {
            }
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        notifyIcon.Dispose();
        menu.Dispose();
        icon?.Dispose();
        foreach (var worker in workers.Values)
            worker.Process.Dispose();
        stop.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint window, int command);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);
}
