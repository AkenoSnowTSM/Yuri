using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Yuri.Localization;
using Yuri.Models;
using Yuri.Styles;
using static Yuri.Styles.AppTheme;

namespace Yuri.Controls;

public class ChatHistoryPanel : UserControl
{
    public const double ExpandedWidth = 260;
    public const double CollapsedWidth = 44;

    private const int SearchDebounceMilliseconds = 175;

    private readonly StackPanel _chatList = new() { Spacing = 4 };
    private readonly DispatcherTimer _searchDebounceTimer;
    private readonly Dictionary<Guid, ChatSearchEntry> _searchIndex = new();
    private readonly Border _root;
    private readonly Control _expandedView;
    private readonly Control _collapsedView;

    private IReadOnlyList<ChatSession> _chats = Array.Empty<ChatSession>();
    private ChatSession? _activeChat;
    private TextBox? _searchBox;
    private Border? _clearSearchButton;
    private string _searchQuery = "";
    private bool _searchIndexDirty = true;
    private bool _suppressSearchTextChanged;

    public event Action<ChatSession>? ChatSelected;
    public event Action? CreateChatRequested;
    public event Action<ChatSession>? DeleteChatRequested;
    public event Action<ChatSession>? PinToggleRequested;
    public event Action? CloseRequested;

    public bool IsCollapsed { get; private set; }

