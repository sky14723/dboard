using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
namespace DBoard;

public sealed partial class LauncherWindow : Window
{
    internal bool AllowClose { get; set; }
    internal event Action<BoardMode>? ModeSelected;
    internal event Action? ScoreboardSelected;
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
        TouchKeyboard.Attach(Root, () => WinRT.Interop.WindowNative.GetWindowHandle(this));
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
        int placed = 0;
        for (int i = 0; i < ClassTools.All.Length; i++)
        {
            var (key, glyph, id, open) = ClassTools.All[i];
            if (id == "Scoreboard") continue; // the group scoreboard has its own big button above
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
            Grid.SetRow(button, placed / 4);
            Grid.SetColumn(button, placed++ % 4);
            ToolsGrid.Children.Add(button);
        }
        SettingsButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { new FontIcon { Glyph = "\uE713", FontSize = 16 }, new TextBlock { Text = Texts.Get("AppSettings") } },
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(SettingsButton, "LauncherSettings");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SettingsButton, Texts.Get("AppSettings"));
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
    private void OpenScoreboard(object sender, RoutedEventArgs args) => ScoreboardSelected?.Invoke();
    private void OpenSettings(object sender, RoutedEventArgs args) => SettingsWindow.Open();
}
