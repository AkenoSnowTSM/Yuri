using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Yuri.Localization;
using Yuri.Models;
using Yuri.Styles;
using static Yuri.Styles.AppTheme;

namespace Yuri.Controls;

public class ChatHistoryPanel : UserControl
{
    public const double ExpandedWidth = 260;
    public const double CollapsedWidth = 44;

    private readonly StackPanel _chatList = new() { Spacing = 4 };
    private readonly Border _root;
    private readonly Control _expandedView;
    private readonly Control _collapsedView;

    private IReadOnlyList<ChatSession> _chats = Array.Empty<ChatSession>();
    private ChatSession? _activeChat;

    public event Action<ChatSession>? ChatSelected;
    public event Action? CreateChatRequested;
    public event Action<ChatSession>? DeleteChatRequested;
    public event Action<ChatSession>? PinToggleRequested;
    public event Action? CloseRequested;

    public bool IsCollapsed { get; private set; }

    public ChatHistoryPanel()
    {
        _expandedView = BuildExpandedView();
        _collapsedView = BuildCollapsedView();

        var views = new Grid();
        views.Children.Add(_expandedView);
        views.Children.Add(_collapsedView);

        _root = new Border
        {
            Background = SurfaceBackground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = views
        };

        Content = _root;
        SetCollapsed(false);
    }

    public void SetChats(IReadOnlyList<ChatSession> chats, ChatSession? activeChat)
    {
        _chats = chats;
        _activeChat = activeChat;
        Refresh();
    }

    public void Refresh()
    {
        _chatList.Children.Clear();

        var pinned = _chats.Where(chat => chat.IsPinned).ToList();
        var unpinned = _chats.Where(chat => !chat.IsPinned).ToList();

        foreach (var chat in pinned)
            _chatList.Children.Add(CreateChatItem(chat));

        if (pinned.Count > 0 && unpinned.Count > 0)
            _chatList.Children.Add(CreateSeparator());

        foreach (var chat in unpinned)
            _chatList.Children.Add(CreateChatItem(chat));
    }

    public void Expand()
    {
        SetCollapsed(false);
    }

    public void Collapse()
    {
        SetCollapsed(true);
    }

    private void SetCollapsed(bool collapsed)
    {
        IsCollapsed = collapsed;
        _root.Width = collapsed ? CollapsedWidth : ExpandedWidth;
        _expandedView.IsVisible = !collapsed;
        _collapsedView.IsVisible = collapsed;
    }

    private Control BuildExpandedView()
    {
        var title = new TextBlock
        {
            Text = Loc.T("history.title"),
            Foreground = AppTheme.Foreground,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };

        var createButton = CreateIconButton(
            new TextBlock { Text = "+", Foreground = AccentBrush, VerticalAlignment = VerticalAlignment.Center },
            Loc.T("history.create"),
            () => CreateChatRequested?.Invoke());
        var closeButton = CreateIconButton(
            new TextBlock { Text = "✕", Foreground = SecondaryForeground, VerticalAlignment = VerticalAlignment.Center },
            Loc.T("history.close"),
            () => CloseRequested?.Invoke());

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            ColumnSpacing = 2,
            Margin = new Thickness(8, 8, 8, 4)
        };
        Grid.SetColumn(title, 0);
        Grid.SetColumn(createButton, 1);
        Grid.SetColumn(closeButton, 2);
        header.Children.Add(title);
        header.Children.Add(createButton);
        header.Children.Add(closeButton);

        var scroll = new ScrollViewer
        {
            Content = _chatList,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(8, 0, 8, 8)
        };

