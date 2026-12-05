using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace DBoard;

public partial class MainWindow : Window
{
    private readonly BoardInk ink = new();
    private Window? overlay;
    private Rect normalBounds;
    private WindowState normalState;
    private readonly BoardMode mode;
    private bool ready;

    private sealed record Swatch(string Name, Color Color)
    {
        public override string ToString() => Name;
    }

    internal MainWindow(BoardMode mode)
    {
        this.mode = mode;
        InitializeComponent();
        InkHost.Child = ink;
        TextSize.ItemsSource = new[] { 24, 36, 48, 60, 72, 96 };
        TextSize.SelectedItem = 48;
        var colors = new Swatch[]
        {
            new(Texts.Get("White"), Colors.White), new(Texts.Get("Black"), Colors.Black), new(Texts.Get("Red"), Colors.OrangeRed),
            new(Texts.Get("Blue"), Colors.DodgerBlue), new(Texts.Get("Green"), Colors.LimeGreen), new(Texts.Get("Yellow"), Colors.Gold)
        };
        TextColor.ItemsSource = colors;
        PenColor.ItemsSource = colors;
        MarkerColor.ItemsSource = new Swatch[]
        {
            new(Texts.Get("Yellow"), Colors.Gold), new(Texts.Get("Green"), Colors.LimeGreen), new(Texts.Get("Pink"), Colors.HotPink),
            new(Texts.Get("SkyBlue"), Colors.DeepSkyBlue)
        };
        BackgroundMode.ItemsSource = new[] { Texts.Get("Blackboard"), Texts.Get("Whiteboard"), Texts.Get("Transparent") };
        InkTool.ItemsSource = new[] { Texts.Get("Pen"), Texts.Get("Marker"), Texts.Get("Eraser") };
        PenStyle.ItemsSource = new[] { Texts.Get("Solid"), Texts.Get("Dotted"), Texts.Get("Thick"), Texts.Get("Rounded") };
        EraserSize.ItemsSource = new[] { Texts.Get("SmallEraser"), Texts.Get("MediumEraser"), Texts.Get("LargeEraser") };
        TextColor.SelectedIndex = PenColor.SelectedIndex = MarkerColor.SelectedIndex = 0;
        BackgroundMode.SelectedIndex = InkTool.SelectedIndex = PenStyle.SelectedIndex = 0;
        EraserSize.SelectedIndex = 1;
        cameraDeviceTimer.Tick += (_, _) => RefreshCameras();

        ready = true;
        StateChanged += (_, _) =>
        {
            if (overlay is not null)
                overlay.Visibility = VisibilityFor(WindowState != WindowState.Minimized);
        };
        KeyboardBoard.Document.Blocks.Clear();
        KeyboardBoard.Document.Blocks.Add(new Paragraph { Margin = new Thickness(0) });
        KeyboardBoard.Document.LineStackingStrategy = LineStackingStrategy.MaxHeight;
        KeyboardBoard.TextChanged += (_, _) => keyboardEdited = true;
        ChangeInkTool(null, null);
        KeyboardPage.Visibility = VisibilityFor(mode == BoardMode.Keyboard);
        TouchPage.Visibility = VisibilityFor(mode == BoardMode.Touch);
        CameraPage.Visibility = VisibilityFor(mode == BoardMode.Camera);
        ModeTitle.Text = BoardModes.GetTitle(mode);
        Title = BoardModes.GetWindowTitle(mode);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel)
            return;

