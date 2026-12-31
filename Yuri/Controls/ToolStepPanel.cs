using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Yuri.Localization;
using Yuri.Models;
using Yuri.Styles;

namespace Yuri.Controls;

public sealed class ToolStepPanel : StackPanel
{
    private const string CollapsedGlyph = "▸";
    private const string ExpandedGlyph = "▾";

    private readonly Button _headerButton;
    private readonly Grid _headerContent;
    private readonly TextBlock _headerText;
    private readonly StackPanel _badgePanel;
    private readonly Border _bodyContainer;
    private readonly StackPanel _bodyContent;
    private Border? _confirmationCard;
    private TaskCompletionSource<bool>? _confirmationTcs;
    private CancellationTokenRegistration _confirmationRegistration;
    private AgentToolStep _step;
    private bool _isHovered;

    public ToolStepPanel(AgentToolStep step)
    {
        _step = step;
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
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        _badgePanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };

        _headerContent = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 6
        };
        Grid.SetColumn(_headerText, 0);
        Grid.SetColumn(_badgePanel, 1);
        _headerContent.Children.Add(_headerText);
        _headerContent.Children.Add(_badgePanel);

        _headerButton = new Button
        {
            Content = _headerContent,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 2),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        AutomationProperties.SetAutomationId(_headerButton, "ToolStep.Header");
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

        _bodyContent = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 4
        };

        _bodyContainer = new Border
        {
            Child = new ScrollViewer
            {
                Content = _bodyContent,
                MaxHeight = 300,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            },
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

    public AgentToolStep Step => _step;

    public bool IsExpanded { get; private set; }

    public bool HasPendingConfirmation => _confirmationTcs is not null;

    public event Action? ConfirmationShown;

    public event Action<ToolStepPanel>? StateChanged;

    public void SetRunning(string runningText)
    {
        _step.Status = AgentToolStatus.Running;
        _step.Summary = runningText;
        IsVisible = true;
        UpdateHeader();
        StateChanged?.Invoke(this);
    }

    public void ApplyStep(AgentToolStep step)
    {
        _step = step;
        if (IsVisible == false)
            IsVisible = true;
        UpdateHeader();
        if (IsExpanded)
            RebuildBody();
        StateChanged?.Invoke(this);
    }

    public void Toggle()
    {
        IsExpanded = !IsExpanded;
        _bodyContainer.IsVisible = IsExpanded;
        if (IsExpanded)
            RebuildBody();
        UpdateHeader();
    }

    public async Task<bool> ShowConfirmationAsync(
        string actionTitle,
        string targetPath,
        string previewText,
        string? diff,
        int addedLines,
        int removedLines,
        CancellationToken ct)
    {
        HideConfirmation();

        var content = new StackPanel { Orientation = Orientation.Vertical, Spacing = 6 };

        var title = new TextBlock
        {
            Text = Loc.T("tool.confirm.title"),
            Foreground = AppTheme.AccentBrush,
            FontSize = AppTheme.FontSizeBody,
            FontWeight = FontWeight.SemiBold
        };
        content.Children.Add(title);

        var action = new TextBlock
        {
            Text = actionTitle,
            Foreground = AppTheme.Foreground,
            FontSize = AppTheme.FontSizeBody,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        content.Children.Add(action);

        if (!string.IsNullOrWhiteSpace(targetPath))
        {
            var path = new TextBlock
            {
                Text = targetPath,
                Foreground = AppTheme.SecondaryForeground,
                FontSize = AppTheme.FontSizeSmall,
                FontFamily = AppTheme.CodeFontFamily,
                TextWrapping = TextWrapping.Wrap
            };
            content.Children.Add(path);
        }

        var hasDiff = !string.IsNullOrWhiteSpace(diff);
        var previewLabel = new TextBlock
        {
            Text = hasDiff ? Loc.T("tool.confirm.preview_diff") : Loc.T("tool.confirm.preview_params"),
            Foreground = AppTheme.SecondaryForeground,
            FontSize = AppTheme.FontSizeSmall,
            FontWeight = FontWeight.SemiBold
        };
        content.Children.Add(previewLabel);

        var previewBox = new Border
        {
            Background = AppTheme.InputBackground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6),
            MaxHeight = 220,
            Child = BuildPreviewControl(hasDiff ? diff! : previewText, hasDiff)
        };
        content.Children.Add(previewBox);

        if (hasDiff && (addedLines > 0 || removedLines > 0))
        {
            var stats = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6
            };
            if (addedLines > 0)
                stats.Children.Add(CreateBadge($"+{addedLines}", AppTheme.DiffAddedBrush, AppTheme.DiffAddedBackground));
            if (removedLines > 0)
                stats.Children.Add(CreateBadge($"-{removedLines}", AppTheme.DiffRemovedBrush, AppTheme.DiffRemovedBackground));
            content.Children.Add(stats);
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _confirmationTcs = tcs;

        var rejectButton = new Button
        {
            Content = Loc.T("tool.confirm.reject"),
            FontSize = AppTheme.FontSizeBody,
            Padding = new Thickness(10, 4)
        };
        ApplyConfirmButtonStyle(rejectButton, isPrimary: false);
        AutomationProperties.SetAutomationId(rejectButton, "ToolStep.Confirm.Reject");
        rejectButton.Click += (_, _) => CompleteConfirmation(false);

        var allowButton = new Button
        {
            Content = Loc.T("tool.confirm.allow"),
            FontSize = AppTheme.FontSizeBody,
            Padding = new Thickness(10, 4)
        };
        ApplyConfirmButtonStyle(allowButton, isPrimary: true);
        AutomationProperties.SetAutomationId(allowButton, "ToolStep.Confirm.Allow");
        allowButton.Click += (_, _) => CompleteConfirmation(true);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        buttons.Children.Add(rejectButton);
        buttons.Children.Add(allowButton);
        content.Children.Add(buttons);

        _confirmationCard = new Border
        {
            Background = AppTheme.ConfirmationBackground,
            BorderBrush = AppTheme.AccentBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10),
            Margin = new Thickness(0, 2, 0, 2),
            Child = content,
            IsVisible = true
        };
        AutomationProperties.SetAutomationId(_confirmationCard, "ToolStep.Confirmation");

        var cardIndex = Children.IndexOf(_bodyContainer);
        Children.Insert(Math.Max(0, cardIndex), _confirmationCard);
        ConfirmationShown?.Invoke();

        _confirmationRegistration = ct.Register(() =>
        {
            var pending = _confirmationTcs;
            _confirmationTcs = null;
            HideConfirmation();
            pending?.TrySetCanceled(ct);
        });

        return await tcs.Task.ConfigureAwait(true);
    }

    public void CancelConfirmation()
    {
        var pending = _confirmationTcs;
        _confirmationTcs = null;
        HideConfirmation();
        pending?.TrySetCanceled();
    }

    private void CompleteConfirmation(bool allowed)
    {
        var pending = _confirmationTcs;
        _confirmationTcs = null;
        HideConfirmation();
        pending?.TrySetResult(allowed);
    }

    private void HideConfirmation()
    {
        _confirmationRegistration.Dispose();
        _confirmationRegistration = default;
        if (_confirmationCard is not null)
        {
            Children.Remove(_confirmationCard);
            _confirmationCard = null;
        }
    }

    private Control BuildPreviewControl(string text, bool isDiff)
    {
        if (!isDiff)
        {
            return new SelectableTextBlock
            {
                Text = string.IsNullOrEmpty(text) ? "—" : text,
                Foreground = AppTheme.Foreground,
                FontSize = AppTheme.FontSizeSecondary,
                FontFamily = AppTheme.CodeFontFamily,
                TextWrapping = TextWrapping.Wrap,
                SelectionBrush = AppTheme.AccentBrush,
                SelectionForegroundBrush = AppTheme.AccentForeground
            };
        }

        var panel = new StackPanel { Orientation = Orientation.Vertical, Spacing = 1 };
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var max = Math.Min(lines.Length, 140);
        for (var i = 0; i < max; i++)
        {
            var line = lines[i];
            var brush = line.StartsWith("+", StringComparison.Ordinal)
                ? AppTheme.DiffAddedBrush
                : line.StartsWith("-", StringComparison.Ordinal)
                    ? AppTheme.DiffRemovedBrush
                    : AppTheme.SecondaryForeground;

            panel.Children.Add(new SelectableTextBlock
            {
                Text = line,
                Foreground = brush,
                FontSize = AppTheme.FontSizeSecondary,
                FontFamily = AppTheme.CodeFontFamily,
                TextWrapping = TextWrapping.NoWrap,
                SelectionBrush = AppTheme.AccentBrush,
                SelectionForegroundBrush = AppTheme.AccentForeground
            });
        }

        if (lines.Length > max)
        {
            panel.Children.Add(new TextBlock
            {
                Text = Loc.F("tool.diff_more_lines", lines.Length - max),
                Foreground = AppTheme.SecondaryForeground,
                FontSize = AppTheme.FontSizeSmall
            });
        }

        return new ScrollViewer
        {
            Content = panel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
    }

    private void RebuildBody()
    {
        _bodyContent.Children.Clear();
        _bodyContent.Children.Add(CreateSectionLabel(Loc.T("tool.section.params")));
        _bodyContent.Children.Add(CreateCodeBlock(FormatArguments(_step.Arguments)));

        _bodyContent.Children.Add(CreateSectionLabel(Loc.T("tool.section.result")));
        var resultText = _step.Result;
        if (string.IsNullOrWhiteSpace(resultText))
        {
            resultText = _step.Status switch
            {
                AgentToolStatus.Running or AgentToolStatus.Pending => Loc.T("tool.status.running"),
                AgentToolStatus.Rejected => Loc.T("tool.status.rejected"),
                AgentToolStatus.Cancelled => Loc.T("tool.status.cancelled"),
                _ => "—"
            };
        }

        _bodyContent.Children.Add(CreateCodeBlock(resultText));

        if (!string.IsNullOrWhiteSpace(_step.Diff))
        {
            _bodyContent.Children.Add(CreateSectionLabel(Loc.T("tool.section.changes")));
            _bodyContent.Children.Add(CreateDiffBody(_step.Diff));
        }
    }

    private static Control CreateSectionLabel(string text)
    {
        return new TextBlock
        {
            Text = text,
            Foreground = AppTheme.SecondaryForeground,
            FontSize = AppTheme.FontSizeSmall,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 2, 0, 0)
        };
    }

    private static Control CreateCodeBlock(string text)
    {
        return new SelectableTextBlock
        {
            Text = string.IsNullOrEmpty(text) ? "—" : text,
            Foreground = AppTheme.Foreground,
            FontSize = AppTheme.FontSizeSecondary,
            FontFamily = AppTheme.CodeFontFamily,
            TextWrapping = TextWrapping.Wrap,
            SelectionBrush = AppTheme.AccentBrush,
            SelectionForegroundBrush = AppTheme.AccentForeground
        };
    }

    private static Control CreateDiffBody(string diff)
    {
        var panel = new StackPanel { Orientation = Orientation.Vertical, Spacing = 1 };
        var lines = diff.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (var line in lines)
        {
            var brush = line.StartsWith("+", StringComparison.Ordinal)
                ? AppTheme.DiffAddedBrush
                : line.StartsWith("-", StringComparison.Ordinal)
                    ? AppTheme.DiffRemovedBrush
                    : AppTheme.SecondaryForeground;

            panel.Children.Add(new SelectableTextBlock
            {
                Text = line,
                Foreground = brush,
                FontSize = AppTheme.FontSizeSecondary,
                FontFamily = AppTheme.CodeFontFamily,
                TextWrapping = TextWrapping.Wrap,
                SelectionBrush = AppTheme.AccentBrush,
                SelectionForegroundBrush = AppTheme.AccentForeground
            });
        }

        return panel;
    }

    private static readonly JsonSerializerOptions ArgumentsDisplayOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string FormatArguments(string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments)) return "{}";
        try
        {
            using var document = JsonDocument.Parse(arguments);
            var nested = TryParseNestedArguments(document.RootElement);
            if (nested is not null)
            {
                using (nested)
                    return JsonSerializer.Serialize(nested.RootElement, ArgumentsDisplayOptions);
            }

            return JsonSerializer.Serialize(document.RootElement, ArgumentsDisplayOptions);
        }
        catch (JsonException)
        {
            return arguments;
        }
    }

    private static JsonDocument? TryParseNestedArguments(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.String) return null;
        var text = root.GetString();
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.TrimStart();
        if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '[')) return null;

        try
        {
            var parsed = JsonDocument.Parse(text);
            if (parsed.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                return parsed;
            parsed.Dispose();
        }
        catch (JsonException)
        {
            // Not double-encoded JSON; display the original string.
        }

        return null;
    }

    private void UpdateHeader()
    {
        var glyph = IsExpanded ? ExpandedGlyph : CollapsedGlyph;
        var prefix = _step.Status switch
        {
            AgentToolStatus.Running or AgentToolStatus.Pending => "⏳ ",
            AgentToolStatus.Rejected => "⚠ ",
            AgentToolStatus.Failed => "✕ ",
            AgentToolStatus.Cancelled => "⏹ ",
            _ => ""
        };

        var title = ToolStepFormatting.GetStepTitle(_step);
        _headerText.Text = $"{glyph} {prefix}{title}";
        ToolTip.SetTip(_headerButton, title);

        _badgePanel.Children.Clear();
        if (_step.Status == AgentToolStatus.Completed)
        {
            if (_step.AddedLines > 0)
                _badgePanel.Children.Add(CreateBadge($"+{_step.AddedLines}", AppTheme.DiffAddedBrush, AppTheme.DiffAddedBackground));
            if (_step.RemovedLines > 0)
                _badgePanel.Children.Add(CreateBadge($"-{_step.RemovedLines}", AppTheme.DiffRemovedBrush, AppTheme.DiffRemovedBackground));
        }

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

    private static Border CreateBadge(string text, IBrush foreground, IBrush background)
    {
        return new Border
        {
            Background = background,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                Foreground = foreground,
                FontSize = AppTheme.FontSizeSmall,
                FontWeight = FontWeight.SemiBold
            }
        };
    }

    private static void ApplyConfirmButtonStyle(Button button, bool isPrimary)
    {
        button.Resources["ButtonBackground"] = isPrimary ? AppTheme.AccentBrush : AppTheme.InputBackground;
        button.Resources["ButtonBackgroundPointerOver"] = isPrimary
            ? AppTheme.AccentHoverBrush
            : AppTheme.SurfaceBackground;
        button.Resources["ButtonBackgroundPressed"] = isPrimary
            ? AppTheme.AccentBrush
            : AppTheme.SurfaceElevated;
        button.Resources["ButtonForeground"] = isPrimary ? AppTheme.AccentForeground : AppTheme.Foreground;
        button.Resources["ButtonForegroundPointerOver"] = isPrimary ? AppTheme.AccentForeground : AppTheme.AccentHoverBrush;
        button.Resources["ButtonForegroundPressed"] = isPrimary ? AppTheme.AccentForeground : AppTheme.AccentBrush;
        button.Resources["ButtonBorderBrush"] = isPrimary ? AppTheme.AccentBrush : AppTheme.BorderBrush;
        button.Resources["ButtonBorderBrushPointerOver"] = isPrimary
            ? AppTheme.AccentHoverBrush
            : AppTheme.AccentHoverBrush;
        button.Resources["ButtonBorderBrushPressed"] = isPrimary
            ? AppTheme.AccentBrush
            : AppTheme.AccentBrush;
    }
}
