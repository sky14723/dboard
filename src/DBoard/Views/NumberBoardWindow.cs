using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace DBoard;

internal sealed class NumberBoardData
{
    /// <summary>0 magnet, 1 color, 2 check mark.</summary>
    public int Look { get; set; }
    public bool SplitGender { get; set; }
    public int From { get; set; } = 1;
    public int To { get; set; } = 25;
    public int BoysFrom { get; set; } = 1;
    public int BoysTo { get; set; } = 13;
    public int GirlsFrom { get; set; } = 51;
    public int GirlsTo { get; set; } = 62;
    /// <summary>A picture inside every magnet (file name in the DBoard folder), or empty.</summary>
    public string MagnetPicture { get; set; } = "";
    /// <summary>A picture behind the whole board (file name in the DBoard folder), or empty.</summary>
    public string BoardPicture { get; set; } = "";
    /// <summary>The boards (tabs), each with its own magnets: homework, milk, notices…</summary>
    public List<NumberBoardTab> Boards { get; set; } = [];
    /// <summary>The board shown.</summary>
    public int Current { get; set; }
    /// <summary>Files from before tabs: the one board's magnets (moved into the first tab on loading).</summary>
    public List<int> On { get; set; } = [];
}

internal sealed class NumberBoardTab
{
    public string Name { get; set; } = "";
    /// <summary>The numbers whose magnet is on.</summary>
    public List<int> On { get; set; } = [];
}

