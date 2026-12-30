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
using Yuri.Styles;

namespace Yuri.Controls;

public sealed class ReasoningPanel : StackPanel
{
    private const string StreamingTitle = "Размышляет...";
    private const string CompletedTitle = "Рассуждения";
    private const string CollapsedGlyph = "▸";
    private const string ExpandedGlyph = "▾";

    private readonly Button _headerButton;
    private readonly TextBlock _headerText;
    private readonly Border _bodyContainer;
    private readonly SelectableTextBlock _bodyText;
    private readonly Stopwatch _stopwatch = new();
    private bool _isStreaming;
    private bool _isHovered;
    private TimeSpan? _duration;

    public ReasoningPanel()
    {
        Orientation = Orientation.Vertical;
        Spacing = 6;
        Margin = new Thickness(0, 0, 0, 8);
        IsVisible = false;

        _headerText = new TextBlock
        {
            Foreground = AppTheme.SecondaryForeground,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };

        _headerButton = new Button
        {
            Content = _headerText,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        AutomationProperties.SetAutomationId(_headerButton, "Reasoning.Header");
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

        _bodyText = new SelectableTextBlock
        {
            Text = "",
            TextWrapping = TextWrapping.Wrap,
            Foreground = AppTheme.SecondaryForeground,
            FontSize = 12,
            SelectionBrush = AppTheme.AccentBrush,
            SelectionForegroundBrush = AppTheme.AccentForeground
        };
        AutomationProperties.SetAutomationId(_bodyText, "Reasoning.Body");

        _bodyContainer = new Border
        {
            Child = _bodyText,
            Background = AppTheme.InputBackground,
            BorderBrush = AppTheme.AccentBrush,
            BorderThickness = new Thickness(2, 0, 0, 0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6),
            IsVisible = false
        };

        Children.Add(_headerButton);
        Children.Add(_bodyContainer);
        UpdateHeader();
    }

    public bool IsExpanded { get; private set; }

    public bool HasReasoning => !string.IsNullOrEmpty(_bodyText.Text);

    public TimeSpan? Duration => _duration;

    public string ReasoningText => _bodyText.Text ?? "";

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

        _bodyText.Text = (_bodyText.Text ?? "") + chunk;
        UpdateHeader();
    }

    public void CompleteStreaming()
    {
        if (!_isStreaming) return;

        _stopwatch.Stop();
        _isStreaming = false;
        _duration = _stopwatch.Elapsed;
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
        _bodyText.Text = reasoning;
        UpdateHeader();
    }

    public void Toggle()
    {
        IsExpanded = !IsExpanded;
        _bodyContainer.IsVisible = IsExpanded;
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
                ? string.Format(CultureInfo.InvariantCulture, "{0} ({1:0.0} сек)", CompletedTitle, duration.TotalSeconds)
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
            _headerButton.Background = Brushes.Transparent;
            _headerText.Foreground = IsExpanded ? AppTheme.AccentBrush : AppTheme.SecondaryForeground;
        }
    }
}
