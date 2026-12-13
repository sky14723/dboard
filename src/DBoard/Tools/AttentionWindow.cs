using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DBoard;

/// <summary>
/// "Eyes on me": the whole screen covered by one big message ("모두 앞을 봐요"), so the class stops and looks up.
/// Tap twice, press Esc or the close button to go back. The message is picked from a few or typed.
/// </summary>
public sealed partial class AttentionWindow : Window
{
    private static readonly string[] Keys = ["AttentionLook", "AttentionStop", "AttentionHands", "AttentionListen"];
    private static AttentionWindow? open;

    private readonly TextBlock message;

    internal static void Open(bool onTop)
    {
        if (open is { } existing) { existing.Activate(); return; }
        var window = new AttentionWindow();
        open = window;
        App.Track(window);
        window.Activate();
    }

    private AttentionWindow()
    {
        Title = $"DBoard · {Texts.Get("Attention")}";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DBoard.ico"));
        var white = new SolidColorBrush(Colors.White);
        var root = new Grid { Background = new SolidColorBrush(Color.FromArgb(255, 18, 32, 26)), RequestedTheme = ElementTheme.Dark };
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        message = new TextBlock { FontSize = 120, FontWeight = FontWeights.Bold, Foreground = white, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 1600 };
        AutomationProperties.SetAutomationId(message, "AttentionMessage");
        var eyes = new TextBlock { Text = "👀", FontSize = 160, HorizontalAlignment = HorizontalAlignment.Center, FontFamily = new FontFamily("Segoe UI Emoji") };
        root.Children.Add(new Viewbox { Margin = new Thickness(60), StretchDirection = StretchDirection.DownOnly, Child = new StackPanel { Spacing = 24, VerticalAlignment = VerticalAlignment.Center, Children = { eyes, message } } });

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 24), Opacity = .8 };
        for (int i = 0; i < Keys.Length; i++)
        {
            int index = i;
            var button = new Button { Content = Texts.Get(Keys[i]), FontSize = 16, CornerRadius = new CornerRadius(10) };
            AutomationProperties.SetAutomationId(button, "Attention" + i);
            button.Click += (_, _) => Show(index, null);
            bar.Children.Add(button);
        }
        var own = new Button { Content = new FontIcon { Glyph = "", FontSize = 16 }, CornerRadius = new CornerRadius(10) };
        AutomationProperties.SetAutomationId(own, "AttentionOwn");
        AutomationProperties.SetName(own, Texts.Get("SignOwn"));
        var box = new TextBox { MaxLength = 40, Width = 300, Header = Texts.Get("SignOwnHelp") };
        var flyout = new Flyout();
        var apply = new Button { Content = Texts.Get("SignShow"), Style = (Style)Application.Current.Resources["AccentButtonStyle"], HorizontalAlignment = HorizontalAlignment.Stretch };
        apply.Click += (_, _) => { if (box.Text.Trim().Length > 0) { flyout.Hide(); Show(-1, box.Text.Trim()); } };
        flyout.Content = new StackPanel { Spacing = 10, Children = { box, apply } };
        own.Flyout = flyout;
        bar.Children.Add(own);
        var close = new Button { Content = new FontIcon { Glyph = "", FontSize = 16 }, CornerRadius = new CornerRadius(10) };
        AutomationProperties.SetAutomationId(close, "AttentionClose");
        AutomationProperties.SetName(close, Texts.Get("CloseTool"));
        close.Click += (_, _) => Close();
        bar.Children.Add(close);
        Grid.SetRow(bar, 1);
        root.Children.Add(bar);

        root.DoubleTapped += (_, _) => Close();
        root.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) Close(); };
        Content = root;
        TouchKeyboard.Attach(root, () => WinRT.Interop.WindowNative.GetWindowHandle(this));

        int saved = ToolSettings.Int("Attention", 0);
        string own0 = ToolSettings.Lines("AttentionText", []).FirstOrDefault() ?? "";
        if (saved < 0 && own0.Length > 0) Show(-1, own0);
        else Show(Math.Clamp(saved, 0, Keys.Length - 1), null);

        // On the chosen monitor, over everything.
        DisplayPlacement.CenterOnTarget(AppWindow);
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        Closed += (_, _) => open = null;
        Activated += (_, _) => root.Focus(FocusState.Programmatic);
    }

    private void Show(int index, string? text)
    {
        if (text is not null)
        {
            message.Text = text;
            ToolSettings.Set("Attention", -1);
            ToolSettings.Set("AttentionText", [text]);
        }
        else
        {
            message.Text = Texts.Get(Keys[index]);
            ToolSettings.Set("Attention", index);
        }
        AutomationProperties.SetName(message, message.Text);
    }
}
