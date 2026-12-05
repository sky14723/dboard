using System.Diagnostics;
using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Dispatching;

namespace DBoard;

// Keep mode processes separate so a camera driver crash cannot destroy the other boards.
internal sealed class TrayHost : IDisposable
{
    private sealed record Worker(Process Process, Guid LogId);
    private readonly App app;
    private readonly Dictionary<BoardMode, Worker> workers = [];
    private readonly CancellationTokenSource stop = new();
    private readonly DispatcherQueueTimer revealTimer;
    private readonly TrayIcon icon;
    private LauncherWindow? launcher;
    private BoardMode? activeMode;
    private bool closing;
    private bool showingCrash;

    public TrayHost(App app)
    {
        this.app = app;
        revealTimer = app.Queue.CreateTimer();
        revealTimer.Interval = TimeSpan.FromMilliseconds(70);
        revealTimer.Tick += (_, _) => RevealActiveMode();
        icon = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DBoard.ico"), "DBoard");
        icon.Activated += ShowLauncher;
        icon.MenuItems = () => new (string? Text, bool Enabled, Action? Action)[]
        {
            (Texts.Get("Open"), true, ShowLauncher),
            (null, false, null),
            (Texts.Get("Keyboard"), true, () => OpenMode(BoardMode.Keyboard)),
            (Texts.Get("Touch"), true, () => OpenMode(BoardMode.Touch)),
            (Texts.Get("Camera"), true, () => OpenMode(BoardMode.Camera)),
            (null, false, null),
            (Texts.Get("Exit"), true, () => _ = ExitAsync())
        };
    }

    public void Start()
    {
        Update.UpdateService.PrepareForUpdateAsync = PrepareUpdateAsync;
        // The updater replaces this exe: take the icon out of the notification area before leaving.
        Update.UpdateService.ExitingForUpdate = () => { closing = true; icon.Dispose(); };
        Listen();
        ShowLauncher();
    }

    private async Task<bool> PrepareUpdateAsync()
    {
        foreach (var entry in workers.ToArray())
        {
            if (entry.Value.Process.HasExited) continue;
            var handle = ModeWindows.Find(entry.Key,entry.Value.Process.Id);
            if (handle == 0) return false;
            ModeWindows.Close(handle);
            try { await entry.Value.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); }
            catch (TimeoutException) { return false; }
        }
        return true;
    }
    private async void Listen()
    {
        try
        {
            await TrayCommands.ListenAsync(command =>
            {
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!app.Queue.TryEnqueue(() =>
                {
                    try
                    {
                        if (command == TrayCommands.OpenUpdate) Update.UpdateWindow.Open();
                        else if (command == TrayCommands.Quit) _ = ExitAsync();
                        else if (command != 0) OpenMode((BoardMode)command);
                        else if (activeMode.HasValue) RevealActiveMode();
                        else ShowLauncher();
                        done.TrySetResult();
                    }
                    catch (Exception error) { done.TrySetException(error); }
                })) done.TrySetCanceled();
                return done.Task;
            }, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error)
        {
            CrashLog.Append(Guid.Empty, "Tray command listener", error.ToString());
            if (!closing) await ExitAsync();
        }
    }

    private void ShowLauncher()
    {
        if (closing || showingCrash || !ConcealActiveMode()) return;
        if (launcher is null)
        {
            launcher = new LauncherWindow();
            launcher.ModeSelected += OpenMode;
            launcher.Closed += (_, _) => launcher = null;
        }
        Appearance.ApplyCurrent(launcher);
        launcher.AppWindow.Show();
        launcher.Activate();
    }

    private bool ConcealActiveMode()
    {
        if (activeMode is BoardMode mode && workers.TryGetValue(mode, out var worker) && !worker.Process.HasExited)
        {
            var handle = ModeWindows.Find(mode, worker.Process.Id);
            if (handle != 0 && !ModeWindows.Conceal(handle)) return false;
        }
        activeMode = null;
        revealTimer.Stop();
        return true;
    }

    private void RevealActiveMode()
    {
        if (activeMode is not BoardMode mode || !workers.TryGetValue(mode, out var worker) || worker.Process.HasExited)
        { revealTimer.Stop(); return; }
        var handle = ModeWindows.Find(mode, worker.Process.Id);
        if (handle != 0 && ModeWindows.Reveal(handle)) revealTimer.Stop();
        else revealTimer.Start();
    }

    private void OpenMode(BoardMode mode)
    {
        if (closing || showingCrash) return;
        if (activeMode == mode) { RevealActiveMode(); return; }
        if (!ConcealActiveMode()) return;
        launcher?.AppWindow.Hide();
        if (workers.TryGetValue(mode, out var old) && old.Process.HasExited) HandleExit(mode, old);
        if (!workers.ContainsKey(mode))
        {
            var id = Guid.NewGuid();
            try
            {
                var process = AppProcess.Start("--mode", mode.ToString(), Environment.ProcessId.ToString(CultureInfo.InvariantCulture), id.ToString("N"))
                    ?? throw new InvalidOperationException(Texts.Get("CannotStartProcess"));
                var worker = new Worker(process, id);
                workers.Add(mode, worker);
                process.Exited += (_, _) => app.Queue.TryEnqueue(() => HandleExit(mode, worker));
                process.EnableRaisingEvents = true;
            }
            catch (Exception error)
            {
                CrashLog.Append(id, BoardModes.GetTitle(mode), error.ToString());
                ShowCrash(new CrashInfo(mode, null, 1, id));
                return;
            }
        }
        activeMode = mode;
        RevealActiveMode();
    }

    private void HandleExit(BoardMode mode, Worker worker)
    {
        if (closing || !workers.TryGetValue(mode, out var current) || current != worker) return;
        workers.Remove(mode);
        if (activeMode == mode) { activeMode = null; revealTimer.Stop(); }
        var crash = new CrashInfo(mode, worker.Process.Id, worker.Process.ExitCode, worker.LogId);
        worker.Process.Dispose();
        if (crash.ExitCode == 0) return;
        CrashLog.Append(crash.LogId, crash.Title, Texts.Get("ExitCode") + " " + crash.Code);
        ShowCrash(crash);
    }

    private void ShowCrash(CrashInfo crash)
    {
        showingCrash = true;
        bool restart;
        try { restart = CrashDialog.Show(crash); }
        finally { showingCrash = false; }
        if (restart && crash.Mode is BoardMode mode) OpenMode(mode);
        else if (!activeMode.HasValue) ShowLauncher();
    }

    private async Task ExitAsync()
    {
        if (closing) return;
        // Ask each board to close. Its unsaved-work dialog may cancel the exit.
        foreach (var entry in workers.ToArray())
        {
            if (entry.Value.Process.HasExited) continue;
            var handle = ModeWindows.Find(entry.Key, entry.Value.Process.Id);
            if (handle == 0) continue;
            ModeWindows.Close(handle);
            // Do not terminate a process with unsaved work on a timeout.
            try { await entry.Value.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); }
            catch (TimeoutException) { return; }
        }
        closing = true;
        revealTimer.Stop();
        stop.Cancel();
        if (launcher is not null)
        {
            launcher.AllowClose = true;
            launcher.Close();
        }
        app.Shutdown();
    }

    public void Dispose()
    {
        stop.Cancel();
        revealTimer.Stop();
        icon.Dispose();
        foreach (var worker in workers.Values) worker.Process.Dispose();
        stop.Dispose();
    }
}
