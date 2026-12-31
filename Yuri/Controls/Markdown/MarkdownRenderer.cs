using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Yuri.Styles;
using MarkdigMarkdown = Markdig.Markdown;
using MarkdownInline = Markdig.Syntax.Inlines.Inline;

namespace Yuri.Controls.Markdown;

internal sealed class MarkdownRenderContext
{
    public MarkdownRenderContext(
        IBrush foreground,
        double fontSize,
        IBrush? selectionBrush = null,
        IBrush? selectionForegroundBrush = null)
    {
        Foreground = foreground;
        FontSize = fontSize;
        SelectionBrush = selectionBrush ?? AppTheme.AccentBrush;
        SelectionForegroundBrush = selectionForegroundBrush ?? AppTheme.AccentForeground;
    }

    public IBrush Foreground { get; }

    public double FontSize { get; }

    public IBrush SelectionBrush { get; }

    public IBrush SelectionForegroundBrush { get; }
}

internal sealed class MarkdownRenderer
{
    public const string NoneKind = "none";

    private readonly MarkdownRenderContext _context;

    public MarkdownRenderer(MarkdownRenderContext context)
    {
        _context = context;
    }

    public static string GetBlockKind(Block block)
    {
        return block switch
        {
            ParagraphBlock => "p",
            HeadingBlock => "h",
            CodeBlock => "code",
            QuoteBlock => "quote",
            ListBlock => "list",
            Table => "table",
            ThematicBreakBlock => "hr",
            HtmlBlock => "html",
            LinkReferenceDefinitionGroup or BlankLineBlock => NoneKind,
            _ => "other"
        };
    }

    public static string GetBlockSignature(Block block)
    {
        return $"{GetBlockKind(block)}:{block.Span.Start}:{block.Span.End}";
    }

    public Control CreateBlock(Block block, out Action<Block>? update)
    {
        switch (block)
        {
            case HeadingBlock heading:
            {
                var fontSize = GetHeadingFontSize(heading.Level);
                var textBlock = CreateTextBlock(fontSize, FontWeight.SemiBold);
                SetInlines(textBlock, heading.Inline, fontSize, FontWeight.SemiBold);
                update = b =>
                {
                    var h = (HeadingBlock)b;
                    var size = GetHeadingFontSize(h.Level);
                    textBlock.FontSize = size;
                    SetInlines(textBlock, h.Inline, size, FontWeight.SemiBold);
                };
                return textBlock;
            }
            case ParagraphBlock paragraph:
            {
                var textBlock = CreateTextBlock(_context.FontSize, FontWeight.Normal);
                SetInlines(textBlock, paragraph.Inline, _context.FontSize, FontWeight.Normal);
                update = b =>
                {
                    var p = (ParagraphBlock)b;
                    SetInlines(textBlock, p.Inline, _context.FontSize, FontWeight.Normal);
                };
                return textBlock;
            }
            case CodeBlock codeBlock:
            {
                var (language, code) = ExtractCode(codeBlock);
                var control = new CodeBlockControl(language, code, Math.Max(AppTheme.FontSizeSecondary, _context.FontSize - 1));
                update = b =>
                {
                    var (newLanguage, newCode) = ExtractCode(b);
                    control.SetCode(newLanguage, newCode);
                };
                return control;
            }
            case QuoteBlock quoteBlock:
            {
                var innerPanel = new StackPanel { Spacing = 4 };
                var innerRenderer = new BlockListRenderer(this, innerPanel);
                innerRenderer.Update(quoteBlock);
                var border = new Border
                {
                    Background = AppTheme.BlockquoteBackground,
                    BorderBrush = AppTheme.AccentBrush,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 6),
                    Child = innerPanel
                };
                update = b => innerRenderer.Update((QuoteBlock)b);
                return border;
            }
            case ListBlock listBlock:
            {
                var listPanel = new StackPanel { Spacing = 4 };
                RenderListInto(listPanel, listBlock);
                update = b => RenderListInto(listPanel, (ListBlock)b);
                return listPanel;
            }
            case Table table:
            {
                var tableControl = CreateTableControl(table, out var updateTable);
                update = b => updateTable((Table)b);
                return tableControl;
            }
            case ThematicBreakBlock:
            {
                update = null;
                return new Border
                {
                    Height = 1,
                    Background = AppTheme.BorderBrush,
                    Margin = new Thickness(0, 6),
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
            }
            case HtmlBlock htmlBlock:
            {
                var textBlock = CreateRawTextBlock(GetLeafText(htmlBlock));
                update = b => textBlock.Text = GetLeafText((LeafBlock)b);
                return textBlock;
            }
            case LeafBlock leafBlock:
            {
                var textBlock = CreateRawTextBlock(GetLeafText(leafBlock));
                update = b => textBlock.Text = GetLeafText((LeafBlock)b);
                return textBlock;
            }
            default:
            {
                update = null;
                return CreateRawTextBlock(block.ToString() ?? "");
            }
        }
    }

