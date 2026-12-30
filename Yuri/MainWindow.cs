using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Yuri.Controls;
using Yuri.Controls.Markdown;
using Yuri.Controls.Settings;
using Yuri.Models;
using Yuri.Models.Settings;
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
    private readonly SettingsStore _settingsStore;
    private AppSettings _settings;
    private readonly List<ChatSession> _chats = new();
    private ChatSession _activeChat = null!;
    private CancellationTokenSource? _cts;
    private bool _updatingModelCombo;

    private ChatHistoryPanel _historyPanel = null!;
    private StackPanel _messages = null!;
    private TextBox _input = null!;
    private Button _send = null!;
    private Button _stop = null!;
    private ScrollViewer _scroll = null!;
    private Button _historyToggle = null!;
    private Button _settingsButton = null!;
    private ComboBox _modelCombo = null!;
    private TextBlock _chatTitle = null!;

    public MainWindow() : this(null, new ChatStore(), null)
    {
    }

    public MainWindow(IChatTransport transport) : this(transport, new ChatStore(), null)
    {
    }

    public MainWindow(IChatTransport? transport, ChatStore store, SettingsStore? settingsStore = null)
    {
        _store = store;
        _settingsStore = settingsStore ?? new SettingsStore();
        _settings = _settingsStore.Load();
        _transport = transport ?? new OpenAiChatTransport(() => _settings.Llm);

        LoadChats();

        ConfigureWindow();
        Content = BuildUi();
        AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel);
        Closing += (_, _) => CancelCurrentRequest();
        Closed += (_, _) => _store.Dispose();

        RefreshModelCombo();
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

        _settingsButton = new Button { Content = "⚙ Настройки" };
        ToolTip.SetTip(_settingsButton, "Открыть настройки");
        _settingsButton.Click += OnSettingsClicked;

        _chatTitle = new TextBlock
        {
            Foreground = AppTheme.Foreground,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        _modelCombo = new ComboBox
        {
            MinWidth = 180,
            MaxWidth = 240,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Avalonia.Automation.AutomationProperties.SetAutomationId(_modelCombo, "Main.ModelCombo");
        ToolTip.SetTip(_modelCombo, "Активный профиль модели");
        _modelCombo.SelectionChanged += OnModelSelectionChanged;

        var bar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"),
            ColumnSpacing = 8,
            Margin = new Thickness(12, 8)
        };
        Grid.SetColumn(_historyToggle, 0);
        Grid.SetColumn(_settingsButton, 1);
        Grid.SetColumn(_chatTitle, 2);
        Grid.SetColumn(_modelCombo, 3);
        bar.Children.Add(_historyToggle);
        bar.Children.Add(_settingsButton);
        bar.Children.Add(_chatTitle);
        bar.Children.Add(_modelCombo);

        return bar;
    }

    private void RefreshModelCombo()
    {
        _updatingModelCombo = true;
        try
        {
            var profiles = _settings.Llm.Models;
            _modelCombo.ItemsSource = profiles
                .Select(profile => string.IsNullOrWhiteSpace(profile.DisplayName)
                    ? profile.ModelId
                    : profile.DisplayName)
                .ToList();

            var active = _settings.Llm.GetActiveProfile();
            _modelCombo.SelectedIndex = active is null ? -1 : profiles.IndexOf(active);
            _modelCombo.IsEnabled = profiles.Count > 0;
        }
        finally
        {
            _updatingModelCombo = false;
        }
    }

    private void OnModelSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingModelCombo) return;

        var index = _modelCombo.SelectedIndex;
        if (index < 0 || index >= _settings.Llm.Models.Count) return;

        _settings.Llm.ActiveModelProfileId = _settings.Llm.Models[index].Id;
        SaveSettingsQuietly();
    }

    private async void OnSettingsClicked(object? sender, RoutedEventArgs e)
    {
        var window = new SettingsWindow(_settings, _settingsStore);
        var saved = await window.ShowDialog<bool>(this);
        if (!saved) return;

        _settings = window.Settings;
        RefreshModelCombo();
    }

    private void SaveSettingsQuietly()
    {
        try
        {
            _settingsStore.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Настройки не сохранились — не прерываем работу чата.
        }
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
        Avalonia.Automation.AutomationProperties.SetAutomationId(_input, "Main.Input");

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
            var view = AppendBubble(assistantMessage);

            try
            {
                await StreamResponseAsync(chat, assistantMessage, view, cts.Token);
                FinishReasoning(assistantMessage, view);
                _store.UpdateMessage(assistantMessage);
            }
            catch (OperationCanceledException)
            {
                FinishReasoning(assistantMessage, view);
                if (HasNoContent(assistantMessage))
                    RemovePlaceholder(chat, assistantMessage, view.Bubble);
                else
                    _store.UpdateMessage(assistantMessage);
            }
            catch (Exception ex)
            {
                FinishReasoning(assistantMessage, view);
                if (HasNoContent(assistantMessage))
                    RemovePlaceholder(chat, assistantMessage, view.Bubble);
                else
                    _store.UpdateMessage(assistantMessage);

                AppendErrorBubble(ex is ChatTransportException
                    ? ex.Message
                    : $"Ошибка запроса: {ex.Message}");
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
        MessageView view,
        CancellationToken ct)
    {
        try
        {
            await foreach (var chunk in _transport.SendAsync(chat.Messages, ct))
            {
                if (!string.IsNullOrEmpty(chunk.Reasoning))
                {
                    assistantMessage.Reasoning += chunk.Reasoning;
                    if (view.Reasoning is not null)
                    {
                        view.Reasoning.AppendStreaming(chunk.Reasoning);
                        if (view.Reasoning.IsExpanded)
                            _scroll.ScrollToEnd();
                    }
                }

                if (!string.IsNullOrEmpty(chunk.Content))
                {
                    view.Reasoning?.CompleteStreaming();
                    assistantMessage.Content += chunk.Content;
                    view.Markdown?.SetMarkdown(assistantMessage.Content);
                }
            }
        }
        finally
        {
            view.Markdown?.Flush(assistantMessage.Content);
        }
    }

    private static bool HasNoContent(Message message)
    {
        return string.IsNullOrEmpty(message.Content) && string.IsNullOrEmpty(message.Reasoning);
    }

    private static void FinishReasoning(Message message, MessageView view)
    {
        var panel = view.Reasoning;
        if (panel is null || !panel.HasReasoning) return;

        panel.Finish();
        if (panel.Duration is TimeSpan duration)
            message.ReasoningDurationMs = (long)Math.Round(duration.TotalMilliseconds);
    }

    private void RemovePlaceholder(ChatSession chat, Message message, Border bubble)
    {
        _messages.Children.Remove(bubble);
        chat.Messages.Remove(message);
        _store.DeleteMessage(message);
    }

    private void AppendErrorBubble(string text)
    {
        var textBlock = new SelectableTextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Foreground = AppTheme.ErrorBrush,
            SelectionBrush = AppTheme.AccentBrush,
            SelectionForegroundBrush = AppTheme.AccentForeground
        };

        var bubble = new Border
        {
            Child = textBlock,
            Margin = new Thickness(BubbleMargin),
            Padding = new Thickness(BubblePadding),
            Background = AppTheme.ErrorBubbleBackground,
            CornerRadius = new CornerRadius(BubbleCornerRadius),
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = BubbleMaxWidth
        };

        _messages.Children.Add(bubble);
        _scroll.ScrollToEnd();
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
        foreach (var block in _messages.GetVisualDescendants().OfType<SelectableTextBlock>())
            block.ClearSelection();
    }

    private MessageView AppendBubble(Message message, bool scrollToEnd = true)
    {
        var isUser = message.Role == MessageRole.User;

        SelectableTextBlock? textBlock = null;
        MarkdownView? markdown = null;
        if (isUser)
        {
            textBlock = new SelectableTextBlock
            {
                Text = message.Content,
                TextWrapping = TextWrapping.Wrap,
                Foreground = AppTheme.AccentForeground,
                SelectionBrush = AppTheme.AccentForeground,
                SelectionForegroundBrush = AppTheme.AccentHoverBrush
            };
        }
        else
        {
            markdown = new MarkdownView(
                AppTheme.Foreground,
                14,
                AppTheme.AccentBrush,
                AppTheme.AccentForeground);
            Avalonia.Automation.AutomationProperties.SetAutomationId(markdown, "Message.Assistant");
            markdown.SetMarkdown(message.Content, immediate: true);
        }

        ReasoningPanel? reasoning = null;
        if (!isUser)
        {
            reasoning = new ReasoningPanel();
            if (!string.IsNullOrEmpty(message.Reasoning))
            {
                reasoning.SetCompleted(
                    message.Reasoning,
                    message.ReasoningDurationMs is long durationMs
                        ? TimeSpan.FromMilliseconds(durationMs)
                        : null);
            }
        }

        var content = new StackPanel
        {
            Orientation = Orientation.Vertical
        };
        if (reasoning is not null)
            content.Children.Add(reasoning);
        if (markdown is not null)
            content.Children.Add(markdown);
        else if (textBlock is not null)
            content.Children.Add(textBlock);

        var bubble = new Border
        {
            Child = content,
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
        return new MessageView(bubble, textBlock, markdown, reasoning);
    }

    private sealed class MessageView
    {
        public MessageView(
            Border bubble,
            SelectableTextBlock? textBlock,
            MarkdownView? markdown,
            ReasoningPanel? reasoning)
        {
            Bubble = bubble;
            TextBlock = textBlock;
            Markdown = markdown;
            Reasoning = reasoning;
        }

        public Border Bubble { get; }

        public SelectableTextBlock? TextBlock { get; }

        public MarkdownView? Markdown { get; }

        public ReasoningPanel? Reasoning { get; }
    }
}