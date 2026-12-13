namespace DBoard;

/// <summary>The class timer in its own card window: an analog clock face, an hourglass, big digital numbers, or a 60/20-minute dial.</summary>
public static class TimerWindow
{
    public static void Open() => Open(false);

    /// <summary>On top: opened from a classroom screen or the board, which may be full screen.</summary>
    public static void Open(bool onTop) => ToolWindow.Open("Timer", () => new DialTimerTool(), onTop);
}
