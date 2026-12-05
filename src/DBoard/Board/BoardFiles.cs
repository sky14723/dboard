using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace DBoard;

public sealed partial class MainWindow
{
    private bool keyboardEdited;
    private string? keyboardFile;
    private string keyboardCleanText = "";
    private bool fileBusy;

    private async Task InsertPictureAsync()
    {
        if(ink is null || fileBusy) return;
        fileBusy=true;
        overlay?.Hide();
        try
        {
            var picker=new FileOpenPicker(AppWindow.Id);
            foreach(var extension in new[]{".png",".jpg",".jpeg",".bmp",".gif",".tif",".tiff"}) picker.FileTypeFilter.Add(extension);
            var file=await picker.PickSingleFileAsync();
            if(file is null) return;
            await ink.InsertPictureAsync(file.Path,overlay?.Width??(float)ink.View.ActualWidth,overlay?.Height??(float)ink.View.ActualHeight);
            selectedInkTool=3;
            ChangeInkTool();
        }
        catch(Exception error) {await ShowErrorAsync(Texts.Format("BoardFileError",error.Message));}
        finally {fileBusy=false;overlay?.Show();Activate();}
    }

    private void TrackKeyboardEdit()
    {
        keyboardBoard!.Document.GetText(TextGetOptions.None,out var text);
        // RichEdit raises TextChanged while it creates its initial empty paragraph and
        // default character format. That is not an unsaved board.
        keyboardEdited = text.TrimEnd('\r','\n').Length != 0 || keyboardCleanText.Length != 0;
    }

    private void MarkKeyboardClean()
    {
        keyboardBoard!.Document.GetText(TextGetOptions.None,out var text);
        keyboardCleanText = text.TrimEnd('\r','\n');
        keyboardEdited = false;
    }

    private async Task OpenKeyboardBoardAsync()
    {
        if (fileBusy) return;
        fileBusy = true;
        try
        {
            if (keyboardEdited && !await ConfirmCloseAsync()) return;
            var picker = new FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add(".md");
            picker.FileTypeFilter.Add(".txt");
            var result = await picker.PickSingleFileAsync();
            if (result is null) return;
            var content = await File.ReadAllTextAsync(result.Path);
            if (IsText(result.Path)) keyboardBoard!.Document.SetText(TextSetOptions.None,content);
            else BoardMarkdown.Read(content,keyboardBoard!.Document);
            keyboardFile = result.Path;
            MarkKeyboardClean();
            keyboardBoard.Focus(FocusState.Programmatic);
        }
        catch (Exception error) { await ShowErrorAsync(Texts.Format("BoardFileError",error.Message)); }
        finally { fileBusy = false; }
    }

    private async Task<bool> SaveKeyboardBoardAsync()
    {
        if (keyboardBoard is null) return false;
        try
        {
            var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = keyboardFile is null ? "DBoard" : Path.GetFileNameWithoutExtension(keyboardFile) };
            picker.FileTypeChoices.Add("Markdown",new List<string> {".md"});
            picker.FileTypeChoices.Add(Texts.Get("PlainText"),new List<string> {".txt"});
            var result = await picker.PickSaveFileAsync();
            if (result is null) return false;
            string content;
            if (IsText(result.Path)) keyboardBoard.Document.GetText(TextGetOptions.None,out content);
            else content = BoardMarkdown.Write(keyboardBoard.Document);
            await AtomicSaveAsync(result.Path,temp => File.WriteAllTextAsync(temp,content));
            keyboardFile = result.Path;
            MarkKeyboardClean();
            return true;
        }
        catch (Exception error) { await ShowErrorAsync(Texts.Format("BoardFileError",error.Message)); return false; }
    }

    private async Task<bool> SaveInkImageAsync()
    {
        if (ink is null || fileBusy) return false;
        fileBusy=true;overlay?.Hide();
        try
        {
            var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = $"DBoard-{DateTime.Now:yyyyMMdd-HHmmss}" };
            picker.FileTypeChoices.Add("PNG",new List<string> {".png"});
            var result = await picker.PickSaveFileAsync();
            if (result is null) return false;
            Root.IsHitTestVisible=false;
            await AtomicSaveAsync(result.Path,temp => overlay is not null
                ? ink.SaveAsync(temp,true,overlay.Width,overlay.Height,overlay.Dpi)
                : ink.SaveAsync(temp,false));
            return true;
        }
        catch (Exception error) { ((App)Application.Current).LogOperation("PNG export",error.ToString()); await ShowErrorAsync(Texts.Format("BoardFileError",error.Message)); return false; }
        finally {Root.IsHitTestVisible=true;fileBusy=false;overlay?.Show();Activate();}
    }

    private static bool IsText(string path) => Path.GetExtension(path).Equals(".txt",StringComparison.OrdinalIgnoreCase);

    internal static async Task AtomicSaveAsync(string path, Func<string,Task> write)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".dboard-{Guid.NewGuid():N}.tmp");
        try
        {
            await write(temporary);
            // Antivirus, search indexing or cloud sync can hold the old file for a moment: retry for about 2 s.
            for (int attempt = 0; ; attempt++)
            {
                try { File.Move(temporary,path,true); break; }
                catch (Exception error) when (attempt < 20 && error is IOException or UnauthorizedAccessException) { await Task.Delay(100); }
            }
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
