using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DBoard;

/// <summary>The class timer floating over the board (and the keyboard board).</summary>
public sealed partial class MainWindow
{
    private ClassTimer? boardTimer;
    private bool timerShown;

    private void ToggleTimer()
    {
        if (boardTimer is null)
        {
            boardTimer = new ClassTimer(DispatcherQueue, floating: true);
            boardTimer.CloseRequested += ToggleTimer;
            Grid.SetRow(boardTimer.Element, 1);
            Grid.SetRowSpan(boardTimer.Element, 2);
            Root.Children.Add(boardTimer.Element);
        }
        timerShown = !timerShown;
        if (!timerShown) { boardTimer.Stop(); boardTimer.SetExpanded(false); }
        SyncTimerWithOverlay();
    }

    /// <summary>The transparent board is a toolbar-sized window: the timer waits until the board is back.</summary>
    private void SyncTimerWithOverlay()
    {
        if (boardTimer is null) return;
        boardTimer.Element.Visibility = overlay is null && timerShown ? Visibility.Visible : Visibility.Collapsed;
    }
}
