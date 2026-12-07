using Microsoft.Graphics.Canvas;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

/// <summary>
/// Drawing on the document camera: a see-through ink layer over the picture with a small pen bar
/// (colours, highlighter, eraser, undo, erase all). Captures include the drawing while it is shown.
/// The drawing stays on the screen when the picture moves; freeze the picture to write on it.
/// </summary>
public sealed partial class MainWindow
{
    private BoardInk? cameraInk;
    private BoardCursorArea? cameraInkArea;
    private Border? cameraPenBar;
    private AppBarToggleButton? cameraDrawButton;
    private readonly List<(Button Button, int Tool, Color Color)> cameraPenButtons = [];
    private int cameraPenChoice;

    private static readonly (string Key, int Tool, Color Color)[] CameraPens =
    [
        ("PenRed", BoardInk.PenTool, Color.FromArgb(255, 230, 40, 40)),
        ("PenBlue", BoardInk.PenTool, Color.FromArgb(255, 30, 110, 240)),
        ("PenBlack", BoardInk.PenTool, Color.FromArgb(255, 20, 20, 20)),
        ("PenWhite", BoardInk.PenTool, Colors.White),
        ("Marker", BoardInk.MarkerTool, Colors.Gold),
        ("Eraser", BoardInk.EraserTool, Colors.Transparent),
    ];

    private UIElement BuildCameraDrawing()
    {
        cameraInk = new BoardInk { Background = Color.FromArgb(0, 0, 0, 0) };
        cameraInk.View.ClearColor = Color.FromArgb(0, 0, 0, 0);
        cameraInkArea = new BoardCursorArea { Visibility = Visibility.Collapsed };
        cameraInkArea.Children.Add(cameraInk.View);
        cameraInk.View.PointerEntered += (_, _) => RefreshCameraCursor();
        cameraInk.View.PointerMoved += (_, _) => RefreshCameraCursor();

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        for (int i = 0; i < CameraPens.Length; i++)
        {
            var (key, tool, color) = CameraPens[i];
            int index = i;
            FrameworkElement face = tool == BoardInk.EraserTool
                ? new FontIcon { Glyph = "", FontSize = 20 }
                : new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = tool == BoardInk.MarkerTool ? 26 : 22, Height = tool == BoardInk.MarkerTool ? 14 : 22,
                    Fill = new SolidColorBrush(tool == BoardInk.MarkerTool ? Color.FromArgb(160, color.R, color.G, color.B) : color),
                    Stroke = new SolidColorBrush(Color.FromArgb(120, 128, 128, 128)), StrokeThickness = 1,
                };
            var button = new Button { Width = 44, Height = 44, Padding = new Thickness(0), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), Content = face };
            AutomationProperties.SetName(button, Texts.Get(key));
            AutomationProperties.SetAutomationId(button, "CameraPen" + i);
            ToolTipService.SetToolTip(button, Texts.Get(key));
            button.Click += (_, _) => ChooseCameraPen(index);
            cameraPenButtons.Add((button, tool, color));
            row.Children.Add(button);
        }
        row.Children.Add(new Border { Width = 1, Margin = new Thickness(4, 8, 4, 8), Background = new SolidColorBrush(Colors.Gray), Opacity = .4 });
        row.Children.Add(CameraInkButton("Undo", "", "CameraInkUndo", () => cameraInk!.Undo()));
        row.Children.Add(CameraInkButton("ClearInk", "", "CameraInkClear", () => cameraInk!.ClearInk()));
        cameraPenBar = new Border
        {
            Child = row, Background = floatingBarBrush, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 6, 8, 6),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12),
            Visibility = Visibility.Collapsed,
        };

        var layer = new Grid();
        layer.Children.Add(cameraInkArea);
        layer.Children.Add(cameraPenBar);
        ChooseCameraPen(0);
        return layer;
    }

    private static Button CameraInkButton(string key, string glyph, string id, Action action)
    {
        var button = new Button { Width = 44, Height = 44, Padding = new Thickness(0), CornerRadius = new CornerRadius(8), Content = new FontIcon { Glyph = glyph, FontSize = 18 } };
        AutomationProperties.SetName(button, Texts.Get(key));
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, Texts.Get(key));
        button.Click += (_, _) => action();
        return button;
    }

    private void ChooseCameraPen(int index)
    {
        if (cameraInk is null) return;
        cameraPenChoice = index;
        var (_, tool, color) = CameraPens[index];
        cameraInk.Tool = tool;
        cameraInk.PenKind = 0;
        cameraInk.PenStyle = 0;
        if (tool != BoardInk.EraserTool) cameraInk.Color = color;
        cameraInk.Width = tool == BoardInk.MarkerTool ? 22 : 5;
        cameraInk.EraserSize = 36;
        for (int i = 0; i < cameraPenButtons.Count; i++)
            cameraPenButtons[i].Button.BorderBrush = new SolidColorBrush(i == index ? Colors.DodgerBlue : Colors.Transparent);
        RefreshCameraCursor();
    }

    /// <summary>The toolbar's pen button: show or put away the drawing and its pen bar.</summary>
    private void ShowCameraDrawing(bool on)
    {
        if (cameraInkArea is null || cameraPenBar is null || cameraInk is null) return;
        cameraInkArea.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        cameraPenBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) cameraInk.End();
        if (on && keystoneButton?.IsChecked == true)
        {
            keystoneButton.IsChecked = false;
            cameraView!.EditingCorners = false;
            cameraStatus!.Text = Texts.Get("CameraConnected");
        }
        cameraInk.Invalidate();
    }

    private void RefreshCameraCursor()
    {
        if (cameraInk is null || cameraInkArea is null) return;
        var cursor = BoardCursors.Xaml(cameraInk, Root.XamlRoot?.RasterizationScale ?? 1);
        if (!ReferenceEquals(cursor, cameraInkArea.Cursor)) cameraInkArea.Cursor = cursor;
    }

    /// <summary>What a capture holds: the picture, and the drawing on it while the drawing is shown.</summary>
    private CanvasRenderTarget? RenderCameraCapture()
    {
        bool withInk = cameraInk is { HasInk: true } && cameraInkArea?.Visibility == Visibility.Visible;
        return cameraView?.RenderCapture(withInk ? cameraInk!.DrawInk : null);
    }
}
