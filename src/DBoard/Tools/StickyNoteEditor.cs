using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.UI;

namespace DBoard;

/// <summary>
/// The sticky note's writing: formatting like Windows Sticky Notes (bold, italic, underline, strikethrough,
/// bullets, centred lines, text colors, pictures), Markdown typed as you go ("**bold**", "- list", "# title"),
/// and the list of every note.
/// </summary>
public sealed partial class StickyNoteWindow
{
    private static readonly (Color Color, string Key)[] TextColors =
    [
        (Color.FromArgb(255, 30, 30, 30), "NoteTextBlack"),
        (Color.FromArgb(255, 220, 50, 40), "NoteTextRed"),
        (Color.FromArgb(255, 30, 110, 220), "NoteTextBlue"),
        (Color.FromArgb(255, 30, 140, 70), "NoteTextGreen"),
        (Color.FromArgb(255, 230, 120, 0), "NoteTextOrange"),
        (Color.FromArgb(255, 140, 60, 180), "NoteTextPurple"),
    ];

    private readonly List<(ToggleButton Button, Func<ITextSelection, bool> IsOn)> formatToggles = [];
    private bool formatting, loading;

    private RichEditBox CreateEditor()
    {
        var editor = new RichEditBox
        {
            FontSize = 20,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(14, 10, 14, 10),
            PlaceholderText = Texts.Get("NotePlaceholder"),
            TextWrapping = TextWrapping.Wrap,
            IsSpellCheckEnabled = false,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
        AutomationProperties.SetAutomationId(editor, "StickyNoteText");
        AutomationProperties.SetName(editor, Texts.Get("StickyNotes"));
        // The box draws its own background on hover and focus: keep the note's color throughout.
        foreach (string key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled" })
            editor.Resources[key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        loading = true;
        try
        {
            if (note.Rtf.Length > 0) editor.Document.SetText(TextSetOptions.FormatRtf, note.Rtf);
            else editor.Document.SetText(TextSetOptions.None, note.Text);
        }
        catch (Exception error) when (error is ArgumentException or System.Runtime.InteropServices.COMException)
        {
            editor.Document.SetText(TextSetOptions.None, note.Text);
        }
        finally { loading = false; }
        editor.SelectionChanged += (_, _) => ShowFormat();
        // Korean is typed through the IME: the marks are looked at once a letter is finished.
        editor.TextCompositionStarted += (_, _) => composing = true;
        editor.TextCompositionEnded += (_, _) => { composing = false; OnEditorChanged(); };
        return editor;
    }

    private void OnEditorChanged()
    {
        if (loading || formatting) return;
        // After the box has finished with the keystroke (and the IME with its letter), not inside its own event.
        if (!markdownQueued)
        {
            markdownQueued = true;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                markdownQueued = false;
                if (loading || formatting || composing) return;
                MarkdownAtCaret();
                Remember();
            });
        }
        Remember();
    }

    private bool markdownQueued, composing;

    private void Remember()
    {
        text.Document.GetText(TextGetOptions.UseCrlf, out string plain);
        // The box always ends with a paragraph mark of its own.
        note.Text = plain.TrimEnd('\r', '\n');
        text.Document.GetText(TextGetOptions.FormatRtf, out string rtf);
        note.Rtf = rtf;
        note.Changed = DateTime.Now;
        saveTimer.Stop();
        saveTimer.Start();
    }

    // ---- The formatting bar ----

    private Grid CreateFormatBar()
    {
        var bar = new Grid { Height = 48, BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = new SolidColorBrush(Color.FromArgb(30, 0, 0, 0)) };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(6, 0, 6, 0) };
        row.Children.Add(Toggle("B", "NoteBold", "StickyNoteBold", s => s.CharacterFormat.Bold == FormatEffect.On,
            s => s.CharacterFormat.Bold = FormatEffect.Toggle, bold: true));
        row.Children.Add(Toggle("I", "NoteItalic", "StickyNoteItalic", s => s.CharacterFormat.Italic == FormatEffect.On,
            s => s.CharacterFormat.Italic = FormatEffect.Toggle, italic: true));
        row.Children.Add(Toggle("U", "NoteUnderline", "StickyNoteUnderline", s => s.CharacterFormat.Underline != UnderlineType.None && s.CharacterFormat.Underline != UnderlineType.Undefined,
            s => s.CharacterFormat.Underline = s.CharacterFormat.Underline == UnderlineType.Single ? UnderlineType.None : UnderlineType.Single, underline: true));
        row.Children.Add(Toggle("ab", "NoteStrike", "StickyNoteStrike", s => s.CharacterFormat.Strikethrough == FormatEffect.On,
            s => s.CharacterFormat.Strikethrough = FormatEffect.Toggle, strike: true));
        row.Children.Add(GlyphToggle("", "NoteBullets", "StickyNoteBullets", s => s.ParagraphFormat.ListType == MarkerType.Bullet,
            s => s.ParagraphFormat.ListType = s.ParagraphFormat.ListType == MarkerType.Bullet ? MarkerType.None : MarkerType.Bullet));
        row.Children.Add(AlignButton());
        row.Children.Add(ColorButton());
        var picture = BarButton("", "NotePicture", "StickyNotePicture");
        picture.Click += async (_, _) => await InsertPictureAsync();
        row.Children.Add(picture);
        bar.Children.Add(new ScrollViewer
        {
            Content = row,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
        });
        return bar;
    }

