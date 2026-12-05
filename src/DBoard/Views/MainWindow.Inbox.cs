namespace DBoard;

/// <summary>Pictures sent to the digital board by the document camera (see <see cref="BoardInbox"/>).</summary>
public sealed partial class MainWindow
{
    private FileSystemWatcher? inboxWatcher;
    private bool importingInbox;

    private void WatchInbox()
    {
        try
        {
            inboxWatcher ??= BoardInbox.Watch(() => DispatcherQueue.TryEnqueue(() => _ = ImportInboxAsync()));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            CrashLog.Append(Guid.Empty, "Board inbox", error.ToString());
        }
    }

    private async Task ImportInboxAsync()
    {
        if (ink is null || importingInbox || !revealed) return;
        importingInbox = true;
        try
        {
            // Just revealed: let the board get its size first, so pictures land in the middle.
            if (overlay is null && ink.View.ActualWidth < 1) await Task.Delay(300);
            foreach (var path in BoardInbox.Pending())
            {
                try
                {
                    await ink.InsertPictureAsync(path, overlay?.Width ?? (float)ink.View.ActualWidth, overlay?.Height ?? (float)ink.View.ActualHeight);
                    selectedInkTool = BoardInk.SelectTool;
                    ChangeInkTool();
                }
                catch (Exception error)
                {
                    CrashLog.Append(Guid.Empty, "Board inbox", error.ToString());
                }
                finally
                {
                    try { File.Delete(path); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        finally
        {
            importingInbox = false;
        }
    }
}
