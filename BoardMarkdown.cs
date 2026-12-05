using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig;
using Markdig.Syntax;
using MarkdownInline = Markdig.Syntax.Inlines;

namespace DBoard;

internal static partial class BoardMarkdown
{
    private const string EmptyParagraph = "&#8203;";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static FlowDocument Read(string source)
    {
        var document = NewDocument();
        AddBlocks(Markdown.Parse(source), document);
        if (document.Blocks.Count == 0)
            document.Blocks.Add(NewParagraph());
        return document;
    }

    public static FlowDocument FromPlainText(string source)
    {
        var document = NewDocument();
        foreach (string line in source.ReplaceLineEndings("\n").Split('\n'))
            document.Blocks.Add(NewParagraph(line));
        return document;
    }

    public static string Write(FlowDocument document, double fontSize, Color? foreground)
    {
        return string.Join("\n\n", WriteBlocks(document.Blocks, fontSize, foreground)) + "\n";
    }

    private static IEnumerable<string> WriteBlocks(BlockCollection blocks, double fontSize, Color? foreground)
    {
        foreach (var block in blocks)
        {
            if (block is Section section)
            {
                foreach (string child in WriteBlocks(section.Blocks, fontSize, foreground))
                    yield return child;
                continue;
            }

            if (block is Paragraph paragraph)
            {
                string line = WriteInlines(paragraph.Inlines, fontSize, foreground, underlined: false);
                yield return line.Length == 0 ? EmptyParagraph : line;
            }
            else
            {
                var text = new TextRange(block.ContentStart, block.ContentEnd).Text.TrimEnd('\r', '\n');
                yield return Escape(text.ReplaceLineEndings(" "));
            }
        }
    }

    private static string WriteInlines(InlineCollection inlines, double fontSize, Color? foreground, bool underlined)
    {
        var output = new StringBuilder();
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case LineBreak:
                    output.Append("  \n");
                    break;
                case Run run when run.Text.Length != 0:
                    string text = Escape(run.Text);
                    if (run.FontWeight >= FontWeights.SemiBold)
                        text = $"<strong>{text}</strong>";
                    if (run.FontStyle != FontStyles.Normal)
                        text = $"<em>{text}</em>";
                    if (underlined || HasUnderline(run))
                        text = $"<u>{text}</u>";

                    var color = (run.Foreground as SolidColorBrush)?.Color;
                    var style = new StringBuilder();
                    if (color is { } rgb && color != foreground)
                        style.Append(Invariant, $"color:#{rgb.R:X2}{rgb.G:X2}{rgb.B:X2};");
                    if (Math.Abs(run.FontSize - fontSize) > 0.01)
                        style.Append(Invariant, $"font-size:{run.FontSize:0.##}px;");
                    if (style.Length != 0)
                        text = $"<span style=\"{style}\">{text}</span>";
                    output.Append(text);
                    break;
                case Span span:
                    output.Append(WriteInlines(span.Inlines, fontSize, foreground, underlined || HasUnderline(span)));
                    break;
            }
        }
        return output.ToString();
    }

    private static bool HasUnderline(Inline inline) =>
        inline.TextDecorations?.Any(item => item.Location == TextDecorationLocation.Underline) == true;

    private static string Escape(string text)
    {
        var output = new StringBuilder(text.Length);
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (character == ' ' && (index == 0 || index == text.Length - 1 || text[index - 1] == ' '))
            {
                output.Append("&#32;");
                continue;
            }
            if ("\\`*_{}[]<>#+-.!|~&".Contains(character))
                output.Append('\\');
            output.Append(character);
        }
        return output.ToString();
    }

    private static void AddBlocks(ContainerBlock blocks, FlowDocument document)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case LeafBlock { Inline: { } children } leaf:
                    var paragraph = NewParagraph();
                    if (leaf is HeadingBlock)
                        paragraph.FontWeight = FontWeights.Bold;
                    var state = new InlineState(paragraph.Inlines);
                    AddInlines(children, state);
                    document.Blocks.Add(paragraph);
                    break;
                case CodeBlock code:
                    foreach (string line in code.Lines.ToString().ReplaceLineEndings("\n").Split('\n'))
                        document.Blocks.Add(NewParagraph(line));
                    break;
                case ContainerBlock container:
                    AddBlocks(container, document);
                    break;
            }
        }
    }

    private static void AddInlines(MarkdownInline.ContainerInline children, InlineState state)
    {
        foreach (var child in children)
        {
            switch (child)
            {
                case MarkdownInline.LiteralInline literal:
                    state.AddText(literal.Content.ToString());
                    break;
                case MarkdownInline.HtmlEntityInline entity:
                    state.AddText(entity.Transcoded.ToString());
                    break;
                case MarkdownInline.CodeInline code:
                    state.AddText(code.Content);
                    break;
                case MarkdownInline.LineBreakInline:
                    state.Inlines.Add(new LineBreak());
                    break;
                case MarkdownInline.HtmlInline html:
                    ApplyHtml(html.Tag, state);
                    break;
                case MarkdownInline.EmphasisInline emphasis:
                    var styled = emphasis.DelimiterCount == 2 ? (Span)new Bold() : new Italic();
                    state.Inlines.Add(styled);
                    AddInlines(emphasis, new InlineState(styled.Inlines));
                    break;
                case MarkdownInline.ContainerInline container:
                    AddInlines(container, state);
                    break;
            }
        }
    }

    private static void ApplyHtml(string tag, InlineState state)
    {
        string normalized = tag.ToLowerInvariant();
        switch (normalized)
        {
            case "<strong>": case "<b>": state.Open("strong", new Bold()); return;
            case "<em>": case "<i>": state.Open("em", new Italic()); return;
            case "<u>": state.Open("u", new Underline()); return;
            case "</strong>": case "</b>": state.Close("strong"); return;
            case "</em>": case "</i>": state.Close("em"); return;
            case "</u>": state.Close("u"); return;
            case "</span>": state.Close("span"); return;
            case "<br>": case "<br />": state.Inlines.Add(new LineBreak()); return;
        }

        var match = SpanStyle().Match(tag);
        if (!match.Success)
            return;
        var span = new Span();
        var color = match.Groups["color"];
        if (color.Success && int.TryParse(color.ValueSpan, NumberStyles.HexNumber, Invariant, out int rgb))
            span.Foreground = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        var size = match.Groups["size"];
        if (size.Success && double.TryParse(size.ValueSpan, NumberStyles.AllowDecimalPoint, Invariant, out double pixels)
            && pixels is >= 1 and <= 400)
            span.FontSize = pixels;
        state.Open("span", span);
    }

    [GeneratedRegex("^<span style=\"(?:color:#(?<color>[0-9a-f]{6});)?(?:font-size:(?<size>[0-9]+(?:\\.[0-9]+)?)px;)?\">$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpanStyle();

    private static FlowDocument NewDocument() => new() { LineStackingStrategy = LineStackingStrategy.MaxHeight };

    private static Paragraph NewParagraph(string text = "") => new(new Run(text)) { Margin = new Thickness(0) };

    private sealed class InlineState(InlineCollection root)
    {
        private readonly Stack<(string Tag, Span Span)> stack = new();
        public InlineCollection Inlines => stack.TryPeek(out var current) ? current.Span.Inlines : root;

        public void AddText(string text)
        {
            if (text != "\u200b")
                Inlines.Add(new Run(text));
        }

        public void Open(string tag, Span span)
        {
            Inlines.Add(span);
            stack.Push((tag, span));
        }

        public void Close(string tag)
        {
            if (stack.TryPeek(out var current) && current.Tag == tag)
                stack.Pop();
        }
    }
}
