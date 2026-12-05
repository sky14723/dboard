using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;
using Windows.Graphics;

namespace DBoard;

public sealed partial class MainWindow : Window
{
    private readonly BoardMode mode;
    private RichEditBox? keyboardBoard;
    private BoardInk? ink;
    private readonly List<Color> colors =
    [
        Colors.White, Colors.Black, Colors.OrangeRed, Colors.DodgerBlue, Colors.LimeGreen, Colors.Gold
    ];
    private ComboBox? backgroundPicker;
    private ComboBox? toolPicker;
    private ComboBox? stylePicker;
    private ComboBox? penPicker;
    private ComboBox? markerPicker;
    private ComboBox? eraserPicker;
    private AppBarButton? interactButton;
    private OverlayWindow? overlay;
    private RectInt32 normalBounds;
    private bool ready;
    private bool revealed;
    private bool closeConfirmed;
    private bool closeDialogOpen;

    internal MainWindow(BoardMode mode)
    {
        this.mode = mode;
        InitializeComponent();
        Title = BoardModes.GetWindowTitle(mode);
        TitleText.Text = Title;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        TitleBar.Loaded += (_, _) => UpdateInsets();
        AppWindow.Changed += (_, _) => UpdateInsets();
        AppWindow.Resize(new SizeInt32(1180, 760));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DBoard.ico"));
        if (Appearance.UseMica(this)) Root.Background = new SolidColorBrush(Colors.Transparent);
        Appearance.Register(this);
        SwitchButton.Label = Texts.Get("SwitchMode");
        ThemeButton.Label = Texts.Get("Theme");
        BuildModeMenu();
        foreach (var theme in Enum.GetValues<AppThemeChoice>())
        {
            var item = new MenuFlyoutItem { Text = Texts.Get("Theme" + theme), Tag = theme };
            item.Click += (_, _) => Appearance.SetTheme((AppThemeChoice)item.Tag);
            ThemeMenu.Items.Add(item);
        }

        if (mode == BoardMode.Keyboard) BuildKeyboard();
        else if (mode == BoardMode.Touch) BuildInk();
        else BuildCamera();
        ready = true;

        AppWindow.Closing += async (_, args) =>
        {
            if (closeConfirmed) return;
            args.Cancel = true;
            if (closeDialogOpen) return;
            closeDialogOpen = true;
            RectInt32? compactBounds = null;
            try
            {
                if (overlay is not null)
                {
                    compactBounds = new RectInt32(AppWindow.Position.X,AppWindow.Position.Y,AppWindow.Size.Width,AppWindow.Size.Height);
                    overlay.Hide();
                    AppWindow.MoveAndResize(normalBounds);
                }
                Activate(); // A board can be hidden when the tray requests an exit.
                if (await ConfirmCloseAsync())
                {
                    closeConfirmed = true;
                    LeaveCameraMode();
                    ExitOverlay();
                    DispatcherQueue.TryEnqueue(Close);
                }
            }
            finally
            {
                closeDialogOpen = false;
                if (!closeConfirmed && overlay is not null && compactBounds is {} bounds)
                {
                    AppWindow.MoveAndResize(bounds);
                    overlay.Show();
                    Activate();
                }
            }
        };
        Closed += (_, _) =>
        {
            LeaveCameraMode();
            ExitOverlay();
            ink?.Dispose();
        };
        Root.Loaded += (_, _) =>
        {
            var escape = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = VirtualKey.Escape };
            escape.Invoked += (_, e) =>
            {
                if (overlay is not null && overlay.PassThrough) { TogglePointer(); e.Handled = true; }
            };
            Root.KeyboardAccelerators.Add(escape);
            if (mode == BoardMode.Touch)
            {
                var transparent = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
                {
                    Key = VirtualKey.F11, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift
                };
                transparent.Invoked += (_, e) =>
                {
                    backgroundPicker!.SelectedIndex = overlay is null ? 2 : 0;
                    e.Handled = true;
                };
                Root.KeyboardAccelerators.Add(transparent);
                ToolTipService.SetToolTip(backgroundPicker, Texts.Get("TransparentShortcut"));
            }
        };
    }

    private void UpdateInsets()
    {
        TitleText.Margin = new Thickness(16 + AppWindow.TitleBar.LeftInset, 0, Math.Max(140, AppWindow.TitleBar.RightInset), 0);
    }

    internal bool HandleHostMessage(uint message)
    {
        if (message == ModeWindows.ConcealMessage)
        {
            LeaveCameraMode();
            ExitOverlay();
            AppWindow.Hide();
            revealed = false;
            return true;
        }
        if (message != ModeWindows.RevealMessage) return false;
        if (revealed) return true;
        Appearance.ApplyCurrent(this);
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.Restore();
        Activate();
        revealed = true;
        keyboardBoard?.Focus(FocusState.Programmatic);
        if (mode == BoardMode.Touch) ApplyBackground();
        if (mode == BoardMode.Camera) StartCameraMode();
        return true;
    }

    private void BuildModeMenu()
    {
        foreach (var next in Enum.GetValues<BoardMode>())
        {
            var item = new MenuFlyoutItem { Text = BoardModes.GetTitle(next), IsEnabled = next != mode };
            item.Click += async (_, _) =>
            {
                if (!await TrayCommands.SendAsync(next)) await ShowErrorAsync(Texts.Get("CannotContactTray"));
            };
            ModeMenu.Items.Add(item);
        }
    }

    private AppBarButton AddButton(string key, string glyph, Action action)
    {
        var button = new AppBarButton { Label = Texts.Get(key), Icon = new FontIcon { Glyph = glyph } };
        button.Click += (_, _) => action();
        Toolbar.PrimaryCommands.Add(button);
        return button;
    }

    private ComboBox AddPicker(string key, object values, int selected, Action<ComboBox> change, double width = 110)
    {
        var picker = new ComboBox { ItemsSource = values, SelectedIndex = selected, Width = width, Margin = new Thickness(4, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center, PlaceholderText = Texts.Get(key) };
        AutomationProperties.SetName(picker, Texts.Get(key));
        ToolTipService.SetToolTip(picker, Texts.Get(key));
        picker.SelectionChanged += (_, _) => { if (ready) change(picker); };
        Toolbar.PrimaryCommands.Add(new AppBarElementContainer { Content = picker });
        return picker;
    }

    private void BuildKeyboard()
    {
        AddButton("OpenBoard", "\uE8E5", () => _ = OpenKeyboardBoardAsync());
        AddButton("SaveBoard", "\uE74E", () => _ = SaveKeyboardBoardAsync());
        Toolbar.PrimaryCommands.Add(new AppBarSeparator());
        AddPicker("TextSize", new[] {24,36,48,60,72,96}, 2, picker =>
        {
            keyboardBoard!.Document.Selection.CharacterFormat.Size = Convert.ToSingle(picker.SelectedItem);
            keyboardBoard.Focus(FocusState.Programmatic);
        }, 85);
        AddButton("Bold", "\uE8DD", () => FormatSelection(f => f.Bold = f.Bold == FormatEffect.On ? FormatEffect.Off : FormatEffect.On));
        AddButton("Italic", "\uE8DB", () => FormatSelection(f => f.Italic = f.Italic == FormatEffect.On ? FormatEffect.Off : FormatEffect.On));
        AddButton("Underline", "\uE8DC", () => FormatSelection(f => f.Underline = f.Underline == UnderlineType.None ? UnderlineType.Single : UnderlineType.None));
        AddPicker("TextColor", ColorNames(), 0, picker => FormatSelection(f => f.ForegroundColor = colors[picker.SelectedIndex]));
        keyboardBoard = new RichEditBox
        {
            FontSize = 48, Padding = new Thickness(24), BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Color.FromArgb(255,18,51,50)), Foreground = new SolidColorBrush(Colors.White),
            IsSpellCheckEnabled = false, AcceptsReturn = true
        };
        // RichEdit's visual states replace Background/Foreground with theme resources.
        // Keep the board palette in every interactive state, including high contrast.
        var boardBackground = new SolidColorBrush(Color.FromArgb(255,18,51,50));
        foreach (var state in new[] { "", "PointerOver", "Focused", "Disabled" })
        {
            keyboardBoard.Resources["TextControlBackground" + state] = boardBackground;
            keyboardBoard.Resources["TextControlForeground" + state] = new SolidColorBrush(Colors.White);
            keyboardBoard.Resources["TextControlBorderBrush" + state] = new SolidColorBrush(Colors.Transparent);
        }
        keyboardBoard.TextChanged += (_, _) => TrackKeyboardEdit();
        Body.Children.Add(keyboardBoard);
        var format = keyboardBoard.Document.GetDefaultCharacterFormat();
        format.Size = 48;
        format.ForegroundColor = Colors.White;
        keyboardBoard.Document.SetDefaultCharacterFormat(format);
    }

    private string[] ColorNames() => new[] {"White","Black","Red","Blue","Green","Yellow"}.Select(Texts.Get).ToArray();
    private void FormatSelection(Action<ITextCharacterFormat> action)
    {
        action(keyboardBoard!.Document.Selection.CharacterFormat);
        keyboardBoard.Focus(FocusState.Programmatic);
        TrackKeyboardEdit();
    }

    private void BuildInk()
    {
        ink = new BoardInk();
        Body.Padding = new Thickness(0);
        Body.Children.Add(ink.View);
        AddButton("SaveImage", "\uE74E", () => _ = SaveInkImageAsync());
        backgroundPicker = AddPicker("BoardBackground", new[] {Texts.Get("Blackboard"),Texts.Get("Whiteboard"),Texts.Get("Transparent")},0,_ => ApplyBackground());
        interactButton = AddButton("Interact", "\uE7C9", TogglePointer);
        interactButton.Visibility = Visibility.Collapsed;
        AddButton("CloseBoard", "\uE711", Close);
        toolPicker = AddPicker("InkTool",new[] {Texts.Get("Pen"),Texts.Get("Marker"),Texts.Get("Eraser")},0,_ => ChangeInkTool());
        stylePicker = AddPicker("PenStyle",new[] {Texts.Get("Solid"),Texts.Get("Dotted"),Texts.Get("Thick"),Texts.Get("Rounded")},0,_ => ChangeInkTool());
        penPicker = AddPicker("PenColor",ColorNames(),0,_ => ChangeInkTool());
        markerPicker = AddPicker("MarkerColor",new[] {Texts.Get("Yellow"),Texts.Get("Green"),Texts.Get("Pink"),Texts.Get("SkyBlue")},0,_ => ChangeInkTool());
        eraserPicker = AddPicker("EraserSize",new[] {Texts.Get("SmallEraser"),Texts.Get("MediumEraser"),Texts.Get("LargeEraser")},1,_ => ChangeInkTool());
        ChangeInkTool();
    }

    private void ChangeInkTool()
    {
        if (ink is null || toolPicker is null || stylePicker is null || penPicker is null || markerPicker is null || eraserPicker is null) return;
        bool marker = toolPicker.SelectedIndex == 1;
        bool eraser = toolPicker.SelectedIndex == 2;
        Color[] markers = [Colors.Gold, Colors.LimeGreen, Colors.HotPink, Colors.DeepSkyBlue];
        ink.Color = marker ? markers[markerPicker.SelectedIndex] : colors[penPicker.SelectedIndex];
        ink.Tool = toolPicker.SelectedIndex;
        ink.PenStyle = marker ? 0 : stylePicker.SelectedIndex;
        ink.Width = marker ? 22 : stylePicker.SelectedIndex switch { 2 => 12, 3 => 7, _ => 4 };
        ink.EraserSize = eraserPicker.SelectedIndex switch {0 => 14,2 => 58,_ => 30};
        stylePicker.IsEnabled = penPicker.IsEnabled = !marker && !eraser;
        markerPicker.IsEnabled = marker;
        eraserPicker.IsEnabled = eraser;
    }

    private void ApplyBackground()
    {
        if (ink is null || backgroundPicker is null) return;
        bool white = backgroundPicker.SelectedIndex == 1;
        ink.Background = white ? Colors.White : Color.FromArgb(255,27,32,34);
        if (penPicker?.SelectedIndex is 0 or 1) penPicker.SelectedIndex = white ? 1 : 0;
        if (backgroundPicker.SelectedIndex == 2) EnterOverlay();
        else ExitOverlay();
        ink.Invalidate();
    }

    private void EnterOverlay()
    {
        if (overlay is not null || ink is null) return;
        normalBounds = new RectInt32(AppWindow.Position.X,AppWindow.Position.Y,AppWindow.Size.Width,AppWindow.Size.Height);
        overlay = new OverlayWindow(ink, AppWindow);
        overlay.CommandSelected += ExecuteOverlayCommand;
        ToolTipService.SetToolTip(interactButton, Texts.Get("OverlayMenuHint"));
        Body.Visibility = Visibility.Collapsed;
        interactButton!.Visibility = Visibility.Visible;
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = true;
        AppWindow.Resize(new SizeInt32(Math.Max(760, normalBounds.Width),150));
        Activate();
    }

    private void ExitOverlay()
    {
        if (overlay is null) return;
        overlay.Dispose();
        overlay = null;
        Body.Visibility = Visibility.Visible;
        interactButton!.Visibility = Visibility.Collapsed;
        interactButton.Label = Texts.Get("Interact");
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = false;
        AppWindow.MoveAndResize(normalBounds);
    }

    private void TogglePointer()
    {
        if (overlay is null) return;
        overlay.PassThrough = !overlay.PassThrough;
        interactButton!.Label = Texts.Get(overlay.PassThrough ? "BackToDrawing" : "Interact");
        Activate();
    }

    private void ExecuteOverlayCommand(int command)
    {
        if (command == 1) { backgroundPicker!.SelectedIndex = 0; Activate(); }
        else if (command == 2) { backgroundPicker!.SelectedIndex = 1; Activate(); }
        else if (command == 3) TogglePointer();
        else if (command == 4) { AppWindow.Show(); Activate(); }
        else if (command == 5) Close();
        else if (command == 6) _ = SaveInkImageAsync();
        else if (command >= 100 && command < 103) toolPicker!.SelectedIndex = command - 100;
        else if (command >= 200 && command < 204) { stylePicker!.SelectedIndex = command - 200; toolPicker!.SelectedIndex = 0; }
        else if (command >= 300 && command < 306) { penPicker!.SelectedIndex = command - 300; toolPicker!.SelectedIndex = 0; }
        else if (command >= 400 && command < 404) { markerPicker!.SelectedIndex = command - 400; toolPicker!.SelectedIndex = 1; }
        else if (command >= 500 && command < 503) { eraserPicker!.SelectedIndex = command - 500; toolPicker!.SelectedIndex = 2; }
    }

    private async Task ShowErrorAsync(string message)
    {
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "DBoard", Content = message,
            CloseButtonText = Texts.Get("Close"), RequestedTheme = Root.ActualTheme };
        await dialog.ShowAsync();
    }

    private async Task<bool> ConfirmCloseAsync()
    {
        if (!keyboardEdited && !(ink?.Dirty ?? false)) return true;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = Texts.Get("SaveBoard"), Content = Texts.Get("SaveBeforeClose"),
            PrimaryButtonText = Texts.Get("SaveBoard"), SecondaryButtonText = Texts.Get("Discard"),
            CloseButtonText = Texts.Get("Cancel"), DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = Root.ActualTheme
        };
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Secondary) return true;
        if (result != ContentDialogResult.Primary) return false;
        return keyboardBoard is not null ? await SaveKeyboardBoardAsync() : await SaveInkImageAsync();
    }
}
