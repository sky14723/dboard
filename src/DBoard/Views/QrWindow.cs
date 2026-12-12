using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace DBoard;

/// <summary>
/// "Make a QR code" on its own, from the start window or the tray: type a link, show the code big
/// on the screen (maximize the window), copy it or save it as a picture.
/// </summary>
public sealed partial class QrWindow : Window
{
    private static QrWindow? open;

    public static void Open() => Open(false);

    /// <summary>On top: opened from a classroom screen or the board, which may be full screen.</summary>
    public static void Open(bool onTop)
    {
        var window = open;
        if (window is null)
        {
            window = new QrWindow();
            open = window;
            App.Track(window);
            window.Closed += (_, _) => open = null;
        }
        if (window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter) presenter.IsAlwaysOnTop = onTop;
        window.AppWindow.Show();
        window.Activate();
    }

    private static string lastText = "";
    private bool[,]? code;
    private readonly CanvasControl preview;
    private readonly TextBox input;
    private readonly TextBlock note;
    private readonly Button copy, save;

    private QrWindow()
    {
        Title = $"DBoard · {Texts.Get("QrCode")}";
        var root = new Grid { Padding = new Thickness(20), RowSpacing = 12 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        input = new TextBox { Text = lastText, PlaceholderText = Texts.Get("QrPlaceholder"), MaxLength = QrCode.MaxBytes, FontSize = 18 };
        AutomationProperties.SetAutomationId(input, "QrWindowText");
        AutomationProperties.SetName(input, Texts.Get("QrPlaceholder"));
        root.Children.Add(input);

        // The code as large as the window allows, always square, on white.
        preview = new CanvasControl { ClearColor = Colors.White };
        preview.Draw += (_, args) =>
        {
            var size = preview.Size;
            if (code is null) return;
            int n = code.GetLength(0);
            float side = (float)Math.Min(size.Width, size.Height), cell = side / (n + 8);
            float left = (float)(size.Width - side) / 2, top = (float)(size.Height - side) / 2;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                    if (code[y, x]) args.DrawingSession.FillRectangle(left + (x + 4) * cell, top + (y + 4) * cell, cell + .5f, cell + .5f, Colors.Black);
        };
        var frame = new Border { Child = preview, CornerRadius = new CornerRadius(8) };
        Grid.SetRow(frame, 1);
        root.Children.Add(frame);

        var bottom = new Grid { ColumnSpacing = 8 };
        bottom.ColumnDefinitions.Add(new ColumnDefinition());
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        note = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = .75, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(note, "QrWindowNote");
        bottom.Children.Add(note);
        copy = new Button { Content = Texts.Get("QrCopy") };
        AutomationProperties.SetAutomationId(copy, "QrWindowCopy");
        copy.Click += async (_, _) => await CopyAsync();
        Grid.SetColumn(copy, 1);
        bottom.Children.Add(copy);
        save = new Button { Content = Texts.Get("QrSave"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        AutomationProperties.SetAutomationId(save, "QrWindowSave");
        save.Click += async (_, _) => await SaveAsync();
        Grid.SetColumn(save, 2);
        bottom.Children.Add(save);
        Grid.SetRow(bottom, 2);
        root.Children.Add(bottom);

        input.TextChanged += (_, _) => Update();
        Update();
        Content = root;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(560, 680));
        DisplayPlacement.CenterOnTarget(AppWindow);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DBoard.ico"));
        Appearance.Register(this);
        Appearance.ApplyCurrent(this);
        Activated += (_, e) => { if (e.WindowActivationState != WindowActivationState.Deactivated) input.Focus(FocusState.Programmatic); };
    }

    private void Update()
    {
        string text = input.Text.Trim();
        lastText = text;
        code = text.Length == 0 ? null : QrCode.Encode(text);
        note.Text = text.Length == 0 ? Texts.Get("QrHelp") : code is null ? Texts.Get("QrTooLong") : Texts.Get("QrBigHint");
        copy.IsEnabled = save.IsEnabled = code is not null;
        preview.Invalidate();
    }

    /// <summary>Black on white with the 4-module quiet zone, sharp modules, about 600 px wide.</summary>
    internal static CanvasRenderTarget Render(bool[,] code)
    {
        int n = code.GetLength(0), cell = Math.Max(6, 600 / (n + 8)), size = (n + 8) * cell;
        var target = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(), size, size, 96);
        using var drawing = target.CreateDrawingSession();
        drawing.Antialiasing = CanvasAntialiasing.Aliased;
        drawing.Clear(Colors.White);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                if (code[y, x]) drawing.FillRectangle((x + 4) * cell, (y + 4) * cell, cell, cell, Colors.Black);
        return target;
    }

    private async Task CopyAsync()
    {
        if (code is null) return;
        try
        {
            using var picture = Render(code);
            var stream = new InMemoryRandomAccessStream();
            await picture.SaveAsync(stream, CanvasBitmapFileFormat.Png);
            stream.Seek(0);
            var package = new DataPackage();
            package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
            Clipboard.SetContent(package);
            note.Text = Texts.Get("QrCopied");
            // Keep it on the clipboard after DBoard closes; another app may hold the clipboard for a moment.
            try { Clipboard.Flush(); }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
        }
        catch (Exception error)
        {
            // The clipboard can be busy (another app has it open): say so instead of closing DBoard.
            CrashLog.Append(Guid.Empty, "QR copy", error.ToString());
            note.Text = Texts.Get("QrCopyFailed");
        }
    }

    private async Task SaveAsync()
    {
        if (code is null) return;
        try
        {
            var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = "QR" };
            picker.FileTypeChoices.Add("PNG", new List<string> { ".png" });
            var result = await picker.PickSaveFileAsync();
            if (result is null) return;
            using var picture = Render(code);
            await picture.SaveAsync(result.Path, CanvasBitmapFileFormat.Png);
            note.Text = Texts.Get("QrSaved");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            note.Text = Texts.Format("BoardFileError", error.Message);
        }
    }
}
