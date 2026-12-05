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

    public static (DateTimeOffset? Time, string? Message) ReadSummary(Guid id)
    {
        try
        {
            using var reader = File.OpenText(PathFor(id));
            var header = reader.ReadLine();
            int timestampEnd = header?.IndexOf(']') ?? -1;
            DateTimeOffset? time = timestampEnd > 1 &&
                DateTimeOffset.TryParseExact(header!.AsSpan(1, timestampEnd - 1), "O",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var timestamp)
                ? timestamp : null;

            var message = reader.ReadLine()?.Trim();
            if (string.IsNullOrWhiteSpace(message) || message.StartsWith(Texts.Get("ExitCode"), StringComparison.Ordinal))
                return (time, null);

            const int maxMessageLength = 240;
            return (time, message.Length > maxMessageLength ? message[..maxMessageLength] + "…" : message);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (null, null);
        }
    }
}
