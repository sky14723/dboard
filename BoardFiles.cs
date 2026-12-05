using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace DBoard;

public partial class MainWindow
{
    private bool keyboardEdited;
    private string? keyboardFile;

    private void OpenKeyboardBoard(object sender, RoutedEventArgs e)
    {
        if (keyboardEdited)
        {
            var response = MessageBox.Show(this, Texts.Get("ReplaceBoard"), "DBoard",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (response == MessageBoxResult.Cancel || response == MessageBoxResult.Yes && !SaveKeyboardBoard())
                return;
        }

        var dialog = new OpenFileDialog { Title = Texts.Get("OpenBoard"), Filter = Texts.Get("MarkdownFilter") };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            string content = File.ReadAllText(dialog.FileName);
            KeyboardBoard.Document = IsText(dialog.FileName)
                ? BoardMarkdown.FromPlainText(content) : BoardMarkdown.Read(content);
            keyboardFile = dialog.FileName;
            keyboardEdited = false;
            KeyboardBoard.Focus();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowFileError(error);
        }
    }

    private void SaveKeyboardBoard(object sender, RoutedEventArgs e) => SaveKeyboardBoard();

    private bool SaveKeyboardBoard()
    {
        var dialog = new SaveFileDialog
        {
            Title = Texts.Get("SaveBoard"),
            Filter = Texts.Get("MarkdownFilter"),
            FilterIndex = keyboardFile is not null && IsText(keyboardFile) ? 2 : 1,
            FileName = keyboardFile is null ? "DBoard" : Path.GetFileNameWithoutExtension(keyboardFile),
            InitialDirectory = keyboardFile is null ? "" : Path.GetDirectoryName(keyboardFile)
        };
        if (dialog.ShowDialog(this) != true)
            return false;

        try
        {
            var document = KeyboardBoard.Document;
            bool plainText = IsText(dialog.FileName);
            string content = plainText
                ? new TextRange(document.ContentStart, document.ContentEnd).Text
                : BoardMarkdown.Write(document, KeyboardBoard.FontSize, (KeyboardBoard.Foreground as SolidColorBrush)?.Color);
            if (plainText && content.EndsWith("\r\n", StringComparison.Ordinal))
                content = content[..^2];
            WriteBoardFile(dialog.FileName, output =>
            {
                using var writer = new StreamWriter(output, leaveOpen: true);
                writer.Write(content);
            });
            keyboardFile = dialog.FileName;
            keyboardEdited = false;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowFileError(error);
            return false;
        }
    }

    private void SaveInkImage(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = Texts.Get("SaveImage"),
            Filter = Texts.Get("PngFilter"),
            DefaultExt = ".png",
            FileName = $"DBoard-{DateTime.Now:yyyyMMdd-HHmmss}.png"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(ink.RenderImage(BackgroundMode.SelectedIndex == 2)));
            WriteBoardFile(dialog.FileName, encoder.Save);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowFileError(error);
        }
    }

    private static bool IsText(string path) => Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase);

    private static void WriteBoardFile(string path, Action<Stream> write)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".dboard-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                write(file);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private void ShowFileError(Exception error) => MessageBox.Show(this, Texts.Format("BoardFileError", error.Message),
        "DBoard", MessageBoxButton.OK, MessageBoxImage.Warning);
}