    private static T Plain<T>(T button, string key, string id) where T : ButtonBase
    {
        button.Width = 44;
        button.Height = 40;
        button.Padding = new Thickness(0);
        button.CornerRadius = new CornerRadius(6);
        button.BorderThickness = new Thickness(0);
        button.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(button, Texts.Get(key));
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, Texts.Get(key));
        return button;
    }

    /// <summary>Left, center, right or justified: one button showing the paragraph's alignment, the four under it.</summary>
    private Button AlignButton()
    {
        var choices = new (ParagraphAlignment Value, string Glyph, string Key, string Id)[]
        {
            (ParagraphAlignment.Left, "\uE8E4", "NoteAlignLeft", "StickyNoteAlignLeft"),
            (ParagraphAlignment.Center, "\uE8E3", "NoteCenter", "StickyNoteAlignCenter"),
            (ParagraphAlignment.Right, "\uE8E2", "NoteAlignRight", "StickyNoteAlignRight"),
            (ParagraphAlignment.Justify, "\uE700", "NoteAlignJustify", "StickyNoteAlignJustify"),
        };
        var icon = new FontIcon { Glyph = "\uE8E4", FontSize = 16 };
        var button = Plain(new Button { Content = icon }, "NoteAlign", "StickyNoteAlign");
        var menu = new MenuFlyout();
        foreach (var (value, glyph, key, id) in choices)
        {
            var item = new MenuFlyoutItem { Text = Texts.Get(key), Icon = new FontIcon { Glyph = glyph } };
            AutomationProperties.SetAutomationId(item, id);
            item.Click += (_, _) =>
            {
                text.Document.Selection.ParagraphFormat.Alignment = value;
                ShowFormat();
                text.Focus(FocusState.Programmatic);
                OnEditorChanged();
            };
            menu.Items.Add(item);
        }
        button.Flyout = menu;
        showAlignment = () =>
        {
            var alignment = text.Document.Selection?.ParagraphFormat.Alignment ?? ParagraphAlignment.Left;
            int at = Array.FindIndex(choices, c => c.Value == alignment);
            icon.Glyph = choices[Math.Max(at, 0)].Glyph;
            AutomationProperties.SetItemStatus(button, choices[Math.Max(at, 0)].Id);
        };
        return button;
    }

    private Action? showAlignment;

    /// <summary>A pressed format button shows as a light shade in the note's ink, not the accent blue.</summary>
    private void ShowToggleInk(bool dark)
    {
        var ink = new SolidColorBrush(dark ? Microsoft.UI.Colors.White : Color.FromArgb(255, 30, 30, 30));
        var shade = new SolidColorBrush(dark ? Color.FromArgb(50, 255, 255, 255) : Color.FromArgb(34, 0, 0, 0));
        var deeper = new SolidColorBrush(dark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(52, 0, 0, 0));
        var none = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var (button, _) in formatToggles)
        {
            button.Resources["ToggleButtonBackgroundChecked"] = shade;
            button.Resources["ToggleButtonBackgroundCheckedPointerOver"] = deeper;
            button.Resources["ToggleButtonBackgroundCheckedPressed"] = deeper;
            button.Resources["ToggleButtonForegroundChecked"] = ink;
            button.Resources["ToggleButtonForegroundCheckedPointerOver"] = ink;
            button.Resources["ToggleButtonForegroundCheckedPressed"] = ink;
            button.Resources["ToggleButtonBorderBrushChecked"] = none;
            button.Resources["ToggleButtonBorderBrushCheckedPointerOver"] = none;
            button.Resources["ToggleButtonBorderBrushCheckedPressed"] = none;
        }
    }

    private static Button BarButton(string glyph, string key, string id) =>
        Plain(new Button { Content = new FontIcon { Glyph = glyph, FontSize = 16 } }, key, id);

    private ToggleButton Toggle(string label, string key, string id, Func<ITextSelection, bool> isOn, Action<ITextSelection> apply,
        bool bold = false, bool italic = false, bool underline = false, bool strike = false)
    {
        var content = new TextBlock
        {
            Text = label,
            FontSize = 17,
            FontWeight = bold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
            FontStyle = italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal,
            TextDecorations = underline ? Windows.UI.Text.TextDecorations.Underline : strike ? Windows.UI.Text.TextDecorations.Strikethrough : Windows.UI.Text.TextDecorations.None,
            FontFamily = italic ? new FontFamily("Georgia") : new FontFamily("Segoe UI"),
        };
        return Track(Plain(new ToggleButton { Content = content }, key, id), isOn, apply);
    }

    private ToggleButton GlyphToggle(string glyph, string key, string id, Func<ITextSelection, bool> isOn, Action<ITextSelection> apply) =>
        Track(Plain(new ToggleButton { Content = new FontIcon { Glyph = glyph, FontSize = 16 } }, key, id), isOn, apply);

    private ToggleButton Track(ToggleButton button, Func<ITextSelection, bool> isOn, Action<ITextSelection> apply)
    {
        // Click, not Checked: the button shows the selection's state, set from code as the caret moves.
        button.Click += (_, _) =>
        {
            apply(text.Document.Selection);
            ShowFormat();
            text.Focus(FocusState.Programmatic);
            OnEditorChanged();
        };
        formatToggles.Add((button, isOn));
        return button;
    }

    private void ShowFormat()
    {
        var selection = text.Document.Selection;
        if (selection is null) return;
        foreach (var (button, isOn) in formatToggles)
        {
            try { button.IsChecked = isOn(selection); }
            catch (System.Runtime.InteropServices.COMException) { }
        }
        try { showAlignment?.Invoke(); }
        catch (System.Runtime.InteropServices.COMException) { }
    }

    private Button ColorButton()
    {
        var button = BarButton("", "NoteTextColor", "StickyNoteTextColor");
        var flyout = new Flyout();
        var colors = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        for (int i = 0; i < TextColors.Length; i++)
        {
            var (color, key) = TextColors[i];
            var swatch = new Button
            {
                Width = 24, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(color), BorderThickness = new Thickness(0),
            };
            AutomationProperties.SetName(swatch, Texts.Get(key));
            AutomationProperties.SetAutomationId(swatch, "StickyNoteTextColor" + i);
            swatch.Click += (_, _) =>
            {
                flyout.Hide();
                text.Document.Selection.CharacterFormat.ForegroundColor = color;
                text.Focus(FocusState.Programmatic);
                OnEditorChanged();
            };
            colors.Children.Add(swatch);
        }
        flyout.Content = colors;
        button.Flyout = flyout;
        return button;
    }

    private async Task InsertPictureAsync()
    {
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif" }) picker.FileTypeFilter.Add(extension);
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            if (new FileInfo(file.Path).Length > 8 * 1024 * 1024) { Notify(Texts.Get("NotePictureTooBig")); return; }
            byte[] bytes = await File.ReadAllBytesAsync(file.Path);
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
            // As wide as the note (less its margins), never larger than the picture itself.
            double room = Math.Max(80, text.ActualWidth - 40);
            double scale = Math.Min(1, room / Math.Max(1, decoder.PixelWidth));
            int width = Math.Max(1, (int)(decoder.PixelWidth * scale)), height = Math.Max(1, (int)(decoder.PixelHeight * scale));
            stream.Seek(0);
            text.Document.Selection.InsertImage(width, height, 0, VerticalCharacterAlignment.Baseline, Path.GetFileName(file.Path), stream);
            OnEditorChanged();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            Notify(error.Message);
        }
    }

    // ---- Saving as Markdown ----

    /// <summary>The note as Markdown: bold, italic, crossed out and underlined words, titles, bullets, numbers and quotes.</summary>
    private string ToMarkdown()
    {
        var document = text.Document;
        var all = document.GetRange(0, int.MaxValue);
        int end = all.EndPosition;
        var lines = new List<string>();
        int position = 0, number = 0;
        while (position < end)
        {
            var paragraph = document.GetRange(position, position);
            paragraph.Expand(TextRangeUnit.Paragraph);
            int paragraphEnd = Math.Min(paragraph.EndPosition, end);
            if (paragraphEnd <= position) break;
            var line = new System.Text.StringBuilder();
            int at = position;
            while (at < paragraphEnd)
            {
                var run = document.GetRange(at, at);
                run.Expand(TextRangeUnit.CharacterFormat);
                int runEnd = Math.Min(Math.Max(run.EndPosition, at + 1), paragraphEnd);
                run.SetRange(at, runEnd);
                run.GetText(TextGetOptions.None, out string piece);
                piece = piece.Replace("\r", "").Replace("\n", "").Replace("\uFFFC", "");
                if (piece.Trim().Length > 0)
                {
                    var format = run.CharacterFormat;
                    string lead = piece[..(piece.Length - piece.TrimStart().Length)], tail = piece[piece.TrimEnd().Length..];
                    string core = piece.Trim();
                    if (format.Underline is not UnderlineType.None and not UnderlineType.Undefined) core = "<u>" + core + "</u>";
                    if (format.Strikethrough == FormatEffect.On) core = "~~" + core + "~~";
                    if (format.Italic == FormatEffect.On) core = "*" + core + "*";
                    if (format.Bold == FormatEffect.On && format.Size < 21) core = "**" + core + "**";
                    piece = lead + core + tail;
                }
                line.Append(piece);
                at = runEnd;
            }
            var paragraphFormat = paragraph.ParagraphFormat;
            float size = document.GetRange(position, Math.Min(position + 1, paragraphEnd)).CharacterFormat.Size;
            string prefix = paragraphFormat.ListType switch
            {
                MarkerType.Bullet => "- ",
                MarkerType.Arabic => $"{++number}. ",
                _ => "",
            };
            if (paragraphFormat.ListType != MarkerType.Arabic) number = 0;
            if (prefix.Length == 0)
            {
                if (size >= 29) prefix = "# ";
                else if (size >= 24) prefix = "## ";
                else if (size >= 21) prefix = "### ";
                else if (paragraphFormat.LeftIndent >= 20) prefix = "> ";
            }
            string body = line.ToString();
            lines.Add(body.Length > 0 ? prefix + body : "");
            position = paragraphEnd;
        }
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return string.Join("\r\n", lines);
    }

    // ---- Opening a file ----

    /// <summary>"Open a note": a .txt or .md file becomes a new note (Markdown with its formatting).</summary>
    internal static async Task OpenFileAsync(AppWindow owner, bool onTop)
    {
        try
        {
            var picker = new FileOpenPicker(owner.Id);
            picker.FileTypeFilter.Add(".txt");
            picker.FileTypeFilter.Add(".md");
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            if (new FileInfo(file.Path).Length > 2 * 1024 * 1024) return;
            string content = await File.ReadAllTextAsync(file.Path);
            bool markdown = string.Equals(Path.GetExtension(file.Path), ".md", StringComparison.OrdinalIgnoreCase);
            var fresh = new StickyNote { Text = content.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n").TrimEnd() };
            var notes = Load();
            notes.Add(fresh);
            Save(notes);
            Show(fresh, onTop);
            if (openNotes.TryGetValue(fresh.Id, out var window)) window.Fill(content, markdown);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            CrashLog.Append(Guid.Empty, "Sticky notes", error.ToString());
        }
    }

    private static readonly Regex InlineMarkdown = new(@"\*\*(.+?)\*\*|__(.+?)__|~~(.+?)~~|<u>(.+?)</u>|(?<![\w*])\*([^*]+?)\*(?!\*)|(?<![\w_])_([^_]+?)_(?![\w_])");

    /// <summary>Text with inline marks, into <paramref name="plain"/>: marks inside marks too ("*&lt;u&gt;word&lt;/u&gt;*" italic and underlined).</summary>
    private static void Inline(string text, System.Text.StringBuilder plain, List<(int Start, int Length, int Kind)> runs)
    {
        int at = 0;
        foreach (Match match in InlineMarkdown.Matches(text))
        {
            plain.Append(text, at, match.Index - at);
            int group = Enumerable.Range(1, 6).First(g => match.Groups[g].Success);
            int start = plain.Length;
            Inline(match.Groups[group].Value, plain, runs);
            runs.Add((start, plain.Length - start, group switch { 1 or 2 => 0, 3 => 2, 4 => 3, _ => 1 }));
            at = match.Index + match.Length;
        }
        plain.Append(text, at, text.Length - at);
    }

    /// <summary>Puts the file's text in the box; Markdown marks become the formatting they stand for.</summary>
    private void Fill(string content, bool markdown)
    {
        var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n').Split('\n');
        var plain = new System.Text.StringBuilder();
        var runs = new List<(int Start, int Length, int Kind)>(); // 0 bold, 1 italic, 2 strike, 3 underline
        var paragraphs = new List<(int Start, string Kind)>();
        foreach (string raw in lines)
        {
            int lineStart = plain.Length;
            string line = raw;
            if (markdown)
            {
                var head = Regex.Match(line, @"^(#{1,3}|[-*+]|\d+[.)]|>) ");
                if (head.Success)
                {
                    string mark = head.Groups[1].Value;
                    paragraphs.Add((lineStart, mark.StartsWith('#') ? mark : mark == ">" ? ">" : char.IsDigit(mark[0]) ? "1" : "-"));
                    line = line[head.Length..];
                }
                Inline(line, plain, runs);
            }
            else plain.Append(line);
            plain.Append('\r');
        }
        loading = true;
        try
        {
            var document = text.Document;
            document.SetText(TextSetOptions.None, plain.ToString().TrimEnd('\r'));
            foreach (var (start, length, kind) in runs)
            {
                var format = document.GetRange(start, start + length).CharacterFormat;
                if (kind == 0) format.Bold = FormatEffect.On;
                else if (kind == 1) format.Italic = FormatEffect.On;
                else if (kind == 2) format.Strikethrough = FormatEffect.On;
                else format.Underline = UnderlineType.Single;
            }
            foreach (var (start, kind) in paragraphs)
            {
                var paragraph = document.GetRange(start, start);
                paragraph.Expand(TextRangeUnit.Paragraph);
                if (kind.StartsWith('#'))
                {
                    paragraph.CharacterFormat.Bold = FormatEffect.On;
                    paragraph.CharacterFormat.Size = kind.Length == 1 ? 30 : kind.Length == 2 ? 25 : 22;
                }
                else if (kind == ">")
                {
                    paragraph.ParagraphFormat.SetIndents(0, 24, 0);
                    paragraph.CharacterFormat.ForegroundColor = Color.FromArgb(255, 110, 110, 110);
                }
                else paragraph.ParagraphFormat.ListType = kind == "1" ? MarkerType.Arabic : MarkerType.Bullet;
            }
            document.Selection.SetRange(0, 0);
        }
        catch (Exception error) when (error is ArgumentException or System.Runtime.InteropServices.COMException)
        {
            CrashLog.Append(Guid.Empty, "Sticky notes", error.ToString());
        }
        finally { loading = false; }
        OnEditorChanged();
    }

    // ---- Markdown as you type ----


    /// <summary>
    /// Every finished inline mark in the line so far ("**bold**", "*italic*", "_italic_", "~~struck~~", "&lt;u&gt;underlined&lt;/u&gt;",
    /// marks inside marks too) becomes formatting: the marks go, the words keep any formatting they already had.
    /// The whole line is looked at, so a mark finished while typing in Korean (the IME holds the last letter back) is not missed.
    /// </summary>
    private void InlineAtCaret(RichEditTextDocument document, int lineStart, int caret)
    {
        bool changed = false;
        for (int pass = 0; pass < 6; pass++)
        {
            var line = document.GetRange(lineStart, caret);
            line.GetText(TextGetOptions.None, out string before);
            var matches = InlineMarkdown.Matches(before);
            if (matches.Count == 0) break;
            // From the end, so earlier positions stay right.
            for (int m = matches.Count - 1; m >= 0; m--)
            {
                var match = matches[m];
                int group = Enumerable.Range(1, 6).First(g => match.Groups[g].Success);
                int open = group switch { 1 or 2 or 3 => 2, 4 => 3, _ => 1 }, close = group == 4 ? 4 : open;
                int start = lineStart + match.Index, end = start + match.Length;
                document.GetRange(end - close, end).Text = "";
                document.GetRange(start, start + open).Text = "";
                var format = document.GetRange(start, end - close - open).CharacterFormat;
                if (group is 1 or 2) format.Bold = FormatEffect.On;
                else if (group == 3) format.Strikethrough = FormatEffect.On;
                else if (group == 4) format.Underline = UnderlineType.Single;
                else format.Italic = FormatEffect.On;
                caret -= open + close;
                changed = true;
            }
        }
        if (!changed) return;
        document.Selection.SetRange(caret, caret);
        // What comes next is plain again.
        var next = document.Selection.CharacterFormat;
        next.Bold = FormatEffect.Off;
        next.Italic = FormatEffect.Off;
        next.Strikethrough = FormatEffect.Off;
        next.Underline = UnderlineType.None;
    }

    /// <summary>
    /// Markdown typed in the note turns into formatting as soon as it is complete: "**word**" bold, "*word*" italic,
    /// "~~word~~" crossed out; at the start of a line "- " or "* " a bullet, "1. " numbers, "# " / "## " a title,
    /// "&gt; " an indented quote.
    /// </summary>
    private void MarkdownAtCaret()
    {
        var document = text.Document;
        var selection = document.Selection;
        if (selection is null || selection.Length != 0) return;
        int caret = selection.StartPosition;
        var line = document.GetRange(caret, caret);
        line.StartOf(TextRangeUnit.Paragraph, false);
        int lineStart = line.StartPosition;
        if (caret <= lineStart) return;
        line.EndPosition = caret;
        line.GetText(TextGetOptions.None, out string before);
        if (before.Length == 0) return;
        formatting = true;
        try
        {
            // Line starts: only right after the space that completes them.
            var start = Regex.Match(before, @"^(#{1,3}|[-*+]|\d+[.)]|>) $");
            if (start.Success)
            {
                var marker = document.GetRange(lineStart, caret);
                marker.Text = "";
                string mark = start.Groups[1].Value;
                var paragraph = document.GetRange(lineStart, lineStart);
                paragraph.Expand(TextRangeUnit.Paragraph);
                if (mark.StartsWith('#'))
                {
                    paragraph.CharacterFormat.Bold = FormatEffect.On;
                    paragraph.CharacterFormat.Size = mark.Length == 1 ? 30 : mark.Length == 2 ? 25 : 22;
                    selection.CharacterFormat.Bold = FormatEffect.On;
                    selection.CharacterFormat.Size = paragraph.CharacterFormat.Size;
                }
                else if (mark == ">")
                {
                    paragraph.ParagraphFormat.SetIndents(0, 24, 0);
                    paragraph.CharacterFormat.ForegroundColor = Color.FromArgb(255, 110, 110, 110);
                    selection.CharacterFormat.ForegroundColor = Color.FromArgb(255, 110, 110, 110);
                }
                else paragraph.ParagraphFormat.ListType = char.IsDigit(mark[0]) ? MarkerType.Arabic : MarkerType.Bullet;
                document.Selection.SetRange(lineStart, lineStart);
                return;
            }
            InlineAtCaret(document, lineStart, caret);
        }
        finally { formatting = false; }
    }
}
