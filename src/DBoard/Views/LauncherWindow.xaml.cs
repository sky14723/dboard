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
        // Boards, then the tools for the lesson, then the teacher's own tools: each a heading over a grid of cards.
        var modes = Section("LauncherModes", "\uE70A", 3);
        AddCard(modes, "\uE765", "Keyboard", "KeyboardButton", 0, (_, _) => ModeSelected?.Invoke(BoardMode.Keyboard), wide: true);
        AddCard(modes, "\uEDC6", "Touch", "TouchButton", 1, (_, _) => ModeSelected?.Invoke(BoardMode.Touch), wide: true);
        AddCard(modes, "\uE722", "Camera", "CameraButton", 2, (_, _) => ModeSelected?.Invoke(BoardMode.Camera), wide: true);
        AddCard(modes, "\uE736", "Lesson", "LessonButton", 3, (_, _) => ModeSelected?.Invoke(BoardMode.Lesson), wide: true);
        AddCard(modes, "\uE716", "Classroom", "ClassroomButton", 4, (_, _) => ModeSelected?.Invoke(BoardMode.Classroom), wide: true);
        AddCard(modes, "\uE734", "GroupScoreboard", "LauncherScoreboard", 5, (_, _) => ScoreboardSelected?.Invoke(), wide: true);
        var lesson = Section("ClassTools", "\uE7BE", 5);
        var work = Section("WorkTools", "\uE821", 5);
        int lessonCount = 0, workCount = 0;
        foreach (var (key, glyph, id, open) in ClassTools.All)
        {
            // The group scoreboard has its own big card above; the analog clock and world time are tabs of the clock.
            if (id == "Scoreboard" || ClassTools.Hidden(id)) continue;
            bool isWork = ClassTools.IsWork(id);
            AddCard(isWork ? work : lesson, glyph, key, "Launcher" + id, isWork ? workCount++ : lessonCount++, (_, _) => open(false));
        }
        SettingsButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { new FontIcon { Glyph = "\uE713", FontSize = 16 }, new TextBlock { Text = Texts.Get("AppSettings"), VerticalAlignment = VerticalAlignment.Center } },
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(SettingsButton, "LauncherSettings");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SettingsButton, Texts.Get("AppSettings"));
        Root.Loaded += async (_, _) =>
        {
            await Task.Delay(1500);
            if (Root.XamlRoot is not null) await Update.UpdateDialog.CheckAsync(Root.XamlRoot,false);
        };
    }

    /// <summary>The colours of the cards' icon badges, taken in turn.</summary>
    private static readonly Windows.UI.Color[] Badges =
    [
        Windows.UI.Color.FromArgb(255, 46, 139, 99), Windows.UI.Color.FromArgb(255, 59, 111, 216), Windows.UI.Color.FromArgb(255, 224, 122, 46),
        Windows.UI.Color.FromArgb(255, 142, 78, 198), Windows.UI.Color.FromArgb(255, 214, 69, 93), Windows.UI.Color.FromArgb(255, 31, 154, 168),
        Windows.UI.Color.FromArgb(255, 201, 146, 20), Windows.UI.Color.FromArgb(255, 84, 110, 122),
    ];

    /// <summary>A heading with an icon, over an empty grid of <paramref name="columns"/> columns.</summary>
    private Grid Section(string key, string glyph, int columns)
    {
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children =
            {
                new FontIcon { Glyph = glyph, FontSize = 18, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"] },
                new TextBlock { Text = Texts.Get(key), Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] },
            },
        });
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        for (int i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        panel.Children.Add(grid);
        Body.Children.Add(panel);
        return grid;
    }

    /// <summary>A card: a coloured badge with the icon and the name under it (beside it on the wide board cards).</summary>
    private static void AddCard(Grid grid, string glyph, string key, string automationId, int index, RoutedEventHandler click, bool wide = false)
    {
        int columns = grid.ColumnDefinitions.Count;
        while (grid.RowDefinitions.Count <= index / columns) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var badge = new Border
        {
            Width = wide ? 52 : 46,
            Height = wide ? 52 : 46,
            CornerRadius = new CornerRadius(14),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Badges[(index + (wide ? 0 : 1)) % Badges.Length]),
            Child = new FontIcon { Glyph = glyph, FontSize = wide ? 24 : 22, Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White) },
        };
        var name = new TextBlock
        {
            Text = Texts.Get(key),
            TextWrapping = TextWrapping.Wrap,
            FontSize = wide ? 16 : 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextAlignment = wide ? TextAlignment.Left : TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = wide ? HorizontalAlignment.Left : HorizontalAlignment.Center,
        };
        var content = new StackPanel { Spacing = wide ? 14 : 8, Orientation = wide ? Orientation.Horizontal : Orientation.Vertical };
        content.Children.Add(badge);
        content.Children.Add(name);
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = wide ? HorizontalAlignment.Left : HorizontalAlignment.Center,
            Height = wide ? 92 : 108,
            Padding = new Thickness(wide ? 18 : 8, 8, wide ? 12 : 8, 8),
            CornerRadius = new CornerRadius(14),
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, Texts.Get(key));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button, automationId);
        button.Click += click;
        Grid.SetRow(button, index / columns);
        Grid.SetColumn(button, index % columns);
        grid.Children.Add(button);
    }

    private void OpenSettings(object sender, RoutedEventArgs args) => SettingsWindow.Open();
}
