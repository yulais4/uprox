using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using MdBlock = Markdig.Syntax.Block;
using MdInline = Markdig.Syntax.Inlines.Inline;
using XInline = Microsoft.UI.Xaml.Documents.Inline;

namespace UProx.Controls;

/// <summary>
/// Renders Markdown (CommonMark plus tables, task lists, strikethrough and autolinks, as the PVE
/// web UI does for notes) into native WinUI elements. Raw HTML is shown as text, never executed.
/// </summary>
public static class MarkdownView
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseEmphasisExtras()
        .UseTaskLists()
        .UseAutoLinks()
        // Plain-text notes written before Markdown keep their line breaks.
        .UseSoftlineBreakAsHardlineBreak()
        .Build();

    /// <summary>
    /// Never throws: a block that cannot be rendered is shown as its source text, and if parsing
    /// itself fails the whole text is shown as is (notes are typed live in the editor preview).
    /// </summary>
    public static UIElement Render(string markdown)
    {
        markdown ??= "";
        try
        {
            var doc = Markdown.Parse(markdown, Pipeline);
            var panel = new StackPanel { Spacing = 8 };
            foreach (var b in doc)
            {
                try
                {
                    AddBlock(panel, b);
                }
                catch (Exception ex)
                {
                    UProx.Services.Log.Info($"Markdown block {b.GetType().Name}: {ex.Message}");
                    panel.Children.Add(PlainText(markdown.Substring(b.Span.Start, Math.Max(0, Math.Min(b.Span.Length, markdown.Length - b.Span.Start)))));
                }
            }
            return panel;
        }
        catch (Exception ex)
        {
            UProx.Services.Log.Info($"Markdown: {ex.Message}");
            return PlainText(markdown);
        }
    }

    private static TextBlock PlainText(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    /// <summary>The lines of a code or HTML block; an empty unclosed fence ("```") has none at all.</summary>
    private static string LinesOf(LeafBlock block) =>
        block.Lines.Lines is { } lines
            ? string.Join("\n", lines.Take(block.Lines.Count).Select(l => l.ToString()))
            : "";

    /// <summary>A style from Styles/Theme.xaml (its ThemeResource setters follow the element's theme).</summary>
    internal static Style St(string key) => (Style)Application.Current.Resources[key];

    private static FontFamily Mono => (FontFamily)Application.Current.Resources["MonoFontFamily"];

    private static void AddBlock(Panel panel, MdBlock block)
    {
        if (Build(block) is { } e) panel.Children.Add(e);
    }

    private static UIElement? Build(MdBlock block)
    {
        switch (block)
        {
            case HeadingBlock h:
            {
                var rtb = Rich(h.Inline);
                rtb.FontWeight = FontWeights.SemiBold;
                rtb.FontSize = h.Level switch { 1 => 22, 2 => 19, 3 => 16, _ => 14 };
                rtb.Margin = new Thickness(0, h.Level <= 2 ? 6 : 2, 0, 0);
                return rtb;
            }
            case ParagraphBlock p:
                return Rich(p.Inline);
            case ListBlock list:
                return BuildList(list);
            case QuoteBlock q:
            {
                var inner = new StackPanel { Spacing = 6 };
                foreach (var c in q) AddBlock(inner, c);
                return new Border { Style = St("MdQuoteStyle"), Child = inner };
            }
            case CodeBlock code:
            {
                var text = LinesOf(code);
                // ```bash, ```python ...: the first word after the fence names the language.
                var language = (code as FencedCodeBlock)?.Info?.Trim();
                var textBlock = new TextBlock { FontFamily = Mono, FontSize = 13 };
                CodeHighlighter.Fill(textBlock.Inlines, text, language);
                // The language name sits in its own small row above the code, never over it.
                var grid = new StackPanel { Spacing = 2 };
                if (!string.IsNullOrEmpty(language))
                    grid.Children.Add(new TextBlock
                    {
                        Style = St("TertiaryCaptionStyle"),
                        Text = language,
                        Margin = new Thickness(0, -4, -4, 0),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        IsHitTestVisible = false,
                    });
                grid.Children.Add(new ScrollViewer
                {
                    HorizontalScrollMode = ScrollMode.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = textBlock,
                });
                return new Border { Style = St("MdCodeBlockStyle"), Child = grid };
            }
            case ThematicBreakBlock:
                return new Rectangle { Style = St("MdRuleStyle") };
            case Table table:
                return BuildTable(table);
            case HtmlBlock html:
                return new TextBlock { Style = St("SecondaryTextStyle"), Text = LinesOf(html) };
            case LinkReferenceDefinitionGroup:
            case BlankLineBlock:
                return null;
            case ContainerBlock container:
            {
                var inner = new StackPanel { Spacing = 8 };
                foreach (var c in container) AddBlock(inner, c);
                return inner;
            }
            case LeafBlock leaf when leaf.Inline != null:
                return Rich(leaf.Inline);
            default:
                return null;
        }
    }

    private static UIElement BuildList(ListBlock list)
    {
        var panel = new StackPanel { Spacing = list.IsLoose ? 6 : 2 };
        var n = int.TryParse(list.OrderedStart, out var start) ? start : 1;
        foreach (var item in list.OfType<ListItemBlock>())
        {
            // A task list item shows its own check box instead of a bullet.
            var isTask = item.FirstOrDefault() is ParagraphBlock { Inline.FirstChild: TaskList };
            var marker = list.IsOrdered ? $"{n++}{list.OrderedDelimiter}" : isTask ? "" : "•";
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(list.IsOrdered ? 22 : isTask ? 0 : 14) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (marker.Length > 0)
                row.Children.Add(new TextBlock { Text = marker, HorizontalAlignment = list.IsOrdered ? HorizontalAlignment.Right : HorizontalAlignment.Center });
            var body = new StackPanel { Spacing = list.IsLoose ? 6 : 2 };
            foreach (var c in item) AddBlock(body, c);
            Grid.SetColumn(body, 1);
            row.Children.Add(body);
            panel.Children.Add(row);
        }
        return panel;
    }

    private static UIElement BuildTable(Table table)
    {
        var grid = new Grid();
        var cols = table.ColumnDefinitions.Count;
        for (var i = 0; i < cols; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var r = 0;
        foreach (var row in table.OfType<TableRow>())
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var c = 0;
            foreach (var cell in row.OfType<TableCell>())
            {
                if (c >= cols) break;
                var inner = new StackPanel();
                foreach (var b in cell) AddBlock(inner, b);
                if (row.IsHeader)
                    foreach (var rtb in inner.Children.OfType<RichTextBlock>()) rtb.FontWeight = FontWeights.SemiBold;
                var align = table.ColumnDefinitions[c].Alignment;
                inner.HorizontalAlignment = align switch
                {
                    TableColumnAlign.Center => HorizontalAlignment.Center,
                    TableColumnAlign.Right => HorizontalAlignment.Right,
                    _ => HorizontalAlignment.Left,
                };
                var border = new Border
                {
                    Style = St(row.IsHeader ? "MdHeaderCellStyle" : "MdCellStyle"),
                    BorderThickness = new Thickness(c == 0 ? 1 : 0, r == 0 ? 1 : 0, 1, 1),
                    Child = inner,
                };
                Grid.SetRow(border, r);
                Grid.SetColumn(border, c);
                Grid.SetColumnSpan(border, Math.Max(1, Math.Min(cell.ColumnSpan, cols - c)));
                grid.Children.Add(border);
                c += Math.Max(1, cell.ColumnSpan);
            }
            r++;
        }
        return new ScrollViewer
        {
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = grid,
        };
    }

    private static RichTextBlock Rich(ContainerInline? inlines)
    {
        var rtb = new RichTextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = false };
        var p = new Paragraph();
        if (inlines != null) AddInlines(p.Inlines, inlines);
        rtb.Blocks.Add(p);
        return rtb;
    }

    private static void AddInlines(InlineCollection target, ContainerInline container)
    {
        foreach (var inline in container) Add(target, inline);
    }

    private static void Add(InlineCollection target, MdInline inline)
    {
        switch (inline)
        {
            case LiteralInline lit:
                target.Add(new Run { Text = lit.Content.ToString() });
                break;
            case EmphasisInline em:
            {
                Span span = em.DelimiterChar == '~'
                    ? new Span { TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough }
                    : em.DelimiterCount >= 2 ? new Bold() : new Italic();
                AddInlines(span.Inlines, em);
                target.Add(span);
                break;
            }
            case CodeInline code:
                target.Add(new Run { Text = code.Content, FontFamily = Mono, Foreground = CodeHighlighter.InlineCodeBrush() });
                break;
            case TaskList task:
                // Checkbox / CheckboxComposite from the system icon font, in the text colour.
                target.Add(new Run { Text = task.Checked ? "\uE73A" : "\uE739", FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"], FontSize = 14 });
                target.Add(new Run { Text = "  " });
                break;
            case AutolinkInline auto:
                target.Add(Link(auto.IsEmail ? "mailto:" + auto.Url : auto.Url, auto.Url));
                break;
            case LinkInline link when link.IsImage:
            {
                // Images are not loaded from notes; show the alt text as a link instead.
                var alt = new Span();
                AddInlines(alt.Inlines, link);
                var text = string.Concat(alt.Inlines.OfType<Run>().Select(x => x.Text));
                target.Add(Link(link.Url, text.Length > 0 ? text : link.Url ?? ""));
                break;
            }
            case LinkInline link:
            {
                var h = MakeHyperlink(link.Url);
                if (h is null)
                {
                    AddInlines(target, link);
                    break;
                }
                AddInlines(h.Inlines, link);
                target.Add(h);
                break;
            }
            case LineBreakInline:
                target.Add(new LineBreak());
                break;
            case HtmlEntityInline entity:
                target.Add(new Run { Text = entity.Transcoded.ToString() });
                break;
            case HtmlInline html:
                if (html.Tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase)) target.Add(new LineBreak());
                break;
            case ContainerInline c:
                AddInlines(target, c);
                break;
        }
    }

    private static XInline Link(string? url, string text)
    {
        var h = MakeHyperlink(url);
        if (h is null) return new Run { Text = text };
        h.Inlines.Add(new Run { Text = text });
        return h;
    }

    /// <summary>Only web and mail links are followed; anything else stays plain text.</summary>
    private static Hyperlink? MakeHyperlink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme is not ("http" or "https" or "mailto")) return null;
        return new Hyperlink { NavigateUri = uri };
    }
}
