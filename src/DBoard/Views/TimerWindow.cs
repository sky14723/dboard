using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DBoard;

/// <summary>The class timer in its own window, opened from the start window or the tray. Maximize it for a big clock.</summary>
public sealed partial class TimerWindow : Window
{
    private static TimerWindow? open;

    public static void Open()
    {
        if (open is { } existing)
        {
            existing.AppWindow.Show();
            existing.Activate();
            return;
        }
        var window = new TimerWindow();
        open = window;
        App.Track(window);
        window.Closed += (_, _) => open = null;
        window.Activate();
    }

    private readonly ClassTimer timer;

    private TimerWindow()
    {
        Title = BoardModes.TimerWindowTitle;
        timer = new ClassTimer(DispatcherQueue, floating: false);
        var root = new Grid();
        root.Children.Add(timer.Element);
        Content = root;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(460, 420));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DBoard.ico"));
        Appearance.Register(this);
        Appearance.ApplyCurrent(this);
        Closed += (_, _) => timer.Stop();
    }
}