    public ChatHistoryPanel()
    {
        _searchDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(SearchDebounceMilliseconds)
        };
        _searchDebounceTimer.Tick += OnSearchDebounceTick;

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
        _searchIndexDirty = true;
        Refresh();
    }

    public void Refresh()
    {
        _chatList.Children.Clear();

        var query = _searchQuery.Trim().ToLowerInvariant();
        var pinned = FilterAndSortChats(_chats.Where(chat => chat.IsPinned), query);
        var unpinned = FilterAndSortChats(_chats.Where(chat => !chat.IsPinned), query);

        if (pinned.Count == 0 && unpinned.Count == 0)
        {
            if (query.Length > 0)
                _chatList.Children.Add(CreateEmptySearchState());
            return;
        }

        AddChatGroups(pinned);
        if (pinned.Count > 0 && unpinned.Count > 0)
            _chatList.Children.Add(CreateSeparator());
        AddChatGroups(unpinned);
    }

    private List<ChatSession> FilterAndSortChats(IEnumerable<ChatSession> chats, string lowerQuery)
    {
        return chats
            .Where(chat => MatchesSearch(chat, lowerQuery))
            .OrderByDescending(GetEffectiveUpdatedAt)
            .ThenByDescending(chat => chat.CreatedAt)
            .ThenBy(chat => chat.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private bool MatchesSearch(ChatSession chat, string lowerQuery)
    {
        if (lowerQuery.Length == 0) return true;

        EnsureSearchIndex();
        if (!_searchIndex.TryGetValue(chat.Id, out var entry))
            return false;

        return entry.Title.Contains(lowerQuery, StringComparison.Ordinal)
               || entry.Content.Contains(lowerQuery, StringComparison.Ordinal);
    }

    private void EnsureSearchIndex()
    {
        if (!_searchIndexDirty) return;

        _searchIndex.Clear();
        foreach (var chat in _chats)
        {
            var content = new StringBuilder();
            foreach (var message in chat.Messages)
            {
                if (!string.IsNullOrEmpty(message.Content))
                    content.Append(message.Content).Append('\n');
                if (!string.IsNullOrEmpty(message.FinalContent))
                    content.Append(message.FinalContent).Append('\n');
            }

            _searchIndex[chat.Id] = new ChatSearchEntry(
                (chat.Title ?? string.Empty).ToLowerInvariant(),
                content.ToString().ToLowerInvariant());
        }

        _searchIndexDirty = false;
    }

    private void AddChatGroups(List<ChatSession> chats)
    {
        if (chats.Count == 0) return;

        foreach (var group in GroupChatsByDate(chats))
        {
            _chatList.Children.Add(CreateGroupHeader(group.Label));
            foreach (var chat in group.Chats)
                _chatList.Children.Add(CreateChatItem(chat));
        }
    }

    private static List<ChatDateGroup> GroupChatsByDate(List<ChatSession> chats)
    {
        var today = DateTime.Today;
        var culture = GetUiCulture();
        var groups = new List<ChatDateGroup>();

        foreach (var chat in chats)
        {
            var (key, label) = GetDateGroup(GetEffectiveUpdatedAt(chat), today, culture);
            if (groups.Count == 0 || !string.Equals(groups[^1].Key, key, StringComparison.Ordinal))
                groups.Add(new ChatDateGroup(key, label, new List<ChatSession>()));
            groups[^1].Chats.Add(chat);
        }

        return groups;
    }

    private static (string Key, string Label) GetDateGroup(DateTime updatedAt, DateTime today, CultureInfo culture)
    {
        var date = updatedAt.Date;
        if (date >= today)
            return ("today", Loc.T("history.group.today"));
        if (date >= today.AddDays(-1))
            return ("yesterday", Loc.T("history.group.yesterday"));
        if (date >= today.AddDays(-7))
            return ("days7", Loc.T("history.group.days7"));
        if (date >= today.AddDays(-30))
            return ("days30", Loc.T("history.group.days30"));

        var monthName = culture.DateTimeFormat.GetMonthName(date.Month);
        if (!string.IsNullOrEmpty(monthName))
            monthName = char.ToUpper(monthName[0], culture) + monthName[1..];
        return ($"month:{date.Year:D4}-{date.Month:D2}", $"{monthName} {date.Year}");
    }

    private static DateTime GetEffectiveUpdatedAt(ChatSession chat)
    {
        if (chat.UpdatedAt != default) return chat.UpdatedAt;
        if (chat.CreatedAt != default) return chat.CreatedAt;
        return DateTime.Today;
    }

    private static CultureInfo GetUiCulture()
    {
        return CultureInfo.GetCultureInfo(Loc.CurrentCode == Loc.RussianCode ? "ru-RU" : "en-US");
    }

    private static Control CreateGroupHeader(string label)
    {
        return new TextBlock
        {
            Text = label,
            Foreground = SecondaryForeground,
            FontSize = AppTheme.FontSizeSmall,
            FontWeight = FontWeight.SemiBold,
            Opacity = 0.8,
            Margin = new Thickness(4, 6, 4, 1),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
    }

    private static Control CreateEmptySearchState()
    {
        return new TextBlock
        {
            Text = Loc.T("history.search.empty"),
            Foreground = SecondaryForeground,
            FontSize = AppTheme.FontSizeBody,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(8, 16, 8, 8)
        };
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

        var searchBox = new TextBox
        {
            PlaceholderText = Loc.T("history.search.placeholder"),
            FontSize = AppTheme.FontSizeBody,
            MinHeight = 34,
            Padding = new Thickness(28, 6, 28, 6),
            Background = AppTheme.InputBackground,
            Foreground = AppTheme.Foreground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            CaretBrush = AccentBrush,
            SelectionBrush = AccentBrush,
            SelectionForegroundBrush = AccentForeground
        };
        _searchBox = searchBox;
        searchBox.TextChanged += OnSearchTextChanged;
        searchBox.KeyDown += OnSearchKeyDown;

        var searchIcon = new TextBlock
        {
            Text = "🔍",
            Foreground = SecondaryForeground,
            FontSize = AppTheme.FontSizeBody,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(9, 0, 0, 0),
            IsHitTestVisible = false
        };

        var clearText = new TextBlock
        {
            Text = "✕",
            Foreground = SecondaryForeground,
            VerticalAlignment = VerticalAlignment.Center
        };
        var clearButton = CreateIconButton(
            clearText,
            Loc.T("history.search.clear"),
            ClearSearch);
        clearButton.HorizontalAlignment = HorizontalAlignment.Right;
        clearButton.VerticalAlignment = VerticalAlignment.Center;
        clearButton.Margin = new Thickness(0, 0, 2, 0);
        clearButton.IsVisible = false;
        _clearSearchButton = clearButton;

        var searchGrid = new Grid();
        searchGrid.Children.Add(searchBox);
        searchGrid.Children.Add(searchIcon);
        searchGrid.Children.Add(clearButton);

        var searchArea = new Border
        {
            Child = searchGrid,
            Margin = new Thickness(8, 0, 8, 6)
        };

        var scroll = new ScrollViewer
        {
            Content = _chatList,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(8, 0, 8, 8)
        };

        var grid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*")
        };
        Grid.SetRow(header, 0);
        Grid.SetRow(searchArea, 1);
        Grid.SetRow(scroll, 2);
        grid.Children.Add(header);
        grid.Children.Add(searchArea);
        grid.Children.Add(scroll);
        return grid;
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_clearSearchButton is not null)
            _clearSearchButton.IsVisible = !string.IsNullOrEmpty(_searchBox?.Text);

        if (_suppressSearchTextChanged) return;

        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void OnSearchDebounceTick(object? sender, EventArgs e)
    {
        _searchDebounceTimer.Stop();
        var query = (_searchBox?.Text ?? string.Empty).Trim();
        if (string.Equals(query, _searchQuery, StringComparison.Ordinal))
            return;

        _searchQuery = query;
        Refresh();
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(_searchBox?.Text))
        {
            ClearSearch();
            e.Handled = true;
        }
    }

    private void ClearSearch()
    {
        _searchDebounceTimer.Stop();
        _suppressSearchTextChanged = true;
        try
        {
            if (_searchBox is not null)
                _searchBox.Text = string.Empty;
        }
        finally
        {
            _suppressSearchTextChanged = false;
        }

        if (_clearSearchButton is not null)
            _clearSearchButton.IsVisible = false;

        if (_searchQuery.Length == 0)
            return;

        _searchQuery = string.Empty;
        Refresh();
        _searchBox?.Focus();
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
            Padding = new Thickness(4, 3),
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
            Padding = new Thickness(4, 3),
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

    private sealed record ChatSearchEntry(string Title, string Content);

    private sealed record ChatDateGroup(string Key, string Label, List<ChatSession> Chats);
}
