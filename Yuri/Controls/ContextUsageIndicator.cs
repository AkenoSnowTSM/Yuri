using System;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Yuri.Localization;
using Yuri.Services;
using Yuri.Styles;

namespace Yuri.Controls;

public sealed class ContextUsageIndicator : UserControl
{
    private const double BarWidth = 72;
    private const double BarHeight = 5;

    private readonly TextBlock _text;
    private readonly Border _track;
    private readonly Border _fill;
    private readonly StackPanel _root;

    public ContextUsageIndicator()
    {
        _text = new TextBlock
        {
            FontSize = AppTheme.FontSizeSecondary,
            Foreground = AppTheme.SecondaryForeground,
            VerticalAlignment = VerticalAlignment.Center
        };

        _fill = new Border
        {
            Height = BarHeight,
            Width = 0,
            Background = AppTheme.AccentBrush,
            CornerRadius = new CornerRadius(BarHeight / 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            IsVisible = false
        };

        _track = new Border
        {
            Width = BarWidth,
            Height = BarHeight,
            Background = AppTheme.BorderBrush,
            CornerRadius = new CornerRadius(BarHeight / 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _fill
        };

        _root = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Background = Brushes.Transparent
        };
        _root.Children.Add(_track);
        _root.Children.Add(_text);

        Content = _root;
        AutomationProperties.SetAutomationId(this, "Context.Usage");
    }

    public void Update(ContextUsage usage)
    {
        var ratio = usage.Ratio;
        var percent = usage.Percent;
        var isWarning = ratio >= 0.9;

        _text.Text = Loc.F("context.usage", FormatTokens(usage.UsedTokens), FormatTokens(usage.LimitTokens), percent);
        _text.Foreground = isWarning ? AppTheme.ErrorBrush : AppTheme.SecondaryForeground;

        _fill.Width = BarWidth * ratio;
        _fill.IsVisible = ratio > 0;
        _fill.Background = isWarning ? AppTheme.ErrorBrush : AppTheme.AccentBrush;

        var tooltip = Loc.F(
            "context.tooltip",
            FormatTokens(usage.SystemTokens),
            FormatTokens(usage.MessageTokens),
            FormatTokens(usage.AttachmentTokens),
            usage.LimitTokens);
        ToolTip.SetTip(_root, tooltip);
    }

    private static string FormatTokens(int tokens)
    {
        if (tokens >= 1_000_000)
            return (tokens / 1_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M";
        if (tokens >= 1_000)
            return (tokens / 1_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K";
        return tokens.ToString(CultureInfo.InvariantCulture);
    }
}
