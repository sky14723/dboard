using System.Diagnostics;
using System.Globalization;

namespace DBoard;

/// <summary>
/// Leaves a small marker file while the tray process runs. A clean exit removes it, so a marker
/// whose process is gone means the tray ended without closing normally (native crash, killed,
/// power loss). The watchdog reads these markers; see <see cref="Watchdog"/>.
/// Marker format: line 1 PID, line 2 process start time (UTC ticks), line 3 log id.
/// </summary>
internal static class CrashMonitor
{
    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DBoard", "sessions");

    private static string? marker;

    public sealed record Session(int ProcessId, long StartTicks, Guid LogId, string Marker);

    public static void Start(Guid logId)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            using var self = Process.GetCurrentProcess();
            marker = Path.Combine(Folder, $"{Environment.ProcessId}.run");
            File.WriteAllText(marker, string.Join('\n',
                Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                self.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
                logId.ToString("N")));
            // Environment.Exit and a normal return from Main both raise ProcessExit; a native crash or a kill does not.
            AppDomain.CurrentDomain.ProcessExit += (_, _) => MarkCleanExit();
        }
        catch (Exception error)
        {
            CrashLog.Append(logId, "Crash monitor", error.ToString());
        }
    }

    /// <summary>The user already knows (or nothing went wrong): the watchdog must not report this exit.</summary>
    public static void MarkCleanExit()
    {
        if (marker is { } path) TryDelete(path);
        marker = null;
    }

    public static IEnumerable<Session> ReadSessions()
    {
        string[] files;
        try
        {
            files = Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.run") : [];
        }
        catch (Exception)
        {
            yield break;
        }

        foreach (var file in files)
        {
            string[] lines;
            try { lines = File.ReadAllLines(file); }
            catch (Exception) { continue; }
            if (lines.Length >= 3
                && int.TryParse(lines[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid)
                && long.TryParse(lines[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks)
                && Guid.TryParseExact(lines[2], "N", out var logId))
            {
                yield return new Session(pid, ticks, logId, file);
            }
            else
            {
                TryDelete(file);
            }
        }
    }

    public static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception) { }
    }
}
