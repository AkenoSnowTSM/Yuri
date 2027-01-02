using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Yuri.Controls;
using Yuri.Controls.Markdown;
using Yuri.Controls.Settings;
using Yuri.Localization;
using Yuri.Models;
using Yuri.Models.Settings;
using Yuri.Services;
using Yuri.Services.Agent;
using Yuri.Storage;
using Yuri.Styles;

namespace Yuri;

public partial class MainWindow : Window
{
    private const string WindowTitle = "Yuri AI";
    private const double WindowWidth = 1120;
    private const double WindowHeight = 650;
    private const double RightSidebarDefaultWidth = 360;
    private const double RightSidebarMinWidth = 280;
    private const double RightSidebarMaxWidth = 640;

    private const double MessageSpacing = 8;
    private const double MessageMargin = 12;
    private const double ComposerMargin = 12;
    private const double ComposerColumnSpacing = 8;
    private const double InputMinHeight = 68;
    private const double BubbleMargin = 8;
    private const double BubblePadding = 11;
    private const double BubbleCornerRadius = 8;
    private const double BubbleMaxWidth = 660;

    private static string InputPlaceholder => Loc.T("main.input.placeholder");
    private static string SendButtonText => Loc.T("main.send");
    private static string StopButtonText => Loc.T("main.stop");
    private static string DefaultChatTitle => Loc.T("chat.default_title");
    private static bool IsDefaultChatTitle(string? title) =>
        string.Equals(title, DefaultChatTitle, StringComparison.OrdinalIgnoreCase)
        || string.Equals(title, "Новый чат", StringComparison.OrdinalIgnoreCase)
        || string.Equals(title, "New chat", StringComparison.OrdinalIgnoreCase);
    private const int MaxChatTitleLength = 30;
    private static string EmptyAgentFinalReminder => Loc.T("main.prompt.empty_final_reminder");

    private static readonly HashSet<string> ParallelReadOnlyTools = new(StringComparer.OrdinalIgnoreCase)
    {
        AgentToolNames.ListFiles,
        AgentToolNames.ReadFile,
        AgentToolNames.SearchText,
        AgentToolNames.FindFiles,
        AgentToolNames.GetFileInfo,
        AgentToolNames.ListArchive,
        AgentToolNames.ReadImage
    };

    private static bool IsParallelReadOnlyTool(string name) => ParallelReadOnlyTools.Contains(name);

