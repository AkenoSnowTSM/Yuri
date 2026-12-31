using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Yuri.Localization;
using Yuri.Styles;

namespace Yuri.Controls;

public sealed class CodeBlockControl : Border
{
    private static string CopyText => Loc.T("code.copy");
    private static string CopiedText => Loc.T("code.copied");
    private static readonly TimeSpan CopiedFeedbackDuration = TimeSpan.FromMilliseconds(1500);

    private readonly TextBlock _languageText;
    private readonly Button _copyButton;
    private readonly SelectableTextBlock _codeText;
    private readonly DispatcherTimer _resetTimer;
    private bool _isCopyHovered;
    private bool _showingCopied;
    private string _code = "";

    public CodeBlockControl(string? language, string code, double fontSize = 13)
    {
        Background = AppTheme.CodeBlockBackground;
        BorderBrush = AppTheme.BorderBrush;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        ClipToBounds = true;
        Margin = new Thickness(0, 2);

        _languageText = new TextBlock
        {
            Foreground = AppTheme.SecondaryForeground,
            FontSize = AppTheme.FontSizeSmall,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        AutomationProperties.SetAutomationId(_languageText, "CodeBlock.Language");

        _copyButton = new Button
        {
            Content = CopyText,
            FontSize = AppTheme.FontSizeSmall,
            Padding = new Thickness(8, 3),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = AppTheme.SecondaryForeground,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        AutomationProperties.SetAutomationId(_copyButton, "CodeBlock.Copy");
        _copyButton.Click += OnCopyClicked;
        _copyButton.PointerEntered += (_, _) =>
        {
            _isCopyHovered = true;
            ApplyCopyButtonColors();
        };
        _copyButton.PointerExited += (_, _) =>
        {
            _isCopyHovered = false;
            ApplyCopyButtonColors();
        };

        _resetTimer = new DispatcherTimer { Interval = CopiedFeedbackDuration };
        _resetTimer.Tick += (_, _) => ResetCopyFeedback();
        DetachedFromVisualTree += (_, _) => _resetTimer.Stop();

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8
        };
        Grid.SetColumn(_languageText, 0);
        Grid.SetColumn(_copyButton, 1);
        headerGrid.Children.Add(_languageText);
        headerGrid.Children.Add(_copyButton);

        var header = new Border
        {
            Background = AppTheme.CodeBlockHeaderBackground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 3),
            Child = headerGrid
        };

        _codeText = new SelectableTextBlock
        {
            FontFamily = AppTheme.CodeFontFamily,
            FontSize = Math.Max(11, fontSize),
            Foreground = AppTheme.Foreground,
            TextWrapping = TextWrapping.NoWrap,
            SelectionBrush = AppTheme.AccentBrush,
            SelectionForegroundBrush = AppTheme.AccentForeground
        };

        var scroll = new HorizontalWheelScrollViewer
        {
            Content = _codeText,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(10, 8)
        };
        scroll.ReserveHorizontalScrollbarInset(_codeText);

        var grid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*")
        };
        Grid.SetRow(header, 0);
        Grid.SetRow(scroll, 1);
        grid.Children.Add(header);
        grid.Children.Add(scroll);

        Child = grid;
        SetCode(language, code);
    }

    public string Code => _code;

    public string Language { get; private set; } = "";

    public void SetCode(string? language, string code)
    {
        Language = NormalizeLanguage(language);
        _code = code ?? "";
        _languageText.Text = Language;
        _codeText.Text = _code;
        if (_showingCopied)
            ResetCopyFeedback();
    }

    private static string NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return "";
        var trimmed = language.Trim();
        var space = trimmed.IndexOfAny(new[] { ' ', '\t' });
        return space >= 0 ? trimmed[..space] : trimmed;
    }

    private async void OnCopyClicked(object? sender, RoutedEventArgs e)
    {
        await CopyCodeAsync();
    }

    private async Task CopyCodeAsync()
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
                await clipboard.SetTextAsync(_code);
        }
        catch
        {
            // Буфер обмена может быть недоступен — визуальный отклик всё равно показываем.
        }

        _showingCopied = true;
        _copyButton.Content = CopiedText;
        ApplyCopyButtonColors();
        _resetTimer.Stop();
        _resetTimer.Start();
    }

    private void ResetCopyFeedback()
    {
        _resetTimer.Stop();
        _showingCopied = false;
        _copyButton.Content = CopyText;
        ApplyCopyButtonColors();
    }

    private void ApplyCopyButtonColors()
    {
        if (_isCopyHovered)
        {
            _copyButton.Background = AppTheme.AccentHoverBrush;
            _copyButton.Foreground = AppTheme.AccentForeground;
        }
        else
        {
            _copyButton.Background = Brushes.Transparent;
            _copyButton.Foreground = _showingCopied ? AppTheme.AccentBrush : AppTheme.SecondaryForeground;
        }
    }
}
