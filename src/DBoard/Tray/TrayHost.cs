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
    // The camera shown as a small window beside the board (not the active mode).
    private bool cameraBeside;
    private int cameraBesideAttempts;
    private readonly DispatcherQueueTimer cameraBesideTimer;
    // The floating pen button, shown while the digital board is not.
    private FloatingPen? pen;
    private readonly DispatcherQueueTimer penTimer;

    public TrayHost(App app)
    {
        this.app = app;
        revealTimer = app.Queue.CreateTimer();
        revealTimer.Interval = TimeSpan.FromMilliseconds(70);
        revealTimer.Tick += (_, _) => RevealActiveMode();
        cameraBesideTimer = app.Queue.CreateTimer();
        cameraBesideTimer.Interval = TimeSpan.FromMilliseconds(70);
        cameraBesideTimer.Tick += (_, _) => ShowCameraBeside();
        penTimer = app.Queue.CreateTimer();
        penTimer.Interval = TimeSpan.FromSeconds(1);
        penTimer.Tick += (_, _) => UpdatePen();
        icon = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DBoard.ico"), "DBoard");
        icon.Activated += ShowLauncher;
        icon.MenuItems = () => new (string? Text, bool Enabled, Action? Action)[]
        {
            (Texts.Get("Open"), true, ShowLauncher),
            (null, false, null),
            (Texts.Get("Keyboard"), true, () => OpenMode(BoardMode.Keyboard)),
            (Texts.Get("Touch"), true, () => OpenMode(BoardMode.Touch)),
            (Texts.Get("Camera"), true, () => OpenMode(BoardMode.Camera)),
            (Texts.Get("Lesson"), true, () => OpenMode(BoardMode.Lesson)),
            (Texts.Get("Classroom"), true, () => OpenMode(BoardMode.Classroom)),
            (Texts.Get("GroupScoreboard"), true, OpenScoreboard),
            (null, false, null),
            (Texts.Get("Timer"), true, TimerWindow.Open),
            (Texts.Get("NumberBoard"), true, NumberBoardWindow.Open),
            (Texts.Get("Roulette"), true, () => ClassTools.Open("Roulette")),
            (Texts.Get("Lottery"), true, () => ClassTools.Open("Lottery")),
            (Texts.Get("Dice"), true, () => ClassTools.Open("Dice")),
            (Texts.Get("ClockLearn"), true, () => ClassTools.Open("ClockLearn")),
            (Texts.Get("Magnifier"), true, () => ClassTools.Open("Magnifier")),
            (Texts.Get("QrCode"), true, QrWindow.Open),
            (Texts.Get("NoiseMeter"), true, () => ClassTools.Open("NoiseMeter")),
            (Texts.Get(WirelessMicTool.IsOn ? "WirelessMicOff" : "WirelessMic"), true, () => { if (WirelessMicTool.IsOn) WirelessMicTool.TurnOff(); else ClassTools.Open("WirelessMic"); }),
            (Texts.Get("Seats"), true, () => ClassTools.Open("Seats")),
            (Texts.Get(PointerHighlight.IsOn ? "PointerHighlightOff" : "PointerHighlightOn"), true, PointerHighlight.Toggle),
            (Texts.Get("Vote"), true, () => ClassTools.Open("Vote")),
            (Texts.Get("Sign"), true, () => ClassTools.Open("Sign")),
            (Texts.Get("Attention"), true, () => ClassTools.Open("Attention")),
            (Texts.Get("Shade"), true, () => ClassTools.Open("Shade")),
            (Texts.Get("MathTools"), true, () => ClassTools.Open("MathTools")),
            (null, false, null),
            (Texts.Get("DDay"), true, () => ClassTools.Open("DDay")),
            (Texts.Get("StickyNotes"), true, () => ClassTools.Open("StickyNotes")),
            (Texts.Get("Clock"), true, () => ClassTools.Open("Clock")),
            (Texts.Get("Calendar"), true, () => ClassTools.Open("Calendar")),
            (null, false, null),
            (Texts.Get("AppSettings"), true, SettingsWindow.Open),
            (Texts.Get("Exit"), true, () => _ = ExitAsync())
        };
    }

    /// <param name="startup">Started with Windows: the start window may stay hidden, and D-days and sticky notes may come up.</param>
    public void Start(bool startup = false)
    {
        Update.UpdateService.PrepareForUpdateAsync = PrepareUpdateAsync;
        AutoStart.Refresh();
        SettingsWindow.PenButtonChanged += UpdatePen;
        // The updater replaces this exe: take the icon out of the notification area before leaving.
        Update.UpdateService.ExitingForUpdate = () => { closing = true; penTimer.Stop(); pen?.Dispose(); pen = null; icon.Dispose(); };
        Listen();
        try
        {
            pen = new FloatingPen();
            pen.Clicked += OpenBoardOverScreen;
            pen.MenuRequested += ShowPenMenu;
        }
        catch (Exception error)
        {
            // A missing pen button must not stop DBoard.
            CrashLog.Append(Guid.Empty, "Pen button", error.ToString());
            pen = null;
        }
        UpdatePen();
        penTimer.Start();
        if (!startup || !AutoStart.HideLauncher) ShowLauncher();
        if (startup && AutoStart.OpenDDays) DDayWindow.OpenSaved();
        if (startup && AutoStart.OpenNotes) StickyNoteWindow.OpenSaved();
        if (startup && AutoStart.OpenCalendar) CalendarWindow.OpenSaved();
    }

    /// <summary>The pen button shows while the digital board is closed or hidden; it follows the chosen monitor.</summary>
    private void UpdatePen()
    {
        if (pen is null) return;
        bool show = !closing && !preparingUpdate && DisplayPlacement.PenButton && activeMode != BoardMode.Touch;
        pen.SetVisible(show);
        if (show) pen.Refresh();
    }

    /// <summary>Holding the pen button: which board to open, hide the button, or quit DBoard.</summary>
    private void ShowPenMenu()
    {
        if (closing || showingCrash) return;
        icon.ShowMenu(new (string? Text, bool Enabled, Action? Action)[]
        {
            (Texts.Get("PenMenuTransparent"), true, () => OpenBoardOverScreen(2)),
            (Texts.Get("Blackboard"), true, () => OpenBoardOverScreen(0)),
            (Texts.Get("Greenboard"), true, () => OpenBoardOverScreen(3)),
            (Texts.Get("Whiteboard"), true, () => OpenBoardOverScreen(1)),
            (null, false, null),
            (Texts.Get("PenMenuHide"), true, () => { DisplayPlacement.PenButton = false; UpdatePen(); }),
            (Texts.Get("Exit"), true, () => _ = ExitAsync()),
        });
    }

    /// <summary>The pen button: the digital board opens in its transparent mode, to draw over what is on screen.</summary>
    private void OpenBoardOverScreen() => OpenBoardOverScreen(2);

    private void OpenBoardOverScreen(int background)
    {
        if (closing || showingCrash) return;
        MainWindow.RequestTransparentStart(pen?.Bounds, background);
        OpenMode(BoardMode.Touch);
        UpdatePen();
    }

    private bool preparingUpdate;

    private async Task<bool> PrepareUpdateAsync()
    {
        // Stays set once the workers are closed: their exit notices can arrive after this returns.
        preparingUpdate = true;
        bool closed = await CloseWorkersForUpdateAsync();
        if (!closed) preparingUpdate = false;
        return closed;
    }

    private async Task<bool> CloseWorkersForUpdateAsync()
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
                        else if (command == TrayCommands.CameraBeside) OpenCameraBeside();
                        else if (command == TrayCommands.NumberBoard) NumberBoardWindow.Open(onTop: true);
                        else if (ClassTools.IsCommand(command)) ClassTools.Run(command);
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
            launcher.ScoreboardSelected += OpenScoreboard;
            launcher.Closed += (_, _) => launcher = null;
        }
        Appearance.ApplyCurrent(launcher);
        CenterOnScreen(launcher.AppWindow);
        launcher.AppWindow.Show();
        launcher.Activate();
    }

    /// <summary>The start window opens in the middle of the chosen monitor (automatic: the one with the mouse).</summary>
    private static void CenterOnScreen(Microsoft.UI.Windowing.AppWindow window)
    {
        var work = DisplayPlacement.Target().WorkArea;
        var size = window.Size;
        window.Move(new Windows.Graphics.PointInt32(work.X + Math.Max(0, (work.Width - size.Width) / 2), work.Y + Math.Max(0, (work.Height - size.Height) / 2)));
    }

    private bool ConcealActiveMode()
    {
        if (activeMode is BoardMode mode && workers.TryGetValue(mode, out var worker) && !worker.Process.HasExited)
        {
            var handle = ModeWindows.Find(mode, worker.Process.Id);
            if (handle != 0 && !ModeWindows.Conceal(handle)) return false;
        }
        // The small camera belongs to the board: it leaves with it.
        if (cameraBeside && workers.TryGetValue(BoardMode.Camera, out var camera) && !camera.Process.HasExited)
        {
            var handle = ModeWindows.Find(BoardMode.Camera, camera.Process.Id);
            if (handle != 0) ModeWindows.Conceal(handle);
        }
        cameraBeside = false;
        cameraBesideTimer.Stop();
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

    private async void OpenMode(BoardMode mode)
    {
        if (closing || showingCrash) return;
        if (activeMode == mode) { RevealActiveMode(); return; }
        if (mode == BoardMode.Camera && !await CameraReadyAsync()) return;
        if (closing || showingCrash || activeMode == mode) return;
        // Opening the camera in full from its small window: it grows, it isn't closed first.
        if (mode == BoardMode.Camera) { cameraBeside = false; cameraBesideTimer.Stop(); }
        if (!ConcealActiveMode()) return;
        launcher?.AppWindow.Hide();
        if (!EnsureWorker(mode)) return;
        activeMode = mode;
        RevealActiveMode();
    }

    /// <summary>The group scoreboard on its own: the classroom screens, opened on the scoreboard.</summary>
    /// <summary>The group scoreboard: a card window over whatever is on screen (the classroom screens keep their own view of it).</summary>
    private void OpenScoreboard() => ClassTools.Open("Scoreboard");

    private bool askingAboutCamera;

    /// <summary>
    /// Before the document camera starts: is a USB camera plugged in? If not, a Windows message box
    /// says so and asks whether to open it anyway (it turns the camera on by itself once plugged in).
    /// A camera process that is already running is just shown.
    /// </summary>
    private async Task<bool> CameraReadyAsync()
    {
        if (workers.TryGetValue(BoardMode.Camera, out var running) && !running.Process.HasExited) return true;
        if (askingAboutCamera) return false;
        askingAboutCamera = true;
        try
        {
            try
            {
                if ((await CameraDevices.FindUsbCamerasAsync()).Length > 0) return true;
            }
            catch (Exception error)
            {
                CrashLog.Append(Guid.Empty, "Camera enumeration", error.ToString());
                return true; // can't tell: let the camera window say what it finds
            }
            const uint YesNo = 0x4, Information = 0x40, DefaultNo = 0x100, Foreground = 0x10000, TopMost = 0x40000;
            // On a worker thread so the tray keeps answering while the box is open.
            int answer = await Task.Run(() => Native.MessageBoxW(0, Texts.Get("NoCameraPrompt"), BoardModes.GetWindowTitle(BoardMode.Camera),
                YesNo | Information | DefaultNo | Foreground | TopMost));
            return answer == 6; // IDYES
        }
        finally
        {
            askingAboutCamera = false;
        }
    }

    /// <summary>Starts the mode's process if it isn't running. <paramref name="compact"/> starts the camera small.</summary>
    private bool EnsureWorker(BoardMode mode, bool compact = false)
    {
        if (workers.TryGetValue(mode, out var old) && old.Process.HasExited) HandleExit(mode, old);
        if (workers.ContainsKey(mode)) return true;
        var id = Guid.NewGuid();
        try
        {
            string[] args = ["--mode", mode.ToString(), Environment.ProcessId.ToString(CultureInfo.InvariantCulture), id.ToString("N")];
            var process = AppProcess.Start(compact ? [.. args, App.CompactArgument] : args)
                ?? throw new InvalidOperationException(Texts.Get("CannotStartProcess"));
            var worker = new Worker(process, id);
            workers.Add(mode, worker);
            process.Exited += (_, _) => app.Queue.TryEnqueue(() => HandleExit(mode, worker));
            process.EnableRaisingEvents = true;
            return true;
        }
        catch (Exception error)
        {
            CrashLog.Append(id, BoardModes.GetTitle(mode), error.ToString());
            ShowCrash(new CrashInfo(mode, null, 1, id));
            return false;
        }
    }

    /// <summary>The board's camera button: the camera opens as a small window beside the board, which stays open.</summary>
    private async void OpenCameraBeside()
    {
        if (closing || showingCrash) return;
        if (activeMode == BoardMode.Camera) { RevealActiveMode(); return; }
        if (!await CameraReadyAsync() || closing || showingCrash) return;
        if (!EnsureWorker(BoardMode.Camera, compact: true)) return;
        cameraBeside = true;
        cameraBesideAttempts = 0;
        ShowCameraBeside();
    }

    private void ShowCameraBeside()
    {
        if (!cameraBeside || !workers.TryGetValue(BoardMode.Camera, out var worker) || worker.Process.HasExited)
        { cameraBesideTimer.Stop(); return; }
        var handle = ModeWindows.Find(BoardMode.Camera, worker.Process.Id);
        // A new camera process shows itself small; an existing one is asked to. Give a slow start 10 s.
        if ((handle != 0 && ModeWindows.Compact(handle)) || ++cameraBesideAttempts > 140) cameraBesideTimer.Stop();
        else cameraBesideTimer.Start();
    }

    private void HandleExit(BoardMode mode, Worker worker)
    {
        if (closing || !workers.TryGetValue(mode, out var current) || current != worker) return;
        workers.Remove(mode);
        bool wasShown = activeMode == mode;
        if (wasShown) { activeMode = null; revealTimer.Stop(); }
        if (mode == BoardMode.Camera) { cameraBeside = false; cameraBesideTimer.Stop(); }
        var crash = new CrashInfo(mode, worker.Process.Id, worker.Process.ExitCode, worker.LogId);
        worker.Process.Dispose();
        if (crash.ExitCode == 0)
        {
            // A mode closed normally: back to the start window, unless an update is closing everything.
            if (wasShown && !preparingUpdate && activeMode is null) ShowLauncher();
            return;
        }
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
        penTimer.Stop();
        pen?.Dispose();
        pen = null;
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
        penTimer.Stop();
        pen?.Dispose();
        icon.Dispose();
        foreach (var worker in workers.Values) worker.Process.Dispose();
        stop.Dispose();
    }
}
