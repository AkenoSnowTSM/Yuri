using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Yuri.Localization;
using Yuri.Models;
using Yuri.Models.Settings;
using Yuri.Services.Agent;
using Yuri.Styles;

namespace Yuri.Controls;

public sealed class RightSidebarPanel : UserControl
{
    private const double HeaderFontSize = 15;
    private const double BodyFontSize = 13.5;
    private const double SecondaryFontSize = 12.5;
    private const double IconFontSize = 16;
    private const double IconButtonSize = 32;

    private readonly StackPanel _dirsPanel = new() { Spacing = 6 };
    private readonly StackPanel _changesPanel = new() { Spacing = 4 };
    private readonly TextBlock _changesCountText = new()
    {
        Foreground = AppTheme.SecondaryForeground,
        FontSize = SecondaryFontSize,
        VerticalAlignment = VerticalAlignment.Center
    };
    private Button _acceptAllButton = null!;
    private Button _cancelAllButton = null!;
    private readonly HashSet<string> _collapsedNodes = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<FileChangeRecord> _changes = Array.Empty<FileChangeRecord>();

    public event Action? AddDirectoryRequested;
    public event Action<string>? RemoveDirectoryRequested;
    public event Action<string>? OpenDirectoryRequested;
    public event Action<string, bool>? AcceptRequested;
    public event Action<string, bool>? CancelRequested;
    public event Action? AcceptAllRequested;
    public event Action? CancelAllRequested;

