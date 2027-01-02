using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Yuri.Controls.Markdown;
using Yuri.Localization;
using Yuri.Styles;

namespace Yuri.Controls;

public enum ReasoningPanelVariant
{
    Primary,
    Inline
}

public sealed class ReasoningPanel : StackPanel
{
    private static string StreamingTitle => Loc.T("reasoning.streaming");
    private static string CompletedTitle => Loc.T("reasoning.completed");
    private const string CollapsedGlyph = "▸";
    private const string ExpandedGlyph = "▾";

    private readonly Button _headerButton;
    private readonly TextBlock _headerText;
    private readonly Border _bodyContainer;
    private readonly MarkdownView _bodyView;
    private readonly Stopwatch _stopwatch = new();
    private readonly bool _isInline;
    private string _reasoningText = "";
    private bool _isStreaming;
    private bool _isHovered;
    private TimeSpan? _duration;

    public ReasoningPanel() : this(ReasoningPanelVariant.Primary)
    {
    }

    public ReasoningPanel(ReasoningPanelVariant variant)
    {
        _isInline = variant == ReasoningPanelVariant.Inline;
        Orientation = Orientation.Vertical;
        Spacing = 6;
        Margin = _isInline ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 0, 8);
        IsVisible = false;

        _headerText = new TextBlock
        {
            Foreground = AppTheme.SecondaryForeground,
            FontSize = AppTheme.FontSizeBody,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };

        _headerButton = new Button
        {
            Content = _headerText,
            Background = _isInline ? AppTheme.InputBackground : Brushes.Transparent,
            BorderBrush = _isInline ? AppTheme.AccentBrush : Brushes.Transparent,
            BorderThickness = _isInline ? new Thickness(1) : new Thickness(0),
            CornerRadius = _isInline ? new CornerRadius(6) : new CornerRadius(0),
            Padding = _isInline ? new Thickness(8, 3) : new Thickness(6, 2),
            HorizontalAlignment = _isInline ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        AutomationProperties.SetAutomationId(_headerButton, _isInline ? "Reasoning.Inline.Header" : "Reasoning.Header");
        _headerButton.Click += OnHeaderClicked;
        _headerButton.PointerEntered += (_, _) =>
        {
            _isHovered = true;
            ApplyHeaderColors();
        };
        _headerButton.PointerExited += (_, _) =>
        {
            _isHovered = false;
            ApplyHeaderColors();
        };

        _bodyView = new MarkdownView(
            AppTheme.SecondaryForeground,
            AppTheme.FontSizeBody,
            AppTheme.AccentBrush,
            AppTheme.AccentForeground);
        AutomationProperties.SetAutomationId(_bodyView, _isInline ? "Reasoning.Inline.Body" : "Reasoning.Body");

        _bodyContainer = new Border
        {
            Child = _bodyView,
            Background = AppTheme.InputBackground,
            BorderBrush = AppTheme.AccentBrush,
            BorderThickness = _isInline ? new Thickness(1) : new Thickness(2, 0, 0, 0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6),
            IsVisible = false
        };

        Children.Add(_headerButton);
        Children.Add(_bodyContainer);
        UpdateHeader();
    }

    public bool IsExpanded { get; private set; }

    public bool HasReasoning => !string.IsNullOrEmpty(_reasoningText);

    public TimeSpan? Duration => _duration;

    public string ReasoningText => _reasoningText;

    public void AppendStreaming(string chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return;

        IsVisible = true;
        if (!_isStreaming)
        {
            _isStreaming = true;
            _duration = null;
            _stopwatch.Restart();
        }

        _reasoningText += chunk;
        if (IsExpanded)
            _bodyView.SetMarkdown(_reasoningText);
        UpdateHeader();
    }

    public void CompleteStreaming()
    {
        if (!_isStreaming) return;

        _stopwatch.Stop();
        _isStreaming = false;
        _duration = _stopwatch.Elapsed;
        if (IsExpanded)
            _bodyView.Flush(_reasoningText);
        UpdateHeader();
    }

    public void Finish()
    {
        if (!HasReasoning)
        {
            IsVisible = false;
            return;
        }

        CompleteStreaming();
        if (IsExpanded)
            _bodyView.Flush(_reasoningText);
        UpdateHeader();
    }

    public void SetCompleted(string reasoning, TimeSpan? duration)
    {
        if (string.IsNullOrEmpty(reasoning))
        {
            IsVisible = false;
            return;
        }

        IsVisible = true;
        _isStreaming = false;
        _duration = duration;
        _reasoningText = reasoning;
        if (IsExpanded)
            _bodyView.SetMarkdown(_reasoningText, immediate: true);
        UpdateHeader();
    }

    public void Toggle()
    {
        IsExpanded = !IsExpanded;
        _bodyContainer.IsVisible = IsExpanded;
        if (IsExpanded)
            _bodyView.SetMarkdown(_reasoningText, immediate: true);
        UpdateHeader();
    }

    private void OnHeaderClicked(object? sender, RoutedEventArgs e)
    {
        Toggle();
    }

    private void UpdateHeader()
    {
        var glyph = IsExpanded ? ExpandedGlyph : CollapsedGlyph;
        var title = _isStreaming
            ? StreamingTitle
            : _duration is TimeSpan duration
                ? Loc.F("reasoning.completed_seconds", CompletedTitle, duration.TotalSeconds)
                : CompletedTitle;

        _headerText.Text = $"{glyph} {title}";
        ApplyHeaderColors();
    }

    private void ApplyHeaderColors()
    {
        if (_isHovered)
        {
            _headerButton.Background = AppTheme.AccentHoverBrush;
            _headerText.Foreground = AppTheme.AccentForeground;
        }
        else
        {
            _headerButton.Background = _isInline ? AppTheme.InputBackground : Brushes.Transparent;
            _headerText.Foreground = _isInline || IsExpanded
                ? AppTheme.AccentBrush
                : AppTheme.SecondaryForeground;
        }
    }
}
