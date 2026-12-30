using System;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Markdig;
using Markdig.Syntax;
using Yuri.Styles;
using MarkdigMarkdown = Markdig.Markdown;

namespace Yuri.Controls.Markdown;

public sealed class MarkdownView : UserControl
{
    private static readonly TimeSpan RenderThrottle = TimeSpan.FromMilliseconds(70);
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseEmphasisExtras()
        .UseAutoLinks()
        .Build();

    private readonly StackPanel _root;
    private readonly BlockListRenderer _blocks;
    private readonly DispatcherTimer _throttleTimer;
    private readonly MarkdownRenderContext _context;
    private string _pending = "";
    private string _rendered = "";
    private bool _hasPending;
    private SelectableTextBlock? _fallback;

    public MarkdownView(
        IBrush? foreground = null,
        double fontSize = 14,
        IBrush? selectionBrush = null,
        IBrush? selectionForegroundBrush = null)
    {
        _context = new MarkdownRenderContext(
            foreground ?? AppTheme.Foreground,
            fontSize,
            selectionBrush,
            selectionForegroundBrush);

        _root = new StackPanel { Spacing = 6 };
        AutomationProperties.SetAutomationId(_root, "Markdown.Root");
        _blocks = new BlockListRenderer(new MarkdownRenderer(_context), _root);
        Content = _root;

        _throttleTimer = new DispatcherTimer { Interval = RenderThrottle };
        _throttleTimer.Tick += (_, _) =>
        {
            _throttleTimer.Stop();
            RenderPending();
        };
        DetachedFromVisualTree += (_, _) => _throttleTimer.Stop();
    }

    public string Markdown => _pending;

    public void SetMarkdown(string? markdown, bool immediate = false)
    {
        var text = markdown ?? "";
        if (!immediate && text == _pending && (_hasPending || text == _rendered))
            return;

        _pending = text;
        _hasPending = true;

        if (immediate)
        {
            _throttleTimer.Stop();
            RenderPending();
            return;
        }

        if (!_throttleTimer.IsEnabled)
            _throttleTimer.Start();
    }

    public void Flush(string? markdown = null)
    {
        if (markdown is not null)
        {
            _pending = markdown;
            _hasPending = true;
        }

        _throttleTimer.Stop();
        RenderPending();
    }

    private void RenderPending()
    {
        if (!_hasPending)
            return;

        _hasPending = false;
        var text = _pending;
        if (text == _rendered)
            return;

        try
        {
            if (_fallback is not null)
            {
                _fallback = null;
                _blocks.Reset();
            }

            var document = MarkdigMarkdown.Parse(text, Pipeline, null);
            _blocks.Update(document);
            _rendered = text;
        }
        catch
        {
            RenderFallback(text);
            _rendered = text;
        }
    }

    private void RenderFallback(string text)
    {
        _blocks.Reset();
        _fallback = new SelectableTextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Foreground = _context.Foreground,
            FontSize = _context.FontSize,
            SelectionBrush = _context.SelectionBrush,
            SelectionForegroundBrush = _context.SelectionForegroundBrush
        };
        AutomationProperties.SetAutomationId(_fallback, "Markdown.Fallback");
        _root.Children.Add(_fallback);
    }
}
