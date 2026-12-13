using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Microsoft.UI;
using Microsoft.UI.Text;
using Windows.UI;
using Inline = Markdig.Syntax.Inlines;

namespace DBoard;

// Translate Markdown to native RichEdit ranges; no HTML renderer or WebView is involved.
internal static partial class BoardMarkdown
{
    private readonly record struct Style(bool Bold = false, bool Italic = false, bool Underline = false,
        float Size = 48, byte R = 255, byte G = 255, byte B = 255);
    private sealed record Run(int Start,int Length,Style Style);
    private sealed class Reader
    {
        public readonly StringBuilder Text = new();
        public readonly List<Run> Runs = [];
        private readonly Stack<(string Tag,Style Previous)> tags = new();
        public Style Current = new(false, false, false, 48, 255, 255, 255);
        public void Append(string text)
        {
            text = text.Replace("\u200b","");
            if (text.Length == 0) return;
            Runs.Add(new Run(Text.Length,text.Length,Current));
            Text.Append(text);
        }
        public void Open(string tag,Style style) { tags.Push((tag,Current)); Current = style; }
        public void Close(string tag)
        {
            if (tags.TryPeek(out var previous) && previous.Tag == tag) { Current = previous.Previous; tags.Pop(); }
        }
    }

    public static void Read(string source, RichEditTextDocument document)
    {
        var reader = new Reader();
        AddBlocks(Markdown.Parse(source),reader);
        document.SetText(TextSetOptions.None,reader.Text.ToString());
        foreach (var run in reader.Runs)
        {
            var format = document.GetRange(run.Start,run.Start+run.Length).CharacterFormat;
            format.Bold = run.Style.Bold ? FormatEffect.On : FormatEffect.Off;
            format.Italic = run.Style.Italic ? FormatEffect.On : FormatEffect.Off;
            format.Underline = run.Style.Underline ? UnderlineType.Single : UnderlineType.None;
            format.Size = run.Style.Size;
            format.ForegroundColor = Color.FromArgb(255,run.Style.R,run.Style.G,run.Style.B);
        }
    }

    private static void AddBlocks(ContainerBlock blocks,Reader reader)
    {
        foreach (var block in blocks)
        {
            if (block is LeafBlock { Inline: {} children } leaf)
            {
                var original = reader.Current;
                if (leaf is HeadingBlock) reader.Current = original with {Bold = true};
                AddInlines(children,reader);
                reader.Append("\r");
                reader.Current = original;
            }
            else if (block is CodeBlock code)
            {
                reader.Append(code.Lines.ToString().ReplaceLineEndings("\r"));
                reader.Append("\r");
            }
            else if (block is ContainerBlock container) AddBlocks(container,reader);
        }
    }

    private static void AddInlines(Inline.ContainerInline children,Reader reader)
    {
        foreach (var child in children)
        {
            switch (child)
            {
                case Inline.LiteralInline literal: reader.Append(literal.Content.ToString()); break;
                case Inline.HtmlEntityInline entity: reader.Append(entity.Transcoded.ToString()); break;
                case Inline.CodeInline code: reader.Append(code.Content); break;
                case Inline.LineBreakInline: reader.Append("\r"); break;
                case Inline.HtmlInline html: ApplyHtml(html.Tag,reader); break;
                case Inline.EmphasisInline emphasis:
                    var previous = reader.Current;
                    reader.Current = emphasis.DelimiterCount == 2 ? previous with {Bold = true} : previous with {Italic = true};
                    AddInlines(emphasis,reader);
                    reader.Current = previous;
                    break;
                case Inline.ContainerInline nested: AddInlines(nested,reader); break;
            }
        }
    }

    private static void ApplyHtml(string tag,Reader reader)
    {
        switch (tag.ToLowerInvariant())
        {
            case "<strong>": case "<b>": reader.Open("strong",reader.Current with {Bold=true}); return;
            case "<em>": case "<i>": reader.Open("em",reader.Current with {Italic=true}); return;
            case "<u>": reader.Open("u",reader.Current with {Underline=true}); return;
            case "</strong>": case "</b>": reader.Close("strong"); return;
            case "</em>": case "</i>": reader.Close("em"); return;
            case "</u>": reader.Close("u"); return;
            case "</span>": reader.Close("span"); return;
            case "<br>": case "<br />": reader.Append("\r"); return;
        }
        var match = SpanStyle().Match(tag);
        if (!match.Success) return;
        var style = reader.Current;
        if (int.TryParse(match.Groups["color"].Value,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out int rgb))
            style = style with {R=(byte)(rgb>>16),G=(byte)(rgb>>8),B=(byte)rgb};
        if (float.TryParse(match.Groups["size"].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out float size) && size is >=1 and <=400)
            style = style with {Size=size};
        reader.Open("span",style);
    }

    public static string Write(RichEditTextDocument document)
    {
        document.GetText(TextGetOptions.None,out var text);
        // RichEdit always appends the final story paragraph.
        if (text.EndsWith('\r')) text = text[..^1];
        var output = new StringBuilder();
        int position = 0;
        while (position < text.Length)
        {
            if (text[position] == '\r')
            {
                if (position == 0 || text[position-1] == '\r') output.Append("&#8203;");
                output.Append("\n\n");
                position++;
                continue;
            }
            var format = Snapshot(document.GetRange(position,position+1).CharacterFormat);
            int end = position+1;
            while (end < text.Length && text[end] != '\r' && Snapshot(document.GetRange(end,end+1).CharacterFormat) == format) end++;
            var value = MarkdownPunctuation().Replace(text[position..end],@"\$0");
            // Escape Markdown syntax while preserving arbitrary user whitespace.
            value = WebUtility.HtmlEncode(value).Replace(" ","&#32;");
            if (format.Bold) value = "<strong>"+value+"</strong>";
            if (format.Italic) value = "<em>"+value+"</em>";
            if (format.Underline) value = "<u>"+value+"</u>";
            var css = new StringBuilder();
            if (format.R != 255 || format.G != 255 || format.B != 255)
                css.Append(CultureInfo.InvariantCulture,$"color:#{format.R:X2}{format.G:X2}{format.B:X2};");
            if (Math.Abs(format.Size-48) > .01)
                css.Append(CultureInfo.InvariantCulture,$"font-size:{format.Size:0.##}px;");
            if (css.Length > 0) value = "<span style=\""+css+"\">"+value+"</span>";
            output.Append(value);
            position = end;
        }
        return output.Append('\n').ToString();
    }

    private static Style Snapshot(ITextCharacterFormat format) => new(format.Bold==FormatEffect.On,
        format.Italic==FormatEffect.On,format.Underline!=UnderlineType.None,format.Size,
        format.ForegroundColor.R,format.ForegroundColor.G,format.ForegroundColor.B);

    [GeneratedRegex("^<span style=\"(?:color:#(?<color>[0-9a-f]{6});)?(?:font-size:(?<size>[0-9]+(?:\\.[0-9]+)?)px;)?\">$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpanStyle();
    [GeneratedRegex(@"[\\`*_{}\[\]#+.!|~-]")]
    private static partial Regex MarkdownPunctuation();
}
