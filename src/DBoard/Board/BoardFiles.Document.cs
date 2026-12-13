using Microsoft.UI.Xaml;
using Microsoft.Windows.Storage.Pickers;
using Windows.Graphics;

namespace DBoard;

public sealed partial class MainWindow
{
    private string? inkDocumentPath;

    private async Task OpenInkDocumentAsync()
    {
        if(mode==BoardMode.Lesson) {await OpenLessonAsync();return;}
        if(ink is null || fileBusy) return;
        if(ink.Dirty)
        {
            RectInt32? compact=null;
            if(overlay is not null) {overlay.Hide();compact=new RectInt32(AppWindow.Position.X,AppWindow.Position.Y,AppWindow.Size.Width,AppWindow.Size.Height);AppWindow.MoveAndResize(normalBounds);}
            bool proceed;
            try {proceed=await ConfirmCloseAsync();}
            finally {if(compact is {} rect && overlay is not null) {AppWindow.MoveAndResize(rect);overlay.Show();}}
            if(!proceed) return;
        }
        fileBusy=true;overlay?.Hide();
        try
        {
            var picker=new FileOpenPicker(AppWindow.Id);picker.FileTypeFilter.Add(".dboard");
            var file=await picker.PickSingleFileAsync();if(file is null) return;
            Root.IsHitTestVisible=false;
            int background=await ink.LoadDocumentAsync(file.Path);
            inkDocumentPath=file.Path;selectedInkTool=3;
            SetBoardBackground(background);ink.Dirty=false;ChangeInkTool();
        }
        catch(Exception error) {((App)Application.Current).LogOperation("Open board",error.ToString());await ShowErrorAsync(Texts.Format("BoardFileError",error.Message));}
        finally {Root.IsHitTestVisible=true;fileBusy=false;overlay?.Show();Activate();}
    }

    private async Task<bool> SaveInkDocumentAsync(bool saveAs=false)
    {
        if(mode==BoardMode.Lesson) return await SaveLessonAsync(saveAs);
        ((App)Application.Current).LogOperation("Save board",$"SaveAs={saveAs}, busy={fileBusy}");
        if(ink is null || fileBusy) return false;
        fileBusy=true;overlay?.Hide();
        try
        {
            string? path=saveAs?null:inkDocumentPath;
            if(path is null)
            {
                var picker=new FileSavePicker(AppWindow.Id) {SuggestedFileName=inkDocumentPath is null?"DBoard":Path.GetFileNameWithoutExtension(inkDocumentPath)};
                picker.FileTypeChoices.Add(Texts.Get("EditableBoard"),new List<string> {".dboard"});
                var result=await picker.PickSaveFileAsync();if(result is null) return false;
                path=result.Path;
            }
            Root.IsHitTestVisible=false;
            float width=overlay?.Width??(float)ink.View.ActualWidth,height=overlay?.Height??(float)ink.View.ActualHeight;
            await AtomicSaveAsync(path,temp=>ink.SaveDocumentAsync(temp,boardBackgroundMode,Math.Max(1,width),Math.Max(1,height)));
            inkDocumentPath=path;ink.Dirty=false;
            return true;
        }
        catch(Exception error) {((App)Application.Current).LogOperation("Save board",error.ToString());await ShowErrorAsync(Texts.Format("BoardFileError",error.Message));return false;}
        finally {Root.IsHitTestVisible=true;fileBusy=false;overlay?.Show();Activate();}
    }
}
