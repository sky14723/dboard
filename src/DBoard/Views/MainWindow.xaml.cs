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
        Colors.White, Colors.Black, Colors.OrangeRed, Colors.DodgerBlue, Colors.LimeGreen, Colors.Gold, Colors.MediumPurple
    ];
    private int boardBackgroundMode;
    private int selectedInkTool;
    /// <summary>Line style of each pen (solid, dotted, thick, rounded): each pen keeps its own.</summary>
    private readonly int[] penStyles = [0, 0, 0];
    private int selectedPenStyle { get => penStyles[activePen]; set => penStyles[activePen] = value; }
    private bool touchHold = true, palmErase = true;
    private int inkSmoothing;
    private int selectedPenColor;
    private int selectedMarkerColor;
    /// <summary>The eraser's side in DIPs: small 14, medium 30, large 58, or any size from the slider.</summary>
    private float eraserSize = 30;
    private static readonly float[] EraserPresets = [14, 30, 58];
    private bool palmCluster;

    private OverlayWindow? overlay;
    private RectInt32 normalBounds;
    private bool ready;
    private bool revealed;
    private bool closeConfirmed;
    private bool closeDialogOpen;
    private bool boardFullScreen;
    private bool boardPresentationInitialized;
    private bool restoreBoardFullScreen;
    private RectInt32 windowedBoardBounds;

    internal MainWindow(BoardMode mode)
    {
        this.mode = mode;
        InitializeComponent();
        Title = BoardModes.GetWindowTitle(mode);
        TitleText.Text = Title;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        TitleBar.Loaded += (_, _) => UpdateInsets();
        AppWindow.Changed += (_, _) => {UpdateInsets();if(InkMode) UpdatePaletteLayout();};
        AppWindow.Resize(new SizeInt32(1180, 760));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DBoard.ico"));
        if (Appearance.UseMica(this)) Root.Background = new SolidColorBrush(Colors.Transparent);
        Appearance.Register(this);
        TouchKeyboard.Attach(Root, () => WinRT.Interop.WindowNative.GetWindowHandle(this));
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
        else if (mode == BoardMode.Lesson) BuildLesson();
        else if (mode == BoardMode.Classroom) BuildClassroom();
        else BuildCamera();
        ready = true;
        Root.ActualThemeChanged += (_,_) => { if (InkMode) RefreshInkPalette(); };

        AppWindow.Closing += async (_, args) =>
        {
            if (closeConfirmed) return;
            args.Cancel = true;
            if(fileBusy) return;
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
                    SaveWindowBounds();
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
            inboxWatcher?.Dispose();
            ink?.Dispose();
        };
        Root.Loaded += (_, _) =>
        {
            var escape = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = VirtualKey.Escape };
            escape.Invoked += (_, e) =>
            {
                if (overlay is not null && overlay.PassThrough) { TogglePointer(); e.Handled = true; }
                else if (boardFullScreen) { SetBoardFullScreen(false); e.Handled = true; }
            };
            Root.KeyboardAccelerators.Add(escape);
            var fullScreen = new Microsoft.UI.Xaml.Input.KeyboardAccelerator {Key=VirtualKey.F11};
            fullScreen.Invoked += (_, e) => { if(overlay is null) SetBoardFullScreen(!boardFullScreen); e.Handled=true; };
            Root.KeyboardAccelerators.Add(fullScreen);
            if (InkMode)
            {
                var insertPicture = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key=VirtualKey.I, Modifiers=VirtualKeyModifiers.Control };
                insertPicture.Invoked += async (_,e)=>{palettePopup?.Hide();e.Handled=true;await InsertPictureAsync();};
                Root.KeyboardAccelerators.Add(insertPicture);
                var savePicture = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key=VirtualKey.S, Modifiers=VirtualKeyModifiers.Control };
                savePicture.Invoked += async (_,e)=>{palettePopup?.Hide();e.Handled=true;await SaveInkDocumentAsync();};
                Root.KeyboardAccelerators.Add(savePicture);
                var openBoard=new Microsoft.UI.Xaml.Input.KeyboardAccelerator {Key=VirtualKey.O,Modifiers=VirtualKeyModifiers.Control};
                openBoard.Invoked+=async (_,e)=>{e.Handled=true;await OpenInkDocumentAsync();};Root.KeyboardAccelerators.Add(openBoard);
                var exportBoard=new Microsoft.UI.Xaml.Input.KeyboardAccelerator {Key=VirtualKey.E,Modifiers=VirtualKeyModifiers.Control};
                exportBoard.Invoked+=async (_,e)=>{e.Handled=true;await SaveInkImageAsync();};Root.KeyboardAccelerators.Add(exportBoard);
                var saveAsBoard=new Microsoft.UI.Xaml.Input.KeyboardAccelerator {Key=VirtualKey.S,Modifiers=VirtualKeyModifiers.Control|VirtualKeyModifiers.Shift};
                saveAsBoard.Invoked+=async (_,e)=>{e.Handled=true;await SaveInkDocumentAsync(true);};Root.KeyboardAccelerators.Add(saveAsBoard);
                AddBoardViewAccelerators();
                if (mode == BoardMode.Lesson) return;
                var transparent = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
                {
                    Key = VirtualKey.F11, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift
                };
                transparent.Invoked += (_, e) =>
                {
                    SetBoardBackground(overlay is null ? 2 : 0);
                    e.Handled = true;
                };
                Root.KeyboardAccelerators.Add(transparent);
                ToolTipService.SetToolTip(inkPaletteHost, Texts.Get("TransparentShortcut"));
            }
        };
    }

    /// <summary>Modes drawn with the board's pens: the digital board and the lesson viewer.</summary>
    private bool InkMode => mode is BoardMode.Touch or BoardMode.Lesson;

    private void UpdateInsets()
    {
        TitleText.Margin = new Thickness(16 + AppWindow.TitleBar.LeftInset, 0, Math.Max(140, AppWindow.TitleBar.RightInset), 0);
    }

    internal bool HandleHostMessage(uint message)
    {
        if (message == ModeWindows.ConcealMessage)
        {
            EndCameraCompact();
            LeaveCameraMode();
            ExitOverlay();
            AppWindow.Hide();
            revealed = false;
            return true;
        }
        if (message == ModeWindows.CompactMessage)
        {
            if (mode != BoardMode.Camera) return false;
            ShowCameraBeside();
            return true;
        }
        if (message != ModeWindows.RevealMessage) return false;
        if (cameraCompact) { LeaveCameraCompact(); return true; }
        if (mode == BoardMode.Classroom) ApplyClassroomStartView();
        // Opened from the floating pen button: draw over the screen (transparent mode), or the board its menu chose.
        int startBackground = mode == BoardMode.Touch ? TakeStartBackground() : -1;
        if (startBackground >= 0)
        {
            if (startBackground != 2) overlayAnchor = null;
            if (revealed)
            {
                bool wasTransparent = overlay is not null;
                SetBoardBackground(startBackground);
                if (wasTransparent && startBackground == 2) ResizeOverlayToolbar(); // already open: still move beside the pen button
                return true;
            }
            boardBackgroundMode = startBackground;
        }
        // The digital board opens on the background it was last used with (transparent included).
        else if (mode == BoardMode.Touch && !revealed && !boardPresentationInitialized) boardBackgroundMode = SavedBoardBackground();
        if (revealed)
        {
            // Shown already, but the camera may have been stopped meanwhile: bring it back rather than a black picture.
            if (mode == BoardMode.Camera && !CameraRunning) StartCameraMode();
            return true;
        }
        Appearance.ApplyCurrent(this);
        if (!windowPlaced) { windowPlaced = true; PlaceWindow(); }
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.Restore();
        Activate();
        windowActivated = true;
        revealed = true;
        keyboardBoard?.Focus(FocusState.Programmatic);
        if (mode is BoardMode.Lesson or BoardMode.Classroom)
        {
            // Lessons and classroom screens are shown on the big screen: start maximized, the page as large as possible.
            if (!boardPresentationInitialized && AppWindow.Presenter is OverlappedPresenter lessonPresenter) lessonPresenter.Maximize();
            boardPresentationInitialized = true;
            if (mode == BoardMode.Lesson) ApplyBackground();
        }
        if (mode == BoardMode.Touch)
        {
            if(!boardPresentationInitialized) {boardPresentationInitialized=true;SetBoardFullScreen(true);}
            ApplyBackground();
        }
        if (mode == BoardMode.Camera) StartCameraMode();
        if (mode == BoardMode.Touch) { WatchInbox(); _ = ImportInboxAsync(); }
        return true;
    }

    private bool windowPlaced;

    private const string TransparentStartName = "StartTransparent", TransparentNearName = "StartTransparentNear";
    // Where the pen button was when it opened the board: the floating toolbar opens beside it.
    private RectInt32? overlayAnchor;

    /// <summary>Called in the tray process before it opens the board from the pen button at <paramref name="near"/>.</summary>
    /// <param name="background">0 blackboard, 1 whiteboard, 2 transparent (draw over the screen), 3 green board.</param>
    internal static void RequestTransparentStart(RectInt32? near = null, int background = 2)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(InkPreferenceKey);
            key.SetValue(TransparentStartName, Math.Clamp(background, 0, 3) + 1, Microsoft.Win32.RegistryValueKind.DWord);
            if (near is { } r) key.SetValue(TransparentNearName, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{r.X},{r.Y},{r.Width},{r.Height}"));
            else key.DeleteValue(TransparentNearName, false);
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }

    /// <summary>Reads and clears the pen button's one-time request (and where the button was).</summary>
    private int TakeStartBackground()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(InkPreferenceKey, writable: true);
            if (key?.GetValue(TransparentStartName) is not int value) return -1;
            key.DeleteValue(TransparentStartName, false);
            overlayAnchor = null;
            if (key.GetValue(TransparentNearName) is string near)
            {
                key.DeleteValue(TransparentNearName, false);
                var parts = near.Split(',');
                if (parts.Length == 4 && parts.All(p => int.TryParse(p, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _)))
                {
                    int[] v = [.. parts.Select(p => int.Parse(p, System.Globalization.CultureInfo.InvariantCulture))];
                    overlayAnchor = new RectInt32(v[0], v[1], v[2], v[3]);
                }
            }
            // Stored as background + 1.
            return value is >= 1 and <= 4 ? value - 1 : -1;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return -1; }
    }

    /// <summary>
    /// First showing: full-screen modes go to the monitor chosen in the start window (their last
    /// windowed place if it is on that monitor); windowed modes open where they were last closed.
    /// </summary>
    private void PlaceWindow()
    {
        try
        {
            var saved = DisplayPlacement.LastBounds(mode);
            var size = AppWindow.Size;
            // Every mode opens on the monitor chosen in the start window; its last place is used only if it is on that monitor.
            var target = DisplayPlacement.Target(saved);
            AppWindow.MoveAndResize(saved is { } last && DisplayPlacement.IsOn(last, target) ? last : DisplayPlacement.Centered(target, size.Width, size.Height));
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or ArgumentException)
        {
            ((App)Application.Current).LogOperation("Place window", error.Message);
        }
    }

    /// <summary>Remembers the window's place for next time: its windowed size, not full screen or maximized.</summary>
    private void SaveWindowBounds()
    {
        if (cameraCompact || !windowPlaced) return;
        RectInt32 bounds;
        if (boardFullScreen) bounds = windowedBoardBounds;
        else if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
            bounds = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        else return;
        DisplayPlacement.SaveBounds(mode, bounds);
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
        Toolbar.PrimaryCommands.Add(Centered(picker));
        return picker;
    }

    /// <summary>
    /// A toolbar item that is not a button (a picker, a label), centred on the buttons' height.
    /// The container alone puts its content at the top.
    /// </summary>
    private static AppBarElementContainer Centered(FrameworkElement content)
    {
        content.VerticalAlignment = VerticalAlignment.Center;
        return new AppBarElementContainer
        {
            Content = content, VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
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
        Toolbar.PrimaryCommands.Add(new AppBarSeparator());
        AutomationProperties.SetAutomationId(AddButton("Timer", "\uE916", ToggleTimer), "KeyboardTimerTool");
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

    private string[] ColorNames() => new[] {"White","Black","Red","Blue","Green","Yellow","Purple"}.Select(Texts.Get).ToArray();
    private void FormatSelection(Action<ITextCharacterFormat> action)
    {
        action(keyboardBoard!.Document.Selection.CharacterFormat);
        keyboardBoard.Focus(FocusState.Programmatic);
        TrackKeyboardEdit();
    }

    private void BuildInk()
    {
        ink = new BoardInk();
        LoadInkPreferences();
        Root.SizeChanged+=(_,_)=>UpdatePaletteLayout();
        Root.Loaded+=(_,_)=>{UpdatePaletteLayout();if(Root.XamlRoot is {} root) root.Changed+=(_,_)=>UpdatePaletteLayout();};
        ink.ToolsRequested += ShowInkPalette;
        HookShapeEvents();
        ink.HistoryChanged += RefreshHistoryButtons;
        Body.Padding = new Thickness(0);
        Grid.SetRow(Body,1);
        Grid.SetRowSpan(Body,2);
        // Draw under the compact toolbar; the toolbar itself keeps normal XAML hit testing.
        Root.Children.Remove(Body);
        Root.Children.Insert(0,Body);
        Toolbar.HorizontalAlignment=HorizontalAlignment.Center;
        Toolbar.IsDynamicOverflowEnabled=false;
        Toolbar.Background=new SolidColorBrush(Colors.Transparent);
        Body.Children.Add(InkHost());
        inkPaletteHost = CreateInkPalette();
        Toolbar.PrimaryCommands.Add(Centered(inkPaletteHost));
        ChangeInkTool();
    }

    private BoardCursorArea? inkCursorArea;

    /// <summary>The canvas inside an area whose pointer shows the pen's ring or the eraser's square.</summary>
    private BoardCursorArea InkHost()
    {
        inkCursorArea = new BoardCursorArea();
        inkCursorArea.Children.Add(ink!.View);
        ink.View.PointerEntered += (_, _) => RefreshBoardCursor();
        ink.View.PointerMoved += (_, _) => RefreshBoardCursor();
        return inkCursorArea;
    }

    private void RefreshBoardCursor()
    {
        if (ink is null || inkCursorArea is null) return;
        var cursor = BoardCursors.Xaml(ink, Root.XamlRoot?.RasterizationScale ?? 1);
        if (!ReferenceEquals(cursor, inkCursorArea.Cursor)) inkCursorArea.Cursor = cursor;
    }

    private void ChangeInkTool()
    {
        if (ink is null) return;
        bool marker = selectedInkTool == 1;
        Color[] markers = [Colors.Gold, Colors.LimeGreen, Colors.HotPink, Colors.DeepSkyBlue];
        ink.Color = marker ? (selectedMarkerColor<0?customMarkerColor:markers[selectedMarkerColor]) : PenColor(activePen);
        ink.PenKind=activePen;
        ink.Tool = selectedInkTool;
        ink.PenStyle = marker ? 0 : selectedPenStyle;
        // "Thick" is the pen's own width made bolder, so the width slider still works with it.
        ink.Width = marker ? markerWidth : selectedPenStyle == 2 ? Math.Max(8, penWidths[activePen] * 2.5f) : penWidths[activePen];
        ink.TouchHold = touchHold;
        ink.PalmErase = palmErase;
        ink.Smoothing = inkSmoothing;
        ink.EraserSize = eraserSize;
        ink.PalmCluster = palmCluster;
        ink.EraseWholeStrokes = eraseWholeStrokes;
        ink.ShapeRecognition = shapeRecognition;
        RefreshInkPalette();
        RefreshBoardCursor();
    }

    private void SetBoardBackground(int value)
    {
        if(boardBackgroundMode!=value && ink is not null) ink.Dirty=true;
        boardBackgroundMode = value;
        if (mode == BoardMode.Touch) SaveBoardBackground(value);
        ApplyBackground();
    }

    private void ApplyBackground()
    {
        if (ink is null) return;
        bool white = boardBackgroundMode == 1;
        ink.Background = mode == BoardMode.Lesson ? Color.FromArgb(255,232,234,237) : white ? Colors.White : boardBackgroundMode==3 ? Color.FromArgb(255,18,51,50) : Colors.Black;
        // A white pen on a light board (whiteboard, transparent over the screen) turns black, and a black pen
        // on a dark board (blackboard, green board) turns white, so the ink never disappears.
        bool light = mode == BoardMode.Lesson || boardBackgroundMode is 1 or 2;
        for (int slot = 0; slot < penColors.Length; slot++)
        {
            var color = PenColor(slot);
            bool isWhite = color.R > 225 && color.G > 225 && color.B > 225, isBlack = color.R < 30 && color.G < 30 && color.B < 30;
            if (light && isWhite) penColors[slot] = 1;
            else if (!light && isBlack) penColors[slot] = 0;
        }
        selectedPenColor = penColors[activePen];
        if (boardBackgroundMode == 2) EnterOverlay();
        else ExitOverlay();
        ChangeInkTool();
        ink.Invalidate();
    }

    private void EnterOverlay()
    {
        if (overlay is not null || ink is null) return;
        normalBounds = new RectInt32(AppWindow.Position.X,AppWindow.Position.Y,AppWindow.Size.Width,AppWindow.Size.Height);
        restoreBoardFullScreen=boardFullScreen;
        if(boardFullScreen)
        {
            SetBoardFullScreen(false);
            normalBounds=new RectInt32(AppWindow.Position.X,AppWindow.Position.Y,AppWindow.Size.Width,AppWindow.Size.Height);
        }
        // The transparent board draws in screen coordinates: show the board unmoved and unzoomed.
        ink.ResetView();
        overlay = new OverlayWindow(ink, AppWindow);
        overlay.CommandSelected += ExecuteOverlayCommand;
        overlay.PaletteRequested += ShowInkPalette;
        ToolTipService.SetToolTip(inkPaletteHost, Texts.Get("OverlayMenuHint"));
        Body.Visibility = Visibility.Collapsed;
        SyncTimerWithOverlay();
        RefreshInkPalette();
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = true;
        ShowFloatingToolbar(true);
        ResizeOverlayToolbar();
        Activate();
    }

    private void ExitOverlay()
    {
        if (overlay is null) return;
        palettePopup?.Hide();
        overlay.Dispose();
        overlay = null;
        Body.Visibility = Visibility.Visible;
        SyncTimerWithOverlay();
        RefreshInkPalette();

        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = false;
        ShowFloatingToolbar(false);
        AppWindow.MoveAndResize(normalBounds);
        if(restoreBoardFullScreen) {restoreBoardFullScreen=false;SetBoardFullScreen(true);}
    }

    private void TogglePointer()
    {
        if (overlay is null) return;
        overlay.PassThrough = !overlay.PassThrough;
        RefreshInkPalette();
        Activate();
    }

    private void ExecuteOverlayCommand(int command)
    {
        if (command == 1) { SetBoardBackground(0); Activate(); }
        else if (command == 2) { SetBoardBackground(1); Activate(); }
        else if (command == 3) TogglePointer();
        else if (command == 4) { AppWindow.Show(); Activate(); ShowInkPalette(); }
        else if (command == 5) Close();
        else if (command == 6) _ = SaveInkImageAsync();
        else if (command == 7) SetBoardBackground(3);
        else if (command == 8) _=SaveInkDocumentAsync();
        else if (command == 9) _=OpenInkDocumentAsync();
        else if (command >= 100 && command < 103) selectedInkTool = command - 100;
        else if (command >= 200 && command < 204) { selectedPenStyle = command - 200; selectedInkTool = 0; }
        else if (command >= 300 && command < 306) { selectedPenColor = command - 300; selectedInkTool = 0; }
        else if (command >= 400 && command < 404) { selectedMarkerColor = command - 400; selectedInkTool = 1; }
        else if (command >= 500 && command < 503) { eraserSize = EraserPresets[command - 500]; selectedInkTool = 2; }
        if(command>=300 && command<306) penColors[activePen] = selectedPenColor;
        ChangeInkTool();
    }

    private void SetBoardFullScreen(bool enabled)
    {
        if(overlay is not null) return;
        if(boardFullScreen==enabled) return;
        if(enabled) windowedBoardBounds=new RectInt32(AppWindow.Position.X,AppWindow.Position.Y,AppWindow.Size.Width,AppWindow.Size.Height);
        boardFullScreen=enabled;
        AppWindow.SetPresenter(enabled?AppWindowPresenterKind.FullScreen:AppWindowPresenterKind.Overlapped);
        if(!enabled && windowedBoardBounds.Width>0) AppWindow.MoveAndResize(windowedBoardBounds);
        TitleBar.Visibility=enabled?Visibility.Collapsed:Visibility.Visible;
        Root.RowDefinitions[0].Height=new GridLength(enabled?0:40);
    }

    private async Task ShowErrorAsync(string message)
    {
        Root.IsHitTestVisible=true;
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
        return keyboardBoard is not null ? await SaveKeyboardBoardAsync() : await SaveInkDocumentAsync();
    }
}
