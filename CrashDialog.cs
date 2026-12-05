namespace DBoard;
internal static class CrashDialog
{
    public static bool Show(CrashInfo crash)
    {
        var message = Texts.Format("BoardCrashInfo", crash.Code) + "\n\n" + CrashLog.PathFor(crash.LogId) +
            "\n\n" + Texts.Get("RestartQuestion");
        return Native.MessageBoxW(0, message, Texts.Get("CrashCaption"), 0x24) == 6;
    }
}
