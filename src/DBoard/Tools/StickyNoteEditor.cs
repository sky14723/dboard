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
        return editor;
    }

    private void OnEditorChanged()
    {
        if (loading || formatting) return;
        MarkdownAtCaret();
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
        row.Children.Add(GlyphToggle("", "NoteCenter", "StickyNoteCenter", s => s.ParagraphFormat.Alignment == ParagraphAlignment.Center,
            s => s.ParagraphFormat.Alignment = s.ParagraphFormat.Alignment == ParagraphAlignment.Center ? ParagraphAlignment.Left : ParagraphAlignment.Center));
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

    // ---- Markdown as you type ----

    private static readonly (Regex Pattern, Action<ITextCharacterFormat> Apply)[] InlineMarks =
    [
        (new Regex(@"\*\*([^*\r\n]+)\*\*$"), f => f.Bold = FormatEffect.On),
        (new Regex(@"__([^_\r\n]+)__$"), f => f.Bold = FormatEffect.On),
        (new Regex(@"~~([^~\r\n]+)~~$"), f => f.Strikethrough = FormatEffect.On),
        (new Regex(@"(?<![*\w])\*([^*\r\n]+)\*$"), f => f.Italic = FormatEffect.On),
        (new Regex(@"(?<![_\w])_([^_\r\n]+)_$"), f => f.Italic = FormatEffect.On),
    ];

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
            foreach (var (pattern, apply) in InlineMarks)
            {
                var match = pattern.Match(before);
                if (!match.Success) continue;
                string inner = match.Groups[1].Value;
                int from = lineStart + match.Index;
                var whole = document.GetRange(from, caret);
                whole.Text = inner;
                var styled = document.GetRange(from, from + inner.Length);
                apply(styled.CharacterFormat);
                int end = from + inner.Length;
                document.Selection.SetRange(end, end);
                // What comes next is plain again.
                var next = document.Selection.CharacterFormat;
                next.Bold = FormatEffect.Off;
                next.Italic = FormatEffect.Off;
                next.Strikethrough = FormatEffect.Off;
                return;
            }
        }
        finally { formatting = false; }
    }

    // ---- The list of notes ----

    private Flyout NotesList()
    {
        var flyout = new Flyout();
        var search = new TextBox { PlaceholderText = Texts.Get("NoteSearch"), Width = 300 };
        AutomationProperties.SetAutomationId(search, "StickyNoteSearch");
        var items = new StackPanel { Spacing = 6 };
        var scroll = new ScrollViewer { Content = items, MaxHeight = 420, Width = 300 };
        var fresh = new Button { Content = "+ " + Texts.Get("NoteNew"), HorizontalAlignment = HorizontalAlignment.Stretch };
        fresh.Click += (_, _) => { flyout.Hide(); NewNote(); };
        void Fill()
        {
            items.Children.Clear();
            string query = search.Text.Trim();
            var notes = Load().OrderByDescending(n => n.Changed).ToList();
            int shown = 0;
            foreach (var n in notes)
            {
                if (query.Length > 0 && !n.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase)) continue;
                string first = n.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
                var (body, stripColor, _) = Colors[Math.Clamp(n.Color, 0, Colors.Length - 1)];
                bool dark = IsDark(n.Color);
                var ink = new SolidColorBrush(dark ? Microsoft.UI.Colors.White : Color.FromArgb(255, 30, 30, 30));
                var card = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Background = new SolidColorBrush(body),
                    BorderBrush = new SolidColorBrush(stripColor),
                    BorderThickness = new Thickness(0, 4, 0, 0),
                    Padding = new Thickness(10, 6, 10, 8),
                    Content = new StackPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = n.Changed.ToString("g", System.Globalization.CultureInfo.CurrentCulture), FontSize = 11, Foreground = ink, Opacity = .6 },
                            new TextBlock { Text = first.Length > 0 ? first : Texts.Get("NoteEmpty"), Foreground = ink, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                            new TextBlock { Text = string.Join(" ", n.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Skip(1).Take(2)), Foreground = ink, Opacity = .75, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13 },
                        },
                    },
                };
                AutomationProperties.SetAutomationId(card, "StickyNoteListItem" + shown);
                AutomationProperties.SetName(card, first);
                var target = n;
                card.Click += (_, _) =>
                {
                    flyout.Hide();
                    bool onTop = AppWindow.Presenter is OverlappedPresenter { IsAlwaysOnTop: true };
                    if (!target.Open) { target.Open = true; var all = Load(); int at = all.FindIndex(x => x.Id == target.Id); if (at >= 0) { all[at].Open = true; Save(all); } }
                    Show(target, onTop);
                };
                items.Children.Add(card);
                shown++;
            }
            if (shown == 0) items.Children.Add(new TextBlock { Text = Texts.Get("NoteNoneFound"), Opacity = .7 });
        }
        search.TextChanged += (_, _) => Fill();
        flyout.Opening += (_, _) =>
        {
            // The newest text of this note first.
            saveTimer.Stop();
            Store();
            Fill();
        };
        flyout.Content = new StackPanel { Spacing = 8, Children = { fresh, search, scroll } };
        return flyout;
    }
}
