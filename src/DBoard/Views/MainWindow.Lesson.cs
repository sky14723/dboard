using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Graphics.Canvas;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using Windows.Data.Pdf;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;

namespace DBoard;

internal sealed class LessonFileData
{
    public int Version { get; set; } = 1;
    public int Current { get; set; }
    public List<LessonSourceData> Sources { get; set; } = [];
    public List<LessonPageData> Pages { get; set; } = [];
}
internal sealed record LessonSourceData(string Entry, string Name, bool Pdf);
internal sealed record LessonPageData(int Source, int Number, double Width, double Height, string? Ink);

[JsonSerializable(typeof(LessonFileData))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal partial class LessonJsonContext : JsonSerializerContext { }

/// <summary>
/// Lesson viewer: PDFs and pictures shown page by page with the board's pens on top. Page thumbnails
/// on the left only choose the page; ink stays on the page and each page keeps its own ink.
/// A .dlesson file keeps the original files and the ink together.
/// </summary>
public sealed partial class MainWindow
{
    private const string LessonExtension = ".dlesson";
    private const int PageRenderWidth = 2200, ThumbnailWidth = 150;

    private sealed class LessonSource(string name, byte[] bytes, bool pdf)
    {
        public string Name { get; } = name;
        public byte[] Bytes { get; } = bytes;
        public bool Pdf { get; } = pdf;
        public InMemoryRandomAccessStream? Stream { get; set; }
        public PdfDocument? Document { get; set; }
    }

    private sealed class LessonPage(int source, int number, Size size)
    {
        public int Source { get; } = source;
        public int Number { get; } = number;
        public Size Size { get; } = size;
        public BoardInk.Snapshot? Ink { get; set; }
    }

    private readonly List<LessonSource> lessonSources = [];
    private readonly List<LessonPage> lessonPages = [];
    private readonly Dictionary<LessonPage, CanvasBitmap> pageImages = [];
    private int lessonIndex = -1;
    private int lessonGeneration;
    private ListView? lessonThumbs;
    private TextBlock? lessonPageLabel, lessonEmpty;
    private string? lessonPath;
    private bool selectingThumb;

    private void BuildLesson()
    {
        ink = new BoardInk();
        LoadInkPreferences();
        boardBackgroundMode = 1; // light: pens start dark
        ink.ToolsRequested += ShowInkPalette;
        HookShapeEvents();
        ink.HistoryChanged += RefreshHistoryButtons;
        Root.SizeChanged += (_, _) => UpdatePaletteLayout();
        ink.View.SizeChanged += (_, _) => { if (lessonIndex >= 0) ink.FitPage(); };

        AutomationProperties.SetAutomationId(AddButton("OpenLesson", "", () => _ = OpenLessonAsync()), "LessonOpen");
        Toolbar.PrimaryCommands.Add(new AppBarSeparator());
        AutomationProperties.SetAutomationId(AddButton("PreviousPage", "", () => GoToPage(lessonIndex - 1)), "LessonPrevious");
        lessonPageLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), MinWidth = 56, TextAlignment = TextAlignment.Center };
        AutomationProperties.SetAutomationId(lessonPageLabel, "LessonPage");
        Toolbar.PrimaryCommands.Add(Centered(lessonPageLabel));
        AutomationProperties.SetAutomationId(AddButton("NextPage", "", () => GoToPage(lessonIndex + 1)), "LessonNext");
        Toolbar.PrimaryCommands.Add(new AppBarSeparator());
        AddButton("BoardZoomIn", "", () => ink.ZoomBy(1.25f));
        AddButton("BoardZoomOut", "", () => ink.ZoomBy(1 / 1.25f));
        AutomationProperties.SetAutomationId(AddButton("FitPage", "", () => ink.FitPage()), "LessonFit");
        Toolbar.PrimaryCommands.Add(new AppBarSeparator());
        AddButton("SaveBoard", "", () => _ = SaveLessonAsync(false));
        AutomationProperties.SetAutomationId(AddButton("NumberBoard", "\uE8FD", () => _ = OpenNumberBoardAsync()), "LessonNumberBoard");
        AddButton("FullScreen", "", () => SetBoardFullScreen(!boardFullScreen));

        lessonThumbs = new ListView { Width = ThumbnailWidth + 40, SelectionMode = ListViewSelectionMode.Single, Padding = new Thickness(0, 8, 0, 8) };
        AutomationProperties.SetAutomationId(lessonThumbs, "LessonThumbnails");
        lessonThumbs.SelectionChanged += (_, _) => { if (!selectingThumb && lessonThumbs.SelectedIndex >= 0) GoToPage(lessonThumbs.SelectedIndex); };

        var stage = new Grid();
        stage.Children.Add(InkHost());
        lessonEmpty = new TextBlock { Text = Texts.Get("LessonEmpty"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Opacity = .7, FontSize = 18, TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false };
        stage.Children.Add(lessonEmpty);
        inkPaletteHost = CreateInkPalette();
        inkPaletteHost.HorizontalAlignment = HorizontalAlignment.Center;
        inkPaletteHost.VerticalAlignment = VerticalAlignment.Bottom;
        inkPaletteHost.Margin = new Thickness(8, 8, 8, 16);
        stage.Children.Add(inkPaletteHost);

        var layout = new Grid { ColumnSpacing = 8 };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.Children.Add(lessonThumbs);
        Grid.SetColumn(stage, 1);
        layout.Children.Add(stage);
        Body.Padding = new Thickness(0);
        Body.Children.Add(layout);
        Root.Loaded += (_, _) => AddLessonAccelerators();
        ShowLessonState();
        ChangeInkTool();
    }

    private void AddLessonAccelerators()
    {
        void Add(VirtualKey key, Action action)
        {
            var accelerator = new KeyboardAccelerator { Key = key };
            accelerator.Invoked += (_, e) =>
            {
                if (FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox or RichEditBox or NumberBox) return;
                e.Handled = true;
                action();
            };
            Root.KeyboardAccelerators.Add(accelerator);
        }
        Add(VirtualKey.PageDown, () => GoToPage(lessonIndex + 1));
        Add(VirtualKey.PageUp, () => GoToPage(lessonIndex - 1));
        Add(VirtualKey.Right, () => GoToPage(lessonIndex + 1));
        Add(VirtualKey.Left, () => GoToPage(lessonIndex - 1));
    }

    private void ShowLessonState()
    {
        lessonPageLabel!.Text = lessonPages.Count == 0 ? "– / –" : $"{lessonIndex + 1} / {lessonPages.Count}";
        AutomationProperties.SetName(lessonPageLabel, lessonPageLabel.Text);
        lessonEmpty!.Visibility = lessonPages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        inkPaletteHost!.Visibility = lessonPages.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void GoToPage(int index)
    {
        if (ink is null || index < 0 || index >= lessonPages.Count) return;
        if (lessonIndex >= 0 && lessonIndex < lessonPages.Count) lessonPages[lessonIndex].Ink = ink.Capture();
        lessonIndex = index;
        var page = lessonPages[index];
        pageImages.TryGetValue(page, out var image);
        ink.ShowPage(image, page.Size, page.Ink);
        selectingThumb = true;
        try { lessonThumbs!.SelectedIndex = index; lessonThumbs.ScrollIntoView(lessonThumbs.SelectedItem); }
        finally { selectingThumb = false; }
        ShowLessonState();
        _ = PreparePagesAsync(index);
    }

    /// <summary>Renders the page and its neighbours; only those stay in memory.</summary>
    private async Task PreparePagesAsync(int index)
    {
        int generation = lessonGeneration;
        foreach (int i in new[] { index, index + 1, index - 1 })
        {
            if (i < 0 || i >= lessonPages.Count) continue;
            var page = lessonPages[i];
            if (pageImages.ContainsKey(page)) continue;
            CanvasBitmap? image = null;
            try { image = await RenderPageAsync(page, PageRenderWidth); }
            catch (Exception error) { ((App)Application.Current).LogOperation("Lesson page", error.ToString()); }
            if (image is null) continue;
            if (generation != lessonGeneration || pageImages.ContainsKey(page)) { image.Dispose(); return; }
            pageImages[page] = image;
            if (lessonIndex == i) ink?.SetPageImage(image);
        }
        if (generation != lessonGeneration) return;
        foreach (var (page, image) in pageImages.ToArray())
        {
            int at = lessonPages.IndexOf(page);
            if (Math.Abs(at - lessonIndex) <= 1) continue;
            pageImages.Remove(page);
            image.Dispose();
        }
    }

    private async Task<CanvasBitmap?> RenderPageAsync(LessonPage page, uint width)
    {
        var source = lessonSources[page.Source];
        using var stream = new InMemoryRandomAccessStream();
        if (source.Pdf)
        {
            if (source.Document is null) return null;
            using var pdfPage = source.Document.GetPage((uint)page.Number);
            await pdfPage.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = width });
        }
        else await WriteBytesAsync(stream, source.Bytes);
        stream.Seek(0);
        return await CanvasBitmap.LoadAsync(CanvasDevice.GetSharedDevice(), stream);
    }

    private static async Task WriteBytesAsync(InMemoryRandomAccessStream stream, byte[] bytes)
    {
        using var writer = new DataWriter(stream.GetOutputStreamAt(0));
        writer.WriteBytes(bytes);
        await writer.StoreAsync();
        writer.DetachStream();
    }

    /// <summary>Thumbnails for the left list, made one by one after the pages are added.</summary>
    private async Task MakeThumbnailsAsync(int from)
    {
        int generation = lessonGeneration;
        for (int i = from; i < lessonPages.Count; i++)
        {
            var page = lessonPages[i];
            var picture = new Image { Width = ThumbnailWidth, Height = ThumbnailWidth * page.Size.Height / Math.Max(1, page.Size.Width), Stretch = Stretch.Uniform };
            var item = new StackPanel { Spacing = 4, Padding = new Thickness(0, 6, 0, 6) };
            item.Children.Add(new Border { Child = picture, Background = new SolidColorBrush(Colors.White), BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)) });
            item.Children.Add(new TextBlock { Text = (i + 1).ToString(System.Globalization.CultureInfo.CurrentCulture), HorizontalAlignment = HorizontalAlignment.Center, Opacity = .7 });
            AutomationProperties.SetName(item, Texts.Format("PageNumber", i + 1));
            lessonThumbs!.Items.Add(item);
        }
        for (int i = from; i < lessonPages.Count; i++)
        {
            if (generation != lessonGeneration) return;
            try
            {
                var page = lessonPages[i];
                var source = lessonSources[page.Source];
                using var stream = new InMemoryRandomAccessStream();
                if (source.Pdf && source.Document is not null)
                {
                    using var pdfPage = source.Document.GetPage((uint)page.Number);
                    await pdfPage.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = (uint)ThumbnailWidth * 2 });
                }
                else await WriteBytesAsync(stream, source.Bytes);
                stream.Seek(0);
                var bitmap = new BitmapImage { DecodePixelWidth = ThumbnailWidth * 2 };
                await bitmap.SetSourceAsync(stream);
                if (generation != lessonGeneration) return;
                if (lessonThumbs!.Items[i] is StackPanel item && item.Children[0] is Border { Child: Image image }) image.Source = bitmap;
            }
            catch (Exception error) { ((App)Application.Current).LogOperation("Lesson thumbnail", error.ToString()); }
        }
    }

    /// <summary>Adds a PDF (every page) or a picture (one page) at the end of the lesson.</summary>
    private async Task AddLessonFileAsync(string path)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path);
        bool pdf = Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        var source = new LessonSource(Path.GetFileName(path), bytes, pdf);
        await AddLessonSourceAsync(source, null);
    }

    /// <summary>Opens a source; with <paramref name="pages"/> null every page of it is added.</summary>
    private async Task AddLessonSourceAsync(LessonSource source, IEnumerable<LessonPage>? pages)
    {
        int index = lessonSources.Count;
        if (source.Pdf)
        {
            source.Stream = new InMemoryRandomAccessStream();
            await WriteBytesAsync(source.Stream, source.Bytes);
            source.Document = await PdfDocument.LoadFromStreamAsync(source.Stream);
        }
        lessonSources.Add(source);
        if (pages is not null) { lessonPages.AddRange(pages); return; }
        if (source.Document is { } document)
        {
            if (document.PageCount > 2000) throw new InvalidDataException(Texts.Get("InvalidBoard"));
            for (uint i = 0; i < document.PageCount; i++)
            {
                using var pdfPage = document.GetPage(i);
                lessonPages.Add(new LessonPage(index, (int)i, new Size(Math.Max(1, pdfPage.Size.Width), Math.Max(1, pdfPage.Size.Height))));
            }
        }
        else
        {
            using var stream = new InMemoryRandomAccessStream();
            await WriteBytesAsync(stream, source.Bytes);
            stream.Seek(0);
            using var probe = await CanvasBitmap.LoadAsync(CanvasDevice.GetSharedDevice(), stream);
            // Pictures get the size of a page: about 1000 world units on their longer side.
            double scale = 1000 / Math.Max(probe.SizeInPixels.Width, probe.SizeInPixels.Height);
            lessonPages.Add(new LessonPage(index, -1, new Size(probe.SizeInPixels.Width * scale, probe.SizeInPixels.Height * scale)));
        }
    }

    private void ClearLesson()
    {
        lessonGeneration++;
        foreach (var image in pageImages.Values) image.Dispose();
        pageImages.Clear();
        foreach (var source in lessonSources) source.Stream?.Dispose();
        lessonSources.Clear();
        lessonPages.Clear();
        lessonThumbs!.Items.Clear();
        lessonIndex = -1;
        lessonPath = null;
        ink!.ClearPages();
    }

    /// <summary>"Open": a .dlesson file replaces the lesson; PDFs and pictures are added as pages.</summary>
    private async Task OpenLessonAsync()
    {
        if (ink is null || fileBusy) return;
        fileBusy = true;
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            foreach (var type in new[] { ".pdf", ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", LessonExtension }) picker.FileTypeFilter.Add(type);
            var files = await picker.PickMultipleFilesAsync();
            if (files is null || files.Count == 0) return;
            var lesson = files.FirstOrDefault(f => f.Path.EndsWith(LessonExtension, StringComparison.OrdinalIgnoreCase));
            Root.IsHitTestVisible = false;
            if (lesson is not null)
            {
                fileBusy = false;
                if (ink.Dirty && !await ConfirmCloseAsync()) return;
                fileBusy = true;
                await LoadLessonAsync(lesson.Path);
                return;
            }
            int first = lessonPages.Count;
            foreach (var file in files) await AddLessonFileAsync(file.Path);
            if (lessonPages.Count == first) return;
            ink.Dirty = true;
            _ = MakeThumbnailsAsync(first);
            GoToPage(first);
        }
        catch (Exception error)
        {
            ((App)Application.Current).LogOperation("Open lesson", error.ToString());
            await ShowErrorAsync(Texts.Format("BoardFileError", error.Message));
        }
        finally { Root.IsHitTestVisible = true; fileBusy = false; ShowLessonState(); }
    }

    private async Task LoadLessonAsync(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.GetEntry("lesson.json") ?? throw new InvalidDataException(Texts.Get("InvalidBoard"));
        if (entry.Length > 16 * 1024 * 1024) throw new InvalidDataException(Texts.Get("InvalidBoard"));
        LessonFileData data;
        using (var json = entry.Open())
            data = await JsonSerializer.DeserializeAsync(json, LessonJsonContext.Default.LessonFileData) ?? throw new InvalidDataException(Texts.Get("InvalidBoard"));
        if (data.Version != 1 || data.Sources is null || data.Pages is null || data.Sources.Count > 500 || data.Pages.Count > 5000
            || data.Pages.Any(p => p is null || p.Source < 0 || p.Source >= data.Sources.Count || !double.IsFinite(p.Width) || !double.IsFinite(p.Height)
                || p.Width is <= 0 or > 32768 || p.Height is <= 0 or > 32768 || p.Number < -1))
            throw new InvalidDataException(Texts.Get("InvalidBoard"));

        ClearLesson();
        for (int s = 0; s < data.Sources.Count; s++)
        {
            var info = data.Sources[s] ?? throw new InvalidDataException(Texts.Get("InvalidBoard"));
            var file = archive.GetEntry(info.Entry ?? "") ?? throw new InvalidDataException(Texts.Get("InvalidBoard"));
            if (file.Length > 512L * 1024 * 1024) throw new InvalidDataException(Texts.Get("InvalidBoard"));
            using var input = file.Open();
            using var bytes = new MemoryStream();
            await input.CopyToAsync(bytes);
            await AddLessonSourceAsync(new LessonSource(info.Name ?? "", bytes.ToArray(), info.Pdf), []);
        }
        foreach (var p in data.Pages)
        {
            var source = lessonSources[p.Source];
            if (source.Pdf && (source.Document is null || p.Number < 0 || p.Number >= source.Document.PageCount)) throw new InvalidDataException(Texts.Get("InvalidBoard"));
            var page = new LessonPage(p.Source, p.Number, new Size(p.Width, p.Height));
            if (!string.IsNullOrEmpty(p.Ink))
            {
                var (_, content) = await BoardInk.ReadBoardAsync(archive, p.Ink);
                ink!.Adopt(content);
                page.Ink = content;
            }
            lessonPages.Add(page);
        }
        lessonPath = path;
        _ = MakeThumbnailsAsync(0);
        GoToPage(Math.Clamp(data.Current, 0, Math.Max(0, lessonPages.Count - 1)));
        ink!.Dirty = false;
    }

    private async Task<bool> SaveLessonAsync(bool saveAs)
    {
        if (ink is null || fileBusy) return false;
        if (lessonPages.Count == 0) return true;
        fileBusy = true;
        try
        {
            string? path = saveAs ? null : lessonPath;
            if (path is null)
            {
                var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = lessonPath is null
                    ? Path.GetFileNameWithoutExtension(lessonSources.FirstOrDefault()?.Name ?? "DBoard") : Path.GetFileNameWithoutExtension(lessonPath) };
                picker.FileTypeChoices.Add(Texts.Get("LessonFile"), new List<string> { LessonExtension });
                var result = await picker.PickSaveFileAsync();
                if (result is null) return false;
                path = result.Path;
            }
            Root.IsHitTestVisible = false;
            lessonPages[lessonIndex].Ink = ink.Capture();
            await AtomicSaveAsync(path, WriteLessonAsync);
            lessonPath = path;
            ink.Dirty = false;
            return true;
        }
        catch (Exception error)
        {
            ((App)Application.Current).LogOperation("Save lesson", error.ToString());
            await ShowErrorAsync(Texts.Format("BoardFileError", error.Message));
            return false;
        }
        finally { Root.IsHitTestVisible = true; fileBusy = false; }
    }

    private async Task WriteLessonAsync(string path)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var data = new LessonFileData { Current = Math.Max(0, lessonIndex) };
        for (int s = 0; s < lessonSources.Count; s++)
        {
            var source = lessonSources[s];
            string extension = source.Pdf ? ".pdf" : Path.GetExtension(source.Name).ToLowerInvariant();
            string name = $"sources/{s}{extension}";
            data.Sources.Add(new LessonSourceData(name, source.Name, source.Pdf));
            using var output = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
            await output.WriteAsync(source.Bytes);
        }
        for (int i = 0; i < lessonPages.Count; i++)
        {
            var page = lessonPages[i];
            string? prefix = null;
            if (page.Ink is { } content && (content.Strokes.Length > 0 || content.Shapes.Length > 0 || content.Pictures.Length > 0))
            {
                prefix = $"pages/{i}/";
                await BoardInk.WriteBoardAsync(archive, prefix, content, 1, 0, (float)page.Size.Width, (float)page.Size.Height);
            }
            data.Pages.Add(new LessonPageData(page.Source, page.Number, page.Size.Width, page.Size.Height, prefix));
        }
        using var json = archive.CreateEntry("lesson.json", CompressionLevel.Optimal).Open();
        await JsonSerializer.SerializeAsync(json, data, LessonJsonContext.Default.LessonFileData);
    }
}
