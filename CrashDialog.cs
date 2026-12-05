namespace DBoard;
internal static class CrashDialog
{
    public static bool Show(CrashInfo crash)
    {
        var (time,message) = CrashLog.ReadSummary(crash.LogId);
        var details = Texts.Get("ExitCode")+": "+crash.Code+"\n"+Texts.Get("Pid")+": "+crash.Pid;
        if (time.HasValue) details += "\n"+Texts.Get("OccurredAt")+": "+time.Value.ToLocalTime().ToString("G");
        if (message is not null) details += "\n\n"+message.Replace("<","&lt;").Replace(">","&gt;");
        return ErrorDialog.Show(Texts.Get("CrashCaption"),Texts.Format("BoardExited",crash.Title),
            Texts.Format("BoardCrashInfo",crash.Code),
            [new ErrorDialog.Choice(1,Texts.Get("Restart")),new ErrorDialog.Choice(2,Texts.Get("Close"))],
            cancelId:2,details:details,logPath:CrashLog.PathFor(crash.LogId)) == 1;
    }
}
