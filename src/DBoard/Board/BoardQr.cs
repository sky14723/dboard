using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace DBoard;

/// <summary>The board's "QR code": type a link or a short text, see the code, put it on the board.</summary>
public sealed partial class MainWindow
{
    private string lastQrText = "";

    private void ShowQrMaker(FrameworkElement anchor)
    {
        if (ink is null) return;
        bool[,]? code = null;
        var panel = new StackPanel { Spacing = 10, Width = 300 };
        panel.Children.Add(new TextBlock { Text = Texts.Get("QrCode"), FontSize = 18 });
        var input = new TextBox { Text = lastQrText, PlaceholderText = Texts.Get("QrPlaceholder"), TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, MaxLength = QrCode.MaxBytes };
        AutomationProperties.SetAutomationId(input, "QrText");
        AutomationProperties.SetName(input, Texts.Get("QrPlaceholder"));
        panel.Children.Add(input);
        var preview = new CanvasControl { Width = 240, Height = 240, HorizontalAlignment = HorizontalAlignment.Center, ClearColor = Colors.White };
        preview.Draw += (_, args) =>
        {
            if (code is null) return;
            int n = code.GetLength(0);
            float cell = 240f / (n + 8);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                    if (code[y, x]) args.DrawingSession.FillRectangle((x + 4) * cell, (y + 4) * cell, cell + .5f, cell + .5f, Colors.Black);
        };
        panel.Children.Add(preview);
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = .75 };
        panel.Children.Add(note);
        var insert = new Button { Content = Texts.Get("QrInsert"), HorizontalAlignment = HorizontalAlignment.Stretch, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        AutomationProperties.SetAutomationId(insert, "QrInsert");
        panel.Children.Add(insert);

        void Update()
        {
            string text = input.Text.Trim();
            code = text.Length == 0 ? null : QrCode.Encode(text);
            note.Text = text.Length == 0 ? Texts.Get("QrHelp") : code is null ? Texts.Get("QrTooLong") : "";
            insert.IsEnabled = code is not null;
            preview.Invalidate();
        }
        input.TextChanged += (_, _) => Update();
        Update();

        var flyout = new Flyout { Content = panel, ShouldConstrainToRootBounds = false, Placement = FlyoutPlacementMode.Auto };
        insert.Click += async (_, _) =>
        {
            if (code is null || ink is null) return;
            lastQrText = input.Text.Trim();
            flyout.Hide();
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "DBoard-QR-" + Guid.NewGuid().ToString("N") + ".png");
                await SaveQrPictureAsync(code, path);
                try
                {
                    await ink.InsertPictureAsync(path, overlay?.Width ?? (float)ink.View.ActualWidth, overlay?.Height ?? (float)ink.View.ActualHeight);
                }
                finally { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
                selectedInkTool = BoardInk.SelectTool;
                ChangeInkTool();
            }
            catch (Exception error) { await ShowErrorAsync(Texts.Format("BoardFileError", error.Message)); }
        };
        flyout.Opened += (_, _) => input.Focus(FocusState.Programmatic);
        flyout.ShowAt(anchor);
    }

    /// <summary>Black on white with the 4-module quiet zone, sharp modules, about 600 px wide.</summary>
    private static async Task SaveQrPictureAsync(bool[,] code, string path)
    {
        int n = code.GetLength(0), cell = Math.Max(6, 600 / (n + 8)), size = (n + 8) * cell;
        using var target = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(), size, size, 96);
        using (var drawing = target.CreateDrawingSession())
        {
            drawing.Antialiasing = Microsoft.Graphics.Canvas.CanvasAntialiasing.Aliased;
            drawing.Clear(Colors.White);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                    if (code[y, x]) drawing.FillRectangle((x + 4) * cell, (y + 4) * cell, cell, cell, Colors.Black);
        }
        await target.SaveAsync(path, CanvasBitmapFileFormat.Png);
    }
}
