using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace DBoard;

public partial class CrashWindow : Window
{
    private readonly CrashInfo crash;
    internal bool RestartRequested { get; private set; }

    internal CrashWindow(CrashInfo crash)
    {
        this.crash = crash;
        InitializeComponent();
        Heading.Text = crash.Mode.HasValue
            ? $"‘{crash.Title}’ 모드가 종료되었습니다."
            : "DBoard 트레이가 종료되었습니다.";
        Description.Text = crash.Mode.HasValue
            ? "프로그램을 재시작하면 이 모드를 다시 엽니다. 종료된 모드에서 저장하지 않은 판서는 복구되지 않을 수 있습니다."
            : "프로그램을 재시작하면 트레이 아이콘을 다시 엽니다.";
        Summary.Text = $"종료 코드  {crash.Code}{Environment.NewLine}프로세스 ID  {crash.Pid}";
        string log = CrashLog.Read(crash.LogId);
        LogPreview.Text = log.Length <= 6000 ? log : "…\n" + log[^6000..];
        OpenLogButton.IsEnabled = File.Exists(CrashLog.PathFor(crash.LogId));
    }

    private void Dismiss(object sender, RoutedEventArgs e) => Close();

    private void Restart(object sender, RoutedEventArgs e)
    {
        RestartRequested = true;
        if (crash.Mode.HasValue)
            Close();
        else
            DialogResult = true;
    }

    private void OpenLog(object sender, RoutedEventArgs e)
    {
        var path = CrashLog.PathFor(crash.LogId);
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            LogStatus.Text = "";
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            LogStatus.Text = $"기본 앱에서 로그를 열 수 없습니다.{Environment.NewLine}{path}";
        }
    }
}
