using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Inbox.Models;
using Inbox.UI.Shared;
using Markdig;
using Markdig.Extensions.Alerts;
using Markdig.Extensions.Emoji;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using static Microsoft.UI.Reactor.Factories;
using Inline = Microsoft.UI.Xaml.Documents.Inline;

namespace Inbox.UI.Detail;

/// <summary>Render GitHub text as native, selectable WinUI content without executing HTML or fetching images.</summary>
internal sealed class MarkdownBody : Component<(string Text, string Repository)>
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAutoLinks().UseTaskLists().UsePipeTables().UseAlertBlocks()
        .UseEmojiAndSmiley(EmojiMapping.DefaultEmojisOnlyMapping).Build();
    private static readonly Regex DetailsHeader = new(
        @"^<details(?<open>\s+open)?>\s*<summary>(?<label>.*?)</summary>$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.NonBacktracking);
    private static readonly Regex Tags = new("<[^>]*>", RegexOptions.NonBacktracking);

    public override Element Render() =>
        UseMemo(() => Blocks(Markdown.Parse(Props.Text, Pipeline)), Props);

    private Element Blocks(ContainerBlock container, bool isHeader = false)
    {
        var elements = new List<Element>();
        var groups = new Stack<(List<Element> Parent, string Title, bool Expanded)>();
        foreach (var block in container)
        {
            switch (block)
            {
                case Table table:
                    elements.Add(BuildTable(table));
                    break;
                case CodeBlock code:
                    elements.Add(CodePanel(code.Lines.ToString()));
                    break;
                case QuoteBlock quote:
                    var content = Blocks(quote);
                    if (quote is AlertBlock alert)
                    {
                        var kind = alert.Kind.ToString().ToLowerInvariant();
                        var label = System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(kind);
                        content = VStack(4, Body(label).SemiBold(), content);
                    }
                    elements.Add(Border(content).BorderBrush(Theme.ControlStrokeSecondary)
                        .BorderThickness(3, 0, 0, 0).Padding(12, 2));
                    break;
                case ListBlock list:
                    var number = int.TryParse(list.OrderedStart, out var start) ? start : 1;
                    foreach (var item in list.OfType<ListItemBlock>())
                    {
                        var bullet = list.IsOrdered ? $"{number++}." : "•";
                        elements.Add(Grid(columns: [GridSize.Auto, GridSize.Star(1)], rows: [GridSize.Auto],
                            Body(bullet).Margin(4, 0, 8, 0).Grid(0, 0), Blocks(item).Grid(0, 1)));
                    }
                    break;
                case ThematicBreakBlock:
                    elements.Add(Border(Empty()).Height(1).Background(Theme.DividerStroke));
                    break;
                case LeafBlock { Inline: { } inlines }:
                    var paragraph = Body("").IsTextSelectionEnabled().TextWrapping(TextWrapping.Wrap)
                        .Set(text =>
                        {
                            if (ReferenceEquals(text.Tag, inlines)) return;
                            text.Tag = inlines;
                            text.TextHighlighters.Clear();
                            text.Inlines.Clear();
                            Append(text.Inlines, inlines, Props.Repository);
                            EndLinkHitArea(text.Inlines);
                            StyleCode(text, null);
                        })
                        .OnMount(text => text.ActualThemeChanged += StyleCode)
                        .OnUnmount(text => text.ActualThemeChanged -= StyleCode);
                    if (block is HeadingBlock h)
                        paragraph = paragraph.SemiBold().FontSize(h.Level <= 2 ? 18 : 14);
                    else if (isHeader)
                        paragraph = paragraph.SemiBold();
                    elements.Add(paragraph);
                    break;
                case HtmlBlock html:
                    var raw = html.Lines.ToString().Trim();
                    var header = DetailsHeader.Match(raw);
                    if (header.Success)
                    {
                        groups.Push((elements, PlainText(header.Groups["label"].Value), header.Groups["open"].Success));
                        elements = [];
                    }
                    else if (raw.Equals("</details>", StringComparison.OrdinalIgnoreCase) && groups.TryPop(out var group))
                    {
                        group.Parent.Add(Expander(group.Title, VStack(8, elements.ToArray()), group.Expanded)
                            .HorizontalContentAlignment(HorizontalAlignment.Stretch)
                            .HAlign(HorizontalAlignment.Stretch));
                        elements = group.Parent;
                    }
                    else if (!raw.StartsWith("<!--", StringComparison.Ordinal) && PlainText(raw) is { Length: > 0 } text)
                    {
                        elements.Add(Body(text).IsTextSelectionEnabled().TextWrapping(TextWrapping.Wrap));
                    }
                    break;
            }
        }
        // Preserve all text if a comment contains an unclosed details block.
        while (groups.TryPop(out var open))
        {
            open.Parent.Add(Body(open.Title).SemiBold());
            open.Parent.AddRange(elements);
            elements = open.Parent;
        }
        return elements.Count == 0 ? Empty() : VStack(container is ListItemBlock ? 4 : 12, elements.ToArray());
    }

    private static string PlainText(string html) => WebUtility.HtmlDecode(Tags.Replace(html, "")).Trim();

    private Element BuildTable(Table table)
    {
        var cells = new List<Element>();
        var columns = table.ColumnDefinitions.Count;
        for (var row = 0; row < table.Count; row++)
        {
            if (table[row] is not TableRow line) continue;
            for (var col = 0; col < Math.Min(columns, line.Count); col++)
            {
                if (line[col] is not TableCell cell) continue;
                var content = Border(Blocks(cell, line.IsHeader)).Padding(10, 6)
                    .BorderBrush(Theme.CardStroke).BorderThickness(col == 0 ? 0 : 1, row == 0 ? 0 : 1, 0, 0);
                if (line.IsHeader) content = content.Background(Theme.SubtleFill);
                cells.Add(content.Grid(row, col));
            }
        }
        if (cells.Count == 0) return Empty();
        var grid = Grid(Enumerable.Repeat(GridSize.Star(1), columns).ToArray(),
            Enumerable.Repeat(GridSize.Auto, table.Count).ToArray(), cells.ToArray());
        return Border(grid).WithBorder(Theme.CardStroke, 1).CornerRadius(4);
    }

    private static Element CodePanel(string text)
    {
        var content = Body(text.TrimEnd()).FontFamily(InboxTheme.Monospace)
            .IsTextSelectionEnabled().TextWrapping(TextWrapping.NoWrap);
        return Border(ScrollViewer(content) with
            {
                HorizontalScrollMode = ScrollMode.Enabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollMode = ScrollMode.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            })
            .Background(Theme.SubtleFill).CornerRadius(InboxTheme.ControlCornerRadius).Padding(12);
    }

    // Keep inline code in the selectable paragraph. Highlighter ranges are
    // measured in UTF-16 across the rendered runs, not the Markdown source.
    private static void StyleCode(FrameworkElement element, object? _)
    {
        if (element is not TextBlock text) return;
        text.TextHighlighters.Clear();
        var offset = 0;
        TextHighlighter? spans = null;
        Visit(text.Inlines, false);
        if (spans != null) text.TextHighlighters.Add(spans);

        void Visit(InlineCollection runs, bool insideLink)
        {
            foreach (var inline in runs)
            {
                if (inline is Run run)
                {
                    if (!insideLink && run.FontFamily?.Source == InboxTheme.Monospace && run.Text.Length > 0)
                    {
                        var dark = text.ActualTheme == ElementTheme.Dark;
                        spans ??= new TextHighlighter
                        {
                            Background = ThemeRef.Resolve(Theme.SubtleFill.ResourceKey, dark) as Brush,
                            Foreground = ThemeRef.Resolve(Theme.PrimaryText.ResourceKey, dark) as Brush,
                        };
                        spans.Ranges.Add(new TextRange { StartIndex = offset, Length = run.Text.Length });
                    }
                    offset += run.Text.Length;
                }
                else if (inline is Span span) Visit(span.Inlines, insideLink || span is Hyperlink);
                else if (inline is LineBreak) offset++;
            }
        }
    }

    private static void Append(InlineCollection target, ContainerInline content, string? repository = null)
    {
        foreach (var node in content)
        {
            // Link labels and code spans have their own semantics. Only scan
            // plain text, including text inside bold and italic spans.
            if (node is LiteralInline plain)
            {
                var text = plain.Content.ToString();
                var pos = 0;
                foreach (var reference in repository == null ? [] : GitHubReference.Find(text, repository))
                {
                    if (reference.Index > pos) AppendLiteral(target, text[pos..reference.Index]);
                    target.Add(GitHubLinks.Prose(reference.Text, reference.Url));
                    pos = reference.Index + reference.Text.Length;
                }
                if (pos < text.Length) AppendLiteral(target, text[pos..]);
                continue;
            }
            Inline? inline = node switch
            {
                CodeInline code => new Run { Text = code.Content, FontFamily = new FontFamily(InboxTheme.Monospace) },
                HtmlEntityInline entity => new Run { Text = entity.Transcoded.ToString() },
                LineBreakInline => new LineBreak(),
                HtmlInline html when html.Tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase) => new LineBreak(),
                TaskList task => new Run { Text = task.Checked ? "☑ " : "☐ " },
                EmphasisInline emphasis => SpanWithChildren(emphasis.DelimiterCount > 1 ? new Bold() : new Italic(), emphasis, repository),
                AutolinkInline link => Link(link.Url, null),
                LinkInline { IsImage: true } image => new Run { Text = image.FirstChild?.ToString() ?? "Image" },
                LinkInline link => Link(link.Url, link),
                ContainerInline children => SpanWithChildren(new Span(), children, repository),
                _ => null,
            };
            if (inline is LineBreak) EndLinkHitArea(target);
            if (inline != null) target.Add(inline);
        }
    }

    // WinUI clips color glyphs when synthesizing bold. Keep joined emoji
    // and their modifiers in one normal-weight run inside emphasized text.
    private static void AppendLiteral(InlineCollection target, string text)
    {
        if (System.Text.Ascii.IsValid(text))
        {
            target.Add(new Run { Text = text });
            return;
        }
        var start = 0;
        for (var i = 0; i < text.Length;)
        {
            var length = StringInfo.GetNextTextElementLength(text, i);
            if (char.GetUnicodeCategory(text, i) == UnicodeCategory.OtherSymbol &&
                char.ConvertToUtf32(text, i) is >= 0x1F000 and <= 0x1FAFF or >= 0x2600 and <= 0x27BF)
            {
                if (i > start) target.Add(new Run { Text = text[start..i] });
                target.Add(new Run { Text = text.Substring(i, length), FontWeight = Microsoft.UI.Text.FontWeights.Normal });
                start = i + length;
            }
            i += length;
        }
        if (start < text.Length) target.Add(new Run { Text = text[start..] });
    }

    // WinUI maps clicks beyond the last character to that character. End
    // a linked line with a plain space so its blank tail won't navigate.
    // Empty runs and zero-width spaces are skipped during hit testing.
    private static void EndLinkHitArea(InlineCollection inlines)
    {
        var last = inlines.LastOrDefault();
        while (last is Span span && last is not Microsoft.UI.Xaml.Documents.Hyperlink)
            last = span.Inlines.LastOrDefault();
        if (last is Hyperlink) inlines.Add(new Run { Text = " " });
    }

    private static Span Link(string? address, ContainerInline? label)
    {
        Span span = Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
            ? new Hyperlink { NavigateUri = uri } : new Span();
        if (label?.FirstChild == null)
            span.Inlines.Add(new Run { Text = address ?? "" });
        else
            Append(span.Inlines, label);
        return span;
    }

    private static Span SpanWithChildren(Span span, ContainerInline children, string? repository)
    {
        Append(span.Inlines, children, repository);
        return span;
    }
}