    private SelectableTextBlock CreateTextBlock(double fontSize, FontWeight weight)
    {
        return new SelectableTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = _context.Foreground,
            FontSize = fontSize,
            FontWeight = weight,
            SelectionBrush = _context.SelectionBrush,
            SelectionForegroundBrush = _context.SelectionForegroundBrush
        };
    }

    private SelectableTextBlock CreateRawTextBlock(string text)
    {
        return new SelectableTextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Foreground = _context.Foreground,
            FontSize = _context.FontSize,
            SelectionBrush = _context.SelectionBrush,
            SelectionForegroundBrush = _context.SelectionForegroundBrush
        };
    }

    private double GetHeadingFontSize(int level)
    {
        return level switch
        {
            1 => _context.FontSize + 8,
            2 => _context.FontSize + 5,
            3 => _context.FontSize + 2,
            _ => _context.FontSize + 1
        };
    }

    private void SetInlines(
        SelectableTextBlock target,
        ContainerInline? container,
        double fontSize,
        FontWeight baseWeight)
    {
        var inlines = new InlineCollection();
        if (container is not null)
            AppendInlines(inlines, container, new InlineStyle(false, false, false, fontSize, baseWeight));
        target.Inlines = inlines;
        AutomationProperties.SetName(target, GetPlainText(container));
    }

    private void AppendInlines(InlineCollection target, ContainerInline container, InlineStyle style)
    {
        for (MarkdownInline? inline = container.FirstChild; inline is not null; inline = inline.NextSibling)
            AppendInline(target, inline, style);
    }

    private void AppendInline(InlineCollection target, MarkdownInline inline, InlineStyle style)
    {
        switch (inline)
        {
            case LiteralInline literal:
                target.Add(CreateRun(literal.Content.ToString(), style));
                break;
            case EmphasisInline emphasis:
            {
                var bold = style.Bold;
                var italic = style.Italic;
                var strike = style.Strike;
                if (emphasis.DelimiterChar == '~')
                {
                    if (emphasis.DelimiterCount >= 2)
                        strike = true;
                }
                else
                {
                    if (emphasis.DelimiterCount >= 2)
                        bold = true;
                    if ((emphasis.DelimiterCount & 1) == 1)
                        italic = true;
                }

                AppendInlines(target, emphasis, style with { Bold = bold, Italic = italic, Strike = strike });
                break;
            }
            case CodeInline code:
                target.Add(CreateInlineCode(code.Content ?? "", style));
                break;
            case LinkInline link:
                if (link.IsImage)
                {
                    var alt = GetPlainText(link);
                    if (string.IsNullOrEmpty(alt))
                        alt = link.Url ?? "";
                    target.Add(CreateRun(alt, style));
                }
                else
                {
                    AppendLink(target, GetPlainText(link), link.Url ?? "", style);
                }
                break;
            case AutolinkInline autolink:
            {
                var url = autolink.Url ?? "";
                if (autolink.IsEmail && !url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                    url = "mailto:" + url;
                AppendLink(target, autolink.Url ?? "", url, style);
                break;
            }
            case LineBreakInline lineBreak:
                if (lineBreak.IsHard)
                    target.Add(new LineBreak());
                else
                    target.Add(CreateRun(" ", style));
                break;
            case HtmlEntityInline entity:
                target.Add(CreateRun(entity.Transcoded.ToString(), style));
                break;
            case HtmlInline html:
                target.Add(CreateRun(html.Tag, style));
                break;
            case ContainerInline container:
                AppendInlines(target, container, style);
                break;
            default:
                target.Add(CreateRun(inline.ToString() ?? "", style));
                break;
        }
    }

    private static Run CreateRun(string text, InlineStyle style)
    {
        var run = new Run(text)
        {
            FontWeight = style.Bold ? FontWeight.Bold : style.BaseWeight,
            FontStyle = style.Italic ? FontStyle.Italic : FontStyle.Normal
        };
        if (style.Strike)
            run.TextDecorations = TextDecorations.Strikethrough;
        return run;
    }

    private InlineUIContainer CreateInlineCode(string code, InlineStyle style)
    {
        var fontSize = Math.Max(AppTheme.FontSizeSmall, style.FontSize - 1);
        var textBlock = new SelectableTextBlock
        {
            Text = code,
            FontFamily = AppTheme.CodeFontFamily,
            FontSize = fontSize,
            Foreground = _context.Foreground,
            TextWrapping = TextWrapping.NoWrap,
            SelectionBrush = _context.SelectionBrush,
            SelectionForegroundBrush = _context.SelectionForegroundBrush,
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(textBlock, code);

        var border = new Border
        {
            Background = AppTheme.InlineCodeBackground,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4, 1),
            Margin = new Thickness(1, 0, 1, 0),
            Child = textBlock,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left
        };

        return new InlineUIContainer
        {
            Child = border,
            BaselineAlignment = BaselineAlignment.TextBottom
        };
    }

    private void AppendLink(InlineCollection target, string label, string url, InlineStyle style)
    {
        var display = string.IsNullOrEmpty(label) ? url : label;
        if (string.IsNullOrEmpty(url))
        {
            target.Add(CreateRun(display, style));
            return;
        }

        var labelBlock = new TextBlock
        {
            Text = display,
            Foreground = AppTheme.LinkBrush,
            FontSize = style.FontSize,
            FontWeight = style.Bold ? FontWeight.Bold : style.BaseWeight,
            FontStyle = style.Italic ? FontStyle.Italic : FontStyle.Normal,
            TextDecorations = CreateLinkDecorations(style.Strike)
        };

        var link = new HyperlinkButton
        {
            Content = labelBlock,
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        link.Resources["ButtonBackground"] = Brushes.Transparent;
        link.Resources["ButtonBackgroundPointerOver"] = Brushes.Transparent;
        link.Resources["ButtonBackgroundPressed"] = Brushes.Transparent;
        link.Resources["ButtonBorderBrush"] = Brushes.Transparent;
        link.Resources["ButtonBorderBrushPointerOver"] = Brushes.Transparent;
        link.Resources["ButtonBorderBrushPressed"] = Brushes.Transparent;
        AutomationProperties.SetName(link, display);
        ToolTip.SetTip(link, url);
        link.PointerEntered += (_, _) => labelBlock.Foreground = AppTheme.LinkHoverBrush;
        link.PointerExited += (_, _) => labelBlock.Foreground = AppTheme.LinkBrush;

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsAllowedUriScheme(uri))
        {
            link.Click += async (_, _) =>
            {
                try
                {
                    var topLevel = TopLevel.GetTopLevel(link);
                    if (topLevel?.Launcher is { } launcher)
                        await launcher.LaunchUriAsync(uri);
                }
                catch
                {
                    // Игнорируем ошибки запуска внешней ссылки.
                }
            };
        }

        target.Add(new InlineUIContainer
        {
            Child = link,
            BaselineAlignment = BaselineAlignment.TextBottom
        });
    }

    private static TextDecorationCollection CreateLinkDecorations(bool strike)
    {
        var decorations = new TextDecorationCollection
        {
            new TextDecoration { Location = TextDecorationLocation.Underline }
        };
        if (strike)
            decorations.Add(new TextDecoration { Location = TextDecorationLocation.Strikethrough });
        return decorations;
    }

    private static bool IsAllowedUriScheme(Uri uri)
    {
        return uri.Scheme == Uri.UriSchemeHttp
            || uri.Scheme == Uri.UriSchemeHttps
            || uri.Scheme == Uri.UriSchemeMailto;
    }

    private Control CreateTableControl(Table table, out Action<Table> update)
    {
        var grid = new Grid();
        var scrollViewer = new HorizontalWheelScrollViewer
        {
            Content = grid,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top
        };
        scrollViewer.ReserveHorizontalScrollbarInset(grid);
        AutomationProperties.SetAutomationId(scrollViewer, "Markdown.Table.Scroll");

        var border = new Border
        {
            Background = AppTheme.InputBackground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Child = scrollViewer
        };
        AutomationProperties.SetAutomationId(border, "Markdown.Table");

        RenderTableInto(grid, table);
        update = newTable => RenderTableInto(grid, newTable);
        return border;
    }

    private void RenderTableInto(Grid grid, Table table)
    {
        grid.Children.Clear();
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();

        var rows = table.OfType<TableRow>().ToList();
        if (rows.Count == 0) return;

        var columnCount = table.ColumnDefinitions.Count;
        foreach (var row in rows)
        {
            var columnsInRow = 0;
            foreach (var cell in row.OfType<TableCell>())
                columnsInRow += Math.Max(1, cell.ColumnSpan);
            if (columnsInRow > columnCount)
                columnCount = columnsInRow;
        }

        if (columnCount <= 0) return;

        for (var column = 0; column < columnCount; column++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        for (var row = 0; row < rows.Count; row++)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            var columnIndex = 0;
            foreach (var cell in row.OfType<TableCell>())
            {
                var span = Math.Max(1, cell.ColumnSpan);
                if (columnIndex >= columnCount) break;
                if (columnIndex + span > columnCount)
                    span = columnCount - columnIndex;

                var cellControl = CreateTableCellControl(
                    cell,
                    table,
                    isHeader: row.IsHeader,
                    rowIndex,
                    rows.Count,
                    columnIndex,
                    span,
                    columnCount);
                Grid.SetRow(cellControl, rowIndex);
                Grid.SetColumn(cellControl, columnIndex);
                Grid.SetColumnSpan(cellControl, span);
                grid.Children.Add(cellControl);
                columnIndex += span;
            }
        }
    }

    private Control CreateTableCellControl(
        TableCell cell,
        Table table,
        bool isHeader,
        int rowIndex,
        int rowCount,
        int columnIndex,
        int columnSpan,
        int columnCount)
    {
        var weight = isHeader ? FontWeight.SemiBold : FontWeight.Normal;
        var textBlock = new SelectableTextBlock
        {
            TextWrapping = TextWrapping.NoWrap,
            Foreground = isHeader ? AppTheme.Foreground : _context.Foreground,
            FontSize = _context.FontSize,
            FontWeight = weight,
            TextAlignment = GetColumnTextAlignment(table, columnIndex),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            SelectionBrush = _context.SelectionBrush,
            SelectionForegroundBrush = _context.SelectionForegroundBrush
        };
        SetTableCellContent(textBlock, cell, weight);

        var isLastColumn = columnIndex + columnSpan >= columnCount;
        var isLastRow = rowIndex == rowCount - 1;
        var background = isHeader
            ? AppTheme.SurfaceBackground
            : rowIndex % 2 == 0
                ? AppTheme.InputBackground
                : AppTheme.CodeBlockBackground;
        var cellBorder = new Border
        {
            Background = background,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(0, 0, isLastColumn ? 0 : 1, isLastRow ? 0 : 1),
            Padding = new Thickness(8, 5),
            MinWidth = 40,
            Child = textBlock
        };
        AutomationProperties.SetAutomationId(cellBorder, "Markdown.Table.Cell");
        return cellBorder;
    }

    private static TextAlignment GetColumnTextAlignment(Table table, int columnIndex)
    {
        if (columnIndex < 0 || columnIndex >= table.ColumnDefinitions.Count)
            return TextAlignment.Left;

        return table.ColumnDefinitions[columnIndex].Alignment switch
        {
            TableColumnAlign.Center => TextAlignment.Center,
            TableColumnAlign.Right => TextAlignment.Right,
            _ => TextAlignment.Left
        };
    }

    private void SetTableCellContent(SelectableTextBlock target, TableCell cell, FontWeight weight)
    {
        var paragraphs = cell.OfType<ParagraphBlock>().ToList();
        if (paragraphs.Count == 1)
        {
            SetInlines(target, paragraphs[0].Inline, _context.FontSize, weight);
            return;
        }

        if (paragraphs.Count > 1)
        {
            target.Text = string.Join(" ", paragraphs.Select(paragraph => GetPlainText(paragraph.Inline)));
            AutomationProperties.SetName(target, target.Text);
            return;
        }

        var leaf = cell.OfType<LeafBlock>().FirstOrDefault();
        target.Text = leaf is null ? "" : GetLeafText(leaf);
        AutomationProperties.SetName(target, target.Text);
    }

    private void RenderListInto(StackPanel panel, ListBlock list)
    {
        panel.Children.Clear();

        var ordered = list.IsOrdered;
        var index = 1;
        if (ordered && int.TryParse(list.OrderedStart, out var start))
            index = start;

        foreach (var child in list)
        {
            if (child is not ListItemBlock item)
                continue;

            var marker = new TextBlock
            {
                Text = ordered ? $"{index}." : "•",
                Foreground = _context.Foreground,
                FontSize = _context.FontSize,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Right,
                MinWidth = ordered ? 20 : 14,
                TextAlignment = ordered ? TextAlignment.Right : TextAlignment.Left
            };
            if (ordered)
                index++;

            var itemContent = new StackPanel { Spacing = 2 };
            foreach (var itemChild in item)
            {
                if (GetBlockKind(itemChild) == NoneKind)
                    continue;
                itemContent.Children.Add(CreateBlock(itemChild, out _));
            }

            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = 6
            };
            Grid.SetColumn(marker, 0);
            Grid.SetColumn(itemContent, 1);
            row.Children.Add(marker);
            row.Children.Add(itemContent);
            panel.Children.Add(row);
        }
    }

    private static (string Language, string Code) ExtractCode(Block block)
    {
        var language = block is FencedCodeBlock fenced ? fenced.Info ?? "" : "";
        var code = block is LeafBlock leaf ? GetLeafText(leaf) : "";
        return (language, code);
    }

    private static string GetLeafText(LeafBlock leaf)
    {
        var lines = leaf.Lines;
        var count = lines.Count;
        if (count == 0) return "";

        var sb = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
                sb.Append('\n');
            sb.Append(lines.Lines[i].Slice.ToString());
        }

        return sb.ToString();
    }

    private static string GetPlainText(ContainerInline? container)
    {
        if (container is null) return "";
        var sb = new StringBuilder();
        for (MarkdownInline? inline = container.FirstChild; inline is not null; inline = inline.NextSibling)
            AppendPlainText(sb, inline);
        return sb.ToString();
    }

    private static void AppendPlainText(StringBuilder sb, MarkdownInline inline)
    {
        switch (inline)
        {
            case LiteralInline literal:
                sb.Append(literal.Content.ToString());
                break;
            case CodeInline code:
                sb.Append(code.Content);
                break;
            case HtmlEntityInline entity:
                sb.Append(entity.Transcoded.ToString());
                break;
            case HtmlInline html:
                sb.Append(html.Tag);
                break;
            case LineBreakInline:
                sb.Append('\n');
                break;
            case AutolinkInline autolink:
                sb.Append(autolink.Url);
                break;
            case LinkInline link:
                if (link.IsImage)
                {
                    var alt = GetPlainText(link);
                    sb.Append(string.IsNullOrEmpty(alt) ? link.Url : alt);
                }
                else
                {
                    var label = GetPlainText(link);
                    if (!string.IsNullOrEmpty(label))
                        sb.Append(label);
                    else
                        sb.Append(link.Url);
                }
                break;
            case ContainerInline container:
                for (MarkdownInline? child = container.FirstChild; child is not null; child = child.NextSibling)
                    AppendPlainText(sb, child);
                break;
            default:
                sb.Append(inline.ToString());
                break;
        }
    }

    private readonly record struct InlineStyle(
        bool Bold,
        bool Italic,
        bool Strike,
        double FontSize,
        FontWeight BaseWeight);
}

