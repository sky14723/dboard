using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace DBoard;

/// <summary>The start window's settings in a small window of their own: theme, which monitor DBoard opens on,
/// the floating pen button, and checking for updates.</summary>
internal sealed partial class SettingsWindow : Window
{
    private static SettingsWindow? s_open;

    private readonly ComboBox theme = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox monitor = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CheckBox penButton = new();
    private bool ready;

    /// <summary>Fires when the pen button setting changes, so the tray can show or hide it at once.</summary>
    public static event Action? PenButtonChanged;

    public static void Open()
    {
        if (s_open is { } existing)
        {
            existing.Activate();
            return;
        }
        var window = new SettingsWindow();
        App.Track(window);
        window.Activate();
    }

    private SettingsWindow()
    {
        s_open = this;
        Title = $"{AppInfo.DisplayName} · {Texts.Get("AppSettings")}";
        if (File.Exists(AppInfo.IconPath)) AppWindow.SetIcon(AppInfo.IconPath);
        Appearance.UseMica(this);
        double scale = Native.GetDpiForWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id)) is var dpi and > 0 ? dpi / 96.0 : 1;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(520 * scale), (int)(700 * scale)));
        DisplayPlacement.CenterOnTarget(AppWindow);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }

        var panel = new StackPanel { Spacing = 18, Padding = new Thickness(28, 24, 28, 24) };
        panel.Children.Add(new TextBlock { Text = Texts.Get("AppSettings"), Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });

        theme.Header = Texts.Get("Theme");
        theme.ItemsSource = new[] { Texts.Get("ThemeSystem"), Texts.Get("ThemeLight"), Texts.Get("ThemeDark") };
        theme.SelectedIndex = (int)Appearance.Theme;
        AutomationProperties.SetAutomationId(theme, "SettingsTheme");
        theme.SelectionChanged += (_, _) => { if (ready && theme.SelectedIndex >= 0) Appearance.SetTheme((AppThemeChoice)theme.SelectedIndex); };
        panel.Children.Add(theme);

        monitor.Header = Texts.Get("Monitor");
        AutomationProperties.SetAutomationId(monitor, "LauncherMonitor");
        AutomationProperties.SetName(monitor, Texts.Get("Monitor"));
        ToolTipService.SetToolTip(monitor, Texts.Get("MonitorHelp"));
        monitor.SelectionChanged += (_, _) => { if (ready && monitor.SelectedItem is DisplayPlacement.Choice choice) DisplayPlacement.Preferred = choice.Id; };
        panel.Children.Add(monitor);
        panel.Children.Add(new TextBlock { Text = Texts.Get("MonitorHelp"), TextWrapping = TextWrapping.Wrap, Opacity = .7 });

        penButton.Content = Texts.Get("PenButtonShow");
        penButton.IsChecked = DisplayPlacement.PenButton;
        AutomationProperties.SetAutomationId(penButton, "LauncherPenButton");
        ToolTipService.SetToolTip(penButton, Texts.Get("PenButtonHelp"));
        penButton.Click += (_, _) =>
        {
            DisplayPlacement.PenButton = penButton.IsChecked == true;
            PenButtonChanged?.Invoke();
        };
        panel.Children.Add(penButton);
        var penOnTop = new CheckBox { Content = Texts.Get("PenOnTop"), IsChecked = DisplayPlacement.PenOnTop, Margin = new Thickness(28, -12, 0, 0) };
        AutomationProperties.SetAutomationId(penOnTop, "SettingsPenOnTop");
        ToolTipService.SetToolTip(penOnTop, Texts.Get("PenOnTopHelp"));
        penOnTop.Click += (_, _) =>
        {
            DisplayPlacement.PenOnTop = penOnTop.IsChecked == true;
            PenButtonChanged?.Invoke();
        };
        penOnTop.IsEnabled = DisplayPlacement.PenButton;
        penButton.Click += (_, _) => penOnTop.IsEnabled = penButton.IsChecked == true;
        panel.Children.Add(penOnTop);

        // Starting with Windows, and what comes up then.
        var autoStart = new CheckBox { Content = Texts.Get("AutoStart"), IsChecked = AutoStart.Enabled };
        AutomationProperties.SetAutomationId(autoStart, "SettingsAutoStart");
        var startHidden = new CheckBox { Content = Texts.Get("AutoStartHidden"), IsChecked = AutoStart.HideLauncher, Margin = new Thickness(28, -12, 0, 0) };
        AutomationProperties.SetAutomationId(startHidden, "SettingsStartHidden");
        ToolTipService.SetToolTip(startHidden, Texts.Get("AutoStartHiddenHelp"));
        var startDDays = new CheckBox { Content = Texts.Get("AutoStartDDays"), IsChecked = AutoStart.OpenDDays, Margin = new Thickness(28, -12, 0, 0) };
        AutomationProperties.SetAutomationId(startDDays, "SettingsStartDDays");
        var startNotes = new CheckBox { Content = Texts.Get("AutoStartNotes"), IsChecked = AutoStart.OpenNotes, Margin = new Thickness(28, -12, 0, 0) };
        AutomationProperties.SetAutomationId(startNotes, "SettingsStartNotes");
        var startCalendar = new CheckBox { Content = Texts.Get("AutoStartCalendar"), IsChecked = AutoStart.OpenCalendar, Margin = new Thickness(28, -12, 0, 0) };
        AutomationProperties.SetAutomationId(startCalendar, "SettingsStartCalendar");
        void ShowStartup() => startHidden.IsEnabled = startDDays.IsEnabled = startNotes.IsEnabled = startCalendar.IsEnabled = autoStart.IsChecked == true;
        // Checked/Unchecked rather than Click: a touch, a click and UI automation all come through here.
        void OnAutoStart(object sender, RoutedEventArgs e)
        {
            bool want = autoStart.IsChecked == true;
            if (AutoStart.Enabled != want) AutoStart.Enabled = want;
            ShowStartup();
        }
        autoStart.Checked += OnAutoStart;
        autoStart.Unchecked += OnAutoStart;
        startHidden.Checked += (_, _) => AutoStart.HideLauncher = true;
        startHidden.Unchecked += (_, _) => AutoStart.HideLauncher = false;
        startDDays.Checked += (_, _) => AutoStart.OpenDDays = true;
        startDDays.Unchecked += (_, _) => AutoStart.OpenDDays = false;
        startNotes.Checked += (_, _) => AutoStart.OpenNotes = true;
        startNotes.Unchecked += (_, _) => AutoStart.OpenNotes = false;
        startCalendar.Checked += (_, _) => AutoStart.OpenCalendar = true;
        startCalendar.Unchecked += (_, _) => AutoStart.OpenCalendar = false;
        ShowStartup();
        panel.Children.Add(autoStart);
        panel.Children.Add(startHidden);
        panel.Children.Add(startDDays);
        panel.Children.Add(startNotes);
        panel.Children.Add(startCalendar);

        var sendOpens = new CheckBox { Content = Texts.Get("CameraSendOpensBoard"), IsChecked = MainWindow.SendOpensBoard };
        AutomationProperties.SetAutomationId(sendOpens, "SettingsCameraSendOpensBoard");
        sendOpens.Checked += (_, _) => MainWindow.SendOpensBoard = true;
        sendOpens.Unchecked += (_, _) => MainWindow.SendOpensBoard = false;
        panel.Children.Add(sendOpens);

        var update = new Button { Content = Texts.Get("CheckUpdates") };
        AutomationProperties.SetAutomationId(update, "SettingsUpdate");
        update.Click += (_, _) => Update.UpdateWindow.Open();
        panel.Children.Add(update);

        Content = new ScrollViewer { Content = panel };
        Appearance.Register(this);
        RefreshMonitors();
        // Monitors come and go (a projector plugged in): list them again each time the window comes up.
        Activated += (_, e) => { if (e.WindowActivationState != WindowActivationState.Deactivated) RefreshMonitors(); };
        Closed += (_, _) => s_open = null;
        ready = true;
    }

    private void RefreshMonitors()
    {
        bool wasReady = ready;
        ready = false;
        try
        {
            var choices = DisplayPlacement.Choices();
            monitor.ItemsSource = choices;
            string preferred = DisplayPlacement.Preferred;
            monitor.SelectedItem = choices.FirstOrDefault(c => c.Id == preferred) ?? choices[0];
        }
        finally { ready = wasReady; }
    }
}
