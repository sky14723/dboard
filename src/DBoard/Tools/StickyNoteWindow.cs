using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.UI;

namespace DBoard;

internal sealed class StickyNote
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Text { get; set; } = "";
    /// <summary>The note with its formatting (bold, colors, lists, pictures) as RTF; empty for plain notes.</summary>
    public string Rtf { get; set; } = "";
    public DateTime Changed { get; set; } = DateTime.Now;
    public int Color { get; set; }
    public bool Open { get; set; } = true;
    /// <summary>Where the note was, in screen pixels (0 size: not placed yet).</summary>
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}

[JsonSerializable(typeof(List<StickyNote>))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal partial class StickyNoteJsonContext : JsonSerializerContext { }

/// <summary>
/// A sticky note like Windows' own: a small colored window of its own, moved anywhere by its top strip,
/// remembered with its text, color, place and size. "+" makes another note; "⋯" changes the color or deletes it.
/// </summary>
public sealed partial class StickyNoteWindow : Window
{
    /// <summary>Note colors as Windows Sticky Notes has them: body, top strip.</summary>
    private static readonly (Color Body, Color Strip, string Key)[] Colors =
    [
        (Color.FromArgb(255, 255, 247, 209), Color.FromArgb(255, 255, 235, 129), "NoteYellow"),
        (Color.FromArgb(255, 228, 249, 224), Color.FromArgb(255, 196, 238, 186), "NoteGreen"),
        (Color.FromArgb(255, 255, 228, 241), Color.FromArgb(255, 255, 199, 226), "NotePink"),
        (Color.FromArgb(255, 242, 230, 255), Color.FromArgb(255, 222, 200, 250), "NotePurple"),
        (Color.FromArgb(255, 226, 241, 255), Color.FromArgb(255, 196, 225, 252), "NoteBlue"),
        (Color.FromArgb(255, 243, 242, 241), Color.FromArgb(255, 224, 222, 220), "NoteGray"),
        (Color.FromArgb(255, 105, 105, 105), Color.FromArgb(255, 80, 80, 80), "NoteCharcoal"),
        // Added later: kept after the first seven, so saved notes keep their color.
        (Color.FromArgb(255, 255, 234, 214), Color.FromArgb(255, 255, 200, 150), "NoteOrange"),
        (Color.FromArgb(255, 255, 226, 220), Color.FromArgb(255, 255, 180, 165), "NoteCoral"),
        (Color.FromArgb(255, 241, 250, 208), Color.FromArgb(255, 214, 236, 140), "NoteLime"),
        (Color.FromArgb(255, 218, 246, 238), Color.FromArgb(255, 160, 228, 208), "NoteMint"),
        (Color.FromArgb(255, 235, 228, 216), Color.FromArgb(255, 212, 196, 170), "NoteBeige"),
        (Color.FromArgb(255, 52, 66, 96), Color.FromArgb(255, 36, 46, 70), "NoteNavy"),
    ];

    /// <summary>The colors in the menu's order: light ones by hue, then the dark ones.</summary>
    private static readonly int[] ColorOrder = [0, 7, 8, 2, 9, 1, 10, 4, 3, 11, 5, 6, 12];

    private static bool IsDark(int color) => Colors[Math.Clamp(color, 0, Colors.Length - 1)].Key is "NoteCharcoal" or "NoteNavy";

    private static string DataFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DBoard", "notes.json");
    private static readonly Dictionary<string, StickyNoteWindow> openNotes = [];

    private readonly StickyNote note;
    private readonly Grid root;
    private readonly Grid strip;
    private readonly RichEditBox text;
    private readonly DispatcherQueueTimer saveTimer;
    private bool dragging, deleted;
    private Windows.Graphics.PointInt32 dragCursor, dragWindow;

    /// <summary>The "sticky notes" tool: shows every note left open (or a new one when there is none).</summary>
    internal static void OpenAll(bool onTop)
    {
        var notes = Load();
        var shown = notes.Where(n => n.Open).ToList();
        if (shown.Count == 0)
        {
            // Nothing open: the last closed note comes back, or a new one.
            if (notes.LastOrDefault() is { } last) { last.Open = true; shown.Add(last); Save(notes); }
            else { var fresh = new StickyNote(); notes.Add(fresh); Save(notes); shown.Add(fresh); }
        }
        foreach (var n in shown) Show(n, onTop);
    }

    /// <summary>Started with Windows: the notes left open come back (none open: the last one); no new empty note.</summary>
    internal static void OpenSaved()
    {
        var notes = Load();
        var shown = notes.Where(n => n.Open).ToList();
        if (shown.Count == 0 && notes.LastOrDefault() is { } last) { last.Open = true; shown.Add(last); Save(notes); }
        foreach (var n in shown) Show(n, false);
    }

    private static void Show(StickyNote n, bool onTop)
    {
        if (!openNotes.TryGetValue(n.Id, out var window))
        {
            window = new StickyNoteWindow(n);
            openNotes[n.Id] = window;
            App.Track(window);
        }
        if (window.AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = onTop;
        window.AppWindow.Show();
        window.Activate();
    }

    private static List<StickyNote> Load()
    {
        try
        {
            if (File.Exists(DataFile) && new FileInfo(DataFile).Length < 4 * 1024 * 1024
                && JsonSerializer.Deserialize(File.ReadAllText(DataFile), StickyNoteJsonContext.Default.ListStickyNote) is { } notes)
                return notes.Where(n => n is not null && !string.IsNullOrEmpty(n.Id)).Take(100).ToList();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            CrashLog.Append(Guid.Empty, "Sticky notes", error.ToString());
        }
        return [];
    }

    private static void Save(List<StickyNote> notes)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DataFile)!);
            string temp = DataFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(notes, StickyNoteJsonContext.Default.ListStickyNote));
            File.Move(temp, DataFile, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            CrashLog.Append(Guid.Empty, "Sticky notes", error.ToString());
        }
    }

    /// <summary>Writes this note into the file, keeping the other notes as they are there.</summary>
    private void Store()
    {
        var notes = Load();
        int at = notes.FindIndex(n => n.Id == note.Id);
        if (deleted) { if (at >= 0) notes.RemoveAt(at); }
        else if (at >= 0) notes[at] = note;
        else notes.Add(note);
        Save(notes);
    }

    private StickyNoteWindow(StickyNote note)
    {
        this.note = note;
        Title = $"DBoard · {Texts.Get("StickyNotes")}";
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        if (AppWindow.Presenter is OverlappedPresenter overlapped)
        {
            overlapped.SetBorderAndTitleBar(true, false);
            overlapped.IsMaximizable = false;
            overlapped.IsMinimizable = false;
        }
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DBoard.ico"));

        root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        strip = new Grid { Height = 40, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        var add = StripButton("", "NoteNew", "StickyNoteNew");
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Click += (_, _) => NewNote();
        strip.Children.Add(add);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var list = StripButton("\uE8FD", "NoteList", "StickyNoteList");
        list.Flyout = NotesList();
        right.Children.Add(list);
        var more = StripButton("", "NoteMenu", "StickyNoteMenu");
        more.Flyout = Menu();
        right.Children.Add(more);
        var close = StripButton("", "CloseTool", "StickyNoteClose");
        close.Click += (_, _) => { note.Open = false; Store(); Close(); };
        right.Children.Add(close);
        strip.Children.Add(right);
        HookDrag(strip);
        root.Children.Add(strip);

        text = CreateEditor();
        Grid.SetRow(text, 1);
        root.Children.Add(text);
        var tools = CreateFormatBar();
        Grid.SetRow(tools, 2);
        root.Children.Add(tools);
        Content = root;
        TouchKeyboard.Attach(root, () => WinRT.Interop.WindowNative.GetWindowHandle(this));

        saveTimer = DispatcherQueue.CreateTimer();
        saveTimer.Interval = TimeSpan.FromMilliseconds(600);
        saveTimer.IsRepeating = false;
        saveTimer.Tick += (_, _) => Store();
        text.TextChanged += (_, _) => OnEditorChanged();
        ApplyColor();

        double scale = Native.GetDpiForWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id)) / 96.0;
        if (scale <= 0) scale = 1;
        if (note.Width > 100 && note.Height > 80 && OnSomeScreen(note))
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(note.X, note.Y, note.Width, note.Height));
        else
        {
            AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(340 * scale), (int)(340 * scale)));
            DisplayPlacement.CenterOnTarget(AppWindow);
            // New notes a little apart from each other, like a stack of paper.
            var at = AppWindow.Position;
            int step = (int)(28 * scale) * (openNotes.Count % 8);
            AppWindow.Move(new Windows.Graphics.PointInt32(at.X + step, at.Y + step));
        }
        AppWindow.Changed += (_, change) =>
        {
            if (!change.DidPositionChange && !change.DidSizeChange) return;
            note.X = AppWindow.Position.X;
            note.Y = AppWindow.Position.Y;
            note.Width = AppWindow.Size.Width;
            note.Height = AppWindow.Size.Height;
            saveTimer.Stop();
            saveTimer.Start();
        };
        Closed += (_, _) =>
        {
            saveTimer.Stop();
            if (!deleted) Store();
            openNotes.Remove(note.Id);
        };
    }

    private static bool OnSomeScreen(StickyNote n)
    {
        try
        {
            var area = DisplayArea.GetFromRect(new Windows.Graphics.RectInt32(n.X, n.Y, n.Width, n.Height), DisplayAreaFallback.None);
            return area is not null;
        }
        catch (ArgumentException) { return false; }
    }

    private void ApplyColor()
    {
        var (body, stripColor, _) = Colors[Math.Clamp(note.Color, 0, Colors.Length - 1)];
        bool dark = IsDark(note.Color);
        root.Background = new SolidColorBrush(body);
        root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        strip.Background = new SolidColorBrush(stripColor);
        text.Foreground = new SolidColorBrush(dark ? Microsoft.UI.Colors.White : Color.FromArgb(255, 30, 30, 30));
    }

    private static Button StripButton(string glyph, string key, string id)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 14 },
            Width = 44,
            Height = 40,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        AutomationProperties.SetName(button, Texts.Get(key));
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, Texts.Get(key));
        return button;
    }

    private Flyout Menu()
    {
        var flyout = new Flyout();
        // Small swatches, seven to a row.
        var colors = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (int c = 0; c < 7; c++) colors.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int r = 0; r < (Colors.Length + 6) / 7; r++) colors.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int place = 0; place < ColorOrder.Length; place++)
        {
            int i = ColorOrder[place], index = i;
            var swatch = new Button
            {
                Width = 24, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(Colors[i].Strip), BorderBrush = new SolidColorBrush(Color.FromArgb(80, 0, 0, 0)), BorderThickness = new Thickness(1),
            };
            AutomationProperties.SetName(swatch, Texts.Get(Colors[i].Key));
            AutomationProperties.SetAutomationId(swatch, "StickyNoteColor" + i);
            swatch.Click += (_, _) => { note.Color = index; ApplyColor(); Store(); flyout.Hide(); };
            ToolTipService.SetToolTip(swatch, Texts.Get(Colors[i].Key));
            Grid.SetColumn(swatch, place % 7);
            Grid.SetRow(swatch, place / 7);
            colors.Children.Add(swatch);
        }
        // Save this note as a text file, all the notes in one file (to keep or take to another computer), or bring them back.
        var saveText = new Button { Content = Texts.Get("NoteSaveText"), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(saveText, "StickyNoteSaveText");
        saveText.Click += async (_, _) => { flyout.Hide(); await SaveTextAsync(); };
        var export = new Button { Content = Texts.Get("NoteExport"), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(export, "StickyNoteExport");
        export.Click += async (_, _) => { flyout.Hide(); await ExportAsync(); };
        var import = new Button { Content = Texts.Get("NoteImport"), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(import, "StickyNoteImport");
        import.Click += async (_, _) => { flyout.Hide(); await ImportAsync(); };
        var delete = new Button { Content = Texts.Get("NoteDelete"), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(delete, "StickyNoteDelete");
        delete.Click += (_, _) =>
        {
            flyout.Hide();
            deleted = true;
            Store();
            Close();
        };
        flyout.Content = new StackPanel { Spacing = 8, Children = { colors, saveText, export, import, delete } };
        return flyout;
    }

    private const string NotesExtension = ".dboardnotes";

    private async Task SaveTextAsync()
    {
        try
        {
            string first = note.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
            string name = string.Concat(first.Take(30).Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
            var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = name.Length > 0 ? name : Texts.Get("StickyNotes") };
            picker.FileTypeChoices.Add(Texts.Get("NoteTextFile"), new List<string> { ".txt" });
            var file = await picker.PickSaveFileAsync();
            if (file is null) return;
            await File.WriteAllTextAsync(file.Path, note.Text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n"), new System.Text.UTF8Encoding(true));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Notify(error.Message);
        }
    }

    private async Task ExportAsync()
    {
        try
        {
            saveTimer.Stop();
            Store();
            var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = Texts.Get("StickyNotes") + " " + DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) };
            picker.FileTypeChoices.Add(Texts.Get("NoteNotesFile"), new List<string> { NotesExtension });
            var file = await picker.PickSaveFileAsync();
            if (file is null) return;
            await File.WriteAllTextAsync(file.Path, JsonSerializer.Serialize(Load(), StickyNoteJsonContext.Default.ListStickyNote));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Notify(error.Message);
        }
    }

    /// <summary>A text file becomes a new note; a notes file brings back every note in it (ones already here are left as they are).</summary>
    private async Task ImportAsync()
    {
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add(NotesExtension);
            picker.FileTypeFilter.Add(".txt");
            var file = await picker.PickSingleFileAsync();
            if (file is null || new FileInfo(file.Path).Length > 4 * 1024 * 1024) return;
            string content = await File.ReadAllTextAsync(file.Path);
            bool onTop = AppWindow.Presenter is OverlappedPresenter { IsAlwaysOnTop: true };
            var notes = Load();
            var added = new List<StickyNote>();
            if (file.Path.EndsWith(NotesExtension, StringComparison.OrdinalIgnoreCase))
            {
                var imported = JsonSerializer.Deserialize(content, StickyNoteJsonContext.Default.ListStickyNote) ?? [];
                foreach (var n in imported.Where(n => n is not null && !string.IsNullOrEmpty(n.Id)).Take(100))
                {
                    if (notes.Any(old => old.Id == n.Id)) continue;
                    n.Open = true;
                    n.Text ??= "";
                    added.Add(n);
                }
            }
            else added.Add(new StickyNote { Text = content.Length > 20000 ? content[..20000] : content, Color = note.Color });
            if (added.Count == 0) return;
            notes.AddRange(added);
            Save(notes);
            foreach (var n in added) Show(n, onTop);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or System.Runtime.InteropServices.COMException)
        {
            Notify(error.Message);
        }
    }

    private void Notify(string message)
    {
        string title = Title;
        _ = Task.Run(() => Native.MessageBoxW(0, Texts.Format("BoardFileError", message), title, 0x30 | 0x10000));
    }

    private void NewNote()
    {
        var fresh = new StickyNote { Color = note.Color };
        var notes = Load();
        notes.Add(fresh);
        Save(notes);
        bool onTop = AppWindow.Presenter is OverlappedPresenter { IsAlwaysOnTop: true };
        Show(fresh, onTop);
        // Beside this one, not on top of it.
        if (openNotes.TryGetValue(fresh.Id, out var window))
            window.AppWindow.Move(new Windows.Graphics.PointInt32(AppWindow.Position.X + AppWindow.Size.Width / 3, AppWindow.Position.Y + AppWindow.Size.Height / 5));
    }

    private void HookDrag(FrameworkElement grip)
    {
        grip.PointerPressed += (_, e) =>
        {
            if (!Native.GetCursorPos(out var cursor)) return;
            dragging = grip.CapturePointer(e.Pointer);
            dragCursor = new Windows.Graphics.PointInt32(cursor.X, cursor.Y);
            dragWindow = AppWindow.Position;
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (!dragging || !Native.GetCursorPos(out var cursor)) return;
            AppWindow.Move(new Windows.Graphics.PointInt32(dragWindow.X + cursor.X - dragCursor.X, dragWindow.Y + cursor.Y - dragCursor.Y));
            e.Handled = true;
        };
        void End(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (!dragging) return;
            dragging = false;
            grip.ReleasePointerCapture(e.Pointer);
        }
        grip.PointerReleased += End;
        grip.PointerCanceled += End;
        grip.PointerCaptureLost += (_, _) => dragging = false;
    }
}