        var grid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*")
        };
        Grid.SetRow(header, 0);
        Grid.SetRow(scroll, 1);
        grid.Children.Add(header);
        grid.Children.Add(scroll);
        return grid;
    }

    private Control BuildCollapsedView()
    {
        return new TextBlock
        {
            Text = Loc.T("history.collapsed_title"),
            Foreground = AppTheme.Foreground,
            FontWeight = FontWeight.SemiBold,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0)
        };
    }

    private static Control CreateSeparator()
    {
        return new Border
        {
            Height = 1,
            Background = SeparatorBrush,
            Margin = new Thickness(2, 4)
        };
    }

    private Control CreateChatItem(ChatSession chat)
    {
        var isActive = ReferenceEquals(chat, _activeChat);
        var baseBackground = isActive ? AccentBrush : Brushes.Transparent;
        var itemHovered = false;

        var titleText = new TextBlock
        {
            Text = chat.Title,
            Foreground = isActive ? AccentForeground : AppTheme.Foreground,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        var pinNormalForeground = chat.IsPinned
            ? (isActive ? AccentForeground : AccentBrush)
            : (isActive ? AccentForeground : SecondaryForeground);
        var pinText = new TextBlock
        {
            Text = chat.IsPinned ? "★" : "☆",
            Foreground = pinNormalForeground,
            VerticalAlignment = VerticalAlignment.Center
        };
        var pinButton = CreateIconButton(
            pinText,
            chat.IsPinned ? Loc.T("history.unpin") : Loc.T("history.pin"),
            () => PinToggleRequested?.Invoke(chat),
            () => itemHovered || isActive);

        var deleteNormalForeground = isActive ? AccentForeground : SecondaryForeground;
        var deleteText = new TextBlock
        {
            Text = "✕",
            Foreground = deleteNormalForeground,
            VerticalAlignment = VerticalAlignment.Center
        };
        var deleteButton = CreateIconButton(
            deleteText,
            Loc.T("history.delete"),
            () => DeleteChatRequested?.Invoke(chat),
            () => itemHovered || isActive);

        var titleArea = new Border
        {
            Child = titleText,
            Padding = new Thickness(4, 2),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 2
        };
        Grid.SetColumn(pinButton, 0);
        Grid.SetColumn(titleArea, 1);
        Grid.SetColumn(deleteButton, 2);
        grid.Children.Add(pinButton);
        grid.Children.Add(titleArea);
        grid.Children.Add(deleteButton);

        var item = new Border
        {
            Child = grid,
            Background = baseBackground,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(4, 2),
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        ToolTip.SetTip(item, chat.Title);

        void UpdateItem()
        {
            item.Background = itemHovered ? AccentHoverBrush : baseBackground;
            var highlighted = itemHovered || isActive;
            titleText.Foreground = highlighted ? AccentForeground : AppTheme.Foreground;
            pinText.Foreground = highlighted ? AccentForeground : pinNormalForeground;
            deleteText.Foreground = highlighted ? AccentForeground : deleteNormalForeground;
        }

        item.PointerEntered += (_, _) =>
        {
            itemHovered = true;
            UpdateItem();
        };
        item.PointerExited += (_, _) =>
        {
            itemHovered = false;
            UpdateItem();
        };
        item.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(item).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                ChatSelected?.Invoke(chat);
            }
        };

        return item;
    }

    private static Border CreateIconButton(
        TextBlock text,
        string tooltip,
        Action onClick,
        Func<bool>? isParentHighlighted = null)
    {
        var normalForeground = text.Foreground;
        var button = new Border
        {
            Child = text,
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2),
            MinWidth = 24,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        ToolTip.SetTip(button, tooltip);

        var isHovered = false;

        void Update()
        {
            button.Background = isHovered ? AccentHoverStrongBrush : Brushes.Transparent;
            var highlighted = isHovered || (isParentHighlighted?.Invoke() ?? false);
            text.Foreground = highlighted ? AccentForeground : normalForeground;
        }

        button.PointerEntered += (_, _) =>
        {
            isHovered = true;
            Update();
        };
        button.PointerExited += (_, _) =>
        {
            isHovered = false;
            Update();
        };
        button.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(button).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                onClick();
            }
        };

        return button;
    }
}