    private static string BuildToolCallSignature(ChatToolCall call)
    {
        var arguments = call.Arguments ?? "";
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);
            arguments = SerializeCanonicalJson(document.RootElement, skipTopLevelDescription: true);
        }
        catch (JsonException)
        {
            arguments = arguments.Trim();
        }

        return call.Name + "\n" + arguments;
    }

    private static string SerializeCanonicalJson(JsonElement element, bool skipTopLevelDescription = false)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var properties = element.EnumerateObject()
                    .Where(property => !(skipTopLevelDescription && property.NameEquals("description")))
                    .OrderBy(property => property.Name, StringComparer.Ordinal)
                    .Select(property => JsonSerializer.Serialize(property.Name) + ":" +
                                        SerializeCanonicalJson(property.Value));
                return "{" + string.Join(",", properties) + "}";
            case JsonValueKind.Array:
                var items = element.EnumerateArray().Select(item => SerializeCanonicalJson(item));
                return "[" + string.Join(",", items) + "]";
            default:
                return JsonSerializer.Serialize(element);
        }
    }

    private static void AppendToolStepPanel(StackPanel blocksPanel, ToolStepPanel panel)
    {
        if (blocksPanel.Children.Count > 0)
        {
            var last = blocksPanel.Children[blocksPanel.Children.Count - 1];
            if (last is ToolStepGroupPanel group
                && string.Equals(group.ToolName, panel.Step.Name, StringComparison.OrdinalIgnoreCase))
            {
                group.AddStep(panel);
                return;
            }

            if (last is ToolStepPanel previous
                && string.Equals(previous.Step.Name, panel.Step.Name, StringComparison.OrdinalIgnoreCase))
            {
                blocksPanel.Children.RemoveAt(blocksPanel.Children.Count - 1);
                var newGroup = new ToolStepGroupPanel(panel.Step.Name);
                newGroup.AddStep(previous);
                newGroup.AddStep(panel);
                blocksPanel.Children.Add(newGroup);
                return;
            }
        }

        blocksPanel.Children.Add(panel);
    }

    private static IEnumerable<ToolStepPanel> GetToolStepPanels(StackPanel? blocksPanel)
    {
        if (blocksPanel is null) yield break;

        foreach (var child in blocksPanel.Children)
        {
            if (child is ToolStepPanel panel)
            {
                yield return panel;
            }
            else if (child is ToolStepGroupPanel group)
            {
                foreach (var groupPanel in group.Steps)
                    yield return groupPanel;
            }
        }
    }

    private static string BuildSoftStepLimitReminder(int used, int limit)
    {
        var remaining = Math.Max(0, limit - used);
        return Loc.F("main.prompt.soft_step_limit", used, limit, remaining);
    }

    private static string BuildStepLimitNotice(int limit)
    {
        return Loc.F("main.step_limit_notice", limit);
    }

    private static string BuildLoopNotice(string toolName)
    {
        return Loc.F("main.loop_notice", toolName);
    }

    private readonly IChatTransport _transport;
    private readonly ChatStore _store;
    private readonly SettingsStore _settingsStore;
    private readonly CurrencyRateService _currency = new();
    private readonly FileSnapshotStore _fileSnapshots = new();
    private readonly FileChangeTracker _fileChangeTracker;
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
    private Button _attachButton = null!;
    private AttachmentPreviewBar _attachmentPreview = null!;
    private Border _noticeBar = null!;
    private TextBlock _noticeText = null!;
    private Border _composerBorder = null!;
    private ImageOverlay _imageOverlay = null!;
    private ContextUsageIndicator _contextUsage = null!;
    private Button _modeChatButton = null!;
    private Button _modeAgentButton = null!;
    private StackPanel _agentControlsPanel = null!;
    private Button _manualProfileButton = null!;
    private Button _autopilotProfileButton = null!;
    private Button _chatContextChip = null!;
    private Popup _chatContextPopup = null!;
    private Button _chatToolsChip = null!;
    private Popup _chatToolsPopup = null!;
    private readonly Dictionary<string, CheckBox> _chatToolsChecks = new(StringComparer.OrdinalIgnoreCase);
    private TextBlock? _chatToolsCountText;
    private bool _updatingChatToolsUi;
    private Popup _mentionPopup = null!;
    private StackPanel _mentionList = null!;
    private readonly List<MentionSuggestion> _mentionSuggestions = new();
    private readonly List<Button> _mentionSuggestionButtons = new();
    private readonly List<MessageReference> _pendingReferences = new();
    private List<MentionSuggestion>? _mentionAllEntries;
    private string? _mentionCacheKey;
    private int _mentionStart = -1;
    private int _mentionEnd = -1;
    private string _mentionQuery = "";
    private int _mentionSelectedIndex = -1;
    private bool _mentionSuppressRefresh;
    private bool _mentionDismissed;
    private readonly List<MessageView> _messageViews = new();
    private readonly List<Attachment> _pendingAttachments = new();
    private MessageView? _editingView;
    private bool _composerDragActive;
    private RightSidebarPanel _rightSidebar = null!;
    private Border _rightSidebarSplitter = null!;
    private Button _rightSidebarToggle = null!;
    private bool _rightSidebarVisible = true;
    private double _rightSidebarWidth = RightSidebarDefaultWidth;
    private bool _resizingRightSidebar;
    private double _rightSidebarDragStartX;
    private double _rightSidebarDragStartWidth;

    public MainWindow() : this(null, new ChatStore(), null)
    {
    }

    public MainWindow(IChatTransport transport) : this(transport, new ChatStore(), null)
    {
    }

    public MainWindow(IChatTransport? transport, ChatStore store, SettingsStore? settingsStore = null)
    {
        _store = store;
        _fileChangeTracker = new FileChangeTracker(_fileSnapshots);
        _settingsStore = settingsStore ?? new SettingsStore();
        _settings = _settingsStore.Load();
        Loc.SetLanguage(_settings.Language);
        if (SkillService.EnsureDefaultSkills(_settings.Agent))
            SaveSettingsQuietly();
        _transport = transport ?? new OpenAiChatTransport(() => _settings.Llm);
        _currency.RatesChanged += OnCurrencyRatesChanged;
        _currency.RefreshIfStale();

        LoadChats();

        ConfigureWindow();
        Content = BuildUi();
        InitializeAutoScroll();
        AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel);
        Closing += (_, _) => CancelCurrentRequest();
        Closed += (_, _) =>
        {
            StopAutoScroll();
            _imageOverlay?.Hide();
            _store.Dispose();
        };

        RefreshModelCombo();
        RefreshHistoryPanel();
        ShowChat(_activeChat);
    }

    private ChatSession CreateNewChatSession()
    {
        return new ChatSession
        {
            Title = DefaultChatTitle,
            ConfirmationMode = _settings.Agent.DefaultConfirmationMode,
            EnabledSkillIds = _settings.Agent.DefaultSkillIds.ToList(),
            EnabledToolIds = AgentToolAvailability.GetGlobalToolIds(_settings.Agent)
        };
    }

    private void LoadChats()
    {
        _chats.AddRange(_store.LoadChats());

        // Фиксируем глобальные наборы инструментов и навыков в существующих чатах,
        // чтобы последующие изменения общих настроек их не затрагивали.
        foreach (var chat in _chats)
        {
            var changed = false;
            if (chat.EnabledSkillIds is null)
            {
                chat.EnabledSkillIds = _settings.Agent.DefaultSkillIds.ToList();
                changed = true;
            }

            if (chat.EnabledToolIds is null)
            {
                chat.EnabledToolIds = AgentToolAvailability.GetGlobalToolIds(_settings.Agent);
                changed = true;
            }

            if (changed)
                _store.SaveChat(chat);
        }

        if (_chats.Count == 0)
        {
            var initialChat = CreateNewChatSession();
            _chats.Add(initialChat);
            _store.SaveChat(initialChat);
        }

        _activeChat = _chats.OrderByDescending(chat => chat.IsPinned).First();
    }

    private void ConfigureWindow()
    {
        Title = WindowTitle;
        AppIcon.Apply(this);
        Width = WindowWidth;
        Height = WindowHeight;
        Background = AppTheme.WindowBackground;
    }

    private Control BuildUi()
    {
        _historyPanel = BuildHistoryPanel();
        var chatArea = BuildChatArea();
        _rightSidebar = BuildRightSidebarPanel();
        _rightSidebar.Width = _rightSidebarWidth;
        _rightSidebar.IsVisible = _rightSidebarVisible;

        _rightSidebarSplitter = new Border
        {
            Width = 5,
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.SizeWestEast),
            IsVisible = _rightSidebarVisible
        };
        _rightSidebarSplitter.PointerPressed += OnRightSidebarSplitterPointerPressed;
        _rightSidebarSplitter.PointerMoved += OnRightSidebarSplitterPointerMoved;
        _rightSidebarSplitter.PointerReleased += OnRightSidebarSplitterPointerReleased;
        _rightSidebarSplitter.PointerCaptureLost += (_, _) => _resizingRightSidebar = false;

        var root = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto")
        };
        _imageOverlay = new ImageOverlay { ZIndex = 100 };
        Grid.SetColumnSpan(_imageOverlay, 4);

        Grid.SetColumn(_historyPanel, 0);
        Grid.SetColumn(chatArea, 1);
        Grid.SetColumn(_rightSidebarSplitter, 2);
        Grid.SetColumn(_rightSidebar, 3);
        root.Children.Add(_historyPanel);
        root.Children.Add(chatArea);
        root.Children.Add(_rightSidebarSplitter);
        root.Children.Add(_rightSidebar);
        root.Children.Add(_imageOverlay);

        return root;
    }

    private RightSidebarPanel BuildRightSidebarPanel()
    {
        var panel = new RightSidebarPanel();
        Avalonia.Automation.AutomationProperties.SetAutomationId(panel, "Main.RightSidebar");
        panel.AddDirectoryRequested += OnRightSidebarAddDirectoryRequested;
        panel.RemoveDirectoryRequested += OnRightSidebarRemoveDirectoryRequested;
        panel.OpenDirectoryRequested += OnRightSidebarOpenDirectoryRequested;
        panel.AcceptRequested += OnRightSidebarAcceptRequested;
        panel.CancelRequested += OnRightSidebarCancelRequested;
        panel.AcceptAllRequested += OnRightSidebarAcceptAllRequested;
        panel.CancelAllRequested += OnRightSidebarCancelAllRequested;
        return panel;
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
        var autoScrollOverlay = BuildAutoScrollOverlay();
        var composer = new Border
        {
            Background = AppTheme.SurfaceBackground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = BuildComposer()
        };
        _composerBorder = composer;
        DragDrop.SetAllowDrop(composer, true);
        DragDrop.AddDragOverHandler(composer, OnComposerDragOver);
        DragDrop.AddDragLeaveHandler(composer, OnComposerDragLeave);
        DragDrop.AddDropHandler(composer, OnComposerDrop);

        var chatArea = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            Background = AppTheme.WindowBackground
        };
        Grid.SetRow(topBar, 0);
        Grid.SetRow(messagesView, 1);
        Grid.SetRow(autoScrollOverlay, 1);
        Grid.SetRow(composer, 2);
        chatArea.Children.Add(topBar);
        chatArea.Children.Add(messagesView);
        chatArea.Children.Add(autoScrollOverlay);
        chatArea.Children.Add(composer);

        return chatArea;
    }

    private Control BuildTopBar()
    {
        _historyToggle = new Button { Content = Loc.T("main.history_button") };
        ToolTip.SetTip(_historyToggle, Loc.T("main.history_tooltip"));
        _historyToggle.Click += OnHistoryToggleClicked;

        _settingsButton = new Button { Content = Loc.T("main.settings_button") };
        ToolTip.SetTip(_settingsButton, Loc.T("main.settings_tooltip"));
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
        ToolTip.SetTip(_modelCombo, Loc.T("main.model_combo_tooltip"));
        _modelCombo.SelectionChanged += OnModelSelectionChanged;

        _rightSidebarToggle = new Button { Content = Loc.T("main.right_sidebar_button") };
        Avalonia.Automation.AutomationProperties.SetAutomationId(_rightSidebarToggle, "Main.RightSidebarToggle");
        ToolTip.SetTip(_rightSidebarToggle, Loc.T("main.right_sidebar_tooltip"));
        _rightSidebarToggle.Click += OnRightSidebarToggleClicked;

        var bar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"),
            ColumnSpacing = 8,
            Margin = new Thickness(12, 8)
        };
        Grid.SetColumn(_historyToggle, 0);
        Grid.SetColumn(_settingsButton, 1);
        Grid.SetColumn(_chatTitle, 2);
        Grid.SetColumn(_modelCombo, 3);
        Grid.SetColumn(_rightSidebarToggle, 4);
        bar.Children.Add(_historyToggle);
        bar.Children.Add(_settingsButton);
        bar.Children.Add(_chatTitle);
        bar.Children.Add(_modelCombo);
        bar.Children.Add(_rightSidebarToggle);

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
        RefreshContextUsage();
    }

    private async void OnSettingsClicked(object? sender, RoutedEventArgs e)
    {
        var window = new SettingsWindow(_settings, _settingsStore);
        var saved = await window.ShowDialog<bool>(this);
        if (!saved) return;

        _settings = window.Settings;
        RefreshModelCombo();
        UpdateComposerAgentUi();
        _currency.RefreshIfStale();
        RefreshContextUsage();
        RefreshAllMessageStats();
        RefreshRightSidebar();

        if (!string.Equals(_settings.Language, Loc.CurrentCode, StringComparison.OrdinalIgnoreCase))
            ShowNotice(Loc.T("settings.general.restart_notice"));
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

    private Control BuildComposer()
    {
        _input = new TextBox
        {
            AcceptsReturn = true,
            PlaceholderText = InputPlaceholder,
            FontSize = AppTheme.FontSizeMessage,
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
        _input.PastingFromClipboard += OnInputPastingFromClipboard;
        _input.TextChanged += OnInputTextChanged;
        _input.AddHandler(KeyDownEvent, OnInputKeyDown, RoutingStrategies.Tunnel);
        _input.KeyUp += OnInputKeyUp;
        _input.PointerReleased += OnInputPointerReleased;

        _attachButton = new Button
        {
            Content = "📎",
            FontSize = 18,
            Padding = new Thickness(10, 0),
            MinHeight = InputMinHeight,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        Avalonia.Automation.AutomationProperties.SetAutomationId(_attachButton, "Composer.Attach");
        Avalonia.Automation.AutomationProperties.SetName(_attachButton, Loc.T("main.attach"));
        ToolTip.SetTip(_attachButton, Loc.T("main.attach"));
        _attachButton.Click += OnAttachClicked;

        _send = CreateSendButton();
        _stop = CreateStopButton();

        _noticeText = new TextBlock
        {
            Foreground = AppTheme.ErrorBrush,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var noticeCloseText = new TextBlock
        {
            Text = "✕",
            Foreground = AppTheme.SecondaryForeground,
            VerticalAlignment = VerticalAlignment.Center
        };
        var noticeClose = new Button
        {
            Content = noticeCloseText,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 2),
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        noticeClose.Resources["ButtonBackground"] = Brushes.Transparent;
        noticeClose.Resources["ButtonBackgroundPointerOver"] = Brushes.Transparent;
        noticeClose.Resources["ButtonBackgroundPressed"] = Brushes.Transparent;
        noticeClose.Resources["ButtonBorderBrush"] = Brushes.Transparent;
        noticeClose.Resources["ButtonBorderBrushPointerOver"] = Brushes.Transparent;
        noticeClose.Resources["ButtonBorderBrushPressed"] = Brushes.Transparent;
        Avalonia.Automation.AutomationProperties.SetAutomationId(noticeClose, "Composer.Notice.Close");
        Avalonia.Automation.AutomationProperties.SetName(noticeClose, Loc.T("main.notice_close"));
        noticeClose.Click += (_, _) => HideNotice();

        var noticeGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8
        };
        Grid.SetColumn(_noticeText, 0);
        Grid.SetColumn(noticeClose, 1);
        noticeGrid.Children.Add(_noticeText);
        noticeGrid.Children.Add(noticeClose);

        _noticeBar = new Border
        {
            Background = AppTheme.ErrorBubbleBackground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6),
            Margin = new Thickness(0, 0, 0, 8),
            IsVisible = false,
            Child = noticeGrid
        };
        Avalonia.Automation.AutomationProperties.SetAutomationId(_noticeBar, "Composer.Notice");

        _attachmentPreview = new AttachmentPreviewBar
        {
            Margin = new Thickness(0, 0, 0, 8)
        };

        var inputRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            ColumnSpacing = ComposerColumnSpacing
        };
        Grid.SetColumn(_attachButton, 0);
        Grid.SetColumn(_input, 1);
        Grid.SetColumn(_send, 2);
        Grid.SetColumn(_stop, 3);
        inputRow.Children.Add(_attachButton);
        inputRow.Children.Add(_input);
        inputRow.Children.Add(_send);
        inputRow.Children.Add(_stop);

        var composer = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Margin = new Thickness(ComposerMargin)
        };
        _contextUsage = new ContextUsageIndicator
        {
            VerticalAlignment = VerticalAlignment.Center
        };

        _modeChatButton = CreateSegmentedButton(Loc.T("main.mode.chat"), "Composer.Mode.Chat", OnModeChatClicked);
        ToolTip.SetTip(_modeChatButton, Loc.T("main.mode.chat_tip"));
        _modeAgentButton = CreateSegmentedButton(Loc.T("main.mode.agent"), "Composer.Mode.Agent", OnModeAgentClicked);
        ToolTip.SetTip(_modeAgentButton, Loc.T("main.mode.agent_tip"));
        var modePanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4
        };
        modePanel.Children.Add(_modeChatButton);
        modePanel.Children.Add(_modeAgentButton);

        _manualProfileButton = CreateSegmentedButton(Loc.T("main.profile.manual"), "Composer.Profile.Manual", OnManualProfileClicked);
        ToolTip.SetTip(_manualProfileButton, Loc.T("main.profile.manual_tip"));
        _autopilotProfileButton = CreateSegmentedButton(Loc.T("main.profile.autopilot"), "Composer.Profile.Autopilot", OnAutopilotProfileClicked);
        ToolTip.SetTip(_autopilotProfileButton, Loc.T("main.profile.autopilot_tip"));
        var profilePanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4
        };
        profilePanel.Children.Add(_manualProfileButton);
        profilePanel.Children.Add(_autopilotProfileButton);

        _chatContextChip = new Button
        {
            Content = Loc.T("main.context_chip"),
            FontSize = AppTheme.FontSizeBody,
            Padding = new Thickness(9, 4),
            VerticalAlignment = VerticalAlignment.Center
        };
        Avalonia.Automation.AutomationProperties.SetAutomationId(_chatContextChip, "Composer.ChatContext");
        Avalonia.Automation.AutomationProperties.SetName(_chatContextChip, Loc.T("main.context_chip_name"));
        _chatContextChip.Click += OnChatContextChipClicked;

        _chatToolsChip = new Button
        {
            Content = Loc.T("main.tools_chip"),
            FontSize = AppTheme.FontSizeBody,
            Padding = new Thickness(9, 4),
            VerticalAlignment = VerticalAlignment.Center
        };
        Avalonia.Automation.AutomationProperties.SetAutomationId(_chatToolsChip, "Composer.ChatTools");
        Avalonia.Automation.AutomationProperties.SetName(_chatToolsChip, Loc.T("main.tools_chip_name"));
        _chatToolsChip.Click += OnChatToolsChipClicked;

        _agentControlsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false
        };
        _agentControlsPanel.Children.Add(profilePanel);
        _agentControlsPanel.Children.Add(_chatContextChip);
        _agentControlsPanel.Children.Add(_chatToolsChip);

        var leftControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        leftControls.Children.Add(modePanel);
        leftControls.Children.Add(_agentControlsPanel);

        _chatContextPopup = new Popup
        {
            Placement = PlacementMode.TopEdgeAlignedLeft,
            IsLightDismissEnabled = true,
            PlacementTarget = _chatContextChip
        };

        _chatToolsPopup = new Popup
        {
            Placement = PlacementMode.TopEdgeAlignedLeft,
            IsLightDismissEnabled = true,
            PlacementTarget = _chatToolsChip
        };

        _mentionList = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 2
        };
        var mentionScroll = new ScrollViewer
        {
            Content = _mentionList,
            MaxHeight = 240,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var mentionBorder = new Border
        {
            Background = AppTheme.SurfaceElevated,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(4),
            Width = 420,
            Child = mentionScroll
        };
        _mentionPopup = new Popup
        {
            Placement = PlacementMode.TopEdgeAlignedLeft,
            IsLightDismissEnabled = true,
            PlacementTarget = _input,
            Child = mentionBorder
        };

        var bottomRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            Margin = new Thickness(0, 6, 0, 0)
        };
        Grid.SetColumn(leftControls, 0);
        Grid.SetColumn(_contextUsage, 1);
        bottomRow.Children.Add(leftControls);
        bottomRow.Children.Add(_contextUsage);

        composer.Children.Add(_noticeBar);
        composer.Children.Add(_attachmentPreview);
        composer.Children.Add(inputRow);
        composer.Children.Add(bottomRow);
        composer.Children.Add(_chatContextPopup);
        composer.Children.Add(_chatToolsPopup);
        composer.Children.Add(_mentionPopup);

        UpdateComposerAgentUi();
        return composer;
    }

    private static Button CreateSegmentedButton(string text, string automationId, EventHandler<RoutedEventArgs> onClick)
    {
        var button = new Button
        {
            Content = text,
            FontSize = AppTheme.FontSizeBody,
            Padding = new Thickness(9, 4),
            CornerRadius = new CornerRadius(6)
        };
        Avalonia.Automation.AutomationProperties.SetAutomationId(button, automationId);
        button.Click += onClick;
        return button;
    }

    private static void ApplySegmentedButtonStyle(Button button, bool active)
    {
        button.Background = active ? AppTheme.AccentBrush : AppTheme.InputBackground;
        button.Foreground = active ? AppTheme.AccentForeground : AppTheme.Foreground;
        button.BorderBrush = active ? AppTheme.AccentBrush : AppTheme.BorderBrush;
        button.BorderThickness = new Thickness(1);
        button.Resources["ButtonBackground"] = active ? AppTheme.AccentBrush : AppTheme.InputBackground;
        button.Resources["ButtonBackgroundPointerOver"] = active ? AppTheme.AccentHoverBrush : AppTheme.SurfaceElevated;
        button.Resources["ButtonBackgroundPressed"] = active ? AppTheme.AccentBrush : AppTheme.SurfaceBackground;
        button.Resources["ButtonForeground"] = active ? AppTheme.AccentForeground : AppTheme.Foreground;
        button.Resources["ButtonForegroundPointerOver"] = active ? AppTheme.AccentForeground : AppTheme.AccentHoverBrush;
        button.Resources["ButtonForegroundPressed"] = active ? AppTheme.AccentForeground : AppTheme.AccentBrush;
        button.Resources["ButtonBorderBrush"] = active ? AppTheme.AccentBrush : AppTheme.BorderBrush;
        button.Resources["ButtonBorderBrushPointerOver"] = active ? AppTheme.AccentHoverBrush : AppTheme.AccentHoverBrush;
        button.Resources["ButtonBorderBrushPressed"] = active ? AppTheme.AccentBrush : AppTheme.AccentBrush;
    }

    private void UpdateComposerAgentUi()
    {
        if (_modeChatButton is null || _activeChat is null) return;

        var isAgent = _activeChat.Mode == AgentMode.Agent;
        ApplySegmentedButtonStyle(_modeChatButton, !isAgent);
        ApplySegmentedButtonStyle(_modeAgentButton, isAgent);
        _agentControlsPanel.IsVisible = isAgent;

        if (isAgent)
        {
            ApplySegmentedButtonStyle(_manualProfileButton, _activeChat.ConfirmationMode == AgentConfirmationMode.Manual);
            ApplySegmentedButtonStyle(_autopilotProfileButton, _activeChat.ConfirmationMode == AgentConfirmationMode.Autopilot);
            UpdateChatContextChip();
            UpdateChatToolsChip();
        }

        var canChangeMode = _cts is null;
        _modeChatButton.IsEnabled = canChangeMode;
        _modeAgentButton.IsEnabled = canChangeMode;
        _manualProfileButton.IsEnabled = canChangeMode;
        _autopilotProfileButton.IsEnabled = canChangeMode;
        _chatContextChip.IsEnabled = canChangeMode;
        _chatToolsChip.IsEnabled = canChangeMode;
    }

    private void UpdateChatContextChip()
    {
        if (_chatContextChip is null || _activeChat is null) return;

        var chat = _activeChat;
        var extraCount = chat.ExtraDirectories.Count + chat.ExtraFiles.Count + chat.ExtraExcludePatterns.Count;
        var enabledSkills = SkillService.GetEnabledSkills(chat, _settings.Agent).Count;
        _chatContextChip.Content = extraCount > 0 || enabledSkills > 0
            ? Loc.F("main.context_chip_count", extraCount + enabledSkills)
            : Loc.T("main.context_chip");

        var globalDirs = _settings.Agent.AllowedDirectories.Count;
        ToolTip.SetTip(
            _chatContextChip,
            Loc.F("main.context_tooltip", globalDirs, extraCount, enabledSkills));
    }

    private void OnModeChatClicked(object? sender, RoutedEventArgs e)
    {
        SetChatMode(AgentMode.Chat);
    }

    private void OnModeAgentClicked(object? sender, RoutedEventArgs e)
    {
        SetChatMode(AgentMode.Agent);
    }

    private void SetChatMode(AgentMode mode)
    {
        if (_cts is not null || _activeChat is null) return;
        if (_activeChat.Mode == mode)
        {
            UpdateComposerAgentUi();
            return;
        }

        _activeChat.Mode = mode;
        _chatContextPopup.IsOpen = false;
        _chatToolsPopup.IsOpen = false;
        _store.SaveChat(_activeChat);
        UpdateComposerAgentUi();
        RefreshContextUsage();
    }

    private void OnManualProfileClicked(object? sender, RoutedEventArgs e)
    {
        SetConfirmationMode(AgentConfirmationMode.Manual);
    }

    private void OnAutopilotProfileClicked(object? sender, RoutedEventArgs e)
    {
        SetConfirmationMode(AgentConfirmationMode.Autopilot);
    }

    private void SetConfirmationMode(AgentConfirmationMode mode)
    {
        if (_cts is not null || _activeChat is null) return;
        if (_activeChat.ConfirmationMode == mode)
        {
            UpdateComposerAgentUi();
            return;
        }

        _activeChat.ConfirmationMode = mode;
        _settings.Agent.DefaultConfirmationMode = mode;
        SaveSettingsQuietly();
        _store.SaveChat(_activeChat);
        UpdateComposerAgentUi();
    }

    private void OnChatContextChipClicked(object? sender, RoutedEventArgs e)
    {
        if (_cts is not null || _activeChat is null) return;

        if (_chatContextPopup.IsOpen)
        {
            _chatContextPopup.IsOpen = false;
            return;
        }

        _chatToolsPopup.IsOpen = false;
        RefreshChatContextPanel();
        _chatContextPopup.IsOpen = true;
    }

    private void RefreshChatContextPanel()
    {
        if (_activeChat is null) return;
        _chatContextPopup.Child = BuildChatContextPanel(_activeChat);
    }

    private void OnChatToolsChipClicked(object? sender, RoutedEventArgs e)
    {
        if (_cts is not null || _activeChat is null) return;

        if (_chatToolsPopup.IsOpen)
        {
            _chatToolsPopup.IsOpen = false;
            return;
        }

        _chatContextPopup.IsOpen = false;
        RefreshChatToolsPanel();
        _chatToolsPopup.IsOpen = true;
    }

    private void RefreshChatToolsPanel()
    {
        if (_activeChat is null) return;
        _chatToolsPopup.Child = BuildChatToolsPanel(_activeChat);
    }

    private Control BuildChatToolsPanel(ChatSession chat)
    {
        _chatToolsChecks.Clear();
        var root = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 10
        };

        var headerText = new TextBlock
        {
            Text = Loc.T("chat_tools.title"),
            Foreground = AppTheme.Foreground,
            FontSize = AppTheme.FontSizeHeading,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        var closeButton = new Button
        {
            Content = "✕",
            FontSize = AppTheme.FontSizeBody,
            Padding = new Thickness(8, 2),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };
        closeButton.Resources["ButtonBackground"] = Brushes.Transparent;
        closeButton.Resources["ButtonBackgroundPointerOver"] = AppTheme.AccentHoverBrush;
        closeButton.Resources["ButtonBackgroundPressed"] = AppTheme.AccentBrush;
        closeButton.Resources["ButtonBorderBrush"] = Brushes.Transparent;
        closeButton.Resources["ButtonBorderBrushPointerOver"] = Brushes.Transparent;
        closeButton.Resources["ButtonBorderBrushPressed"] = Brushes.Transparent;
        closeButton.Click += (_, _) => _chatToolsPopup.IsOpen = false;
        Avalonia.Automation.AutomationProperties.SetAutomationId(closeButton, "Composer.ChatTools.Close");
        Avalonia.Automation.AutomationProperties.SetName(closeButton, Loc.T("chat_tools.close_name"));

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto")
        };
        Grid.SetColumn(headerText, 0);
        Grid.SetColumn(closeButton, 1);
        header.Children.Add(headerText);
        header.Children.Add(closeButton);
        root.Children.Add(header);

        if (chat.Messages.Count > 0)
        {
            var warning = new Border
            {
                Background = AppTheme.WarningBackground,
                BorderBrush = AppTheme.WarningBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 6),
                Child = new TextBlock
                {
                    Text = Loc.T("chat_tools.warning"),
                    Foreground = AppTheme.WarningBrush,
                    FontSize = AppTheme.FontSizeSmall,
                    TextWrapping = TextWrapping.Wrap
                }
            };
            Avalonia.Automation.AutomationProperties.SetAutomationId(warning, "Composer.ChatTools.Warning");
            root.Children.Add(warning);
        }

        var effective = new HashSet<string>(
            AgentToolAvailability.GetEffectiveToolIds(chat, _settings.Agent),
            StringComparer.OrdinalIgnoreCase);

        var countText = new TextBlock
        {
            Foreground = AppTheme.SecondaryForeground,
            FontSize = AppTheme.FontSizeSmall,
            TextWrapping = TextWrapping.Wrap
        };
        _chatToolsCountText = countText;
        countText.Text = Loc.F("chat_tools.count", effective.Count, AgentToolNames.All.Length);

        var allButton = new Button
        {
            Content = Loc.T("chat_tools.enable_all"),
            FontSize = AppTheme.FontSizeSecondary,
            Padding = new Thickness(9, 4)
        };
        Avalonia.Automation.AutomationProperties.SetAutomationId(allButton, "Composer.ChatTools.EnableAll");
        allButton.Click += (_, _) => SetChatTools(chat, AgentToolNames.All);

        var filesButton = new Button
        {
            Content = Loc.T("chat_tools.files_only"),
            FontSize = AppTheme.FontSizeSecondary,
            Padding = new Thickness(9, 4)
        };
        Avalonia.Automation.AutomationProperties.SetAutomationId(filesButton, "Composer.ChatTools.FilesOnly");
        filesButton.Click += (_, _) => SetChatTools(chat, AgentToolCatalog.GetFileOnlyToolIds());

        var presetButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };
        presetButtons.Children.Add(allButton);
        presetButtons.Children.Add(filesButton);
        root.Children.Add(presetButtons);
        root.Children.Add(countText);
        root.Children.Add(new TextBlock
        {
            Text = Loc.T("chat_tools.hint"),
            Foreground = AppTheme.SecondaryForeground,
            FontSize = AppTheme.FontSizeSmall,
            TextWrapping = TextWrapping.Wrap
        });

        foreach (var category in AgentToolCatalog.Categories)
        {
            var categoryPanel = new StackPanel { Spacing = 3 };
            foreach (var toolId in category.ToolIds)
            {
                var check = new CheckBox
                {
                    IsChecked = effective.Contains(toolId),
                    Content = $"{AgentPolicy.GetToolTitle(toolId)} · {toolId}",
                    Foreground = AppTheme.Foreground,
                    FontSize = AppTheme.FontSizeBody
                };
                Avalonia.Automation.AutomationProperties.SetAutomationId(check, $"Composer.ChatTools.Tool.{toolId}");
                Avalonia.Automation.AutomationProperties.SetName(check, toolId);
                check.IsCheckedChanged += (_, _) =>
                {
                    if (_updatingChatToolsUi) return;
                    if (check.IsChecked is not bool enabled) return;
                    SetChatTool(chat, toolId, enabled);
                };
                _chatToolsChecks[toolId] = check;
                categoryPanel.Children.Add(check);
            }

            root.Children.Add(CreateContextSection(Loc.T(category.TitleKey), categoryPanel));
        }

        var border = new Border
        {
            Background = AppTheme.SurfaceElevated,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12),
            Child = new ScrollViewer
            {
                Content = root,
                Width = 420,
                MaxHeight = 520,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            }
        };
        Avalonia.Automation.AutomationProperties.SetAutomationId(border, "Composer.ChatTools.Panel");
        return border;
    }

    private void SetChatTool(ChatSession chat, string toolId, bool enabled)
    {
        var current = new HashSet<string>(
            AgentToolAvailability.GetEffectiveToolIds(chat, _settings.Agent),
            StringComparer.OrdinalIgnoreCase);
        if (enabled)
            current.Add(toolId);
        else
            current.Remove(toolId);

        chat.EnabledToolIds = AgentToolNames.All.Where(current.Contains).ToList();
        _store.SaveChat(chat);
        UpdateChatToolsChip();
        UpdateChatToolsCount(chat);
    }

    private void SetChatTools(ChatSession chat, IEnumerable<string> toolIds)
    {
        chat.EnabledToolIds = AgentToolAvailability.Normalize(toolIds);
        _store.SaveChat(chat);
        UpdateChatToolsChip();
        if (ReferenceEquals(chat, _activeChat))
            SyncChatToolsPanel(chat);
    }

    private void SyncChatToolsPanel(ChatSession chat)
    {
        var effective = new HashSet<string>(
            AgentToolAvailability.GetEffectiveToolIds(chat, _settings.Agent),
            StringComparer.OrdinalIgnoreCase);

        _updatingChatToolsUi = true;
        try
        {
            foreach (var (toolId, check) in _chatToolsChecks)
                check.IsChecked = effective.Contains(toolId);
        }
        finally
        {
            _updatingChatToolsUi = false;
        }

        UpdateChatToolsCount(chat);
    }

    private void UpdateChatToolsCount(ChatSession chat)
    {
        if (_chatToolsCountText is null) return;

        var enabledCount = AgentToolAvailability.GetEffectiveToolIds(chat, _settings.Agent).Count;
        _chatToolsCountText.Text = Loc.F("chat_tools.count", enabledCount, AgentToolNames.All.Length);
    }

    private void UpdateChatToolsChip()
    {
        if (_chatToolsChip is null || _activeChat is null) return;

        var enabledCount = AgentToolAvailability.GetEffectiveToolIds(_activeChat, _settings.Agent).Count;
        var total = AgentToolNames.All.Length;
        _chatToolsChip.Content = enabledCount == total
            ? Loc.T("main.tools_chip")
            : Loc.F("main.tools_chip_count", enabledCount, total);
        ToolTip.SetTip(_chatToolsChip, Loc.F("main.tools_tooltip", enabledCount, total));
    }

    private Control BuildChatContextPanel(ChatSession chat)
    {
        var root = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 10,
            Width = 420
        };

        var headerText = new TextBlock
        {
            Text = Loc.T("chat_context.title"),
            Foreground = AppTheme.Foreground,
            FontSize = AppTheme.FontSizeHeading,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        var closeButton = new Button
        {
            Content = "✕",
            FontSize = AppTheme.FontSizeBody,
            Padding = new Thickness(8, 2),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };
        closeButton.Resources["ButtonBackground"] = Brushes.Transparent;
        closeButton.Resources["ButtonBackgroundPointerOver"] = AppTheme.AccentHoverBrush;
        closeButton.Resources["ButtonBackgroundPressed"] = AppTheme.AccentBrush;
        closeButton.Resources["ButtonBorderBrush"] = Brushes.Transparent;
        closeButton.Resources["ButtonBorderBrushPointerOver"] = Brushes.Transparent;
        closeButton.Resources["ButtonBorderBrushPressed"] = Brushes.Transparent;
        closeButton.Click += (_, _) => _chatContextPopup.IsOpen = false;

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto")
        };
        Grid.SetColumn(headerText, 0);
        Grid.SetColumn(closeButton, 1);
        header.Children.Add(headerText);
        header.Children.Add(closeButton);
        root.Children.Add(header);

        root.Children.Add(CreateContextSection(
            Loc.T("chat_context.global_dirs"),
            CreateContextPathList(
                _settings.Agent.AllowedDirectories,
                _settings.Agent.AllowedDirectories.Count == 0
                    ? Loc.T("chat_context.no_global_dirs")
                    : null)));

        root.Children.Add(CreateContextSection(
            Loc.T("chat_context.local_dirs"),
            CreateLocalPathsSection(
                chat,
                chat.ExtraDirectories,
                isDirectory: true,
                Loc.T("chat_context.add_dir_placeholder"),
                Loc.T("chat_context.browse_dir"))));

        root.Children.Add(CreateContextSection(
            Loc.T("chat_context.local_files"),
            CreateLocalPathsSection(
                chat,
                chat.ExtraFiles,
                isDirectory: false,
                Loc.T("chat_context.add_file_placeholder"),
                Loc.T("chat_context.browse_file"))));

        var exclusionsPanel = new StackPanel { Spacing = 4 };
        exclusionsPanel.Children.Add(CreateContextPathList(
            chat.ExtraExcludePatterns,
            Loc.T("chat_context.no_exclusions")));
        var excludeInput = CreateContextTextBox(Loc.T("chat_context.exclude_placeholder"));
        var excludeStatus = CreateContextStatusText();
        var addExcludeButton = new Button { Content = Loc.T("chat_context.add"), FontSize = AppTheme.FontSizeSecondary, Padding = new Thickness(9, 4) };
        addExcludeButton.Click += (_, _) =>
            AddLocalExcludePattern(chat, excludeInput.Text, excludeStatus);
        var excludeRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 6
        };
        Grid.SetColumn(excludeInput, 0);
        Grid.SetColumn(addExcludeButton, 1);
        excludeRow.Children.Add(excludeInput);
        excludeRow.Children.Add(addExcludeButton);
        exclusionsPanel.Children.Add(excludeRow);
        exclusionsPanel.Children.Add(excludeStatus);
        if (_settings.Agent.ExcludePatterns.Count > 0)
        {
            exclusionsPanel.Children.Add(new TextBlock
            {
                Text = Loc.F("chat_context.global_exclusions", string.Join(", ", _settings.Agent.ExcludePatterns)),
                Foreground = AppTheme.SecondaryForeground,
                FontSize = AppTheme.FontSizeSmall,
                TextWrapping = TextWrapping.Wrap
            });
        }

        root.Children.Add(CreateContextSection(Loc.T("chat_context.exclusions"), exclusionsPanel));
        root.Children.Add(CreateContextSection(Loc.T("chat_context.skills"), CreateChatSkillsSection(chat)));

        var border = new Border
        {
            Background = AppTheme.SurfaceElevated,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12),
            Child = new ScrollViewer
            {
                Content = root,
                MaxHeight = 480,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            }
        };
        Avalonia.Automation.AutomationProperties.SetAutomationId(border, "Composer.ChatContext.Panel");
        return border;
    }

    private Control CreateContextSection(string title, Control content)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = AppTheme.Foreground,
            FontSize = AppTheme.FontSizeBody,
            FontWeight = FontWeight.SemiBold
        });
        panel.Children.Add(content);
        return new Border
        {
            Background = AppTheme.SurfaceBackground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8),
            Child = panel
        };
    }

    private Control CreateContextPathList(IReadOnlyList<string> items, string? emptyText)
    {
        var panel = new StackPanel { Spacing = 3 };
        if (items.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = emptyText ?? Loc.T("chat_context.none"),
                Foreground = AppTheme.SecondaryForeground,
                FontSize = AppTheme.FontSizeSecondary,
                TextWrapping = TextWrapping.Wrap
            });
            return panel;
        }

        foreach (var item in items)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "• " + item,
                Foreground = AppTheme.SecondaryForeground,
                FontSize = AppTheme.FontSizeSecondary,
                TextWrapping = TextWrapping.Wrap
            });
        }

        return panel;
    }

    private Control CreateLocalPathsSection(
        ChatSession chat,
        List<string> items,
        bool isDirectory,
        string watermark,
        string browseText)
    {
        var panel = new StackPanel { Spacing = 4 };
        if (items.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = isDirectory ? Loc.T("chat_context.no_dirs") : Loc.T("chat_context.no_files"),
                Foreground = AppTheme.SecondaryForeground,
                FontSize = AppTheme.FontSizeSecondary
            });
        }
        else
        {
            foreach (var item in items.ToList())
            {
                var pathText = new TextBlock
                {
                    Text = item,
                    Foreground = AppTheme.SecondaryForeground,
                    FontSize = AppTheme.FontSizeSecondary,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var removeButton = new Button
                {
                    Content = "✕",
                    FontSize = AppTheme.FontSizeSmall,
                    Padding = new Thickness(6, 2),
                    VerticalAlignment = VerticalAlignment.Center
                };
                removeButton.Click += (_, _) =>
                {
                    items.Remove(item);
                    _store.SaveChat(chat);
                    RefreshChatContextPanel();
                    UpdateChatContextChip();
                    RefreshRightSidebar();
                };
                var row = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    ColumnSpacing = 6
                };
                Grid.SetColumn(pathText, 0);
                Grid.SetColumn(removeButton, 1);
                row.Children.Add(pathText);
                row.Children.Add(removeButton);
                panel.Children.Add(row);
            }
        }

        var input = CreateContextTextBox(watermark);
        var status = CreateContextStatusText();
        var addButton = new Button { Content = Loc.T("chat_context.add"), FontSize = AppTheme.FontSizeSecondary, Padding = new Thickness(9, 4) };
        addButton.Click += (_, _) =>
        {
            if (isDirectory)
                AddLocalDirectory(chat, input.Text, status);
            else
                AddLocalFile(chat, input.Text, status);
        };

        var browseButton = new Button { Content = browseText, FontSize = AppTheme.FontSizeSecondary, Padding = new Thickness(9, 4) };
        browseButton.Click += async (_, _) =>
        {
            var selected = isDirectory ? await PickFolderPathAsync() : await PickFilePathAsync();
            if (string.IsNullOrWhiteSpace(selected)) return;
            if (isDirectory)
                AddLocalDirectory(chat, selected, status);
            else
                AddLocalFile(chat, selected, status);
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        buttons.Children.Add(addButton);
        buttons.Children.Add(browseButton);

        var inputRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 6
        };
        Grid.SetColumn(input, 0);
        Grid.SetColumn(buttons, 1);
        inputRow.Children.Add(input);
        inputRow.Children.Add(buttons);
        panel.Children.Add(inputRow);
        panel.Children.Add(status);
        return panel;
    }

    private Control CreateChatSkillsSection(ChatSession chat)
    {
        var panel = new StackPanel { Spacing = 4 };
        var skills = SkillService.LoadSkills();
        if (skills.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = Loc.T("chat_context.skills_empty"),
                Foreground = AppTheme.SecondaryForeground,
                FontSize = AppTheme.FontSizeSecondary,
                TextWrapping = TextWrapping.Wrap
            });
            return panel;
        }

        var effective = new HashSet<string>(
            SkillService.GetEffectiveSkillIds(chat, _settings.Agent)
                .Select(id => id.Trim()),
            StringComparer.OrdinalIgnoreCase);

        panel.Children.Add(new TextBlock
        {
            Text = Loc.T("chat_context.skills_hint"),
            Foreground = AppTheme.SecondaryForeground,
            FontSize = AppTheme.FontSizeSmall,
            TextWrapping = TextWrapping.Wrap
        });

        if (chat.Messages.Count > 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = Loc.T("chat_context.skills_warning"),
                Foreground = AppTheme.WarningBrush,
                FontSize = AppTheme.FontSizeSmall,
                TextWrapping = TextWrapping.Wrap
            });
        }

        foreach (var skill in skills)
        {
            var check = new CheckBox
            {
                IsChecked = effective.Contains(skill.Id),
                Content = string.IsNullOrWhiteSpace(skill.Description)
                    ? skill.Name
                    : $"{skill.Name} — {skill.Description}",
                Foreground = AppTheme.Foreground,
                FontSize = AppTheme.FontSizeBody
            };
            Avalonia.Automation.AutomationProperties.SetAutomationId(check, $"ChatContext.Skill.{skill.Id}");
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked is bool enabled)
                    SetChatSkill(chat, skill.Id, enabled);
            };
            panel.Children.Add(check);
        }

        return panel;
    }

    private static TextBox CreateContextTextBox(string watermark)
    {
        return new TextBox
        {
            PlaceholderText = watermark,
            FontSize = AppTheme.FontSizeBody,
            Background = AppTheme.InputBackground,
            Foreground = AppTheme.Foreground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            CaretBrush = AppTheme.AccentBrush,
            SelectionBrush = AppTheme.AccentBrush,
            SelectionForegroundBrush = AppTheme.AccentForeground
        };
    }

    private static TextBlock CreateContextStatusText()
    {
        return new TextBlock
        {
            Foreground = AppTheme.ErrorBrush,
            FontSize = AppTheme.FontSizeSmall,
            TextWrapping = TextWrapping.Wrap
        };
    }

    private bool TryAddLocalDirectory(ChatSession chat, string? rawPath, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            error = Loc.T("chat_context.error.dir_empty");
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(rawPath.Trim().Trim('"'));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = Loc.T("chat_context.error.invalid_path");
            return false;
        }

        if (!Directory.Exists(fullPath))
        {
            error = Loc.T("chat_context.error.dir_not_found");
            return false;
        }

        fullPath = Path.TrimEndingDirectorySeparator(fullPath);
        if (!chat.ExtraDirectories.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
            chat.ExtraDirectories.Add(fullPath);
        return true;
    }

    private void AddLocalDirectory(ChatSession chat, string? rawPath, TextBlock status)
    {
        if (!TryAddLocalDirectory(chat, rawPath, out var error))
        {
            status.Text = error;
            return;
        }

        status.Text = "";
        _store.SaveChat(chat);
        RefreshChatContextPanel();
        UpdateChatContextChip();
        RefreshRightSidebar();
        _chatContextPopup.IsOpen = true;
    }

    private void AddLocalFile(ChatSession chat, string? rawPath, TextBlock status)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            status.Text = Loc.T("chat_context.error.file_empty");
            return;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(rawPath.Trim().Trim('"'));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            status.Text = Loc.T("chat_context.error.invalid_path");
            return;
        }

        if (!File.Exists(fullPath))
        {
            status.Text = Loc.T("chat_context.error.file_not_found");
            return;
        }

        if (!chat.ExtraFiles.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
            chat.ExtraFiles.Add(fullPath);
        status.Text = "";
        _store.SaveChat(chat);
        RefreshChatContextPanel();
        UpdateChatContextChip();
        _chatContextPopup.IsOpen = true;
    }

    private void AddLocalExcludePattern(ChatSession chat, string? rawPattern, TextBlock status)
    {
        var pattern = rawPattern?.Trim() ?? "";
        if (pattern.Length == 0)
        {
            status.Text = Loc.T("chat_context.error.pattern_empty");
            return;
        }

        if (!chat.ExtraExcludePatterns.Contains(pattern, StringComparer.OrdinalIgnoreCase))
            chat.ExtraExcludePatterns.Add(pattern);
        status.Text = "";
        _store.SaveChat(chat);
        RefreshChatContextPanel();
        UpdateChatContextChip();
        _chatContextPopup.IsOpen = true;
    }

    private void SetChatSkill(ChatSession chat, string skillId, bool enabled)
    {
        if (chat.EnabledSkillIds is null)
        {
            chat.EnabledSkillIds = SkillService.GetEffectiveSkillIds(chat, _settings.Agent).ToList();
        }

        if (enabled)
        {
            if (!chat.EnabledSkillIds.Contains(skillId, StringComparer.OrdinalIgnoreCase))
                chat.EnabledSkillIds.Add(skillId);
        }
        else
        {
            chat.EnabledSkillIds.RemoveAll(id =>
                string.Equals(id, skillId, StringComparison.OrdinalIgnoreCase));
        }

        _store.SaveChat(chat);
        UpdateChatContextChip();
    }

    private async Task<string?> PickFolderPathAsync()
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Loc.T("chat_context.picker.folder_title"),
                AllowMultiple = false
            });
            return folders.FirstOrDefault()?.TryGetLocalPath();
        }
        catch (Exception ex)
        {
            ShowNotice(Loc.F("chat_context.picker.folder_failed", ex.Message));
            return null;
        }
    }

    private async Task<string?> PickFilePathAsync()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.T("chat_context.picker.file_title"),
                AllowMultiple = false,
                FileTypeFilter = new List<FilePickerFileType> { FilePickerFileTypes.All }
            });
            return files.FirstOrDefault()?.TryGetLocalPath();
        }
        catch (Exception ex)
        {
            ShowNotice(Loc.F("chat_context.picker.file_failed", ex.Message));
            return null;
        }
    }

    private async void OnAttachClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.T("main.attach.picker_title"),
                AllowMultiple = true,
                FileTypeFilter = new List<FilePickerFileType>
                {
                    new(Loc.T("main.attach.filter_images")) { Patterns = AttachmentService.ImagePatterns.ToList() },
                    new(Loc.T("main.attach.filter_text")) { Patterns = AttachmentService.TextPatterns.ToList() },
                    FilePickerFileTypes.All
                }
            });

            if (files.Count == 0) return;
            await AddFilesAsync(files);
        }
        catch (Exception ex)
        {
            ShowNotice(Loc.F("main.attach.picker_failed", ex.Message));
        }
    }

    private async void OnInputPastingFromClipboard(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) return;

            var bitmap = await clipboard.TryGetBitmapAsync();
            if (bitmap is not null)
            {
                using (bitmap)
                    AddPendingAttachment(AttachmentService.CreateFromBitmap(bitmap));
                return;
            }

            var files = await clipboard.TryGetFilesAsync();
            if (files is not null && files.Length > 0)
            {
                await AddFilesAsync(files.OfType<IStorageFile>());
                return;
            }

            var text = await clipboard.TryGetTextAsync();
            if (!string.IsNullOrEmpty(text))
                InsertTextAtCaret(text);
        }
        catch (Exception ex)
        {
            ShowNotice(Loc.F("main.clipboard.paste_failed", ex.Message));
        }
    }

    private string? ReadClipboardText()
    {
        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            return clipboard is null ? null : await clipboard.TryGetTextAsync();
        }).GetAwaiter().GetResult();
    }

    private void WriteClipboardText(string text)
    {
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
                await clipboard.SetTextAsync(text);
        }).GetAwaiter().GetResult();
    }

    private void InsertTextAtCaret(string text)
    {
        var current = _input.Text ?? "";
        var start = Math.Clamp(_input.SelectionStart, 0, current.Length);
        var end = Math.Clamp(_input.SelectionEnd, 0, current.Length);
        if (end < start) (start, end) = (end, start);

        _input.Text = current[..start] + text + current[end..];
        _input.CaretIndex = start + text.Length;
        _input.Focus();
    }

    private async Task AddFilesAsync(IEnumerable<IStorageFile> files)
    {
        HideNotice();
        var errors = new List<string>();

        foreach (var file in files)
        {
            if (_pendingAttachments.Count >= AttachmentService.MaxAttachments)
            {
                errors.Add(Loc.F("main.attach.max_files", AttachmentService.MaxAttachments));
                break;
            }

            var result = await AttachmentService.LoadFileAsync(file);
            if (result.Attachment is not null)
                AddPendingAttachment(result.Attachment);
            else if (!string.IsNullOrEmpty(result.Error))
                errors.Add(result.Error!);
        }

        if (errors.Count > 0)
            ShowNotice(string.Join("\n", errors));
    }

    private void AddPendingAttachment(Attachment attachment)
    {
        if (_pendingAttachments.Count >= AttachmentService.MaxAttachments)
        {
            ShowNotice(Loc.F("main.attach.max_files", AttachmentService.MaxAttachments));
            return;
        }

        _pendingAttachments.Add(attachment);
        RefreshAttachmentPreview();
        HideNotice();
    }

    private void RemovePendingAttachment(Attachment attachment)
    {
        _pendingAttachments.Remove(attachment);
        RefreshAttachmentPreview();
        HideNotice();
    }

    private void RefreshAttachmentPreview()
    {
        _attachmentPreview.SetAttachments(_pendingAttachments, RemovePendingAttachment);
    }

    private void ClearPendingAttachments()
    {
        if (_pendingAttachments.Count == 0) return;

        _pendingAttachments.Clear();
        RefreshAttachmentPreview();
    }

    private void ShowNotice(string message)
    {
        _noticeText.Text = message;
        _noticeBar.IsVisible = true;
    }

    private void HideNotice()
    {
        _noticeBar.IsVisible = false;
    }

    private void OnComposerDragOver(object? sender, DragEventArgs e)
    {
        if (!HasDroppableData(e))
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;
        SetComposerDragHighlight(true);
    }

    private void OnComposerDragLeave(object? sender, DragEventArgs e)
    {
        SetComposerDragHighlight(false);
    }

    private async void OnComposerDrop(object? sender, DragEventArgs e)
    {
        SetComposerDragHighlight(false);
        if (!HasDroppableData(e)) return;

        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;

        try
        {
            var files = e.DataTransfer.TryGetFiles();
            if (files is not null && files.Any())
            {
                await AddFilesAsync(files.OfType<IStorageFile>());
                return;
            }

            var bitmap = e.DataTransfer.TryGetBitmap();
            if (bitmap is not null)
            {
                using (bitmap)
                    AddPendingAttachment(AttachmentService.CreateFromBitmap(bitmap));
            }
        }
        catch (Exception ex)
        {
            ShowNotice(Loc.F("main.attach.add_failed", ex.Message));
        }
    }

    private static bool HasDroppableData(DragEventArgs e)
    {
        return e.DataTransfer.Contains(DataFormat.File) || e.DataTransfer.Contains(DataFormat.Bitmap);
    }

    private void SetComposerDragHighlight(bool active)
    {
        if (_composerDragActive == active) return;
        _composerDragActive = active;
        _composerBorder.BorderBrush = active ? AppTheme.AccentBrush : AppTheme.BorderBrush;
        _composerBorder.BorderThickness = active ? new Thickness(0, 2, 0, 0) : new Thickness(0, 1, 0, 0);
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
        var text = _input.Text?.Trim() ?? "";
        var attachments = _pendingAttachments.ToList();
        var references = CollectMessageReferences(text);
        if (string.IsNullOrEmpty(text) && attachments.Count == 0) return;

        if (attachments.Any(attachment => attachment.IsImage))
        {
            var activeProfile = _settings.Llm.GetActiveProfile();
            if (activeProfile is not null && !activeProfile.SupportsVision)
            {
                ShowNotice(Loc.T("main.vision_unsupported"));
                return;
            }
        }

        var chat = _activeChat;
        CloseMentionPopup();
        _input.Text = "";
        _pendingAttachments.Clear();
        ClearPendingReferences();
        RefreshAttachmentPreview();
        HideNotice();

        UpdateChatTitleFromMessage(chat, text, attachments);

        var userMessage = AddMessage(chat, MessageRole.User, text, attachments, references);
        _store.AddMessage(chat, userMessage);
        RefreshHistoryPanel();
        var userView = AppendBubble(userMessage);
        RefreshContextUsage();

        await RunAssistantGenerationAsync(
            chat,
            userMessage,
            userView,
            text,
            attachments,
            references,
            restoreUserMessageOnVisionError: true);
    }

    private async Task RunAssistantGenerationAsync(
        ChatSession chat,
        Message userMessage,
        MessageView userView,
        string userText,
        IReadOnlyList<Attachment> userAttachments,
        IReadOnlyList<MessageReference> userReferences,
        bool restoreUserMessageOnVisionError)
    {
        var cts = new CancellationTokenSource();
        _cts = cts;
        SetStreaming(true);

        try
        {
            var assistantMessage = AddMessage(chat, MessageRole.Assistant, "");
            _store.AddMessage(chat, assistantMessage);
            var view = AppendBubble(assistantMessage);
            RefreshContextUsage();

            try
            {
                if (chat.Mode == AgentMode.Agent)
                    await RunAgentLoopAsync(chat, assistantMessage, view, cts.Token);
                else
                    await StreamResponseAsync(chat, assistantMessage, view, cts.Token);

                FinishReasoning(assistantMessage, view);
                _store.UpdateMessage(assistantMessage);
            }
            catch (OperationCanceledException)
            {
                FinalizeInterruptedToolSteps(assistantMessage, view);
                FinishReasoning(assistantMessage, view);
                if (HasNoContent(assistantMessage))
                    RemovePlaceholder(chat, assistantMessage, view);
                else
                    _store.UpdateMessage(assistantMessage);
            }
            catch (Exception ex)
            {
                FinalizeInterruptedToolSteps(assistantMessage, view);
                FinishReasoning(assistantMessage, view);
                if (HasNoContent(assistantMessage))
                    RemovePlaceholder(chat, assistantMessage, view);
                else
                    _store.UpdateMessage(assistantMessage);

                if (ex is ChatTransportException { IsVisionUnsupported: true } visionEx)
                {
                    if (restoreUserMessageOnVisionError)
                        RestoreUserMessageAfterVisionError(chat, userMessage, userView, userText, userAttachments, userReferences);
                    ShowNotice(visionEx.Message);
                }
                else
                {
                    AppendErrorBubble(ex is ChatTransportException
                        ? ex.Message
                        : Loc.F("main.request_error", ex.Message));
                }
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
            RefreshContextUsage();
            RefreshHistoryPanel();
        }
    }

    private void RestoreUserMessageAfterVisionError(
        ChatSession chat,
        Message userMessage,
        MessageView userView,
        string text,
        IReadOnlyList<Attachment> attachments,
        IReadOnlyList<MessageReference> references)
    {
        _messages.Children.Remove(userView.Bubble);
        _messageViews.Remove(userView);
        chat.Messages.Remove(userMessage);
        _store.DeleteMessage(userMessage);

        if (string.IsNullOrEmpty(_input.Text))
            _input.Text = text;

        if (_pendingAttachments.Count == 0)
        {
            foreach (var attachment in attachments)
            {
                if (_pendingAttachments.Count >= AttachmentService.MaxAttachments) break;
                _pendingAttachments.Add(attachment);
            }
            RefreshAttachmentPreview();
        }

        if (_pendingReferences.Count == 0)
        {
            foreach (var reference in references)
                _pendingReferences.Add(reference.Clone());
        }
    }

    private Message AddMessage(
        ChatSession chat,
        MessageRole role,
        string content,
        IReadOnlyList<Attachment>? attachments = null,
        IReadOnlyList<MessageReference>? references = null)
    {
        var message = new Message { Role = role, Content = content };
        if (attachments is not null)
            message.Attachments.AddRange(attachments);
        if (references is not null)
            message.References.AddRange(references.Select(reference => reference.Clone()));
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
            var request = new ChatRequest(
                chat.Messages,
                OnRequestStarting: () => RecordApiRequest(chat, assistantMessage, view));

            await foreach (var chunk in _transport.SendAgentAsync(request, ct))
            {
                if (chunk.Usage is ChatUsage usage)
                {
                    RecordCost(chat, assistantMessage, view, usage.CostRub);
                    continue;
                }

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
                    var markdown = EnsureAssistantMarkdown(view);
                    markdown.SetMarkdown(assistantMessage.Content);
                    RefreshContextUsage();
                }
            }
        }
        finally
        {
            if (view.Markdown is not null)
                view.Markdown.Flush(assistantMessage.Content);
        }
    }

    private static bool HasNoContent(Message message)
    {
        return string.IsNullOrEmpty(message.Content)
               && string.IsNullOrEmpty(message.Reasoning)
               && message.ReasoningSegments.Count == 0
               && message.ToolSteps.Count == 0;
    }

    private async Task RunAgentLoopAsync(
        ChatSession chat,
        Message assistantMessage,
        MessageView view,
        CancellationToken ct)
    {
        const int MaxEmptyFinalRetries = 2;
        var maxAgentSteps = Math.Clamp(
            _settings.Agent.MaxToolStepsPerResponse,
            AgentSettings.MinToolStepsPerResponse,
            AgentSettings.MaxToolStepsPerResponseLimit);
        var softStepLimit = Math.Max(1, (int)Math.Ceiling(maxAgentSteps * 0.8));
        var activeProfile = _settings.Llm.GetActiveProfile();
        var executor = new AgentToolExecutor(
            _settings.Agent,
            chat,
            supportsVision: activeProfile?.SupportsVision ?? true,
            clipboardReader: ReadClipboardText,
            clipboardWriter: WriteClipboardText,
            snapshotRecorder: _fileSnapshots);
        var skills = SkillService.GetEnabledSkills(chat, _settings.Agent);
        var enabledToolIds = AgentToolAvailability.GetEffectiveToolIds(chat, _settings.Agent);
        var systemPromptSuffix = AgentToolCatalog.BuildSystemPromptSuffix(skills, enabledToolIds);
        var tools = AgentToolCatalog.GetDefinitionsForAgent(enabledToolIds);
        var round = 0;
        var emptyFinalRetries = 0;
        string? systemReminder = null;
        var softReminderSent = false;
        string? lastCallSignature = null;
        var repeatCount = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var request = new ChatRequest(
                chat.Messages,
                tools,
                systemPromptSuffix,
                systemReminder,
                OnRequestStarting: () => RecordApiRequest(chat, assistantMessage, view));
            systemReminder = null;
            var pendingCalls = new List<ChatToolCall>();
            var roundText = new StringBuilder();
            MarkdownView? roundMarkdown = null;
            var contentBeforeRound = assistantMessage.Content.Length;
            ReasoningPanel? roundReasoning = null;
            ReasoningSegment? roundReasoningSegment = null;
            var roundReasoningIsPrimary = false;

            await foreach (var chunk in _transport.SendAgentAsync(request, ct))
            {
                if (chunk.Usage is ChatUsage usage)
                {
                    RecordCost(chat, assistantMessage, view, usage.CostRub);
                    continue;
                }

                if (!string.IsNullOrEmpty(chunk.Reasoning))
                {
                    if (roundReasoning is null)
                    {
                        if (round == 0
                            && assistantMessage.ToolSteps.Count == 0
                            && view.Reasoning is not null)
                        {
                            roundReasoning = view.Reasoning;
                            roundReasoningIsPrimary = true;
                        }
                        else
                        {
                            roundReasoningSegment = new ReasoningSegment { Round = round };
                            assistantMessage.ReasoningSegments.Add(roundReasoningSegment);
                            roundReasoning = new ReasoningPanel(ReasoningPanelVariant.Inline);
                            EnsureBlocksPanel(view).Children.Add(roundReasoning);
                            view.InlineReasonings.Add(new InlineReasoning(roundReasoningSegment, roundReasoning));
                        }
                    }

                    if (roundReasoningIsPrimary)
                        assistantMessage.Reasoning += chunk.Reasoning;
                    else
                        roundReasoningSegment!.Text += chunk.Reasoning;

                    roundReasoning.AppendStreaming(chunk.Reasoning);
                    if (roundReasoning.IsExpanded)
                        _scroll.ScrollToEnd();
                }

                if (!string.IsNullOrEmpty(chunk.Content))
                {
                    if (roundReasoning is not null)
                    {
                        CompleteRoundReasoning(
                            assistantMessage,
                            roundReasoning,
                            roundReasoningSegment,
                            roundReasoningIsPrimary);
                    }

                    if (assistantMessage.Content.Length == contentBeforeRound
                        && assistantMessage.Content.Length > 0
                        && !assistantMessage.Content.EndsWith('\n'))
                    {
                        assistantMessage.Content += "\n\n";
                    }

                    assistantMessage.Content += chunk.Content;
                    roundText.Append(chunk.Content);
                    roundMarkdown ??= EnsureAssistantMarkdown(view);
                    roundMarkdown.SetMarkdown(roundText.ToString());
                    RefreshContextUsage();
                }

                if (chunk.ToolCall is not null)
                    pendingCalls.Add(chunk.ToolCall);
            }

            roundMarkdown?.Flush(roundText.ToString());

            if (pendingCalls.Count == 0)
            {
                var hasToolSteps = assistantMessage.ToolSteps.Count > 0;
                if (hasToolSteps && string.IsNullOrWhiteSpace(roundText.ToString()))
                {
                    RollbackRoundContent(assistantMessage, view, roundMarkdown, contentBeforeRound);
                    if (emptyFinalRetries < MaxEmptyFinalRetries)
                    {
                        emptyFinalRetries++;
                        systemReminder = EmptyAgentFinalReminder;
                        continue;
                    }

                    assistantMessage.FinalContent = "";
                    ShowNotice(Loc.T("main.empty_final_notice"));
                    break;
                }

                assistantMessage.FinalContent = roundText.ToString();
                break;
            }

            if (roundReasoning is not null)
            {
                CompleteRoundReasoning(
                    assistantMessage,
                    roundReasoning,
                    roundReasoningSegment,
                    roundReasoningIsPrimary);
            }

            var preamble = roundText.ToString();
            if (string.IsNullOrWhiteSpace(preamble))
            {
                RollbackRoundContent(assistantMessage, view, roundMarkdown, contentBeforeRound);
                preamble = "";
            }
            else
            {
                view.Markdown = null;
            }

            var remainingSlots = maxAgentSteps - assistantMessage.ToolSteps.Count;
            var allowedCalls = new List<ChatToolCall>();
            ChatToolCall? loopCall = null;
            var limitReached = false;

            foreach (var call in pendingCalls)
            {
                var signature = BuildToolCallSignature(call);
                if (string.Equals(signature, lastCallSignature, StringComparison.Ordinal))
                {
                    repeatCount++;
                }
                else
                {
                    lastCallSignature = signature;
                    repeatCount = 1;
                }

                if (repeatCount >= 3)
                {
                    loopCall = call;
                    break;
                }

                if (allowedCalls.Count >= remainingSlots)
                {
                    limitReached = true;
                    break;
                }

                allowedCalls.Add(call);
            }

            if (allowedCalls.Count > 0)
            {
                await ExecutePendingToolCallsAsync(
                    chat,
                    assistantMessage,
                    view,
                    executor,
                    allowedCalls,
                    round,
                    preamble,
                    ct);
                RefreshContextUsage();
                _scroll.ScrollToEnd();
            }

            view.Markdown = null;
            round++;

            if (loopCall is not null)
            {
                ShowNotice(BuildLoopNotice(loopCall.Name));
                _store.UpdateMessage(assistantMessage);
                return;
            }

            if (limitReached || assistantMessage.ToolSteps.Count >= maxAgentSteps)
            {
                ShowNotice(BuildStepLimitNotice(maxAgentSteps));
                _store.UpdateMessage(assistantMessage);
                return;
            }

            if (!softReminderSent && assistantMessage.ToolSteps.Count >= softStepLimit)
            {
                softReminderSent = true;
                systemReminder = BuildSoftStepLimitReminder(
                    assistantMessage.ToolSteps.Count,
                    maxAgentSteps);
            }
        }
    }

    private async Task ExecutePendingToolCallsAsync(
        ChatSession chat,
        Message assistantMessage,
        MessageView view,
        AgentToolExecutor executor,
        List<ChatToolCall> calls,
        int round,
        string preamble,
        CancellationToken ct)
    {
        var isFirstCall = true;
        var index = 0;
        while (index < calls.Count)
        {
            ct.ThrowIfCancellationRequested();
            var call = calls[index];
            if (IsParallelReadOnlyTool(call.Name)
                && IsToolEnabled(chat, call.Name)
                && !AgentPolicy.RequiresConfirmation(_settings.Agent, chat, call.Name))
            {
                var run = new List<ChatToolCall>();
                while (index < calls.Count
                       && IsParallelReadOnlyTool(calls[index].Name)
                       && IsToolEnabled(chat, calls[index].Name)
                       && !AgentPolicy.RequiresConfirmation(_settings.Agent, chat, calls[index].Name))
                {
                    run.Add(calls[index]);
                    index++;
                }

                if (run.Count > 1)
                {
                    await ExecuteReadOnlyToolBatchAsync(
                        chat,
                        assistantMessage,
                        view,
                        executor,
                        run,
                        round,
                        isFirstCall ? preamble : null,
                        ct);
                    isFirstCall = false;
                    RefreshContextUsage();
                    _scroll.ScrollToEnd();
                    continue;
                }

                await ExecuteAgentToolCallAsync(
                    chat,
                    assistantMessage,
                    view,
                    executor,
                    run[0],
                    round,
                    isFirstCall ? preamble : null,
                    ct);
                isFirstCall = false;
                RefreshContextUsage();
                _scroll.ScrollToEnd();
                continue;
            }

            await ExecuteAgentToolCallAsync(
                chat,
                assistantMessage,
                view,
                executor,
                call,
                round,
                isFirstCall ? preamble : null,
                ct);
            isFirstCall = false;
            index++;
            RefreshContextUsage();
            _scroll.ScrollToEnd();
        }
    }

    private bool IsToolEnabled(ChatSession chat, string toolName) =>
        AgentToolAvailability.IsEnabled(toolName, chat, _settings.Agent);

    private async Task ExecuteReadOnlyToolBatchAsync(
        ChatSession chat,
        Message assistantMessage,
        MessageView view,
        AgentToolExecutor executor,
        List<ChatToolCall> calls,
        int round,
        string? contentBefore,
        CancellationToken ct)
    {
        if (view.BlocksPanel is null)
        {
            view.BlocksPanel = new StackPanel { Orientation = Orientation.Vertical };
            view.Content.Children.Add(view.BlocksPanel);
        }

        var items = new List<ReadOnlyToolBatchItem>();
        for (var i = 0; i < calls.Count; i++)
        {
            var call = calls[i];
            var step = new AgentToolStep
            {
                Id = call.Id,
                Round = round,
                ContentBefore = i == 0 ? contentBefore : null,
                Name = call.Name,
                Arguments = call.Arguments,
                Status = AgentToolStatus.Running
            };
            assistantMessage.ToolSteps.Add(step);

            var panel = new ToolStepPanel(step);
            panel.SetRunning(Loc.F("main.tool.preparing", call.Name));
            AppendToolStepPanel(view.BlocksPanel, panel);
            items.Add(new ReadOnlyToolBatchItem
            {
                Call = call,
                Step = step,
                Panel = panel
            });
        }

        _scroll.ScrollToEnd();

        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var prepared = executor.Prepare(item.Call.Name, item.Call.Arguments);
                item.Prepared = prepared;
                item.Panel.SetRunning(prepared.RunningText);
                item.Step.TargetPath = prepared.TargetPath;
                item.Step.Diff = prepared.Diff;
                item.Step.AddedLines = prepared.AddedLines;
                item.Step.RemovedLines = prepared.RemovedLines;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                item.Failed = true;
                item.Error = ex is AgentToolException ? ex.Message : Loc.F("main.tool.error", ex.Message);
            }
        }

        var executable = items.Where(item => item.Prepared is not null).ToList();
        if (executable.Count > 0)
        {
            var tasks = executable.Select(async item =>
            {
                try
                {
                    item.Result = await Task.Run(() => executor.Execute(item.Prepared!, ct), ct);
                }
                catch (OperationCanceledException)
                {
                    item.Cancelled = true;
                }
                catch (Exception ex)
                {
                    item.Failed = true;
                    item.Error = ex is AgentToolException ? ex.Message : Loc.F("main.tool.error", ex.Message);
                }
            }).ToList();

            await Task.WhenAll(tasks);
        }

        foreach (var item in items)
        {
            item.Stopwatch.Stop();
            var step = item.Step;
            if (item.Prepared is null)
            {
                step.Status = AgentToolStatus.Failed;
                step.Result = item.Error ?? Loc.T("main.tool.prepare_error");
                step.Summary = Loc.F("main.tool.summary_error", item.Call.Name);
            }
            else if (item.Cancelled)
            {
                step.Status = AgentToolStatus.Cancelled;
                step.Result = Loc.T("main.tool.cancelled_result");
                step.Summary = Loc.T("main.tool.cancelled_summary");
            }
            else if (item.Failed)
            {
                step.Status = AgentToolStatus.Failed;
                step.Result = item.Error ?? Loc.T("main.tool.error_generic");
                step.Summary = Loc.F("main.tool.summary_error", item.Call.Name);
            }
            else
            {
                step.Status = AgentToolStatus.Completed;
                step.Result = item.Result ?? "";
                step.Summary = item.Prepared.CompletedText;
                step.ImagePath = item.Prepared.ImagePath;
                step.SnapshotId = item.Prepared.SnapshotId;
            }

            step.DurationMs = (long)Math.Round(item.Stopwatch.Elapsed.TotalMilliseconds);
            item.Panel.ApplyStep(step);
        }

        _store.UpdateMessage(assistantMessage);
        RefreshRightSidebar();
        if (ct.IsCancellationRequested)
            throw new OperationCanceledException(ct);
    }

    private void RollbackRoundContent(
        Message assistantMessage,
        MessageView view,
        MarkdownView? roundMarkdown,
        int contentBeforeRound)
    {
        if (assistantMessage.Content.Length > contentBeforeRound)
            assistantMessage.Content = assistantMessage.Content[..contentBeforeRound];

        if (roundMarkdown is not null && view.BlocksPanel is not null)
        {
            view.BlocksPanel.Children.Remove(roundMarkdown);
            if (ReferenceEquals(view.Markdown, roundMarkdown))
                view.Markdown = null;
        }
    }

    private async Task ExecuteAgentToolCallAsync(
        ChatSession chat,
        Message assistantMessage,
        MessageView view,
        AgentToolExecutor executor,
        ChatToolCall call,
        int round,
        string? contentBefore,
        CancellationToken ct)
    {
        var step = new AgentToolStep
        {
            Id = call.Id,
            Round = round,
            ContentBefore = contentBefore,
            Name = call.Name,
            Arguments = call.Arguments,
            Status = AgentToolStatus.Running
        };
        assistantMessage.ToolSteps.Add(step);

        if (view.BlocksPanel is null)
        {
            view.BlocksPanel = new StackPanel { Orientation = Orientation.Vertical };
            view.Content.Children.Add(view.BlocksPanel);
        }

        var panel = new ToolStepPanel(step);
        panel.SetRunning(Loc.F("main.tool.preparing", call.Name));
        AppendToolStepPanel(view.BlocksPanel, panel);
        _scroll.ScrollToEnd();

        if (!IsToolEnabled(chat, call.Name))
        {
            step.Status = AgentToolStatus.Failed;
            step.Result = Loc.F("main.tool.disabled_result", call.Name);
            step.Summary = Loc.F("main.tool.disabled_summary", call.Name);
            panel.ApplyStep(step);
            _store.UpdateMessage(assistantMessage);
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var prepared = executor.Prepare(call.Name, call.Arguments);
            panel.SetRunning(prepared.RunningText);
            step.TargetPath = prepared.TargetPath;
            step.Diff = prepared.Diff;
            step.AddedLines = prepared.AddedLines;
            step.RemovedLines = prepared.RemovedLines;

            var requiresConfirmation = AgentPolicy.RequiresConfirmation(_settings.Agent, chat, call.Name);
            if (requiresConfirmation)
            {
                _store.UpdateMessage(assistantMessage);
                var actionTitle = $"{AgentPolicy.GetToolTitle(call.Name)} · {call.Name}";
                var approved = await panel.ShowConfirmationAsync(
                    actionTitle,
                    prepared.TargetPath,
                    prepared.PreviewText,
                    prepared.Diff,
                    prepared.AddedLines,
                    prepared.RemovedLines,
                    ct);

                if (!approved)
                {
                    step.Status = AgentToolStatus.Rejected;
                    step.Result = Loc.T("main.tool.rejected_result");
                    step.Summary = Loc.F("main.tool.rejected_summary", prepared.CompletedText);
                    panel.ApplyStep(step);
                    return;
                }
            }

            var result = await Task.Run(() => executor.Execute(prepared, ct), ct);
            step.Status = AgentToolStatus.Completed;
            step.Result = result;
            step.Summary = prepared.CompletedText;
            step.ImagePath = prepared.ImagePath;
            step.SnapshotId = prepared.SnapshotId;
            panel.ApplyStep(step);
        }
        catch (OperationCanceledException)
        {
            step.Status = AgentToolStatus.Cancelled;
            if (string.IsNullOrWhiteSpace(step.Result))
                step.Result = Loc.T("main.tool.cancelled_result");
            if (string.IsNullOrWhiteSpace(step.Summary))
                step.Summary = Loc.T("main.tool.cancelled_summary");
            panel.ApplyStep(step);
            throw;
        }
        catch (Exception ex)
        {
            var error = ex is AgentToolException ? ex.Message : Loc.F("main.tool.error", ex.Message);
            step.Status = AgentToolStatus.Failed;
            step.Result = error;
            step.Summary = Loc.F("main.tool.summary_error", call.Name);
            panel.ApplyStep(step);
        }
        finally
        {
            stopwatch.Stop();
            step.DurationMs = (long)Math.Round(stopwatch.Elapsed.TotalMilliseconds);
            _store.UpdateMessage(assistantMessage);
            RefreshRightSidebar();
        }
    }

    private void FinalizeInterruptedToolSteps(Message assistantMessage, MessageView view)
    {
        foreach (var step in assistantMessage.ToolSteps)
        {
            if (step.Status is not (AgentToolStatus.Pending or AgentToolStatus.Running))
                continue;

            step.Status = AgentToolStatus.Cancelled;
            if (string.IsNullOrWhiteSpace(step.Result))
                step.Result = Loc.T("main.tool.interrupted_result");
            if (string.IsNullOrWhiteSpace(step.Summary))
                step.Summary = Loc.T("main.tool.interrupted_summary");

            var panel = GetToolStepPanels(view.BlocksPanel)
                .FirstOrDefault(candidate => ReferenceEquals(candidate.Step, step));
            panel?.ApplyStep(step);
        }
    }

    private static void CompleteRoundReasoning(
        Message message,
        ReasoningPanel panel,
        ReasoningSegment? segment,
        bool isPrimary)
    {
        panel.CompleteStreaming();
        if (panel.Duration is not TimeSpan duration) return;

        var durationMs = (long)Math.Round(duration.TotalMilliseconds);
        if (isPrimary)
            message.ReasoningDurationMs = durationMs;
        else if (segment is not null)
            segment.DurationMs = durationMs;
    }

    private static void FinishReasoning(Message message, MessageView view)
    {
        var panel = view.Reasoning;
        if (panel is not null && panel.HasReasoning)
        {
            panel.Finish();
            if (panel.Duration is TimeSpan duration)
                message.ReasoningDurationMs = (long)Math.Round(duration.TotalMilliseconds);
        }

        foreach (var inline in view.InlineReasonings)
        {
            if (!inline.Panel.HasReasoning) continue;

            inline.Panel.Finish();
            if (inline.Panel.Duration is TimeSpan duration)
                inline.Segment.DurationMs = (long)Math.Round(duration.TotalMilliseconds);
        }
    }

    private void RemovePlaceholder(ChatSession chat, Message message, MessageView view)
    {
        _messages.Children.Remove(view.Bubble);
        _messageViews.Remove(view);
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

    private void UpdateChatTitleFromMessage(
        ChatSession chat,
        string text,
        IReadOnlyList<Attachment> attachments)
    {
        if (!IsDefaultChatTitle(chat.Title)) return;

        var titleSource = text;
        if (string.IsNullOrWhiteSpace(titleSource) && attachments.Count > 0)
            titleSource = attachments[0].FileName;

        var title = titleSource.ReplaceLineEndings(" ").Trim();
        if (title.Length == 0) return;

        chat.Title = title.Length <= MaxChatTitleLength
            ? title
            : $"{title[..MaxChatTitleLength]}…";
        chat.UpdatedAt = DateTime.Now;

        _store.SaveChat(chat);
        RefreshHistoryPanel();
        if (ReferenceEquals(chat, _activeChat))
            _chatTitle.Text = chat.Title;
    }

    private void SetStreaming(bool isStreaming)
    {
        _send.IsEnabled = !isStreaming;
        _stop.IsEnabled = isStreaming;
        UpdateComposerAgentUi();
    }

    private void CancelCurrentRequest()
    {
        _cts?.Cancel();
    }

    private void OnRightSidebarToggleClicked(object? sender, RoutedEventArgs e)
    {
        SetRightSidebarVisible(!_rightSidebarVisible);
    }

    private void SetRightSidebarVisible(bool visible)
    {
        _rightSidebarVisible = visible;
        _rightSidebar.IsVisible = visible;
        _rightSidebarSplitter.IsVisible = visible;
        if (visible)
            RefreshRightSidebar();
    }

    private void RefreshRightSidebar()
    {
        if (_rightSidebar is null || _activeChat is null) return;

        IReadOnlyList<FileChangeRecord> changes;
        try
        {
            changes = _fileChangeTracker.GetPendingChanges(_activeChat);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            changes = Array.Empty<FileChangeRecord>();
            ShowNotice(Loc.F("right_sidebar.error.load_failed", ex.Message));
        }

        _rightSidebar.UpdateContent(_activeChat, _settings.Agent, changes);
    }

    private async void OnRightSidebarAddDirectoryRequested()
    {
        if (_activeChat is null) return;
        var chat = _activeChat;
        var selected = await PickFolderPathAsync();
        if (string.IsNullOrWhiteSpace(selected)) return;
        if (!_chats.Contains(chat)) return;

        if (!TryAddLocalDirectory(chat, selected, out var error))
        {
            ShowNotice(error);
            return;
        }

        _store.SaveChat(chat);
        RefreshChatContextPanel();
        UpdateChatContextChip();
        RefreshRightSidebar();
    }

    private void OnRightSidebarRemoveDirectoryRequested(string directory)
    {
        if (_activeChat is null) return;
        var chat = _activeChat;
        var removed = chat.ExtraDirectories.RemoveAll(path =>
            string.Equals(path, directory, StringComparison.OrdinalIgnoreCase));
        if (removed == 0) return;

        _store.SaveChat(chat);
        RefreshChatContextPanel();
        UpdateChatContextChip();
        RefreshRightSidebar();
    }

    private void OnRightSidebarOpenDirectoryRequested(string directory)
    {
        if (!Directory.Exists(directory))
        {
            ShowNotice(Loc.F("right_sidebar.error.dir_missing", directory));
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{directory}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            ShowNotice(Loc.F("right_sidebar.error.open_failed", ex.Message));
        }
    }

    private void OnRightSidebarAcceptRequested(string path, bool includeDescendants)
    {
        if (_activeChat is null) return;
        try
        {
            _fileChangeTracker.AcceptPath(_activeChat, path, includeDescendants);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowNotice(Loc.F("right_sidebar.error.accept_failed", ex.Message));
        }
        RefreshRightSidebar();
    }

    private void OnRightSidebarCancelRequested(string path, bool includeDescendants)
    {
        if (_activeChat is null) return;
        try
        {
            _fileChangeTracker.CancelPath(_activeChat, path, includeDescendants);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowNotice(Loc.F("right_sidebar.error.cancel_failed", ex.Message));
        }
        RefreshRightSidebar();
    }

    private void OnRightSidebarAcceptAllRequested()
    {
        if (_activeChat is null) return;
        try
        {
            _fileChangeTracker.AcceptAll(_activeChat);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowNotice(Loc.F("right_sidebar.error.accept_failed", ex.Message));
        }
        RefreshRightSidebar();
    }

    private void OnRightSidebarCancelAllRequested()
    {
        if (_activeChat is null) return;
        try
        {
            _fileChangeTracker.CancelAll(_activeChat);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowNotice(Loc.F("right_sidebar.error.cancel_failed", ex.Message));
        }
        RefreshRightSidebar();
    }

    private void OnRightSidebarSplitterPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        _resizingRightSidebar = true;
        _rightSidebarDragStartX = e.GetPosition(this).X;
        _rightSidebarDragStartWidth = _rightSidebar.Width;
        e.Pointer.Capture(_rightSidebarSplitter);
        e.Handled = true;
    }

    private void OnRightSidebarSplitterPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_resizingRightSidebar) return;

        var delta = _rightSidebarDragStartX - e.GetPosition(this).X;
        var maxWidth = Math.Max(RightSidebarMinWidth, Math.Min(RightSidebarMaxWidth, Bounds.Width - 360));
        var width = Math.Clamp(_rightSidebarDragStartWidth + delta, RightSidebarMinWidth, maxWidth);
        _rightSidebarWidth = width;
        _rightSidebar.Width = width;
        e.Handled = true;
    }

    private void OnRightSidebarSplitterPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_resizingRightSidebar) return;

        _resizingRightSidebar = false;
        e.Pointer.Capture(null);
        e.Handled = true;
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
        ClearPendingAttachments();
        ClearPendingReferences();
        HideNotice();
        _chatContextPopup.IsOpen = false;
        _chatToolsPopup.IsOpen = false;
        _activeChat = chat;
        RefreshHistoryPanel();
        ShowChat(chat);
    }

    private void OnCreateChatRequested()
    {
        CancelCurrentRequest();
        ClearPendingAttachments();
        ClearPendingReferences();
        HideNotice();
        _chatContextPopup.IsOpen = false;
        _chatToolsPopup.IsOpen = false;

        var chat = CreateNewChatSession();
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
        {
            CancelCurrentRequest();
            ClearPendingAttachments();
            ClearPendingReferences();
            HideNotice();
        }

        _chats.Remove(chat);
        _store.DeleteChat(chat.Id);

        if (_chats.Count == 0)
        {
            var newChat = CreateNewChatSession();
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
        StopAutoScroll();
        CancelActiveEdit();
        CloseMentionPopup();
        _chatContextPopup.IsOpen = false;
        _chatToolsPopup.IsOpen = false;
        _messages.Children.Clear();
        _messageViews.Clear();

        foreach (var message in chat.Messages)
            AppendBubble(message, scrollToEnd: false);

        _scroll.ScrollToEnd();
        _chatTitle.Text = chat.Title;
        UpdateComposerAgentUi();
        RefreshContextUsage();
        RefreshRightSidebar();
    }

    private void RefreshContextUsage()
    {
        if (_contextUsage is null || _activeChat is null) return;
        var chat = _activeChat;
        var currency = CurrentCurrency;
        var totalCost = chat.TotalCostRub;
        var costText = totalCost is decimal cost ? FormatCost(cost) : null;
        var costBaseRubText = totalCost is not null && currency != CurrencyCode.Rub
            ? FormatCostRub(totalCost.Value)
            : null;

        _contextUsage.Update(
            ContextUsageEstimator.Estimate(chat, _settings.Llm.GetActiveProfile()),
            chat.TotalApiRequests,
            costText,
            costBaseRubText,
            costText is not null ? BuildRateNote(currency) : null);
    }

    private CurrencyCode CurrentCurrency => CurrencySettings.ToCode(_settings.Currency);

    private string FormatCost(decimal costRub)
    {
        return CurrencyFormatter.Format(costRub, CurrentCurrency, _currency.Rates);
    }

    private string FormatCostRub(decimal costRub)
    {
        return CurrencyFormatter.Format(costRub, CurrencyCode.Rub, _currency.Rates);
    }

    private string? BuildRateNote(CurrencyCode currency)
    {
        if (currency == CurrencyCode.Rub) return null;

        var rates = _currency.Rates;
        var rate = currency == CurrencyCode.Usd ? rates.RubPerUsd : rates.RubPerEur;
        var symbol = currency == CurrencyCode.Usd ? "$" : "€";
        return $"1 {symbol} = {rate.ToString("0.##", CultureInfo.InvariantCulture)} ₽";
    }

    private void OnCurrencyRatesChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            RefreshContextUsage();
            RefreshAllMessageStats();
        });
    }

    private void RefreshAllMessageStats()
    {
        foreach (var view in _messageViews)
            UpdateMessageStats(view);
    }

    private void RecordApiRequest(ChatSession chat, Message assistantMessage, MessageView view)
    {
        chat.TotalApiRequests++;
        assistantMessage.ApiRequests++;
        UpdateMessageStats(view);
        RefreshContextUsage();
    }

    private void RecordCost(ChatSession chat, Message assistantMessage, MessageView view, decimal? costRub)
    {
        if (costRub is not decimal cost) return;

        assistantMessage.CostRub = (assistantMessage.CostRub ?? 0m) + cost;
        chat.TotalCostRub = (chat.TotalCostRub ?? 0m) + cost;
        UpdateMessageStats(view);
        RefreshContextUsage();
    }

    private void UpdateMessageStats(MessageView view)
    {
        if (view.StatsText is null) return;
        if (view.Message.Role != MessageRole.Assistant)
        {
            view.StatsText.IsVisible = false;
            return;
        }

        var requests = view.Message.ApiRequests;
        var costRub = view.Message.CostRub;
        if (requests <= 0 && costRub is null)
        {
            view.StatsText.Text = "";
            view.StatsText.IsVisible = false;
            return;
        }

        var parts = new List<string>();
        if (requests > 0)
            parts.Add(Loc.Plural("message.stats.requests", requests));
        if (costRub is decimal cost)
            parts.Add(FormatCost(cost));

        view.StatsText.Text = string.Join(" · ", parts);
        view.StatsText.IsVisible = true;

        var tooltipParts = new List<string>();
        if (requests > 0)
            tooltipParts.Add(Loc.F("message.stats.tooltip_requests", requests));
        if (costRub is decimal tooltipCost)
        {
            tooltipParts.Add(CurrentCurrency == CurrencyCode.Rub
                ? Loc.F("message.stats.tooltip_cost", FormatCost(tooltipCost))
                : Loc.F(
                    "message.stats.tooltip_cost_with_base",
                    FormatCost(tooltipCost),
                    FormatCostRub(tooltipCost)));
        }

        ToolTip.SetTip(view.StatsText, string.Join("\n", tooltipParts));
    }

    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsMiddleButtonPressed)
        {
            if (_autoScrollActive)
            {
                StopAutoScroll();
                e.Handled = true;
                return;
            }

            if (TryStartAutoScroll(e))
            {
                e.Handled = true;
                return;
            }

            return;
        }

        if (_autoScrollActive)
            StopAutoScroll();

        if (!point.Properties.IsLeftButtonPressed)
            return;

        var source = e.Source as Visual;
        var isTextBox = source is TextBox || source?.FindAncestorOfType<TextBox>() is not null;
        var isSelectableText = source is SelectableTextBlock
                               || source?.FindAncestorOfType<SelectableTextBlock>() is not null;

        if (!isSelectableText)
            ClearSelection();

        // Если клик не по TextBox — снимаем фокус
        if (!isTextBox)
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
        ReasoningPanel? reasoning = null;
        StackPanel? blocksPanel = null;
        TextBlock? statsText = null;
        var content = new StackPanel
        {
            Orientation = Orientation.Vertical
        };

        if (isUser)
        {
            if (message.Attachments.Count > 0)
                content.Children.Add(new MessageAttachmentsView(message.Attachments, ShowImageOverlay));

            if (!string.IsNullOrEmpty(message.Content))
            {
                textBlock = CreateUserTextBlock(message.Content);
                content.Children.Add(textBlock);
            }
        }
        else
        {
            statsText = new TextBlock
            {
                FontSize = AppTheme.FontSizeSecondary,
                Foreground = AppTheme.SecondaryForeground,
                Margin = new Thickness(0, 0, 0, 4),
                IsVisible = false
            };
            Avalonia.Automation.AutomationProperties.SetAutomationId(statsText, "Message.Stats");

            reasoning = new ReasoningPanel();
            if (!string.IsNullOrEmpty(message.Reasoning))
            {
                reasoning.SetCompleted(
                    message.Reasoning,
                    message.ReasoningDurationMs is long durationMs
                        ? TimeSpan.FromMilliseconds(durationMs)
                        : null);
            }

            blocksPanel = new StackPanel
            {
                Orientation = Orientation.Vertical
            };
            markdown = BuildAssistantBlocks(message, blocksPanel);

            content.Children.Add(statsText);
            content.Children.Add(reasoning);
            content.Children.Add(blocksPanel);
        }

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

        var view = new MessageView(message, bubble, content, textBlock, markdown, reasoning)
        {
            BlocksPanel = blocksPanel,
            StatsText = statsText
        };
        bubble.ContextMenu = CreateMessageContextMenu(message, view);
        _messages.Children.Add(bubble);
        _messageViews.Add(view);
        UpdateMessageStats(view);
        if (scrollToEnd)
            _scroll.ScrollToEnd();
        return view;
    }

    private static MarkdownView CreateAssistantMarkdownView(string text, bool immediate)
    {
        var markdown = new MarkdownView(
            AppTheme.Foreground,
            AppTheme.FontSizeMessage,
            AppTheme.AccentBrush,
            AppTheme.AccentForeground);
        Avalonia.Automation.AutomationProperties.SetAutomationId(markdown, "Message.Assistant");
        if (!string.IsNullOrEmpty(text) || immediate)
            markdown.SetMarkdown(text, immediate: immediate);
        return markdown;
    }

    private static MarkdownView EnsureAssistantMarkdown(MessageView view)
    {
        if (view.Markdown is not null)
            return view.Markdown;

        var blocksPanel = EnsureBlocksPanel(view);
        var markdown = CreateAssistantMarkdownView("", immediate: false);
        blocksPanel.Children.Add(markdown);
        view.Markdown = markdown;
        return markdown;
    }

    private static StackPanel EnsureBlocksPanel(MessageView view)
    {
        if (view.BlocksPanel is null)
        {
            view.BlocksPanel = new StackPanel { Orientation = Orientation.Vertical };
            view.Content.Children.Add(view.BlocksPanel);
        }

        return view.BlocksPanel;
    }

    private static MarkdownView? BuildAssistantBlocks(Message message, StackPanel blocksPanel)
    {
        MarkdownView? lastMarkdown = null;
        var segmentsByRound = message.ReasoningSegments
            .Where(segment => !string.IsNullOrWhiteSpace(segment.Text))
            .GroupBy(segment => segment.Round)
            .ToDictionary(group => group.Key, group => group.ToList());
        var stepsByRound = message.ToolSteps
            .GroupBy(step => step.Round)
            .ToDictionary(group => group.Key, group => group.ToList());

        if (stepsByRound.Count == 0)
        {
            foreach (var segments in segmentsByRound.Values.OrderBy(segments => segments[0].Round))
            {
                foreach (var segment in segments)
                    blocksPanel.Children.Add(CreateCompletedReasoningPanel(segment));
            }

            if (!string.IsNullOrEmpty(message.Content))
            {
                lastMarkdown = CreateAssistantMarkdownView(message.Content, immediate: true);
                blocksPanel.Children.Add(lastMarkdown);
            }

            return lastMarkdown;
        }

        var isNewFormat = message.FinalContent is not null
                          || message.ToolSteps.Any(step => step.ContentBefore is not null);
        var addedText = false;

        foreach (var round in stepsByRound.Keys.Union(segmentsByRound.Keys).OrderBy(key => key))
        {
            if (segmentsByRound.TryGetValue(round, out var segments))
            {
                foreach (var segment in segments)
                    blocksPanel.Children.Add(CreateCompletedReasoningPanel(segment));
            }

            if (!stepsByRound.TryGetValue(round, out var steps))
                continue;

            if (isNewFormat)
            {
                var preamble = steps.FirstOrDefault(step => step.ContentBefore is not null)?.ContentBefore;
                if (!string.IsNullOrWhiteSpace(preamble))
                {
                    lastMarkdown = CreateAssistantMarkdownView(preamble, immediate: true);
                    blocksPanel.Children.Add(lastMarkdown);
                    addedText = true;
                }
            }

            foreach (var step in steps)
            {
                if (step.Status is AgentToolStatus.Pending or AgentToolStatus.Running)
                {
                    step.Status = AgentToolStatus.Cancelled;
                    if (string.IsNullOrWhiteSpace(step.Result))
                        step.Result = Loc.T("main.tool.interrupted_result");
                }

                var panel = new ToolStepPanel(step);
                panel.ApplyStep(step);
                AppendToolStepPanel(blocksPanel, panel);
            }
        }

        if (isNewFormat)
        {
            if (!string.IsNullOrEmpty(message.FinalContent))
            {
                lastMarkdown = CreateAssistantMarkdownView(message.FinalContent, immediate: true);
                blocksPanel.Children.Add(lastMarkdown);
                addedText = true;
            }
            else if (!addedText && !string.IsNullOrEmpty(message.Content))
            {
                lastMarkdown = CreateAssistantMarkdownView(message.Content, immediate: true);
                blocksPanel.Children.Add(lastMarkdown);
            }
        }
        else if (!string.IsNullOrEmpty(message.Content))
        {
            lastMarkdown = CreateAssistantMarkdownView(message.Content, immediate: true);
            blocksPanel.Children.Add(lastMarkdown);
        }

        return lastMarkdown;
    }

    private static ReasoningPanel CreateCompletedReasoningPanel(ReasoningSegment segment)
    {
        var panel = new ReasoningPanel(ReasoningPanelVariant.Inline);
        panel.SetCompleted(
            segment.Text,
            segment.DurationMs is long durationMs
                ? TimeSpan.FromMilliseconds(durationMs)
                : null);
        return panel;
    }

    private static SelectableTextBlock CreateUserTextBlock(string text)
    {
        return new SelectableTextBlock
        {
            Text = text,
            FontSize = AppTheme.FontSizeMessage,
            TextWrapping = TextWrapping.Wrap,
            Foreground = AppTheme.AccentForeground,
            SelectionBrush = AppTheme.AccentForeground,
            SelectionForegroundBrush = AppTheme.AccentHoverBrush
        };
    }

    private static void ApplyBubbleActionButtonStyle(Button button, bool isPrimary)
    {
        button.Resources["ButtonBackground"] = AppTheme.AccentForeground;
        button.Resources["ButtonBackgroundPointerOver"] = AppTheme.SurfaceBackground;
        button.Resources["ButtonBackgroundPressed"] = AppTheme.SurfaceElevated;
        button.Resources["ButtonForeground"] = isPrimary ? AppTheme.AccentBrush : AppTheme.Foreground;
        button.Resources["ButtonForegroundPointerOver"] = isPrimary
            ? AppTheme.AccentHoverStrongBrush
            : AppTheme.AccentHoverBrush;
        button.Resources["ButtonForegroundPressed"] = isPrimary
            ? AppTheme.AccentHoverBrush
            : AppTheme.AccentBrush;
        button.Resources["ButtonBorderBrush"] = isPrimary
            ? AppTheme.AccentBrush
            : AppTheme.BorderBrush;
        button.Resources["ButtonBorderBrushPointerOver"] = AppTheme.AccentHoverBrush;
        button.Resources["ButtonBorderBrushPressed"] = AppTheme.AccentBrush;
    }

    private ContextMenu CreateMessageContextMenu(Message message, MessageView view)
    {
        var menu = new ContextMenu
        {
            Background = AppTheme.SurfaceElevated,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4),
            Foreground = AppTheme.Foreground
        };

        var items = new List<MenuItem>();
        if (message.Role == MessageRole.User)
        {
            var editItem = new MenuItem { Header = Loc.T("main.menu.edit") };
            editItem.Click += (_, _) => BeginEditMessage(view);
            items.Add(editItem);
        }

        var branchItem = new MenuItem { Header = Loc.T("main.menu.branch") };
        branchItem.Click += (_, _) => CreateBranchFromMessage(message);
        items.Add(branchItem);

        var deleteItem = new MenuItem { Header = Loc.T("main.menu.delete") };
        deleteItem.Click += (_, _) => DeleteMessageFromChat(message);
        items.Add(deleteItem);

        foreach (var item in items)
            menu.Items.Add(item);

        menu.Opening += (_, _) =>
        {
            var isAvailable = _cts is null && _editingView is null;
            foreach (var item in items)
                item.IsEnabled = isAvailable;
        };

        return menu;
    }

    private void BeginEditMessage(MessageView view)
    {
        if (_cts is not null) return;
        if (view.Message.Role != MessageRole.User) return;
        if (ReferenceEquals(_editingView, view)) return;

        CancelActiveEdit();
        if (!_messageViews.Contains(view)) return;

        if (view.TextBlock is not null)
        {
            view.Content.Children.Remove(view.TextBlock);
            view.TextBlock.IsVisible = false;
        }

        var editor = new TextBox
        {
            Text = view.Message.Content,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontSize = AppTheme.FontSizeMessage,
            MinHeight = InputMinHeight,
            MinWidth = 320,
            Background = AppTheme.InputBackground,
            Foreground = AppTheme.Foreground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            CaretBrush = AppTheme.AccentBrush,
            SelectionBrush = AppTheme.AccentBrush,
            SelectionForegroundBrush = AppTheme.AccentForeground,
            Margin = new Thickness(0, 0, 0, 6)
        };
        editor.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            CancelActiveEdit();
        };

        var saveButton = new Button
        {
            Content = Loc.T("main.edit.save"),
            FontSize = AppTheme.FontSizeBody,
            Padding = new Thickness(9, 4)
        };
        ApplyBubbleActionButtonStyle(saveButton, isPrimary: false);
        saveButton.Click += (_, _) => SaveEdit(view);

        var saveAndSendButton = new Button
        {
            Content = Loc.T("main.edit.save_and_send"),
            FontSize = AppTheme.FontSizeBody,
            Padding = new Thickness(9, 4)
        };
        ApplyBubbleActionButtonStyle(saveAndSendButton, isPrimary: true);
        saveAndSendButton.Click += async (_, _) => await SaveEditAndSendAsync(view);

        var cancelButton = new Button
        {
            Content = Loc.T("main.edit.cancel"),
            FontSize = AppTheme.FontSizeBody,
            Padding = new Thickness(9, 4)
        };
        ApplyBubbleActionButtonStyle(cancelButton, isPrimary: false);
        cancelButton.Click += (_, _) => CancelActiveEdit();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };
        buttons.Children.Add(saveButton);
        buttons.Children.Add(saveAndSendButton);
        buttons.Children.Add(cancelButton);

        var editorPanel = new StackPanel { Orientation = Orientation.Vertical };
        editorPanel.Children.Add(editor);
        editorPanel.Children.Add(buttons);

        view.Editor = editor;
        view.EditorPanel = editorPanel;
        view.Content.Children.Add(editorPanel);
        _editingView = view;

        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_editingView, view) || !ReferenceEquals(view.Editor, editor)) return;
            editor.Focus();
            editor.CaretIndex = editor.Text?.Length ?? 0;
        }, DispatcherPriority.Input);
    }

    private void CancelActiveEdit()
    {
        var view = _editingView;
        if (view is null) return;
        FinishEdit(view, view.Message.Content);
    }

    private void FinishEdit(MessageView view, string displayText)
    {
        if (view.EditorPanel is not null)
        {
            view.Content.Children.Remove(view.EditorPanel);
            view.EditorPanel = null;
            view.Editor = null;
        }

        if (string.IsNullOrEmpty(displayText))
        {
            if (view.TextBlock is not null)
            {
                view.TextBlock.Text = "";
                view.TextBlock.IsVisible = false;
                view.Content.Children.Remove(view.TextBlock);
            }
        }
        else if (view.TextBlock is null)
        {
            view.TextBlock = CreateUserTextBlock(displayText);
            view.Content.Children.Add(view.TextBlock);
        }
        else
        {
            view.TextBlock.Text = displayText;
            view.TextBlock.IsVisible = true;
            if (!view.Content.Children.Contains(view.TextBlock))
                view.Content.Children.Add(view.TextBlock);
        }

        if (ReferenceEquals(_editingView, view))
            _editingView = null;
    }

    private bool TryGetEditedText(MessageView view, out string text)
    {
        text = view.Editor?.Text ?? "";
        if (string.IsNullOrWhiteSpace(text) && view.Message.Attachments.Count == 0)
        {
            ShowNotice(Loc.T("main.error.empty_message"));
            return false;
        }

        return true;
    }

    private void SaveEdit(MessageView view)
    {
        if (!ReferenceEquals(_editingView, view)) return;
        if (!TryGetEditedText(view, out var text)) return;

        view.Message.Content = text;
        _store.UpdateMessage(view.Message);
        FinishEdit(view, text);
        HideNotice();
        RefreshContextUsage();
    }

    private async Task SaveEditAndSendAsync(MessageView view)
    {
        if (_cts is not null || !ReferenceEquals(_editingView, view)) return;
        if (!TryGetEditedText(view, out var text)) return;

        var chat = _activeChat;
        var index = chat.Messages.IndexOf(view.Message);
        if (index < 0)
        {
            CancelActiveEdit();
            return;
        }

        view.Message.Content = text;
        _store.UpdateMessage(view.Message);
        FinishEdit(view, text);
        HideNotice();

        var subsequent = chat.Messages.Skip(index + 1).ToList();
        if (subsequent.Count > 0)
        {
            foreach (var message in subsequent)
            {
                var messageView = _messageViews.FirstOrDefault(candidate => ReferenceEquals(candidate.Message, message));
                if (messageView is null) continue;

                _messages.Children.Remove(messageView.Bubble);
                _messageViews.Remove(messageView);
            }

            chat.Messages.RemoveRange(index + 1, subsequent.Count);
            _store.DeleteMessages(subsequent.Select(message => message.Id));
        }

        RefreshContextUsage();
        RefreshHistoryPanel();

        await RunAssistantGenerationAsync(
            chat,
            view.Message,
            view,
            text,
            view.Message.Attachments.ToList(),
            view.Message.References.ToList(),
            restoreUserMessageOnVisionError: false);
    }

    private void DeleteMessageFromChat(Message message)
    {
        if (_cts is not null) return;

        CancelActiveEdit();
        var chat = _activeChat;
        var index = chat.Messages.IndexOf(message);
        if (index < 0) return;

        var view = _messageViews.FirstOrDefault(candidate => ReferenceEquals(candidate.Message, message));
        if (view is not null)
        {
            _messages.Children.Remove(view.Bubble);
            _messageViews.Remove(view);
        }

        chat.Messages.RemoveAt(index);
        _store.DeleteMessage(message);
        RefreshContextUsage();
        RefreshHistoryPanel();
    }

    private void CreateBranchFromMessage(Message message)
    {
        if (_cts is not null) return;

        CancelActiveEdit();
        var chat = _activeChat;
        var index = chat.Messages.IndexOf(message);
        if (index < 0) return;

        ChatSession branch;
        try
        {
            branch = _store.CreateBranch(chat, index + 1, BuildBranchTitle(chat.Title));
        }
        catch (Exception ex)
        {
            ShowNotice(Loc.F("main.error.branch_failed", ex.Message));
            return;
        }

        _chats.Insert(0, branch);
        _activeChat = branch;
        ClearPendingAttachments();
        ClearPendingReferences();
        HideNotice();
        RefreshHistoryPanel();
        ShowChat(branch);
        _input.Focus();
    }

    private static string BuildBranchTitle(string sourceTitle)
    {
        var normalized = (sourceTitle ?? DefaultChatTitle).ReplaceLineEndings(" ").Trim();
        if (normalized.Length == 0)
            normalized = DefaultChatTitle;

        var title = Loc.F("main.branch_title", normalized);
        return title.Length <= MaxChatTitleLength
            ? title
            : $"{title[..MaxChatTitleLength]}…";
    }

    private void ShowImageOverlay(Attachment attachment)
    {
        _imageOverlay.Show(attachment);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _imageOverlay is { IsVisible: true })
        {
            _imageOverlay.Hide();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && _autoScrollActive)
        {
            StopAutoScroll();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    private sealed record InlineReasoning(ReasoningSegment Segment, ReasoningPanel Panel);

    private sealed class ReadOnlyToolBatchItem
    {
        public ChatToolCall Call { get; init; } = null!;
        public AgentToolStep Step { get; init; } = null!;
        public ToolStepPanel Panel { get; init; } = null!;
        public AgentPreparedCall? Prepared { get; set; }
        public string? Result { get; set; }
        public string? Error { get; set; }
        public bool Failed { get; set; }
        public bool Cancelled { get; set; }
        public Stopwatch Stopwatch { get; } = Stopwatch.StartNew();
    }

    private sealed class MessageView
    {
        public MessageView(
            Message message,
            Border bubble,
            StackPanel content,
            SelectableTextBlock? textBlock,
            MarkdownView? markdown,
            ReasoningPanel? reasoning)
        {
            Message = message;
            Bubble = bubble;
            Content = content;
            TextBlock = textBlock;
            Markdown = markdown;
            Reasoning = reasoning;
        }

        public Message Message { get; }

        public Border Bubble { get; }

        public StackPanel Content { get; }

        public SelectableTextBlock? TextBlock { get; set; }

        public MarkdownView? Markdown { get; set; }

        public ReasoningPanel? Reasoning { get; }

        public TextBlock? StatsText { get; set; }

        public List<InlineReasoning> InlineReasonings { get; } = new();

        public StackPanel? BlocksPanel { get; set; }

        public TextBox? Editor { get; set; }

        public StackPanel? EditorPanel { get; set; }
    }
}