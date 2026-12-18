using Microsoft.Win32;

namespace DBoard;

/// <summary>
/// Starting DBoard with Windows: a "Run" entry for this user that starts the tray with <see cref="Argument"/>,
/// and what it does then: show the start window or stay in the tray, and bring up the D-days and sticky notes.
/// </summary>
internal static class AutoStart
{
    public const string Argument = "--startup";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DBoard";

    public static bool Enabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) is string command && command.Length > 0;
            }
            catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
        }
        set
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (value && Environment.ProcessPath is { } path) key.SetValue(ValueName, $"\"{path}\" {Argument}");
                else key.DeleteValue(ValueName, false);
            }
            catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                CrashLog.Append(Guid.Empty, "Start with Windows", error.ToString());
            }
        }
    }

    /// <summary>Started with Windows: stay in the tray (and the pen button) without the start window.</summary>
    public static bool HideLauncher
    {
        get => ToolSettings.Int("StartupHideLauncher", 1) != 0;
        set => ToolSettings.Set("StartupHideLauncher", value ? 1 : 0);
    }

    public static bool OpenDDays
    {
        get => ToolSettings.Int("StartupDDays", 0) != 0;
        set => ToolSettings.Set("StartupDDays", value ? 1 : 0);
    }

    public static bool OpenNotes
    {
        get => ToolSettings.Int("StartupNotes", 0) != 0;
        set => ToolSettings.Set("StartupNotes", value ? 1 : 0);
    }

    /// <summary>The calendar widget comes back on the desktop (if it was left open).</summary>
    public static bool OpenCalendar
    {
        get => ToolSettings.Int("StartupCalendar", 1) != 0;
        set => ToolSettings.Set("StartupCalendar", value ? 1 : 0);
    }

    /// <summary>The installed exe moved (an update into another folder): the entry follows it.</summary>
    public static void Refresh()
    {
        if (Enabled) Enabled = true;
    }
}
