using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Yuri.Models;
using Yuri.Services;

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

    private readonly IChatTransport _transport;
    private readonly List<Message> _history = new();
    private CancellationTokenSource? _cts;

    private StackPanel _messages = null!;
    private TextBox _input = null!;
    private Button _send = null!;
    private Button _stop = null!;
    private ScrollViewer _scroll = null!;

    public MainWindow() : this(new EchoTransport())
    {
    }

    public MainWindow(IChatTransport transport)
    {
        _transport = transport;

        ConfigureWindow();
        Content = BuildUi();
        AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel);
        AddFocusStyle();
    }

    private void ConfigureWindow()
    {
        Title = WindowTitle;
        Width = WindowWidth;
        Height = WindowHeight;
    }

    private void AddFocusStyle()
    {
        Styles.Add(new Style(x => x.OfType<TextBox>().Class(":focus").Template().Name("PART_BorderElement"))
        {
            Setters =
            {
                new Setter(Border.BorderBrushProperty, Brushes.Gray),
                new Setter(Border.BorderThicknessProperty, new Thickness(1))
            }
        });
    }

    private Control BuildUi()
    {
        var messagesView = BuildMessagesView();
        var composer = BuildComposer();

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto")
        };
        Grid.SetRow(messagesView, 0);
        Grid.SetRow(composer, 1);
        root.Children.Add(messagesView);
        root.Children.Add(composer);

        return root;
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
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1)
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

        _input.Text = "";
        var cts = new CancellationTokenSource();
        _cts = cts;
        SetStreaming(true);

        try
        {
            var userMessage = AddMessage(MessageRole.User, text);
            AppendBubble(userMessage);

            var assistantMessage = AddMessage(MessageRole.Assistant, "");
            var bubble = AppendBubble(assistantMessage);

            await StreamResponseAsync(assistantMessage, bubble, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // остановлено пользователем
        }
        finally
        {
            SetStreaming(false);
            cts.Dispose();
            if (ReferenceEquals(_cts, cts))
                _cts = null;
        }
    }

    private Message AddMessage(MessageRole role, string content)
    {
        var message = new Message { Role = role, Content = content };
        _history.Add(message);
        return message;
    }

    private async Task StreamResponseAsync(Message assistantMessage, SelectableTextBlock bubble, CancellationToken ct)
    {
        await foreach (var chunk in _transport.SendAsync(_history, ct))
        {
            assistantMessage.Content += chunk;
            bubble.Text = assistantMessage.Content;
        }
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

    private SelectableTextBlock AppendBubble(Message message)
    {
        var textBlock = new SelectableTextBlock
        {
            Text = message.Content,
            TextWrapping = TextWrapping.Wrap
        };

        var bubble = new Border
        {
            Child = textBlock,
            Margin = new Thickness(BubbleMargin),
            Padding = new Thickness(BubblePadding),
            Background = message.Role == MessageRole.User
                ? Brushes.SteelBlue
                : Brushes.DimGray,
            CornerRadius = new CornerRadius(BubbleCornerRadius),
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = BubbleMaxWidth
        };

        _messages.Children.Add(bubble);
        _scroll.ScrollToEnd();
        return textBlock;
    }
}