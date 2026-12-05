using Microsoft.Graphics.Canvas;

namespace DBoard;

/// <summary>
/// Hands pictures to the digital board, which runs in its own process: the sender writes a PNG into
/// %LOCALAPPDATA%\DBoard\inbox and the board puts every PNG it finds there on the board, then deletes it.
/// </summary>
internal static class BoardInbox
{
    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DBoard", "inbox");

    public static async Task SendAsync(CanvasBitmap image)
    {
        Directory.CreateDirectory(Folder);
        string name = $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Environment.ProcessId}";
        string temp = Path.Combine(Folder, name + ".tmp");
        await image.SaveAsync(temp, CanvasBitmapFileFormat.Png);
        // Appear under the .png name only when complete.
        File.Move(temp, Path.Combine(Folder, name + ".png"));
    }

    /// <summary>Waiting pictures, oldest first.</summary>
    public static string[] Pending()
    {
        try
        {
            return Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.png").Order(StringComparer.Ordinal).ToArray() : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary><paramref name="arrived"/> runs on a background thread when a picture arrives.</summary>
    public static FileSystemWatcher Watch(Action arrived)
    {
        Directory.CreateDirectory(Folder);
        var watcher = new FileSystemWatcher(Folder, "*.png") { NotifyFilter = NotifyFilters.FileName };
        watcher.Created += (_, _) => arrived();
        watcher.Renamed += (_, _) => arrived();
        watcher.EnableRaisingEvents = true;
        return watcher;
    }
}