        LeaveCameraMode();
        ExitOverlay();
    }

    private void OpenModes(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.IsOpen = true;
    }

    private async void SelectMode(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not string tag || !BoardModes.TryParse(tag, out var next) || mode == next)
            return;

        if (!await TrayCommands.SendAsync(next))
            MessageBox.Show(this, Texts.Get("CannotContactTray"), "DBoard", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    internal nint HandleHostMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == ModeWindows.ConcealMessage)
        {
            handled = true;
            LeaveCameraMode();
            ExitOverlay();
            Hide();
            return 1;
        }
        if (message != ModeWindows.RevealMessage)
            return 0;

        handled = true;
        bool wasHidden = !IsVisible;
        if (wasHidden)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        if (!wasHidden)
            return 1;

        if (mode == BoardMode.Keyboard)
            KeyboardBoard.Focus();
        if (mode == BoardMode.Touch)
            ApplyBackground();
        if (mode == BoardMode.Camera)
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (!IsVisible || cameraDeviceTimer.IsEnabled)
                    return;

                RefreshCameras(reconnect: true);
                cameraDeviceTimer.Start();
            });
        return 1;
    }

    private static Visibility VisibilityFor(bool visible) =>
        visible ? Visibility.Visible : Visibility.Collapsed;

    private void FormatText(object sender, SelectionChangedEventArgs e)
    {
        if (!ready)
            return;

        if (sender == TextSize && TextSize.SelectedItem is int size)
            KeyboardBoard.Selection.ApplyPropertyValue(TextElement.FontSizeProperty, (double)size);
        if (sender == TextColor && TextColor.SelectedItem is Swatch swatch)
            KeyboardBoard.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, new SolidColorBrush(swatch.Color));
        KeyboardBoard.Focus();
    }

    private void ChangeInkTool(object? sender, SelectionChangedEventArgs? e)
    {
        if (!ready)
            return;

        bool marker = InkTool.SelectedIndex == 1;
        bool eraser = InkTool.SelectedIndex == 2;
        var swatch = (Swatch)(marker ? MarkerColor.SelectedItem : PenColor.SelectedItem);
        var width = marker ? 22 : PenStyle.SelectedIndex switch { 2 => 12, 3 => 7, _ => 4 };
        ink.DefaultDrawingAttributes = new DrawingAttributes
        {
            Color = swatch.Color,
            Width = width,
            Height = marker ? 10 : width,
            StylusTip = marker ? StylusTip.Rectangle : StylusTip.Ellipse,
            IsHighlighter = marker,
            FitToCurve = false,
            IgnorePressure = true
        };
        ink.PenStyle = marker ? 0 : PenStyle.SelectedIndex;
        if (ink.EditingMode == InkCanvasEditingMode.EraseByPoint)
            ink.EditingMode = InkCanvasEditingMode.None;
        var size = EraserSize.SelectedIndex switch { 0 => 14, 2 => 58, _ => 30 };
        ink.EraserShape = new EllipseStylusShape(size, size);
        ink.EditingMode = eraser ? InkCanvasEditingMode.EraseByPoint : InkCanvasEditingMode.Ink;
        PenStyle.IsEnabled = PenColor.IsEnabled = !marker && !eraser;
        MarkerColor.IsEnabled = marker;
        EraserSize.IsEnabled = eraser;
    }

    private void ChangeBackground(object sender, SelectionChangedEventArgs e)
    {
        if (!ready)
            return;

        if (PenColor.SelectedIndex is 0 or 1)
            PenColor.SelectedIndex = BackgroundMode.SelectedIndex == 1 ? 1 : 0;
        ApplyBackground();
    }

    private void ApplyBackground()
    {
        if (BackgroundMode.SelectedIndex == 2)
        {
            ink.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            EnterOverlay();
        }
        else
        {
            ExitOverlay();
            ink.Background = BackgroundMode.SelectedIndex == 1
                ? Brushes.White : new SolidColorBrush(Color.FromRgb(27, 32, 34));
        }
    }

    private void EnterOverlay()
    {
        if (overlay is not null)
            return;

        normalState = WindowState;
        normalBounds = RestoreBounds;
        var left = Left;
        var top = Top;
        InkHost.Child = null;
        overlay = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            Left = left,
            Top = top,
            WindowState = WindowState.Maximized,
            Content = ink
        };
        overlay.PreviewKeyDown += WindowKeyDown;
        overlay.Show();

        WindowState = WindowState.Normal;
        MinHeight = 0;
        SizeToContent = SizeToContent.Height;
        Width = Math.Min(1040, Math.Max(650, normalBounds.Width));
        Left = left;
        Top = top;
        ResizeMode = ResizeMode.NoResize;
        PointerMode.Visibility = Visibility.Visible;
        Topmost = true;
        Activate();
    }

    private void ExitOverlay()
    {
        if (overlay is null)
            return;

        overlay.Content = null;
        overlay.Close();
        overlay = null;
        InkHost.Child = ink;
        PointerMode.IsChecked = false;
        PointerMode.Content = Texts.Get("Interact");
        PointerMode.Visibility = Visibility.Collapsed;
        Topmost = false;
        SizeToContent = SizeToContent.Manual;
        ResizeMode = ResizeMode.CanResize;
        MinHeight = 420;
        Left = normalBounds.Left;
        Top = normalBounds.Top;
        Width = normalBounds.Width;
        Height = normalBounds.Height;
        WindowState = normalState;
    }

    private void MoveToolbar(object sender, MouseButtonEventArgs e)
    {
        if (overlay is not null)
            DragMove();
    }

    private void TogglePointer(object sender, RoutedEventArgs e)
    {
        if (overlay is null)
            return;

        const int extendedStyle = -20;
        const int transparent = 0x20;
        var handle = new WindowInteropHelper(overlay).Handle;
        int style = GetWindowLong(handle, extendedStyle);
        bool passThrough = PointerMode.IsChecked == true;
        SetWindowLong(handle, extendedStyle, passThrough ? style | transparent : style & ~transparent);
        PointerMode.Content = passThrough ? Texts.Get("BackToDrawing") : Texts.Get("Interact");
    }

    private void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && PointerMode.IsChecked == true)
        {
            PointerMode.IsChecked = false;
            TogglePointer(PointerMode, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint handle, int index, int value);
}
