using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using Forms = System.Windows.Forms;

namespace DBoard;

internal static class CrashDialog
{
    public static string Caption => Texts.Get("CrashCaption");

    public static bool Show(CrashInfo crash)
    {
        var restart = new Forms.TaskDialogCommandLinkButton(Texts.Get("Restart"));
        var close = new Forms.TaskDialogCommandLinkButton(Texts.Get("Close"));
        var path = CrashLog.PathFor(crash.LogId);
        var (time, message) = CrashLog.ReadSummary(crash.LogId);
        bool hasLog = File.Exists(path);
        string details = $"{Texts.Get("ExitCode")}: {crash.Code}\n{Texts.Get("Pid")}: {crash.Pid}";
        if (time is { } occurred)
            details += $"\n{Texts.Get("OccurredAt")}: {occurred.ToLocalTime():G}";
        if (message is not null)
        {
            // Only the fixed log action below is rendered as a hyperlink.
            if (hasLog)
                message = message.Replace("&", "&&").Replace("<a", "<\u200Ba", StringComparison.OrdinalIgnoreCase);
            details += $"\n\n{message}";
        }
        if (hasLog)
            details += $"\n\n<a href=\"log\">{Texts.Get("OpenLog")}</a>";

        using var icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        var page = new Forms.TaskDialogPage
        {
            Caption = Caption,
            Heading = crash.Mode.HasValue ? Texts.Format("BoardExited", crash.Title) : Texts.Get("TrayCrash"),
            Text = crash.Mode.HasValue
                ? Texts.Format("BoardCrashInfo", crash.Code)
                : Texts.Format("TrayCrashInfo", crash.Code),
            Icon = icon is null ? Forms.TaskDialogIcon.Error : new Forms.TaskDialogIcon(icon),
            AllowCancel = true,
            EnableLinks = hasLog,
            DefaultButton = restart,
            Expander = new Forms.TaskDialogExpander
            {
                Text = details,
                CollapsedButtonText = Texts.Get("ShowProblem"),
                ExpandedButtonText = Texts.Get("HideProblem"),
                Position = Forms.TaskDialogExpanderPosition.AfterFootnote
            }
        };
        page.Buttons.Add(restart);
        page.Buttons.Add(close);
        page.LinkClicked += (_, args) =>
        {
            if (args.LinkHref != "log")
                return;

            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException)
            {
                System.Windows.MessageBox.Show($"{Texts.Get("CannotOpenLog")}\n\n{path}", Caption);
            }
        };

        return Forms.TaskDialog.ShowDialog(page) == restart;
    }
}
