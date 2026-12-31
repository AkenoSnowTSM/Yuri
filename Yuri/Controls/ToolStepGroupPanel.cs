using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Yuri.Localization;
using Yuri.Models;
using Yuri.Styles;

namespace Yuri.Controls;

public sealed class ToolStepGroupPanel : StackPanel
{
    private const string CollapsedGlyph = "▸";
    private const string ExpandedGlyph = "▾";

    private readonly Button _headerButton;
    private readonly TextBlock _headerText;
    private readonly Border _contentContainer;
    private readonly StackPanel _stepsPanel;
    private readonly List<ToolStepPanel> _steps = new();
    private readonly string _toolName;
    private bool _isHovered;

    public ToolStepGroupPanel(string toolName)
    {
        _toolName = toolName;
        Orientation = Orientation.Vertical;
        Spacing = 4;
        Margin = new Thickness(0, 0, 0, 6);

        _headerText = new TextBlock
        {
            Foreground = AppTheme.SecondaryForeground,
            FontSize = AppTheme.FontSizeBody,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 6
        };
        Grid.SetColumn(_headerText, 0);
        headerGrid.Children.Add(_headerText);

        _headerButton = new Button
        {
            Content = headerGrid,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 2),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        AutomationProperties.SetAutomationId(_headerButton, "ToolStepGroup.Header");
        _headerButton.Click += (_, _) => Toggle();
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

        _stepsPanel = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 2
        };

        _contentContainer = new Border
        {
            Child = _stepsPanel,
            Margin = new Thickness(12, 0, 0, 0),
            IsVisible = false
        };

        Children.Add(_headerButton);
        Children.Add(_contentContainer);
        RefreshHeader();
    }

    public string ToolName => _toolName;

    public IReadOnlyList<ToolStepPanel> Steps => _steps;

    public bool IsExpanded { get; private set; }

    public void AddStep(ToolStepPanel panel)
    {
        panel.Margin = new Thickness(0, 0, 0, 4);
        panel.StateChanged += OnStepStateChanged;
        panel.ConfirmationShown += Expand;
        _steps.Add(panel);
        _stepsPanel.Children.Add(panel);
        if (panel.HasPendingConfirmation)
            Expand();
        RefreshHeader();
    }

    public void Expand()
    {
        if (IsExpanded) return;
        IsExpanded = true;
        _contentContainer.IsVisible = true;
        RefreshHeader();
    }

    public void Toggle()
    {
        IsExpanded = !IsExpanded;
        _contentContainer.IsVisible = IsExpanded;
        RefreshHeader();
    }

    private void OnStepStateChanged(ToolStepPanel panel)
    {
        RefreshHeader();
    }

    private void RefreshHeader()
    {
        var stepModels = _steps.Select(panel => panel.Step).ToList();
        var title = ToolStepFormatting.GetGroupTitle(_toolName, stepModels);
        var status = ToolStepFormatting.GetGroupStatus(stepModels);
        var glyph = IsExpanded ? ExpandedGlyph : CollapsedGlyph;
        var statusGlyph = status switch
        {
            AgentToolStatus.Running or AgentToolStatus.Pending => "⏳ ",
            AgentToolStatus.Rejected => "⚠ ",
            AgentToolStatus.Failed => "✕ ",
            AgentToolStatus.Cancelled => "⏹ ",
            _ => ""
        };

        _headerText.Text = $"{glyph} {statusGlyph}{title}";
        ToolTip.SetTip(_headerButton, title);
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
