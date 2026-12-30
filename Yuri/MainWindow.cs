using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Yuri.Controls;
using Yuri.Models;
using Yuri.Services;
using Yuri.Storage;
using Yuri.Styles;

namespace Yuri;

public class MainWindow : Window
{
    private const string WindowTitle = "AI Agent";
    private const double WindowWidth = 900;
    private const double WindowHeight = 650;

    private const double MessageSpacing = 8;
    private const double MessageMargin = 12;
    private const double ComposerMargin = 12;
    private const double ComposerColumnSpacing = 8;
    private const double InputMinHeight = 60;
    private const double BubbleMargin = 8;
    private const double BubblePadding = 10;
    private const double BubbleCornerRadius = 8;
    private const double BubbleMaxWidth = 600;

    private const string InputPlaceholder = "Введите сообщение...";
    private const string SendButtonText = "Отправить";
    private const string StopButtonText = "Стоп";
    private const string DefaultChatTitle = "Новый чат";
    private const int MaxChatTitleLength = 30;

    private readonly IChatTransport _transport;
    private readonly ChatStore _store;
    private readonly List<ChatSession> _chats = new();
    private ChatSession _activeChat = null!;
    private CancellationTokenSource? _cts;

    private ChatHistoryPanel _historyPanel = null!;
    private StackPanel _messages = null!;
    private TextBox _input = null!;
    private Button _send = null!;
    private Button _stop = null!;
    private ScrollViewer _scroll = null!;
    private Button _historyToggle = null!;
    private TextBlock _chatTitle = null!;

    public MainWindow() : this(new EchoTransport(), new ChatStore())
    {
    }

    public MainWindow(IChatTransport transport) : this(transport, new ChatStore())
    {
    }

    public MainWindow(IChatTransport transport, ChatStore store)
    {
        _transport = transport;
        _store = store;

        LoadChats();

        ConfigureWindow();
        Content = BuildUi();
        AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel);
        Closing += (_, _) => CancelCurrentRequest();
        Closed += (_, _) => _store.Dispose();

