using Microsoft.Win32;

namespace DBoard;

/// <summary>What the class tools remember (items, ranges, counts), under HKCU\Software\DBoard\Tools.</summary>
internal static class ToolSettings
{
    private const string Key = @"Software\DBoard\Tools";

    public static int Int(string name, int fallback)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return key?.GetValue(name) is int value ? value : fallback;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return fallback; }
    }

    public static string[] Lines(string name, string[] fallback)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return key?.GetValue(name) is string[] value ? value : fallback;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return fallback; }
    }

    public static void Set(string name, int value) => Write(name, value, RegistryValueKind.DWord);
    public static void Set(string name, string[] value) => Write(name, value, RegistryValueKind.MultiString);

    private static void Write(string name, object value, RegistryValueKind kind)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            key.SetValue(name, value, kind);
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }

    /// <summary>
    /// The items typed in a text box: one per line or separated by commas ("피자, 너구리, 햄버거"),
    /// trimmed, without empty ones. (A WinUI text box breaks lines with "\r" alone.)
    /// </summary>
    public static string[] Split(string text) =>
        text.Split(['\r', '\n', ',', '，', '、'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Take(60).ToArray();
}
