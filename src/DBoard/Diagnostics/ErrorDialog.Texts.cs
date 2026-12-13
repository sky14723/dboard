namespace DBoard;

// Separate file: ErrorDialog.cs is also compiled into the updater, which has no language files.
internal static partial class ErrorDialog
{
    /// <summary>Uses the app's language files for the dialog's fixed labels.</summary>
    public static void UseTexts()
    {
        ShowDetailsText = Texts.Get("ShowProblem");
        HideDetailsText = Texts.Get("HideProblem");
        OpenLogText = Texts.Get("OpenLog");
        LogLabel = Texts.Get("LogLabel");
    }
}
