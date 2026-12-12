using Microsoft.UI.Xaml;

namespace DBoard;

/// <summary>The class timer in its own card window (like the other class tools). Make it large for a big clock.</summary>
public static class TimerWindow
{
    public static void Open() => Open(false);

    /// <summary>On top: opened from a classroom screen or the board, which may be full screen.</summary>
    public static void Open(bool onTop) => ToolWindow.Open("Timer", () => new TimerTool(), onTop);

    private sealed class TimerTool : ClassTool
    {
        private ClassTimer? timer;

        public override string TitleKey => "Timer";
        public override Windows.Foundation.Size DesignSize => new(380, 300);
        public override bool Scaled => false;

        public override FrameworkElement Build(ToolWindow window)
        {
            // The card's own title row names it: no second "Timer" inside.
            timer = new ClassTimer(window.Queue, floating: false, showTitle: false);
            return timer.Element;
        }

        public override void Closed() => timer?.Stop();
    }
}
