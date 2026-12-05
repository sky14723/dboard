using System.Windows;

namespace DBoard;

public partial class LauncherWindow : Window
{
    internal event Action<BoardMode>? ModeSelected;

    public LauncherWindow() => InitializeComponent();

    private void SelectMode(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && BoardModes.TryParse(tag, out var mode))
            ModeSelected?.Invoke(mode);
    }
}
