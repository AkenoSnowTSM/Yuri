using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Yuri.Models;

namespace Yuri.Controls;

public class ChatHistoryPanel : UserControl
{
    public const double ExpandedWidth = 260;
    public const double CollapsedWidth = 44;

    private static readonly IBrush PanelBackground = new SolidColorBrush(Color.Parse("#2B2B31"));
    private static readonly IBrush PanelBorderBrush = new SolidColorBrush(Color.Parse("#4C4C56"));
    private static readonly IBrush PanelForeground = new SolidColorBrush(Color.Parse("#F2F2F5"));
    private static readonly IBrush SecondaryForeground = new SolidColorBrush(Color.Parse("#B8B8C2"));
    private static readonly IBrush AccentBrush = new SolidColorBrush(Color.Parse("#E8A4C0"));
    private static readonly IBrush AccentHoverBrush = new SolidColorBrush(Color.Parse("#F6C0D5"));
    private static readonly IBrush AccentHoverStrongBrush = new SolidColorBrush(Color.Parse("#FFD6E5"));
    private static readonly IBrush AccentForeground = new SolidColorBrush(Color.Parse("#1F1F24"));
    private static readonly IBrush SeparatorBrush = new SolidColorBrush(Color.Parse("#4C4C56"));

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
            Background = PanelBackground,
            BorderBrush = PanelBorderBrush,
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
            Text = "Чаты",
            Foreground = PanelForeground,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };

        var createButton = CreateIconButton(
            new TextBlock { Text = "+", Foreground = AccentBrush, VerticalAlignment = VerticalAlignment.Center },
            "Создать чат",
            () => CreateChatRequested?.Invoke());
        var closeButton = CreateIconButton(
            new TextBlock { Text = "✕", Foreground = SecondaryForeground, VerticalAlignment = VerticalAlignment.Center },
            "Закрыть панель",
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
            Text = "Ч\nа\nт\nы",
            Foreground = PanelForeground,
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
            Foreground = isActive ? AccentForeground : PanelForeground,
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
            chat.IsPinned ? "Открепить чат" : "Закрепить чат",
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
            "Удалить чат",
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
            titleText.Foreground = highlighted ? AccentForeground : PanelForeground;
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
