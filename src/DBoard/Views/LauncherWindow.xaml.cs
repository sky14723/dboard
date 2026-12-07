using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
namespace DBoard;

public sealed partial class LauncherWindow : Window
{
    private bool ready;
    internal bool AllowClose { get; set; }
    internal event Action<BoardMode>? ModeSelected;
    internal event Action? ScoreboardSelected;
    internal event Action? PenButtonChanged;
    public LauncherWindow()
    {
        InitializeComponent();
        Title = Texts.Get("LauncherTitle");
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1460, 400));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DBoard.ico"));
        if (Appearance.UseMica(this)) Root.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Appearance.Register(this);
        // WinUI exits when its last XAML Window closes. Keep this window alive while
        // the native tray is running, including when the user dismisses the launcher.
        AppWindow.Closing += (_, args) =>
        {
            if (AllowClose) return;
            args.Cancel = true;
            AppWindow.Hide();
        };
        Subtitle.Text = Texts.Get("ChooseMode");
        KeyboardButton.Content = Texts.Get("Keyboard");
        TouchButton.Content = Texts.Get("Touch");
        LessonButton.Content = new TextBlock { Text = Texts.Get("Lesson"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        ClassroomButton.Content = new TextBlock { Text = Texts.Get("Classroom"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ClassroomButton, Texts.Get("Classroom"));
        ScoreboardButton.Content = new TextBlock { Text = Texts.Get("GroupScoreboard"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ScoreboardButton, Texts.Get("GroupScoreboard"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(ScoreboardButton, "LauncherScoreboard");
        TimerButton.Content = Texts.Get("Timer");
        NumberBoardButton.Content = new TextBlock { Text = Texts.Get("NumberBoardShort"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(NumberBoardButton, Texts.Get("NumberBoard"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(NumberBoardButton, "LauncherNumberBoard");
        QrButton.Content = new TextBlock { Text = Texts.Get("QrCodeShort"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(QrButton, Texts.Get("QrCode"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(QrButton, "LauncherQr");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LessonButton, Texts.Get("Lesson"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(TimerButton, "LauncherTimer");
        CameraButton.Content = Texts.Get("Camera");
        ThemeLabel.Text = Texts.Get("Theme");
        UpdateButton.Content = Texts.Get("CheckUpdates");
        ThemePicker.ItemsSource = new[] { Texts.Get("ThemeSystem"), Texts.Get("ThemeLight"), Texts.Get("ThemeDark") };
        ThemePicker.SelectedIndex = (int)Appearance.Theme;
        MonitorLabel.Text = Texts.Get("Monitor");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(MonitorPicker, "LauncherMonitor");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MonitorPicker, Texts.Get("Monitor"));
        ToolTipService.SetToolTip(MonitorPicker, Texts.Get("MonitorHelp"));
        RefreshMonitors();
        PenButtonToggle.Content = Texts.Get("PenButtonShow");
        PenButtonToggle.IsChecked = DisplayPlacement.PenButton;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(PenButtonToggle, "LauncherPenButton");
        ToolTipService.SetToolTip(PenButtonToggle, Texts.Get("PenButtonHelp"));
        // Monitors come and go (a projector plugged in): list them again each time the window is shown.
        Activated += (_, e) => { if (e.WindowActivationState != WindowActivationState.Deactivated) RefreshMonitors(); };
        ready = true;
        Root.Loaded += async (_, _) =>
        {
            await Task.Delay(1500);
            if (Root.XamlRoot is not null) await Update.UpdateDialog.CheckAsync(Root.XamlRoot,false);
        };
    }
    private void SelectMode(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: string value } && BoardModes.TryParse(value, out var mode)) ModeSelected?.Invoke(mode);
    }
    private void SelectTheme(object sender, SelectionChangedEventArgs args)
    {
        if (ready && ThemePicker.SelectedIndex >= 0) Appearance.SetTheme((AppThemeChoice)ThemePicker.SelectedIndex);
    }
    private void RefreshMonitors()
    {
        bool wasReady = ready;
        ready = false;
        try
        {
            var choices = DisplayPlacement.Choices();
            MonitorPicker.ItemsSource = choices;
            string preferred = DisplayPlacement.Preferred;
            MonitorPicker.SelectedItem = choices.FirstOrDefault(c => c.Id == preferred) ?? choices[0];
        }
        finally { ready = wasReady; }
    }
    private void SelectMonitor(object sender, SelectionChangedEventArgs args)
    {
        if (ready && MonitorPicker.SelectedItem is DisplayPlacement.Choice choice) DisplayPlacement.Preferred = choice.Id;
    }
    private void TogglePenButton(object sender, RoutedEventArgs args)
    {
        DisplayPlacement.PenButton = PenButtonToggle.IsChecked == true;
        PenButtonChanged?.Invoke();
    }
    private void OpenScoreboard(object sender, RoutedEventArgs args) => ScoreboardSelected?.Invoke();
    private void OpenTimer(object sender, RoutedEventArgs args) => TimerWindow.Open();
    private void OpenNumberBoard(object sender, RoutedEventArgs args) => NumberBoardWindow.Open();
    private void OpenQr(object sender, RoutedEventArgs args) => QrWindow.Open();
    private void OpenUpdate(object sender, RoutedEventArgs args) => Update.UpdateWindow.Open();
}