    public RightSidebarPanel()
    {
        var topSection = BuildTopSection();
        var bottomSection = BuildBottomSection();
        var grid = new Grid
        {
            RowDefinitions = new RowDefinitions("*,1,*")
        };
        Grid.SetRow(topSection, 0);
        var separator = new Border { Background = AppTheme.BorderBrush };
        Grid.SetRow(separator, 1);
        Grid.SetRow(bottomSection, 2);
        grid.Children.Add(topSection);
        grid.Children.Add(separator);
        grid.Children.Add(bottomSection);

        Content = new Border
        {
            Background = AppTheme.SurfaceBackground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1, 0, 0, 0),
            Child = grid
        };
    }

    public void UpdateContent(ChatSession? chat, AgentSettings settings, IReadOnlyList<FileChangeRecord> changes)
    {
        _changes = changes ?? Array.Empty<FileChangeRecord>();
        RebuildDirectories(chat, settings);
        RebuildChanges(chat, settings);
    }

    private static Button CreateIconButton(string content, string tooltip, double fontSize = IconFontSize)
    {
        var button = new Button
        {
            Content = content,
            FontSize = fontSize,
            Padding = new Thickness(4),
            MinWidth = IconButtonSize,
            MinHeight = IconButtonSize - 2,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        button.Resources["ButtonBackground"] = Brushes.Transparent;
        button.Resources["ButtonBackgroundPointerOver"] = AppTheme.AccentHoverBrush;
        button.Resources["ButtonBackgroundPressed"] = AppTheme.AccentBrush;
        button.Resources["ButtonBorderBrush"] = Brushes.Transparent;
        button.Resources["ButtonBorderBrushPointerOver"] = Brushes.Transparent;
        button.Resources["ButtonBorderBrushPressed"] = Brushes.Transparent;
        ToolTip.SetTip(button, tooltip);
        return button;
    }

    private Control BuildTopSection()
    {
        var title = new TextBlock
        {
            Text = Loc.T("right_sidebar.dirs.title"),
            Foreground = AppTheme.Foreground,
            FontSize = HeaderFontSize,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        var addButton = CreateIconButton("＋", Loc.T("right_sidebar.dirs.add_tooltip"), 18);
        Avalonia.Automation.AutomationProperties.SetAutomationId(addButton, "RightSidebar.AddDirectory");
        addButton.Click += (_, _) => AddDirectoryRequested?.Invoke();

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(14, 12, 12, 6)
        };
        Grid.SetColumn(title, 0);
        Grid.SetColumn(addButton, 1);
        header.Children.Add(title);
        header.Children.Add(addButton);

        var scroll = new ScrollViewer
        {
            Content = _dirsPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 6, 0)
        };
        _dirsPanel.Margin = new Thickness(12, 0, 8, 12);
        Avalonia.Automation.AutomationProperties.SetAutomationId(scroll, "RightSidebar.DirectoriesList");

        var section = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*")
        };
        Grid.SetRow(header, 0);
        Grid.SetRow(scroll, 1);
        section.Children.Add(header);
        section.Children.Add(scroll);
        return section;
    }

    private Control BuildBottomSection()
    {
        var title = new TextBlock
        {
            Text = Loc.T("right_sidebar.changes.title"),
            Foreground = AppTheme.Foreground,
            FontSize = HeaderFontSize,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        var titleRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(14, 12, 12, 6)
        };
        Grid.SetColumn(title, 0);
        Grid.SetColumn(_changesCountText, 1);
        titleRow.Children.Add(title);
        titleRow.Children.Add(_changesCountText);

        _acceptAllButton = new Button
        {
            Content = Loc.T("right_sidebar.changes.accept_all"),
            FontSize = BodyFontSize,
            Padding = new Thickness(10, 6),
            MinHeight = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        _acceptAllButton.Classes.Add("primary");
        Avalonia.Automation.AutomationProperties.SetAutomationId(_acceptAllButton, "RightSidebar.AcceptAll");
        ToolTip.SetTip(_acceptAllButton, Loc.T("right_sidebar.changes.accept_all_tooltip"));
        _acceptAllButton.Click += (_, _) => AcceptAllRequested?.Invoke();

        _cancelAllButton = new Button
        {
            Content = Loc.T("right_sidebar.changes.cancel_all"),
            FontSize = BodyFontSize,
            Padding = new Thickness(10, 6),
            MinHeight = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        Avalonia.Automation.AutomationProperties.SetAutomationId(_cancelAllButton, "RightSidebar.CancelAll");
        ToolTip.SetTip(_cancelAllButton, Loc.T("right_sidebar.changes.cancel_all_tooltip"));
        _cancelAllButton.Click += (_, _) => CancelAllRequested?.Invoke();

        var actions = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            ColumnSpacing = 8,
            Margin = new Thickness(12, 0, 12, 10)
        };
        Grid.SetColumn(_acceptAllButton, 0);
        Grid.SetColumn(_cancelAllButton, 1);
        actions.Children.Add(_acceptAllButton);
        actions.Children.Add(_cancelAllButton);

        var scroll = new ScrollViewer
        {
            Content = _changesPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 6, 0)
        };
        _changesPanel.Margin = new Thickness(10, 0, 8, 12);
        Avalonia.Automation.AutomationProperties.SetAutomationId(scroll, "RightSidebar.ChangesList");

        var section = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*")
        };
        Grid.SetRow(titleRow, 0);
        Grid.SetRow(actions, 1);
        Grid.SetRow(scroll, 2);
        section.Children.Add(titleRow);
        section.Children.Add(actions);
        section.Children.Add(scroll);
        return section;
    }

    private void RebuildDirectories(ChatSession? chat, AgentSettings settings)
    {
        _dirsPanel.Children.Clear();

        var globalDirs = settings?.AllowedDirectories ?? new List<string>();
        var localDirs = chat?.ExtraDirectories ?? new List<string>();

        _dirsPanel.Children.Add(CreateDirectoryGroupCaption(Loc.T("right_sidebar.dirs.global")));
        if (globalDirs.Count == 0)
        {
            _dirsPanel.Children.Add(CreateEmptyHint(Loc.T("right_sidebar.dirs.empty_global")));
        }
        else
        {
            foreach (var directory in globalDirs)
                _dirsPanel.Children.Add(CreateDirectoryRow(directory, isLocal: false));
        }

        _dirsPanel.Children.Add(CreateDirectoryGroupCaption(Loc.T("right_sidebar.dirs.local")));
        if (localDirs.Count == 0)
        {
            _dirsPanel.Children.Add(CreateEmptyHint(Loc.T("right_sidebar.dirs.empty_local")));
        }
        else
        {
            foreach (var directory in localDirs)
                _dirsPanel.Children.Add(CreateDirectoryRow(directory, isLocal: true));
        }
    }

    private static TextBlock CreateDirectoryGroupCaption(string text)
    {
        return new TextBlock
        {
            Text = text,
            Foreground = AppTheme.SecondaryForeground,
            FontSize = SecondaryFontSize,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 6, 0, 2)
        };
    }

    private static TextBlock CreateEmptyHint(string text)
    {
        return new TextBlock
        {
            Text = text,
            Foreground = AppTheme.DisabledForeground,
            FontSize = SecondaryFontSize,
            TextWrapping = TextWrapping.Wrap
        };
    }

    private Control CreateDirectoryRow(string directory, bool isLocal)
    {
        var pathText = new TextBlock
        {
            Text = directory,
            Foreground = AppTheme.Foreground,
            FontSize = BodyFontSize,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(pathText, directory);

        var openButton = CreateIconButton("📂", Loc.T("right_sidebar.dirs.open_tooltip"));
        ToolTip.SetTip(openButton, Loc.T("right_sidebar.dirs.open_tooltip"));
        openButton.Click += (_, _) => OpenDirectoryRequested?.Invoke(directory);

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto" + (isLocal ? ",Auto" : "")),
            ColumnSpacing = 4
        };
        Grid.SetColumn(pathText, 0);
        Grid.SetColumn(openButton, 1);
        row.Children.Add(pathText);
        row.Children.Add(openButton);

        if (isLocal)
        {
            var removeButton = CreateIconButton("✕", Loc.T("right_sidebar.dirs.remove_tooltip"));
            removeButton.Click += (_, _) => RemoveDirectoryRequested?.Invoke(directory);
            Grid.SetColumn(removeButton, 2);
            row.Children.Add(removeButton);
        }

        var badgeText = isLocal
            ? Loc.T("right_sidebar.dirs.local_badge")
            : Loc.T("right_sidebar.dirs.global_badge");
        var container = new Border
        {
            Background = AppTheme.InputBackground,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 5, 5, 5),
            Child = row
        };
        ToolTip.SetTip(container, $"{directory}\n{badgeText}");
        return container;
    }

    private void RebuildChanges(ChatSession? chat, AgentSettings settings)
    {
        _changesPanel.Children.Clear();
        _changesCountText.Text = _changes.Count == 0
            ? ""
            : Loc.F("right_sidebar.changes.count", _changes.Count);
        var hasChanges = _changes.Count > 0;
        _acceptAllButton.IsEnabled = hasChanges;
        _cancelAllButton.IsEnabled = hasChanges;

        if (!hasChanges)
        {
            _changesPanel.Children.Add(new TextBlock
            {
                Text = Loc.T("right_sidebar.changes.empty"),
                Foreground = AppTheme.SecondaryForeground,
                FontSize = SecondaryFontSize,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 8, 2, 0)
            });
            return;
        }

        var roots = new List<string>();
        if (settings is not null)
            roots.AddRange(settings.AllowedDirectories);
        if (chat is not null)
            roots.AddRange(chat.ExtraDirectories);

        var nodes = FileChangeTreeBuilder.Build(_changes, roots);
        foreach (var node in nodes)
            _changesPanel.Children.Add(BuildTreeNode(node, 0));
    }

    private Control BuildTreeNode(FileChangeTreeNode node, int depth)
    {
        var container = new StackPanel { Spacing = 3 };
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto,Auto"),
            ColumnSpacing = 6,
            Margin = new Thickness(depth * 16, 2, 0, 2),
            MinHeight = IconButtonSize
        };

        var childrenPanel = new StackPanel { Spacing = 3 };
        var hasChildren = node.Children.Count > 0;
        var collapsed = _collapsedNodes.Contains(node.FullPath);

        var expandButton = CreateIconButton(collapsed ? "▸" : "▾", Loc.T("right_sidebar.changes.expand_tooltip"), 14);
        expandButton.MinWidth = 26;
        expandButton.MinHeight = 26;
        expandButton.Padding = new Thickness(2);
        if (hasChildren)
        {
            expandButton.Click += (_, _) =>
            {
                var nowCollapsed = !_collapsedNodes.Contains(node.FullPath);
                if (nowCollapsed)
                    _collapsedNodes.Add(node.FullPath);
                else
                    _collapsedNodes.Remove(node.FullPath);
                expandButton.Content = nowCollapsed ? "▸" : "▾";
                childrenPanel.IsVisible = !nowCollapsed;
            };
        }
        else
        {
            expandButton.IsVisible = false;
        }

        var iconText = new TextBlock
        {
            Text = node.IsDirectory ? "📁" : "📄",
            FontSize = IconFontSize,
            VerticalAlignment = VerticalAlignment.Center
        };

        var nameText = new TextBlock
        {
            Text = node.Name,
            Foreground = AppTheme.Foreground,
            FontSize = BodyFontSize,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var tooltip = node.FullPath;
        var moveRecord = node.Records.LastOrDefault(record =>
            record.Status == FileChangeStatus.Moved
            && !string.IsNullOrWhiteSpace(record.SourcePath));
        if (moveRecord?.SourcePath is not null)
        {
            tooltip = Loc.F(
                "right_sidebar.changes.moved_tooltip",
                moveRecord.SourcePath,
                moveRecord.DestinationPath ?? node.FullPath);
        }
        ToolTip.SetTip(nameText, tooltip);

        Control? statusBadge = null;
        if (node.Status.HasValue)
            statusBadge = CreateStatusBadge(node.Status.Value);

        var canAcceptOrCancel = node.Records.Count > 0
                                || (!node.IsRoot && node.IsDirectory && node.HasPendingChanges);
        Button? acceptButton = null;
        Button? cancelButton = null;
        if (canAcceptOrCancel)
        {
            acceptButton = CreateIconButton("✓", Loc.T("right_sidebar.changes.accept_tooltip"), 16);
            acceptButton.Click += (_, _) => AcceptRequested?.Invoke(node.FullPath, node.IsDirectory);
            cancelButton = CreateIconButton("↺", Loc.T("right_sidebar.changes.cancel_tooltip"), 16);
            cancelButton.Click += (_, _) => CancelRequested?.Invoke(node.FullPath, node.IsDirectory);
        }

        Grid.SetColumn(expandButton, 0);
        Grid.SetColumn(iconText, 1);
        Grid.SetColumn(nameText, 2);
        if (statusBadge is not null)
            Grid.SetColumn(statusBadge, 3);
        if (acceptButton is not null)
        {
            Grid.SetColumn(acceptButton, 4);
            row.Children.Add(acceptButton);
        }
        if (cancelButton is not null)
        {
            Grid.SetColumn(cancelButton, 5);
            row.Children.Add(cancelButton);
        }
        row.Children.Add(expandButton);
        row.Children.Add(iconText);
        row.Children.Add(nameText);
        if (statusBadge is not null)
            row.Children.Add(statusBadge);

        container.Children.Add(row);
        if (hasChildren)
        {
            foreach (var child in node.Children)
                childrenPanel.Children.Add(BuildTreeNode(child, depth + 1));
            childrenPanel.IsVisible = !collapsed;
            container.Children.Add(childrenPanel);
        }

        return container;
    }

    private static Control CreateStatusBadge(FileChangeStatus status)
    {
        var (foreground, background) = status switch
        {
            FileChangeStatus.Created => (AppTheme.DiffAddedBrush, AppTheme.DiffAddedBackground),
            FileChangeStatus.Deleted => (AppTheme.DiffRemovedBrush, AppTheme.DiffRemovedBackground),
            FileChangeStatus.Moved => (AppTheme.MovedBrush, AppTheme.MovedBackground),
            _ => (AppTheme.WarningBrush, AppTheme.WarningBackground)
        };
        var text = status switch
        {
            FileChangeStatus.Created => Loc.T("right_sidebar.status.created"),
            FileChangeStatus.Deleted => Loc.T("right_sidebar.status.deleted"),
            FileChangeStatus.Moved => Loc.T("right_sidebar.status.moved"),
            _ => Loc.T("right_sidebar.status.modified")
        };
        var badge = new Border
        {
            Background = background,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                Foreground = foreground,
                FontSize = SecondaryFontSize - 0.5,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        ToolTip.SetTip(badge, text);
        return badge;
    }
}
