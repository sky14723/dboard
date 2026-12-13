using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DBoard;

/// <summary>
/// Shows the screen around the mouse (or a touch) bigger, live. "Hold" keeps showing the same place,
/// so the teacher can move the mouse away. The window itself is left out of what it shows.
/// </summary>
internal sealed partial class MagnifierTool : ClassTool
{
    private static readonly int[] Zooms = [2, 3, 4, 6];
    private CanvasControl? view;
    private DispatcherQueueTimer? timer;
    private ToolWindow? window;
    private int zoom = 2;
    private bool hold;
    private Native.Point held;
    private byte[] pixels = [];
    private int width, height;
    private readonly List<Button> zoomButtons = [];
    private Button? holdButton;

    public override string TitleKey => "Magnifier";
    public override Windows.Foundation.Size DesignSize => new(560, 400);
    public override bool Scaled => false;

    public override FrameworkElement Build(ToolWindow window)
    {
        this.window = window;
        zoom = Math.Clamp(ToolSettings.Int("MagnifierZoom", 2), 2, 6);
        var root = new Grid { Padding = new Thickness(8, 0, 8, 8), RowSpacing = 8 };
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        view = new CanvasControl { ClearColor = Colors.Black };
        view.Draw += (_, args) => Draw(args.DrawingSession);
        AutomationProperties.SetAutomationId(view, "MagnifierView");
        root.Children.Add(new Border { Child = view, CornerRadius = new CornerRadius(10) });
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (int z in Zooms)
        {
            int value = z;
            var button = ToolWindow.CardButton($"×{z}", "MagnifierZoom" + z, () => { zoom = value; ToolSettings.Set("MagnifierZoom", zoom); ShowButtons(); }, 16);
            zoomButtons.Add(button);
            bar.Children.Add(button);
        }
        holdButton = ToolWindow.CardButton(Texts.Get("MagnifierHold"), "MagnifierHold", ToggleHold, 16);
        holdButton.Margin = new Thickness(12, 0, 0, 0);
        bar.Children.Add(holdButton);
        Grid.SetRow(bar, 1);
        root.Children.Add(bar);
        ShowButtons();

        // Keep the magnifier out of its own picture.
        SetWindowDisplayAffinity(Microsoft.UI.Win32Interop.GetWindowFromWindowId(window.AppWindow.Id), 0x11); // WDA_EXCLUDEFROMCAPTURE
        timer = window.Queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(40);
        timer.Tick += (_, _) => Capture();
        timer.Start();
        return root;
    }

    private void ShowButtons()
    {
        for (int i = 0; i < zoomButtons.Count; i++)
            zoomButtons[i].Style = Zooms[i] == zoom ? (Style)Application.Current.Resources["AccentButtonStyle"] : null;
        if (holdButton is not null)
        {
            holdButton.Content = Texts.Get(hold ? "MagnifierFollow" : "MagnifierHold");
            holdButton.Style = hold ? (Style)Application.Current.Resources["AccentButtonStyle"] : null;
        }
    }

    private void ToggleHold()
    {
        hold = !hold;
        if (hold && !Native.GetCursorPos(out held)) hold = false;
        ShowButtons();
    }

    /// <summary>Copies the screen around the pointer (in physical pixels) into <see cref="pixels"/>.</summary>
    private void Capture()
    {
        if (view is null || window is null || view.ActualWidth < 4 || view.ActualHeight < 4 || !window.AppWindow.IsVisible) return;
        double scale = view.XamlRoot?.RasterizationScale ?? 1;
        int w = Math.Max(1, (int)(view.ActualWidth * scale / zoom)), h = Math.Max(1, (int)(view.ActualHeight * scale / zoom));
        Native.Point center = held;
        if (!hold && !Native.GetCursorPos(out center)) return;
        int left = center.X - w / 2, top = center.Y - h / 2;
        nint screen = GetDC(0);
        if (screen == 0) return;
        nint memory = CreateCompatibleDC(screen);
        var info = new BitmapInfo { Size = 40, Width = w, Height = -h, Planes = 1, BitCount = 32 };
        nint bitmap = CreateDIBSection(screen, ref info, 0, out nint bits, 0, 0);
        try
        {
            if (memory == 0 || bitmap == 0) return;
            nint old = SelectObject(memory, bitmap);
            BitBlt(memory, 0, 0, w, h, screen, left, top, 0x00CC0020 | 0x40000000); // SRCCOPY | CAPTUREBLT
            SelectObject(memory, old);
            if (pixels.Length != w * h * 4) pixels = new byte[w * h * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            width = w;
            height = h;
        }
        finally
        {
            if (bitmap != 0) DeleteObject(bitmap);
            if (memory != 0) DeleteDC(memory);
            ReleaseDC(0, screen);
        }
        view.Invalidate();
    }

    private void Draw(CanvasDrawingSession drawing)
    {
        if (view is null || width == 0 || pixels.Length != width * height * 4) return;
        using var bitmap = CanvasBitmap.CreateFromBytes(drawing, pixels, width, height, Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized);
        drawing.DrawImage(bitmap, new Windows.Foundation.Rect(0, 0, view.ActualWidth, view.ActualHeight), bitmap.Bounds, 1, CanvasImageInterpolation.Linear);
        // A small cross at the middle: where the pointer is.
        float x = (float)view.ActualWidth / 2, y = (float)view.ActualHeight / 2;
        if (!hold)
        {
            drawing.DrawLine(x - 10, y, x + 10, y, Windows.UI.Color.FromArgb(160, 255, 64, 64), 2);
            drawing.DrawLine(x, y - 10, x, y + 10, Windows.UI.Color.FromArgb(160, 255, 64, 64), 2);
        }
    }

    public override void Closed() => timer?.Stop();

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
        public uint Colors;
    }

    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hwnd, nint dc);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint value);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool BitBlt(nint dest, int x, int y, int w, int h, nint source, int sx, int sy, uint rop);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint value);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
}
