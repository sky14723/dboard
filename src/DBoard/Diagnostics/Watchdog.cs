using System.Diagnostics;
using System.Globalization;

namespace DBoard;

/// <summary>
/// A tiny companion process (DBoard.exe --watchdog) that loads no UI framework. It watches the tray
/// process through its <see cref="CrashMonitor"/> marker. If the tray disappears without a clean exit,
/// it shows the Windows error window with "restart" and the log link. Board windows are separate
/// processes watched by the tray itself (<see cref="TrayHost"/>). One watchdog per user session;
/// it quits about three seconds after nothing is left to watch, so an update is not held up.
/// </summary>
internal static class Watchdog
{
    public const string Argument = "--watchdog";
    private static string MutexName => $@"Local\DBoard.Watchdog.{Environment.UserName}";

    /// <summary>Starts the watchdog if one isn't running yet. Called by the tray at startup.</summary>
    public static void EnsureRunning(Guid logId)
    {
        try
        {
            if (Mutex.TryOpenExisting(MutexName, out var existing))
            {
                existing.Dispose();
                return;
            }

            AppProcess.Start(Argument)?.Dispose();
        }
        catch (Exception error)
        {
            CrashLog.Append(logId, "Watchdog start", error.ToString());
        }
    }

    public static int Run()
    {
        using var mutex = new Mutex(true, MutexName, out bool created);
        if (!created) return 0; // another watchdog is already on duty

        var watched = new Dictionary<int, (Process Process, CrashMonitor.Session Session)>();
        var idleSince = DateTime.UtcNow;
        while (true)
        {
            foreach (var session in CrashMonitor.ReadSessions())
            {
                if (watched.ContainsKey(session.ProcessId)) continue;
                var process = Open(session);
                if (process is not null) watched[session.ProcessId] = (process, session);
                else Report(session, exitCode: null); // gone before we saw it, marker left behind
            }

            foreach (var (pid, entry) in watched.ToArray())
            {
                bool exited;
                try { exited = entry.Process.HasExited; }
                catch (Exception) { exited = true; }
                if (!exited) continue;

                watched.Remove(pid);
                int? code = null;
                try { code = entry.Process.ExitCode; }
                catch (Exception) { }
                entry.Process.Dispose();
                // A clean exit deletes the marker first; a marker left behind means a crash.
                if (File.Exists(entry.Session.Marker)) Report(entry.Session, code);
            }

            if (watched.Count > 0) idleSince = DateTime.UtcNow;
            else if (DateTime.UtcNow - idleSince > TimeSpan.FromSeconds(3)) return 0; // the updater waits for this
            Thread.Sleep(500);
        }
    }

    /// <summary>The process the marker describes, or null if it is gone (a reused PID doesn't count).</summary>
    private static Process? Open(CrashMonitor.Session session)
    {
        try
        {
            var process = Process.GetProcessById(session.ProcessId);
            _ = process.Handle; // keep a handle so the exit code survives the process
            if (!process.HasExited && Math.Abs(process.StartTime.ToUniversalTime().Ticks - session.StartTicks) < TimeSpan.TicksPerSecond)
                return process;
            process.Dispose();
        }
        catch (Exception)
        {
        }

        return null;
    }

    private static void Report(CrashMonitor.Session session, int? exitCode)
    {
        CrashMonitor.TryDelete(session.Marker); // handled here, so it isn't reported twice

        string reason = exitCode switch
        {
            null => Texts.Get("ExitUnknown"),
            unchecked((int)0xC0000005) => Texts.Get("ExitAccessViolation"),
            unchecked((int)0xC0000409) => Texts.Get("ExitFailFast"),
            unchecked((int)0xC00000FD) => Texts.Get("ExitStackOverflow"),
            unchecked((int)0xE0434352) => Texts.Get("ExitDotNet"),
            1 or -1 => Texts.Get("ExitKilled"),
            _ => Texts.Format("ExitOther", $"0x{exitCode.Value:X8}"),
        };
        string details = $"{Texts.Get("ExitCode")}: {(exitCode is { } c ? $"0x{c:X8}" : Texts.Get("Unknown"))}\n"
            + $"{Texts.Get("Pid")}: {session.ProcessId.ToString(CultureInfo.InvariantCulture)}";
        CrashLog.Append(session.LogId, Texts.Format("UnexpectedExit", Texts.Get("Tray")), $"{reason}\n{details}");

        const int RestartId = 100, CloseId = 101;
        ErrorDialog.UseTexts();
        int choice = ErrorDialog.Show(
            Texts.Get("CrashCaption"),
            Texts.Get("TrayCrash"),
            $"{reason}\n\n{Texts.Get("TrayCrashInfo")}",
            [new ErrorDialog.Choice(RestartId, Texts.Get("Restart")), new ErrorDialog.Choice(CloseId, Texts.Get("Close"))],
            cancelId: CloseId,
            details: details,
            logPath: CrashLog.PathFor(session.LogId),
            topmost: true);
        if (choice != RestartId) return;
        try { AppProcess.Start(App.RestartArgument)?.Dispose(); }
        catch (Exception error) { CrashLog.Append(session.LogId, "Watchdog restart", error.ToString()); }
    }
}
