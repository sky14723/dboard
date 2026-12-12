using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace DBoard;

/// <summary>
/// Whiteboard-style board controls: undo / redo, the move-board tool, zoom, background pattern,
/// straightening drawn shapes and the stroke eraser.
/// </summary>
public sealed partial class MainWindow
{
    private readonly List<Button> undoButtons = [];
    private readonly List<Button> redoButtons = [];
    private bool eraseWholeStrokes;
    private bool shapeRecognition;

    private Button CreatePanButton()
    {
        var button = PaletteButton(Texts.Get("PanBoard"));
        button.Content = new FontIcon { Glyph = "", FontSize = 22 };
        AutomationProperties.SetAutomationId(button, "PanTool");
        paletteButtons.Add((button, BoardInk.PanTool, 0));
        button.Click += (_, _) =>
        {
            selectedInkTool = BoardInk.PanTool;
            if (overlay?.PassThrough == true) TogglePointer();
            ChangeInkTool();
        };
        return button;
    }

    private (Button Undo, Button Redo) CreateHistoryButtons()
    {
        var undo = PaletteButton(Texts.Get("Undo") + " (Ctrl+Z)");
        undo.Content = new FontIcon { Glyph = "", FontSize = 22 };
        AutomationProperties.SetAutomationId(undo, "UndoTool");
        undo.Click += (_, _) => ink?.Undo();
        var redo = PaletteButton(Texts.Get("Redo") + " (Ctrl+Y)");
        redo.Content = new FontIcon { Glyph = "", FontSize = 22 };
        AutomationProperties.SetAutomationId(redo, "RedoTool");
        redo.Click += (_, _) => ink?.Redo();
        undoButtons.Add(undo);
        redoButtons.Add(redo);
        RefreshHistoryButtons();
        return (undo, redo);
    }

    private void RefreshHistoryButtons()
    {
        foreach (var button in undoButtons) button.IsEnabled = ink?.CanUndo == true;
        foreach (var button in redoButtons) button.IsEnabled = ink?.CanRedo == true;
    }

