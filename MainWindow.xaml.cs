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
    private enum Mode { Home, Keyboard, Touch, Camera }

    private readonly BoardInk ink = new();
    private Window? overlay;
    private Rect normalBounds;
    private WindowState normalState;
    private Mode mode;
    private bool ready;

    private sealed record Swatch(string Name, Color Color)
    {
        public override string ToString() => Name;
    }

    public MainWindow()
    {
        InitializeComponent();
        InkHost.Child = ink;
        TextSize.ItemsSource = new[] { 24, 36, 48, 60, 72, 96 };
        TextSize.SelectedItem = 48;
        var colors = new Swatch[]
        {
            new("흰색", Colors.White), new("검정", Colors.Black), new("빨강", Colors.OrangeRed),
            new("파랑", Colors.DodgerBlue), new("초록", Colors.LimeGreen), new("노랑", Colors.Gold)
        };
        TextColor.ItemsSource = colors;
        PenColor.ItemsSource = colors;
        MarkerColor.ItemsSource = new Swatch[]
        {
            new("노랑", Colors.Gold), new("초록", Colors.LimeGreen), new("분홍", Colors.HotPink),
            new("하늘", Colors.DeepSkyBlue)
        };
        BackgroundMode.ItemsSource = new[] { "블랙보드", "화이트보드", "투명" };
        InkTool.ItemsSource = new[] { "펜", "형광펜", "지우개" };
        PenStyle.ItemsSource = new[] { "실선", "점선", "굵은선", "둥근 선" };
        EraserSize.ItemsSource = new[] { "지우개 소", "지우개 중", "지우개 대" };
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
        ChangeInkTool(null, null);
        ShowMode(Mode.Home);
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

    private void SelectMode(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is string tag && Enum.TryParse(tag, out Mode next))
            ShowMode(next);
    }

    private void ShowMode(Mode next)
    {
        if (mode == Mode.Camera && next != mode)
            LeaveCameraMode();
        if (mode == Mode.Touch && next != mode)
            ExitOverlay();

        mode = next;
        HomePage.Visibility = VisibilityFor(next == Mode.Home);
        KeyboardPage.Visibility = VisibilityFor(next == Mode.Keyboard);
        TouchPage.Visibility = VisibilityFor(next == Mode.Touch);
        CameraPage.Visibility = VisibilityFor(next == Mode.Camera);
        ModeTitle.Text = next switch
        {
            Mode.Keyboard => "키보드 판서",
            Mode.Touch => "터치 판서",
            Mode.Camera => "디지털 실물화상기",
            _ => ""
        };

        if (next == Mode.Keyboard)
            KeyboardBoard.Focus();
        if (next == Mode.Touch)
            ApplyBackground();
        if (next == Mode.Camera && !cameraDeviceTimer.IsEnabled)
        {
            RefreshCameras(reconnect: true);
            cameraDeviceTimer.Start();
        }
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
            ShowActivated = false,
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
        PointerMode.Content = "화면 조작";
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
        PointerMode.Content = passThrough ? "판서로 돌아가기" : "화면 조작";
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
