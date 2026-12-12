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
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1000, 860));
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
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LessonButton, Texts.Get("Lesson"));
        CameraButton.Content = Texts.Get("Camera");
        ModesLabel.Text = Texts.Get("LauncherModes");
        ToolsLabel.Text = Texts.Get("ClassTools");
        // Class tools, four to a row: an icon over the name.
        for (int row = 0; row < (ClassTools.All.Length + 3) / 4; row++) ToolsGrid.RowDefinitions.Add(new RowDefinition());
        for (int i = 0; i < ClassTools.All.Length; i++)
        {
            var (key, glyph, id, open) = ClassTools.All[i];
            var button = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = 84,
                Content = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new FontIcon { Glyph = glyph, FontSize = 22 },
                        new TextBlock { Text = Texts.Get(key), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
                    },
                },
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, Texts.Get(key));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button, "Launcher" + id);
            button.Click += (_, _) => open(false);
            Grid.SetRow(button, i / 4);
            Grid.SetColumn(button, i % 4);
            ToolsGrid.Children.Add(button);
        }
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
    private void OpenUpdate(object sender, RoutedEventArgs args) => Update.UpdateWindow.Open();
}
