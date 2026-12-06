// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using MdBlock = Markdig.Syntax.Block;
using MdInline = Markdig.Syntax.Inlines.Inline;
using XamlBlockInline = Microsoft.UI.Xaml.Documents.Inline;

namespace PackagePilot.App.Services;

/// <summary>
/// Renders Markdown (parsed by Markdig) as native WinUI elements styled with the app's Fluent theme resources:
/// headings with screen-reader heading levels, paragraphs, lists, pipe tables, code blocks, quotes and links.
/// Raw HTML is never rendered. Links are only made clickable when <paramref name="canOpenLink"/> allows it.
/// </summary>
public sealed class MarkdownRenderer(Func<string, bool> canOpenLink, Action<string> openLink)
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .DisableHtml()
        .Build();

    private static readonly FontFamily Monospace = new("Cascadia Mono, Consolas");

    // The theme of the current Render call. Rendering only happens on the UI thread.
    [ThreadStatic]
    private static ElementTheme t_theme;

    /// <summary>Renders Markdown with brushes for <paramref name="theme"/> (the hosting page's ActualTheme).</summary>
    public IReadOnlyList<UIElement> Render(string markdown, ElementTheme theme)
    {
        var document = Markdown.Parse(markdown ?? string.Empty, Pipeline);
        t_theme = theme;
        return document.Select(RenderBlock).OfType<UIElement>().ToList();
    }

    /// <summary>Plain-text documents (LICENSE, NOTICE): shown in a readable monospace layout.</summary>
    public static UIElement RenderPlainText(string text) => new TextBlock
    {
        Text = text.Replace("\f", string.Empty, StringComparison.Ordinal),
        FontFamily = Monospace,
        FontSize = 13,
        LineHeight = 20,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
    };

    private UIElement? RenderBlock(MdBlock block) => block switch
    {
        HeadingBlock heading => RenderHeading(heading),
        ParagraphBlock paragraph => RenderParagraph(paragraph),
        ListBlock list => RenderList(list),
        Table table => RenderTable(table),
        CodeBlock code => RenderCode(code),
        QuoteBlock quote => RenderQuote(quote),
        ThematicBreakBlock => new Border
        {
            Height = 1,
            Margin = new Thickness(0, 12, 0, 12),
            Background = Brush("DividerStrokeColorDefaultBrush"),
        },
        ContainerBlock container => Stack(container.Select(RenderBlock).OfType<UIElement>(), 8),
        _ => null,
    };

    private TextBlock RenderHeading(HeadingBlock heading)
    {
        var (style, top, level) = heading.Level switch
        {
            1 => ("TitleTextBlockStyle", 0.0, AutomationHeadingLevel.Level1),
            2 => ("SubtitleTextBlockStyle", 20.0, AutomationHeadingLevel.Level2),
            3 => ("BodyStrongTextBlockStyle", 12.0, AutomationHeadingLevel.Level3),
            _ => ("BodyStrongTextBlockStyle", 8.0, AutomationHeadingLevel.Level4),
        };

        var text = new TextBlock
        {
            Style = (Style)Application.Current.Resources[style],
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Margin = new Thickness(0, top, 0, 0),
        };
        if (heading.Level == 3)
        {
            text.FontSize = 16;
        }

        AutomationProperties.SetHeadingLevel(text, level);
        AddInlines(text.Inlines, heading.Inline);
        return text;
    }

    private TextBlock RenderParagraph(LeafBlock paragraph)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, LineHeight = 22 };
        AddInlines(text.Inlines, paragraph.Inline);
        return text;
    }

    private StackPanel RenderList(ListBlock list)
    {
        var panel = new StackPanel { Spacing = 4 };
        var number = int.TryParse(list.OrderedStart, out var start) ? start : 1;
        foreach (var item in list.OfType<ListItemBlock>())
        {
            var marker = new TextBlock
            {
                Text = list.IsOrdered ? $"{number++}." : "•",
                Foreground = Brush("TextFillColorSecondaryBrush"),
                MinWidth = list.IsOrdered ? 22 : 14,
            };
            var content = Stack(item.Select(RenderBlock).OfType<UIElement>(), 4);
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(content, 1);
            row.Children.Add(marker);
            row.Children.Add(content);
            panel.Children.Add(row);
        }

        panel.Margin = new Thickness(4, 0, 0, 0);
        return panel;
    }

    private Border RenderTable(Table table)
    {
        var grid = new Grid();
        var rows = table.OfType<TableRow>().ToList();
        var columnCount = rows.Count == 0 ? 0 : rows.Max(r => r.Count);

        // Size columns by their longest text so wide descriptive columns get more room; everything wraps.
        for (var c = 0; c < columnCount; c++)
        {
            var weight = rows.Select(r => c < r.Count ? CellText((TableCell)r[c]).Length : 0).DefaultIfEmpty(1).Max();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Clamp(weight, 6, 60), GridUnitType.Star) });
        }

        for (var r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var row = rows[r];
            for (var c = 0; c < row.Count; c++)
            {
                var cell = (TableCell)row[c];
                var text = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 13 };
                foreach (var paragraph in cell.OfType<LeafBlock>())
                {
                    AddInlines(text.Inlines, paragraph.Inline);
                }

                if (row.IsHeader)
                {
                    text.FontWeight = FontWeights.SemiBold;
                }

                var border = new Border
                {
                    Child = text,
                    Padding = new Thickness(10, 6, 10, 6),
                    BorderBrush = Brush("ControlStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(0, 0, c < columnCount - 1 ? 1 : 0, r < rows.Count - 1 ? 1 : 0),
                    Background = row.IsHeader ? Brush("SubtleFillColorSecondaryBrush") : null,
                };
                Grid.SetRow(border, r);
                Grid.SetColumn(border, c);
                grid.Children.Add(border);
            }
        }

        return new Border
        {
            Child = grid,
            BorderBrush = Brush("ControlStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = (CornerRadius)Application.Current.Resources["ControlCornerRadius"],
            Margin = new Thickness(0, 4, 0, 4),
        };
    }

    private static Border RenderCode(CodeBlock code)
    {
        var text = string.Join("\n", code.Lines.Lines.Take(code.Lines.Count).Select(l => l.ToString()));
        return new Border
        {
            Background = Brush("SubtleFillColorSecondaryBrush"),
            CornerRadius = (CornerRadius)Application.Current.Resources["ControlCornerRadius"],
            Padding = new Thickness(12, 10, 12, 10),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollMode = ScrollMode.Auto,
                Content = new TextBlock { Text = text, FontFamily = Monospace, FontSize = 12, IsTextSelectionEnabled = true },
            },
        };
    }

    private Border RenderQuote(QuoteBlock quote) => new()
    {
        BorderBrush = Brush("AccentFillColorDefaultBrush"),
        BorderThickness = new Thickness(3, 0, 0, 0),
        Padding = new Thickness(12, 4, 0, 4),
        Child = Stack(quote.Select(RenderBlock).OfType<UIElement>(), 6),
    };

    private void AddInlines(InlineCollection target, ContainerInline? container)
    {
        if (container is null)
        {
            return;
        }

        foreach (var inline in container)
        {
            var rendered = RenderInline(inline);
            if (rendered is not null)
            {
                target.Add(rendered);
            }
        }
    }

    private XamlBlockInline? RenderInline(MdInline inline)
    {
        switch (inline)
        {
            case LiteralInline literal:
                return new Run { Text = literal.Content.ToString() };

            case CodeInline code:
                return new Run { Text = code.Content, FontFamily = Monospace, FontSize = 13 };

            case LineBreakInline lineBreak:
                return lineBreak.IsHard ? new LineBreak() : new Run { Text = " " };

            case HtmlEntityInline entity:
                return new Run { Text = entity.Transcoded.ToString() };

            case AutolinkInline autolink:
                return Link(autolink.Url, new Run { Text = autolink.Url });

            case LinkInline link when !link.IsImage:
            {
                var span = new Span();
                AddInlines(span.Inlines, link);
                return Link(link.Url ?? string.Empty, span);
            }

            case LinkInline image:
            {
                var span = new Span();
                AddInlines(span.Inlines, image);
                return span;
            }

            case EmphasisInline emphasis:
            {
                Span span = emphasis.DelimiterCount >= 2 ? new Bold() : new Italic();
                AddInlines(span.Inlines, emphasis);
                return span;
            }

            case ContainerInline other:
            {
                var span = new Span();
                AddInlines(span.Inlines, other);
                return span;
            }

            default:
                return null;
        }
    }

    private XamlBlockInline Link(string url, XamlBlockInline content)
    {
        if (!canOpenLink(url))
        {
            // Not shipped with the app (for example a repository-only document): show the text, not a dead link.
            return content;
        }

        var hyperlink = new Hyperlink();
        hyperlink.Inlines.Add(content);
        hyperlink.Click += (_, _) => openLink(url);
        ToolTipService.SetToolTip(hyperlink, url);
        return hyperlink;
    }

    private static string CellText(TableCell cell) =>
        string.Concat(cell.Descendants<LiteralInline>().Select(l => l.Content.ToString()))
        + string.Concat(cell.Descendants<CodeInline>().Select(c => c.Content));

    private static StackPanel Stack(IEnumerable<UIElement> children, double spacing)
    {
        var panel = new StackPanel { Spacing = spacing };
        foreach (var child in children)
        {
            panel.Children.Add(child);
        }

        return panel;
    }

    private static Brush Brush(string key) => ThemeResources.Brush(key, t_theme);
}