[JsonSerializable(typeof(NumberBoardData))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal partial class NumberBoardJsonContext : JsonSerializerContext { }

/// <summary>
/// A magnet board of student numbers, in its own window from the start window or the tray.
/// Touch a number to put its magnet on (or take it off). The board is remembered for next time.
/// The settings choose the numbers, boys and girls apart (each with their own first number) and the look.
/// </summary>
public static class NumberBoardWindow
{
    public static void Open() => Open(false);

    /// <summary>On top: opened from a classroom screen or the board, which may be full screen or over everything.</summary>
    public static void Open(bool onTop) => ToolWindow.Open("NumberBoard", () => new NumberBoardTool(), onTop);
}

/// <summary>The number magnet board in a card window like the other class tools.</summary>
internal sealed class NumberBoardTool : ClassTool
{
    private const int MaxNumber = 999, MaxMagnets = 150;
    private static readonly Color Blue = Color.FromArgb(255, 47, 111, 219);
    private static readonly Color Pink = Color.FromArgb(255, 226, 82, 122);
    private static readonly Color Green = Color.FromArgb(255, 31, 150, 90);
    private static readonly Color OffFill = Color.FromArgb(60, 255, 255, 255);
    private static readonly Color OffStroke = Color.FromArgb(150, 255, 255, 255);
    private static string Folder => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DBoard");
    private static string DataFile => System.IO.Path.Combine(Folder, "numberboard.json");

    public override string TitleKey => "NumberBoard";
    public override Windows.Foundation.Size DesignSize => new(860, 560);
    public override bool Scaled => false;
    private ToolWindow? window;

    private sealed class Magnet
    {
        public required int Number;
        public required bool Girl;
        public required Button Button;
        public required Grid Face;
    }

    private NumberBoardData data = new();
    private Canvas board = null!;
    private Border frame = null!;
    private Microsoft.UI.Xaml.Media.Imaging.BitmapImage? magnetPicture;
    // One brush for every magnet, made once: a new brush per redraw made the pictures blink.
    private ImageBrush? magnetBrush;
    private TextBlock count = null!;
    private Button clear = null!;
    private StackPanel legend = null!;
    private readonly List<Magnet> magnets = [];
    private List<int>? undo;
    private StackPanel tabs = null!;

    private NumberBoardTab Tab => data.Boards[Math.Clamp(data.Current, 0, data.Boards.Count - 1)];
    private List<int> On => Tab.On;

    /// <summary>At least one board; a file from before tabs keeps its magnets in the first.</summary>
    private void EnsureBoards()
    {
        if (data.Boards.Count == 0) data.Boards.Add(new NumberBoardTab { Name = Texts.Format("NumberBoardTabName", 1), On = [.. data.On] });
        data.On = [];
        data.Current = Math.Clamp(data.Current, 0, data.Boards.Count - 1);
    }

    public override FrameworkElement Build(ToolWindow window)
    {
        this.window = window;
        data = Load();
        EnsureBoards();
        var root = new Grid { Padding = new Thickness(16, 4, 16, 16), RowSpacing = 10 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());

        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        count = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(count, "NumberBoardCount");
        top.Children.Add(count);
        legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        legend.Children.Add(LegendItem(Blue, Texts.Get("NumberBoardBoys")));
        legend.Children.Add(LegendItem(Pink, Texts.Get("NumberBoardGirls")));
        Grid.SetColumn(legend, 1);
        top.Children.Add(legend);

        clear = new Button { MinHeight = 40, Padding = new Thickness(16, 6, 16, 6) };
        AutomationProperties.SetAutomationId(clear, "NumberBoardClear");
        clear.Click += (_, _) => ClearOrUndo();
        Grid.SetColumn(clear, 2);
        top.Children.Add(clear);

        var settings = new Button
        {
            MinHeight = 40,
            Padding = new Thickness(12, 6, 12, 6),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new FontIcon { Glyph = "", FontSize = 16 }, new TextBlock { Text = Texts.Get("NumberBoardSettings") } },
            },
        };
        AutomationProperties.SetAutomationId(settings, "NumberBoardSettings");
        AutomationProperties.SetName(settings, Texts.Get("NumberBoardSettings"));
        settings.Flyout = SettingsFlyout();
        Grid.SetColumn(settings, 3);
        top.Children.Add(settings);
        root.Children.Add(top);

        board = new Canvas();
        frame = new Border
        {
            Child = board,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)),
            BorderThickness = new Thickness(1),
        };
        ToolTipService.SetToolTip(frame, Texts.Get("NumberBoardHelp"));
        board.SizeChanged += (_, _) => Arrange();
        Grid.SetRow(frame, 2);
        tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var tabScroller = new ScrollViewer { Content = tabs, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled };
        Grid.SetRow(tabScroller, 1);
        root.Children.Add(tabScroller);
        root.Children.Add(frame);

        ShowTabs();
        Rebuild();
        _ = LoadPicturesAsync();
        return root;
    }

    private static StackPanel LegendItem(Color color, string text) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 6,
        Children =
        {
            new Ellipse { Width = 14, Height = 14, Fill = new SolidColorBrush(color), VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center },
        },
    };

    // ---- Numbers ----

    private List<(int Number, bool Girl)> Numbers()
    {
        var list = new List<(int, bool)>();
        if (data.SplitGender)
        {
            for (int n = data.BoysFrom; n <= data.BoysTo && list.Count < MaxMagnets; n++) list.Add((n, false));
            for (int n = data.GirlsFrom; n <= data.GirlsTo && list.Count < MaxMagnets; n++)
                if (n < data.BoysFrom || n > data.BoysTo) list.Add((n, true));
        }
        else
            for (int n = data.From; n <= data.To && list.Count < MaxMagnets; n++) list.Add((n, false));
        return list;
    }

    /// <summary>Makes the magnets for the current numbers, keeping the ones that are on.</summary>
    private void Rebuild()
    {
        board.Children.Clear();
        magnets.Clear();
        foreach (var (number, girl) in Numbers())
        {
            var face = new Grid();
            var button = new Button
            {
                Content = face,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                UseSystemFocusVisuals = false,
            };
            // No grey hover or press box behind the round magnet.
            foreach (string key in new[] { "ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed" })
                button.Resources[key] = new SolidColorBrush(Colors.Transparent);
            AutomationProperties.SetAutomationId(button, $"NumberBoard{number}");
            var magnet = new Magnet { Number = number, Girl = girl, Button = button, Face = face };
            button.Click += (_, _) => Toggle(magnet);
            magnets.Add(magnet);
            board.Children.Add(button);
        }
        foreach (var board in data.Boards) board.On.RemoveAll(n => !magnets.Any(m => m.Number == n));
        legend.Visibility = data.SplitGender ? Visibility.Visible : Visibility.Collapsed;
        undo = null;
        Arrange();
        Refresh();
    }

    /// <summary>The biggest even grid that fits the board; girls start on a new row.</summary>
    private void Arrange()
    {
        double width = board.ActualWidth - 16, height = board.ActualHeight - 16;
        if (width <= 0 || height <= 0 || magnets.Count == 0) return;
        int boys = magnets.Count(m => !m.Girl), girls = magnets.Count - boys;
        int bestColumns = 1;
        double bestCell = 0;
        for (int columns = 1; columns <= magnets.Count; columns++)
        {
            int rows = (boys + columns - 1) / columns + (girls + columns - 1) / columns;
            double cell = Math.Min(width / columns, height / rows);
            if (cell > bestCell) { bestCell = cell; bestColumns = columns; }
        }
        double size = Math.Min(bestCell, 240), diameter = size * .84;
        int used = Math.Min(bestColumns, Math.Max(boys, girls));
        int totalRows = (boys + bestColumns - 1) / bestColumns + (girls + bestColumns - 1) / bestColumns;
        double left = 8 + (width - used * size) / 2, top = 8 + (height - totalRows * size) / 2;
        int index = 0, rowStart = 0;
        bool girlRows = false;
        foreach (var magnet in magnets)
        {
            if (magnet.Girl && !girlRows)
            {
                girlRows = true;
                rowStart = (boys + bestColumns - 1) / bestColumns;
                index = 0;
            }
            int row = rowStart + index / bestColumns, column = index % bestColumns;
            index++;
            magnet.Button.Width = magnet.Button.Height = diameter;
            Canvas.SetLeft(magnet.Button, left + column * size + (size - diameter) / 2);
            Canvas.SetTop(magnet.Button, top + row * size + (size - diameter) / 2);
        }
        Refresh();
    }

    // ---- Boards (tabs) ----

    /// <summary>One button per board (the shown one highlighted, with its count), then "+" to add one and "⋯" to rename or delete the shown one.</summary>
    private void ShowTabs()
    {
        tabs.Children.Clear();
        for (int i = 0; i < data.Boards.Count; i++)
        {
            int index = i;
            var board = data.Boards[i];
            var button = new Button
            {
                Content = $"{board.Name}  {board.On.Count}",
                MinHeight = 38,
                Padding = new Thickness(14, 4, 14, 4),
                CornerRadius = new CornerRadius(10),
            };
            if (i == data.Current) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            AutomationProperties.SetAutomationId(button, "NumberBoardTab" + i);
            AutomationProperties.SetName(button, board.Name);
            button.Click += (_, _) =>
            {
                if (data.Current == index) return;
                data.Current = index;
                undo = null;
                Save();
                ShowTabs();
                Refresh();
            };
            tabs.Children.Add(button);
        }
        var add = new Button { Content = new FontIcon { Glyph = "\uE710", FontSize = 14 }, MinHeight = 38, MinWidth = 40, CornerRadius = new CornerRadius(10) };
        AutomationProperties.SetAutomationId(add, "NumberBoardAddTab");
        AutomationProperties.SetName(add, Texts.Get("NumberBoardAddTab"));
        ToolTipService.SetToolTip(add, Texts.Get("NumberBoardAddTab"));
        add.Click += (_, _) =>
        {
            if (data.Boards.Count >= 12) return;
            data.Boards.Add(new NumberBoardTab { Name = Texts.Format("NumberBoardTabName", data.Boards.Count + 1) });
            data.Current = data.Boards.Count - 1;
            undo = null;
            Save();
            ShowTabs();
            Refresh();
        };
        tabs.Children.Add(add);
        var more = new Button { Content = new FontIcon { Glyph = "\uE712", FontSize = 14 }, MinHeight = 38, MinWidth = 40, CornerRadius = new CornerRadius(10), Flyout = TabFlyout() };
        AutomationProperties.SetAutomationId(more, "NumberBoardTabMenu");
        AutomationProperties.SetName(more, Texts.Get("NumberBoardTabMenu"));
        ToolTipService.SetToolTip(more, Texts.Get("NumberBoardTabMenu"));
        tabs.Children.Add(more);
    }

    /// <summary>Rename the shown board, or delete it (the last one is only emptied).</summary>
    private Flyout TabFlyout()
    {
        var name = new TextBox { Header = Texts.Get("NumberBoardTabRename"), Width = 220, MaxLength = 20 };
        AutomationProperties.SetAutomationId(name, "NumberBoardTabNameBox");
        var flyout = new Flyout();
        var save = new Button { Content = Texts.Get("ToolApply"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        AutomationProperties.SetAutomationId(save, "NumberBoardTabRenameApply");
        save.Click += (_, _) =>
        {
            string text = name.Text.Trim();
            if (text.Length > 0) Tab.Name = text;
            Save();
            flyout.Hide();
            ShowTabs();
        };
        var delete = new Button { Content = Texts.Get("NumberBoardTabDelete") };
        AutomationProperties.SetAutomationId(delete, "NumberBoardTabDelete");
        delete.Click += (_, _) =>
        {
            if (data.Boards.Count > 1)
            {
                data.Boards.RemoveAt(data.Current);
                data.Current = Math.Max(0, data.Current - 1);
            }
            else On.Clear();
            undo = null;
            Save();
            flyout.Hide();
            ShowTabs();
            Refresh();
        };
        flyout.Opening += (_, _) => name.Text = Tab.Name;
        flyout.Content = new StackPanel
        {
            Spacing = 10,
            Children = { name, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { save, delete } } },
        };
        return flyout;
    }

    private void Toggle(Magnet magnet)
    {
        if (!On.Remove(magnet.Number)) On.Add(magnet.Number);
        undo = null;
        Save();
        Refresh();
        ShowTabs();
    }

    private void ClearOrUndo()
    {
        if (undo is { } previous)
        {
            Tab.On = previous;
            undo = null;
        }
        else
        {
            if (On.Count == 0) return;
            undo = [.. On];
            On.Clear();
        }
        Save();
        Refresh();
        ShowTabs();
    }

    private void Refresh()
    {
        int on = 0;
        foreach (var magnet in magnets)
        {
            bool isOn = On.Contains(magnet.Number);
            if (isOn) on++;
            Draw(magnet, isOn);
        }
        count.Text = Texts.Format("NumberBoardCount", on, magnets.Count);
        clear.Content = Texts.Get(undo is null ? "NumberBoardClear" : "NumberBoardUndo");
        clear.IsEnabled = undo is not null || on > 0;
    }

    /// <summary>Off: a flat outlined circle. On: a shiny magnet, a colored circle, or a circle with a check mark.</summary>
    private void Draw(Magnet magnet, bool on)
    {
        double d = magnet.Button.Width;
        if (double.IsNaN(d) || d <= 0) d = 60;
        var face = magnet.Face;
        face.Children.Clear();
        Color color = magnet.Girl ? Pink : Blue;
        if (magnetPicture is not null)
        {
            DrawPicture(magnet, d, on, color);
            return;
        }
        bool filled = on && data.Look != 2;
        if (filled && data.Look == 0)
            face.Children.Add(new Ellipse
            {
                Fill = new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)),
                RenderTransform = new TranslateTransform { X = d * .03, Y = d * .06 },
            });
        Brush body;
        if (!filled) body = new SolidColorBrush(OffFill);
        else if (data.Look == 0)
        {
            var shine = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(.2, 0), EndPoint = new Windows.Foundation.Point(.8, 1) };
            shine.GradientStops.Add(new GradientStop { Color = Mix(color, Colors.White, .35), Offset = 0 });
            shine.GradientStops.Add(new GradientStop { Color = color, Offset = .55 });
            shine.GradientStops.Add(new GradientStop { Color = Mix(color, Colors.Black, .25), Offset = 1 });
            body = shine;
        }
        else body = new SolidColorBrush(color);
        face.Children.Add(new Ellipse
        {
            Fill = body,
            Stroke = filled ? new SolidColorBrush(Mix(color, Colors.Black, .2)) : new SolidColorBrush(OffStroke),
            StrokeThickness = Math.Max(2, d * .03),
        });
        if (filled && data.Look == 0)
            face.Children.Add(new Ellipse
            {
                Width = d * .34,
                Height = d * .2,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(d * .2, d * .12, 0, 0),
                Fill = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)),
            });
        var text = new TextBlock
        {
            Text = magnet.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            FontSize = Math.Max(12, d * (magnet.Number >= 100 ? .32 : .4)),
            FontWeight = filled ? FontWeights.Bold : FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = filled ? 1 : .85,
        };
        if (filled) text.Foreground = new SolidColorBrush(Colors.White);
        else if (data.SplitGender) text.Foreground = new SolidColorBrush(color);
        face.Children.Add(text);
        if (on && data.Look == 2)
        {
            double badge = d * .42;
            face.Children.Add(new Grid
            {
                Width = badge,
                Height = badge,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -d * .04, -d * .04, 0),
                Children =
                {
                    new Ellipse { Fill = new SolidColorBrush(Green), Stroke = new SolidColorBrush(Colors.White), StrokeThickness = Math.Max(2, d * .03) },
                    new FontIcon { Glyph = "", FontSize = badge * .55, Foreground = new SolidColorBrush(Colors.White) },
                },
            });
        }
        face.Opacity = 1;
        magnet.Button.RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
        magnet.Button.RenderTransform = new ScaleTransform { ScaleX = filled ? 1 : .94, ScaleY = filled ? 1 : .94 };
        AutomationProperties.SetName(magnet.Button, Texts.Format(on ? "NumberBoardItemOn" : "NumberBoardItem", magnet.Number));
    }

    /// <summary>The chosen picture fills the magnet: faint when off, bright with a colored ring when on.</summary>
    private void DrawPicture(Magnet magnet, double d, bool on, Color color)
    {
        var face = magnet.Face;
        if (on && data.Look == 0)
            face.Children.Add(new Ellipse
            {
                Fill = new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)),
                RenderTransform = new TranslateTransform { X = d * .03, Y = d * .06 },
            });
        face.Children.Add(new Ellipse
        {
            Fill = magnetBrush ??= new ImageBrush { ImageSource = magnetPicture, Stretch = Stretch.UniformToFill },
            Opacity = on ? 1 : .35,
        });
        face.Children.Add(new Ellipse
        {
            Stroke = new SolidColorBrush(on ? (data.Look == 2 ? Green : color) : OffStroke),
            StrokeThickness = on ? Math.Max(4, d * .07) : Math.Max(2, d * .03),
        });
        double tag = Math.Max(20, d * .34);
        face.Children.Add(new Border
        {
            MinWidth = tag,
            Height = tag,
            CornerRadius = new CornerRadius(tag / 2),
            Padding = new Thickness(tag * .2, 0, tag * .2, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = new SolidColorBrush(on ? color : Color.FromArgb(170, 60, 60, 60)),
            Child = new TextBlock
            {
                Text = magnet.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                FontSize = tag * .62,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        });
        if (on && data.Look == 2)
        {
            double badge = d * .38;
            face.Children.Add(new Grid
            {
                Width = badge,
                Height = badge,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Children =
                {
                    new Ellipse { Fill = new SolidColorBrush(Green), Stroke = new SolidColorBrush(Colors.White), StrokeThickness = Math.Max(2, d * .03) },
                    new FontIcon { Glyph = "\uE73E", FontSize = badge * .55, Foreground = new SolidColorBrush(Colors.White) },
                },
            });
        }
        magnet.Button.RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
        magnet.Button.RenderTransform = new ScaleTransform { ScaleX = on ? 1 : .94, ScaleY = on ? 1 : .94 };
        AutomationProperties.SetName(magnet.Button, Texts.Format(on ? "NumberBoardItemOn" : "NumberBoardItem", magnet.Number));
    }

    // ---- Pictures ----

    private static string? PicturePath(string name) =>
        string.IsNullOrEmpty(name) || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 ? null : System.IO.Path.Combine(Folder, name);

    /// <summary>Decodes the picture from its bytes (a file address does not always load in an app without a package).</summary>
    private static async Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> PictureAsync(string name, int decodeWidth)
    {
        if (PicturePath(name) is not { } path || !File.Exists(path)) return null;
        byte[] bytes = await File.ReadAllBytesAsync(path);
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = decodeWidth };
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }

    private int pictureLoads;

    private async Task LoadPicturesAsync()
    {
        int load = ++pictureLoads;
        Microsoft.UI.Xaml.Media.Imaging.BitmapImage? magnet = null, back = null;
        string status = "";
        try
        {
            magnet = await PictureAsync(data.MagnetPicture, 256);
            back = await PictureAsync(data.BoardPicture, 1600);
        }
        catch (Exception error)
        {
            CrashLog.Append(Guid.Empty, "Number board picture", error.ToString());
            status = Texts.Format("NumberBoardPictureError", error.Message);
        }
        if (load != pictureLoads) return;
        if (!ReferenceEquals(magnetPicture, magnet)) magnetBrush = null;
        magnetPicture = magnet;
        frame.Background = back is not null
            ? new ImageBrush { ImageSource = back, Stretch = Stretch.UniformToFill }
            : new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
        AutomationProperties.SetItemStatus(count, $"magnet={(magnet is not null ? 1 : 0)} board={(back is not null ? 1 : 0)}");
        ShowPictureStatus(status);
        Refresh();
    }

    private TextBlock? pictureStatus;

    private void ShowPictureStatus(string text)
    {
        if (pictureStatus is null) return;
        pictureStatus.Text = text;
        pictureStatus.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Copies the chosen picture into the DBoard folder (a new name each time, so it shows at once) and forgets the old one.</summary>
    private async Task ChoosePictureAsync(bool forMagnet)
    {
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(window!.AppWindow.Id);
            foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif" }) picker.FileTypeFilter.Add(extension);
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            if (new FileInfo(file.Path).Length > 20 * 1024 * 1024)
            {
                ShowPictureStatus(Texts.Get("NumberBoardPictureTooBig"));
                return;
            }
            Directory.CreateDirectory(Folder);
            string name = $"numberboard-{(forMagnet ? "magnet" : "board")}-{DateTime.Now:yyyyMMddHHmmss}{System.IO.Path.GetExtension(file.Path).ToLowerInvariant()}";
            File.Copy(file.Path, System.IO.Path.Combine(Folder, name), true);
            SetPicture(forMagnet, name);
        }
        catch (Exception error)
        {
            CrashLog.Append(Guid.Empty, "Number board picture", error.ToString());
            ShowPictureStatus(Texts.Format("NumberBoardPictureError", error.Message));
        }
    }

    private void SetPicture(bool forMagnet, string name)
    {
        string old = forMagnet ? data.MagnetPicture : data.BoardPicture;
        if (forMagnet) data.MagnetPicture = name; else data.BoardPicture = name;
        if (old != name && PicturePath(old) is { } oldPath)
            try { File.Delete(oldPath); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        Save();
        _ = LoadPicturesAsync();
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromArgb(255,
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    // ---- Settings ----

    private Flyout SettingsFlyout()
    {
        var panel = new StackPanel { Spacing = 12, MinWidth = 300 };
        var look = new ComboBox
        {
            Header = Texts.Get("NumberBoardLook"),
            ItemsSource = new[] { Texts.Get("NumberBoardLookMagnet"), Texts.Get("NumberBoardLookColor"), Texts.Get("NumberBoardLookCheck") },
            SelectedIndex = Math.Clamp(data.Look, 0, 2),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(look, "NumberBoardLook");
        look.SelectionChanged += (_, _) =>
        {
            if (look.SelectedIndex < 0) return;
            data.Look = look.SelectedIndex;
            Save();
            Refresh();
        };
        panel.Children.Add(look);

        var split = new ToggleSwitch { Header = Texts.Get("NumberBoardSplit"), IsOn = data.SplitGender };
        AutomationProperties.SetAutomationId(split, "NumberBoardSplit");
        panel.Children.Add(split);

        var together = Pair(Texts.Get("NumberBoardAll"), "NumberBoardFrom", () => data.From, v => data.From = v, "NumberBoardTo", () => data.To, v => data.To = v);
        var boys = Pair(Texts.Get("NumberBoardBoys"), "NumberBoardBoysFrom", () => data.BoysFrom, v => data.BoysFrom = v, "NumberBoardBoysTo", () => data.BoysTo, v => data.BoysTo = v);
        var girls = Pair(Texts.Get("NumberBoardGirls"), "NumberBoardGirlsFrom", () => data.GirlsFrom, v => data.GirlsFrom = v, "NumberBoardGirlsTo", () => data.GirlsTo, v => data.GirlsTo = v);
        panel.Children.Add(together);
        panel.Children.Add(boys);
        panel.Children.Add(girls);
        void ShowRanges()
        {
            together.Visibility = data.SplitGender ? Visibility.Collapsed : Visibility.Visible;
            boys.Visibility = girls.Visibility = data.SplitGender ? Visibility.Visible : Visibility.Collapsed;
        }
        split.Toggled += (_, _) =>
        {
            data.SplitGender = split.IsOn;
            ShowRanges();
            Save();
            Rebuild();
        };
        ShowRanges();
        panel.Children.Add(PictureRow(Texts.Get("NumberBoardMagnetPicture"), "NumberBoardMagnetPicture", true));
        panel.Children.Add(PictureRow(Texts.Get("NumberBoardBoardPicture"), "NumberBoardBoardPicture", false));
        pictureStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 300, Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 150, 140)), Visibility = Visibility.Collapsed };
        panel.Children.Add(pictureStatus);
        panel.Children.Add(new TextBlock { Text = Texts.Get("NumberBoardHelp"), TextWrapping = TextWrapping.Wrap, Opacity = .7, MaxWidth = 300 });
        return new Flyout { Content = panel, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
    }

    private StackPanel PictureRow(string title, string id, bool forMagnet)
    {
        var choose = new Button { Content = Texts.Get("NumberBoardChoosePicture") };
        AutomationProperties.SetAutomationId(choose, id);
        choose.Click += async (_, _) => await ChoosePictureAsync(forMagnet);
        var remove = new Button { Content = Texts.Get("NumberBoardRemovePicture") };
        AutomationProperties.SetAutomationId(remove, id + "Remove");
        remove.Click += (_, _) => SetPicture(forMagnet, "");
        return new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = title, FontWeight = FontWeights.SemiBold },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { choose, remove } },
            },
        };
    }

    /// <summary>"Boys: from [1] to [13]" — the last number never goes below the first.</summary>
    private StackPanel Pair(string title, string fromId, Func<int> getFrom, Action<int> setFrom, string toId, Func<int> getTo, Action<int> setTo)
    {
        NumberBox Box(string header, int value) => new()
        {
            Header = header,
            Minimum = 1,
            Maximum = MaxNumber,
            Value = value,
            SmallChange = 1,
            LargeChange = 10,
            Width = 140,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };
        var from = Box(Texts.Get("NumberBoardFrom"), getFrom());
        var to = Box(Texts.Get("NumberBoardTo"), getTo());
        AutomationProperties.SetAutomationId(from, fromId);
        AutomationProperties.SetAutomationId(to, toId);
        bool busy = false;
        void Changed(NumberBox box)
        {
            if (busy) return;
            busy = true;
            try
            {
                int first = double.IsNaN(from.Value) ? getFrom() : (int)Math.Clamp(Math.Round(from.Value), 1, MaxNumber);
                int last = double.IsNaN(to.Value) ? getTo() : (int)Math.Clamp(Math.Round(to.Value), 1, MaxNumber);
                if (last < first)
                {
                    if (box == from) last = first;
                    else first = last;
                }
                if (last - first + 1 > MaxMagnets) last = first + MaxMagnets - 1;
                from.Value = first;
                to.Value = last;
                if (first == getFrom() && last == getTo()) return;
                setFrom(first);
                setTo(last);
                Save();
                Rebuild();
            }
            finally { busy = false; }
        }
        from.ValueChanged += (_, _) => Changed(from);
        to.ValueChanged += (_, _) => Changed(to);
        return new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = title, FontWeight = FontWeights.SemiBold },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { from, to } },
            },
        };
    }

    // ---- File ----

    private static NumberBoardData Load()
    {
        try
        {
            if (File.Exists(DataFile) && new FileInfo(DataFile).Length < 256 * 1024
                && JsonSerializer.Deserialize(File.ReadAllText(DataFile), NumberBoardJsonContext.Default.NumberBoardData) is { } loaded)
            {
                loaded.On ??= [];
                loaded.Boards ??= [];
                loaded.Boards.RemoveAll(b => b is null);
                foreach (var b in loaded.Boards) b.On ??= [];
                (loaded.From, loaded.To) = Fix(loaded.From, loaded.To);
                (loaded.BoysFrom, loaded.BoysTo) = Fix(loaded.BoysFrom, loaded.BoysTo);
                (loaded.GirlsFrom, loaded.GirlsTo) = Fix(loaded.GirlsFrom, loaded.GirlsTo);
                loaded.Look = Math.Clamp(loaded.Look, 0, 2);
                return loaded;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            CrashLog.Append(Guid.Empty, "Number board", error.ToString());
        }
        return new NumberBoardData();
    }

    private static (int From, int To) Fix(int from, int to)
    {
        from = Math.Clamp(from, 1, MaxNumber);
        return (from, Math.Clamp(to, from, Math.Min(MaxNumber, from + MaxMagnets - 1)));
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(DataFile)!);
            string temp = DataFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(data, NumberBoardJsonContext.Default.NumberBoardData));
            File.Move(temp, DataFile, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            CrashLog.Append(Guid.Empty, "Number board", error.ToString());
        }
    }
}
