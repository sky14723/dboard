using System.Globalization;
using System.IO;

namespace DBoard;

internal sealed record CrashInfo(BoardMode? Mode, int? ProcessId, int ExitCode, Guid LogId)
{
    public string Title => Mode is BoardMode mode ? BoardModes.GetTitle(mode) : Texts.Get("Tray");
    public string Code => $"0x{unchecked((uint)ExitCode):X8}";
    public string Pid => ProcessId?.ToString(CultureInfo.InvariantCulture) ?? Texts.Get("NotStarted");
}

internal static class CrashLog
{
    public static string PathFor(Guid id) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DBoard", "Logs", $"{id:N}.log");

    public static void Append(Guid id, string heading, string message)
    {
        try
        {
            var path = PathFor(id);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"[{DateTimeOffset.Now:O}] {heading}{Environment.NewLine}{message}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A log write failure must not hide the original crash.
        }
    }

    public static string Read(Guid id)
    {
        try
        {
            return File.ReadAllText(PathFor(id));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Texts.Get("CannotReadLog");
        }
    }
}