        RefreshHistoryPanel();
        ShowChat(_activeChat);
    }

    private void LoadChats()
    {
        _chats.AddRange(_store.LoadChats());

        if (_chats.Count == 0)
        {
            var initialChat = new ChatSession { Title = DefaultChatTitle };
            _chats.Add(initialChat);
            _store.SaveChat(initialChat);
        }

        _activeChat = _chats.OrderByDescending(chat => chat.IsPinned).First();
    }

    private void ConfigureWindow()
    {
        Title = WindowTitle;
        Width = WindowWidth;
        Height = WindowHeight;
        Background = AppTheme.WindowBackground;
    }

    private Control BuildUi()
    {
        _historyPanel = BuildHistoryPanel();
        var chatArea = BuildChatArea();

        var root = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*")
        };
        Grid.SetColumn(_historyPanel, 0);
        Grid.SetColumn(chatArea, 1);
        root.Children.Add(_historyPanel);
        root.Children.Add(chatArea);

        return root;
    }

    private ChatHistoryPanel BuildHistoryPanel()
    {
        var panel = new ChatHistoryPanel();
        panel.ChatSelected += OnChatSelected;
        panel.CreateChatRequested += OnCreateChatRequested;
        panel.DeleteChatRequested += OnDeleteChatRequested;
        panel.PinToggleRequested += OnPinToggleRequested;
        panel.CloseRequested += OnHistoryCloseRequested;
        return panel;
    }

    private Control BuildChatArea()
    {
        var topBar = new Border
        {
            Background = AppTheme.SurfaceBackground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = BuildTopBar()
        };
        var messagesView = BuildMessagesView();
        var composer = new Border
        {
            Background = AppTheme.SurfaceBackground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = BuildComposer()
        };

        var chatArea = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            Background = AppTheme.WindowBackground
        };
        Grid.SetRow(topBar, 0);
        Grid.SetRow(messagesView, 1);
        Grid.SetRow(composer, 2);
        chatArea.Children.Add(topBar);
        chatArea.Children.Add(messagesView);
        chatArea.Children.Add(composer);

        return chatArea;
    }

    private Control BuildTopBar()
    {
        _historyToggle = new Button { Content = "☰ История" };
        ToolTip.SetTip(_historyToggle, "Свернуть или развернуть панель истории");
        _historyToggle.Click += OnHistoryToggleClicked;

        _chatTitle = new TextBlock
        {
            Foreground = AppTheme.Foreground,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var bar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 8,
            Margin = new Thickness(12, 8)
        };
        Grid.SetColumn(_historyToggle, 0);
        Grid.SetColumn(_chatTitle, 1);
        bar.Children.Add(_historyToggle);
        bar.Children.Add(_chatTitle);

        return bar;
    }

    private ScrollViewer BuildMessagesView()
    {
        _messages = new StackPanel
        {
            Spacing = MessageSpacing,
            Margin = new Thickness(MessageMargin)
        };

        _scroll = new ScrollViewer
        {
            Content = _messages,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        return _scroll;
    }

    private Grid BuildComposer()
    {
        _input = new TextBox
        {
            AcceptsReturn = true,
            PlaceholderText = InputPlaceholder,
            MinHeight = InputMinHeight,
            TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.InputBackground,
            Foreground = AppTheme.Foreground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            CaretBrush = AppTheme.AccentBrush,
            SelectionBrush = AppTheme.AccentBrush,
            SelectionForegroundBrush = AppTheme.AccentForeground
        };

        _send = CreateSendButton();
        _stop = CreateStopButton();

        var composer = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            Margin = new Thickness(ComposerMargin),
            ColumnSpacing = ComposerColumnSpacing
        };
        Grid.SetColumn(_input, 0);
        Grid.SetColumn(_send, 1);
        Grid.SetColumn(_stop, 2);
        composer.Children.Add(_input);
        composer.Children.Add(_send);
        composer.Children.Add(_stop);

        return composer;
    }

    private Button CreateSendButton()
    {
        var button = new Button { Content = SendButtonText };
        button.Classes.Add("primary");
        button.Click += OnSendClicked;
        return button;
    }

    private Button CreateStopButton()
    {
        var button = new Button { Content = StopButtonText, IsEnabled = false };
        button.Click += OnStopClicked;
        return button;
    }

    private async void OnSendClicked(object? sender, RoutedEventArgs e)
    {
        await SendAsync();
    }

    private void OnStopClicked(object? sender, RoutedEventArgs e)
    {
        CancelCurrentRequest();
    }

    private async Task SendAsync()
    {
        var text = _input.Text?.Trim();
        if (string.IsNullOrEmpty(text)) return;

        var chat = _activeChat;
        _input.Text = "";
        var cts = new CancellationTokenSource();
        _cts = cts;
        SetStreaming(true);

        try
        {
            UpdateChatTitleFromMessage(chat, text);

            var userMessage = AddMessage(chat, MessageRole.User, text);
            _store.AddMessage(chat, userMessage);
            AppendBubble(userMessage);

            var assistantMessage = AddMessage(chat, MessageRole.Assistant, "");
            _store.AddMessage(chat, assistantMessage);
            var bubble = AppendBubble(assistantMessage);

            try
            {
                await StreamResponseAsync(chat, assistantMessage, bubble, cts.Token);
            }
            finally
            {
                _store.UpdateMessage(assistantMessage);
            }
        }
        catch (OperationCanceledException)
        {
            // остановлено пользователем
        }
        finally
        {
            cts.Dispose();
            if (ReferenceEquals(_cts, cts))
            {
                _cts = null;
                SetStreaming(false);
            }
        }
    }

    private Message AddMessage(ChatSession chat, MessageRole role, string content)
    {
        var message = new Message { Role = role, Content = content };
        chat.Messages.Add(message);
        return message;
    }

    private async Task StreamResponseAsync(
        ChatSession chat,
        Message assistantMessage,
        SelectableTextBlock bubble,
        CancellationToken ct)
    {
        await foreach (var chunk in _transport.SendAsync(chat.Messages, ct))
        {
            assistantMessage.Content += chunk;
            bubble.Text = assistantMessage.Content;
        }
    }

    private void UpdateChatTitleFromMessage(ChatSession chat, string text)
    {
        if (chat.Title != DefaultChatTitle) return;

        var title = text.ReplaceLineEndings(" ").Trim();
        if (title.Length == 0) return;

        chat.Title = title.Length <= MaxChatTitleLength
            ? title
            : $"{title[..MaxChatTitleLength]}…";

        _store.SaveChat(chat);
        RefreshHistoryPanel();
        if (ReferenceEquals(chat, _activeChat))
            _chatTitle.Text = chat.Title;
    }

    private void SetStreaming(bool isStreaming)
    {
        _send.IsEnabled = !isStreaming;
        _stop.IsEnabled = isStreaming;
    }

    private void CancelCurrentRequest()
    {
        _cts?.Cancel();
    }

    private void OnHistoryToggleClicked(object? sender, RoutedEventArgs e)
    {
        if (!_historyPanel.IsVisible)
        {
            OpenHistoryPanel();
            return;
        }

        if (_historyPanel.IsCollapsed)
            _historyPanel.Expand();
        else
            _historyPanel.Collapse();
    }

    private void OnHistoryCloseRequested()
    {
        CloseHistoryPanel();
    }

    private void CloseHistoryPanel()
    {
        _historyPanel.IsVisible = false;
    }

    private void OpenHistoryPanel()
    {
        _historyPanel.IsVisible = true;
        _historyPanel.Expand();
    }

    private void OnChatSelected(ChatSession chat)
    {
        if (ReferenceEquals(chat, _activeChat)) return;

        CancelCurrentRequest();
        _activeChat = chat;
        RefreshHistoryPanel();
        ShowChat(chat);
    }

    private void OnCreateChatRequested()
    {
        CancelCurrentRequest();

        var chat = new ChatSession { Title = DefaultChatTitle };
        _chats.Insert(0, chat);
        _activeChat = chat;
        _store.SaveChat(chat);

        RefreshHistoryPanel();
        ShowChat(chat);
        _input.Focus();
    }

    private void OnDeleteChatRequested(ChatSession chat)
    {
        if (!_chats.Contains(chat)) return;

        var deletingActiveChat = ReferenceEquals(chat, _activeChat);
        if (deletingActiveChat)
            CancelCurrentRequest();

        _chats.Remove(chat);
        _store.DeleteChat(chat.Id);

        if (_chats.Count == 0)
        {
            var newChat = new ChatSession { Title = DefaultChatTitle };
            _chats.Add(newChat);
            _activeChat = newChat;
            _store.SaveChat(newChat);
            RefreshHistoryPanel();
            ShowChat(newChat);
            return;
        }

        if (deletingActiveChat)
            _activeChat = _chats.OrderByDescending(c => c.IsPinned).First();

        RefreshHistoryPanel();

        if (deletingActiveChat)
            ShowChat(_activeChat);
    }

    private void OnPinToggleRequested(ChatSession chat)
    {
        chat.IsPinned = !chat.IsPinned;
        _store.SaveChat(chat);
        RefreshHistoryPanel();
    }

    private void RefreshHistoryPanel()
    {
        _historyPanel.SetChats(_chats, _activeChat);
    }

    private void ShowChat(ChatSession chat)
    {
        _messages.Children.Clear();

        foreach (var message in chat.Messages)
            AppendBubble(message, scrollToEnd: false);

        _scroll.ScrollToEnd();
        _chatTitle.Text = chat.Title;
    }

    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is not SelectableTextBlock)
            ClearSelection();

        // Если клик не по TextBox — снимаем фокус
        if (e.Source is not TextBox)
            TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
    }

    private void ClearSelection()
    {
        foreach (var block in _messages.Children.OfType<Border>().Select(border => border.Child).OfType<SelectableTextBlock>())
            block.ClearSelection();
    }

    private SelectableTextBlock AppendBubble(Message message, bool scrollToEnd = true)
    {
        var isUser = message.Role == MessageRole.User;

        var textBlock = new SelectableTextBlock
        {
            Text = message.Content,
            TextWrapping = TextWrapping.Wrap,
            Foreground = isUser ? AppTheme.AccentForeground : AppTheme.Foreground,
            SelectionBrush = isUser ? AppTheme.AccentForeground : AppTheme.AccentBrush,
            SelectionForegroundBrush = isUser ? AppTheme.AccentHoverBrush : AppTheme.AccentForeground
        };

        var bubble = new Border
        {
            Child = textBlock,
            Margin = new Thickness(BubbleMargin),
            Padding = new Thickness(BubblePadding),
            Background = isUser
                ? AppTheme.UserBubbleBackground
                : AppTheme.AssistantBubbleBackground,
            CornerRadius = new CornerRadius(BubbleCornerRadius),
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = BubbleMaxWidth
        };

        _messages.Children.Add(bubble);
        if (scrollToEnd)
            _scroll.ScrollToEnd();
        return textBlock;
    }
}