    /// <summary>Adds the board view items at the end of the board options ("…") menu.</summary>
    private void AddBoardViewMenuItems(MenuFlyout menu)
    {
        menu.Items.Add(new MenuFlyoutSeparator());
        var undo = new MenuFlyoutItem { Text = Texts.Get("Undo"), Icon = new FontIcon { Glyph = "" } };
        undo.Click += (_, _) => ink?.Undo();
        menu.Items.Add(undo);
        var redo = new MenuFlyoutItem { Text = Texts.Get("Redo"), Icon = new FontIcon { Glyph = "" } };
        redo.Click += (_, _) => ink?.Redo();
        menu.Items.Add(redo);
        var straighten = new ToggleMenuFlyoutItem { Text = Texts.Get("StraightenShapes") };
        straighten.Click += (_, _) =>
        {
            shapeRecognition = straighten.IsChecked;
            ChangeInkTool();
            SaveInkPreferences();
        };
        menu.Items.Add(straighten);

        // Ink tuning for touch boards: draw at once on touch, palm erase, steadier lines, and Windows' own touch calibration.
        var tuning = new MenuFlyoutSubItem { Text = Texts.Get("InkTuning"), Icon = new FontIcon { Glyph = "\uE70F" } };
        AutomationProperties.SetAutomationId(tuning, "InkTuningMenu");
        var drawAtOnce = new ToggleMenuFlyoutItem { Text = Texts.Get("TouchDrawsAtOnce") };
        AutomationProperties.SetAutomationId(drawAtOnce, "TouchDrawsAtOnce");
        drawAtOnce.Click += (_, _) => { touchHold = !drawAtOnce.IsChecked; ChangeInkTool(); SaveInkPreferences(); };
        var palm = new ToggleMenuFlyoutItem { Text = Texts.Get("PalmEraseOption") };
        AutomationProperties.SetAutomationId(palm, "PalmEraseOption");
        palm.Click += (_, _) => { palmErase = palm.IsChecked; ChangeInkTool(); SaveInkPreferences(); };
        var cluster = new ToggleMenuFlyoutItem { Text = Texts.Get("PalmClusterOption") };
        AutomationProperties.SetAutomationId(cluster, "PalmClusterOption");
        cluster.Click += (_, _) => { palmCluster = cluster.IsChecked; ChangeInkTool(); SaveInkPreferences(); };
        tuning.Items.Add(drawAtOnce);
        tuning.Items.Add(palm);
        tuning.Items.Add(cluster);
        tuning.Items.Add(new MenuFlyoutSeparator());
        var smoothingItems = new List<RadioMenuFlyoutItem>();
        foreach (var (key, value) in new[] { ("SmoothingOff", 0), ("SmoothingLow", 1), ("SmoothingHigh", 2) })
        {
            var item = new RadioMenuFlyoutItem { Text = Texts.Get(key), GroupName = "InkSmoothing" };
            AutomationProperties.SetAutomationId(item, "InkSmoothing" + value);
            item.Click += (_, _) => { inkSmoothing = value; ChangeInkTool(); SaveInkPreferences(); };
            tuning.Items.Add(item);
            smoothingItems.Add(item);
        }
        tuning.Items.Add(new MenuFlyoutSeparator());
        var calibrate = new MenuFlyoutItem { Text = Texts.Get("WindowsTouchCalibration") };
        calibrate.Click += async (_, _) =>
        {
            palettePopup?.Hide();
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("tabcal.exe") { UseShellExecute = true }); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                await ShowErrorAsync(Texts.Get("TouchCalibrationMissing"));
            }
        };
        tuning.Items.Add(calibrate);
        menu.Items.Add(tuning);

        var pattern = new MenuFlyoutSubItem { Text = Texts.Get("BackgroundPattern") };
        var patternItems = new List<RadioMenuFlyoutItem>();
        foreach (var (key, value) in new[] { ("PatternNone", BoardInk.PatternNone), ("PatternGrid", BoardInk.PatternGrid), ("PatternLines", BoardInk.PatternLines), ("PatternDots", BoardInk.PatternDots) })
        {
            var item = new RadioMenuFlyoutItem { Text = Texts.Get(key), GroupName = "BoardPattern" };
            item.Click += (_, _) =>
            {
                palettePopup?.Hide();
                if (ink is null || ink.Pattern == value) return;
                ink.Pattern = value;
                ink.Dirty = true;
                ink.Invalidate();
            };
            pattern.Items.Add(item);
            patternItems.Add(item);
        }

        menu.Items.Add(pattern);

        var view = new MenuFlyoutSubItem { Text = Texts.Get("BoardView"), Icon = new FontIcon { Glyph = "" } };
        var move = new MenuFlyoutItem { Text = Texts.Get("PanBoard"), Icon = new FontIcon { Glyph = "" } };
        move.Click += (_, _) => { palettePopup?.Hide(); selectedInkTool = BoardInk.PanTool; ChangeInkTool(); };
        var zoomIn = new MenuFlyoutItem { Text = Texts.Get("BoardZoomIn") + " (Ctrl++)" };
        zoomIn.Click += (_, _) => ink?.ZoomBy(1.25f);
        var zoomOut = new MenuFlyoutItem { Text = Texts.Get("BoardZoomOut") + " (Ctrl+-)" };
        zoomOut.Click += (_, _) => ink?.ZoomBy(1 / 1.25f);
        var fit = new MenuFlyoutItem { Text = Texts.Get("FitBoard") };
        fit.Click += (_, _) => { palettePopup?.Hide(); ink?.FitContent(); };
        var actual = new MenuFlyoutItem { Text = Texts.Get("ActualSize") + " (Ctrl+0)" };
        actual.Click += (_, _) => { palettePopup?.Hide(); ink?.ResetView(); };
        foreach (var item in new[] { move, zoomIn, zoomOut, fit, actual }) view.Items.Add(item);
        menu.Items.Add(view);

        menu.Opening += (_, _) =>
        {
            undo.IsEnabled = ink?.CanUndo == true;
            redo.IsEnabled = ink?.CanRedo == true;
            straighten.IsChecked = shapeRecognition;
            drawAtOnce.IsChecked = !touchHold;
            palm.IsChecked = palmErase;
            cluster.IsChecked = palmCluster;
            for (int i = 0; i < smoothingItems.Count; i++) smoothingItems[i].IsChecked = inkSmoothing == i;
            for (int i = 0; i < patternItems.Count; i++) patternItems[i].IsChecked = ink?.Pattern == i;
            // The transparent board sits on the desktop: no pattern, no moving or zooming.
            pattern.IsEnabled = view.IsEnabled = overlay is null;
            view.Text = Texts.Get("BoardView") + $" · {Math.Round((ink?.Zoom ?? 1) * 100)}%";
        };
    }

    /// <summary>Eraser settings: erase whole strokes, or only the part under the eraser.</summary>
    private UIElement CreateEraserModeSetting()
    {
        var toggle = new ToggleSwitch
        {
            Header = Texts.Get("EraseWholeStrokes"),
            IsOn = eraseWholeStrokes,
            OnContent = Texts.Get("EraseStrokes"),
            OffContent = Texts.Get("ErasePartial"),
        };
        AutomationProperties.SetAutomationId(toggle, "EraseWholeStrokes");
        toggle.Toggled += (_, _) =>
        {
            eraseWholeStrokes = toggle.IsOn;
            selectedInkTool = BoardInk.EraserTool;
            ChangeInkTool();
            SaveInkPreferences();
        };
        return toggle;
    }

    private void AddBoardViewAccelerators()
    {
        void Add(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            accelerator.Invoked += (_, e) =>
            {
                // Text boxes (notes, text, number fields) keep their own Ctrl+Z and Delete.
                if (FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox or RichEditBox or NumberBox) return;
                e.Handled = true;
                action();
            };
            Root.KeyboardAccelerators.Add(accelerator);
        }

        Add(VirtualKey.Z, VirtualKeyModifiers.Control, () => ink?.Undo());
        Add(VirtualKey.Y, VirtualKeyModifiers.Control, () => ink?.Redo());
        Add(VirtualKey.Z, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => ink?.Redo());
        Add(VirtualKey.Delete, VirtualKeyModifiers.None, () => ink?.DeleteSelectedPicture());
        Add(VirtualKey.Number0, VirtualKeyModifiers.Control, () => { if (overlay is null) ink?.ResetView(); });
        Add(VirtualKey.NumberPad0, VirtualKeyModifiers.Control, () => { if (overlay is null) ink?.ResetView(); });
        foreach (var key in new[] { VirtualKey.Add, (VirtualKey)187 }) // numpad +, the =/+ key
            Add(key, VirtualKeyModifiers.Control, () => { if (overlay is null) ink?.ZoomBy(1.25f); });
        foreach (var key in new[] { VirtualKey.Subtract, (VirtualKey)189 }) // numpad -, the -/_ key
            Add(key, VirtualKeyModifiers.Control, () => { if (overlay is null) ink?.ZoomBy(1 / 1.25f); });
    }
}