internal sealed class BlockListRenderer
{
    private readonly MarkdownRenderer _renderer;
    private readonly StackPanel _panel;
    private readonly List<Entry> _entries = new();

    public BlockListRenderer(MarkdownRenderer renderer, StackPanel panel)
    {
        _renderer = renderer;
        _panel = panel;
    }

    public void Update(IEnumerable<Block> blocks)
    {
        var newBlocks = new List<Block>();
        foreach (var block in blocks)
        {
            if (MarkdownRenderer.GetBlockKind(block) == MarkdownRenderer.NoneKind)
                continue;
            newBlocks.Add(block);
        }

        var i = 0;
        for (; i < newBlocks.Count && i < _entries.Count; i++)
        {
            var block = newBlocks[i];
            var kind = MarkdownRenderer.GetBlockKind(block);
            var signature = MarkdownRenderer.GetBlockSignature(block);
            if (_entries[i].Kind != kind)
                break;

            if (_entries[i].Signature != signature)
            {
                _entries[i].Update?.Invoke(block);
                _entries[i].Signature = signature;
            }
        }

        if (i < _entries.Count)
        {
            for (var j = _entries.Count - 1; j >= i; j--)
            {
                _panel.Children.Remove(_entries[j].Control);
                _entries.RemoveAt(j);
            }
        }

        for (; i < newBlocks.Count; i++)
        {
            var block = newBlocks[i];
            var kind = MarkdownRenderer.GetBlockKind(block);
            var signature = MarkdownRenderer.GetBlockSignature(block);
            var control = _renderer.CreateBlock(block, out var update);
            _entries.Add(new Entry(kind, signature, control, update));
            _panel.Children.Add(control);
        }
    }

    public void Reset()
    {
        _entries.Clear();
        _panel.Children.Clear();
    }

    private sealed class Entry
    {
        public Entry(string kind, string signature, Control control, Action<Block>? update)
        {
            Kind = kind;
            Signature = signature;
            Control = control;
            Update = update;
        }

        public string Kind { get; }

        public string Signature { get; set; }

        public Control Control { get; }

        public Action<Block>? Update { get; }
    }
}
