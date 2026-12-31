using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Yuri.Styles;

public static class AppTheme
{
    public static readonly IBrush WindowBackground = CreateBrush("#1F1F24");
    public static readonly IBrush SurfaceBackground = CreateBrush("#2B2B31");
    public static readonly IBrush SurfaceElevated = CreateBrush("#34343B");
    public static readonly IBrush InputBackground = CreateBrush("#24242A");
    public static readonly IBrush BorderBrush = CreateBrush("#4C4C56");
    public static readonly IBrush Foreground = CreateBrush("#F2F2F5");
    public static readonly IBrush SecondaryForeground = CreateBrush("#B8B8C2");
    public static readonly IBrush DisabledForeground = CreateBrush("#6C6C76");
    public static readonly IBrush DisabledBackground = CreateBrush("#292930");
    public static readonly IBrush AccentBrush = CreateBrush("#E8A4C0");
    public static readonly IBrush AccentHoverBrush = CreateBrush("#F6C0D5");
    public static readonly IBrush AccentHoverStrongBrush = CreateBrush("#FFD6E5");
    public static readonly IBrush AccentForeground = CreateBrush("#1F1F24");
    public static readonly IBrush SeparatorBrush = CreateBrush("#4C4C56");
    public static readonly IBrush ErrorBrush = CreateBrush("#E57373");
    public static readonly IBrush ErrorBubbleBackground = CreateBrush("#3A2A2E");
    public static readonly IBrush WarningBrush = CreateBrush("#F0C36D");
    public static readonly IBrush WarningBackground = CreateBrush("#3A3324");
    public static readonly IBrush DiffAddedBrush = CreateBrush("#8ED8A8");
    public static readonly IBrush DiffAddedBackground = CreateBrush("#24382C");
    public static readonly IBrush DiffRemovedBrush = CreateBrush("#F08E98");
    public static readonly IBrush DiffRemovedBackground = CreateBrush("#402A2E");
    public static readonly IBrush MovedBrush = CreateBrush("#9CC7F0");
    public static readonly IBrush MovedBackground = CreateBrush("#243447");
    public static readonly IBrush ConfirmationBackground = CreateBrush("#26262D");
    public static readonly IBrush UserBubbleBackground = AccentBrush;
    public static readonly IBrush AssistantBubbleBackground = SurfaceElevated;
    public static readonly IBrush CodeBlockBackground = CreateBrush("#1B1B21");
    public static readonly IBrush CodeBlockHeaderBackground = CreateBrush("#25252C");
    public static readonly IBrush InlineCodeBackground = CreateBrush("#2A2A32");
    public static readonly IBrush BlockquoteBackground = CreateBrush("#2B2B32");
    public static readonly IBrush LinkBrush = AccentBrush;
    public static readonly IBrush LinkHoverBrush = AccentHoverBrush;
    public static readonly FontFamily CodeFontFamily = new("Cascadia Mono, Consolas, Courier New");

    public const double FontSizeSmall = 12;
    public const double FontSizeSecondary = 12.5;
    public const double FontSizeBody = 13.5;
    public const double FontSizeMessage = 15;
    public const double FontSizeHeading = 16;

    public static void Apply(Application app)
    {
        app.RequestedThemeVariant = ThemeVariant.Dark;
        ApplyResources(app);
        ApplyStyles(app);
    }

    private static void ApplyResources(Application app)
    {
        var resources = app.Resources;

        resources["ButtonBackground"] = SurfaceElevated;
        resources["ButtonBackgroundPointerOver"] = AccentHoverBrush;
        resources["ButtonBackgroundPressed"] = AccentBrush;
        resources["ButtonBackgroundDisabled"] = DisabledBackground;
        resources["ButtonForeground"] = Foreground;
        resources["ButtonForegroundPointerOver"] = AccentForeground;
        resources["ButtonForegroundPressed"] = AccentForeground;
        resources["ButtonForegroundDisabled"] = DisabledForeground;
        resources["ButtonBorderBrush"] = BorderBrush;
        resources["ButtonBorderBrushPointerOver"] = AccentHoverBrush;
        resources["ButtonBorderBrushPressed"] = AccentBrush;
        resources["ButtonBorderBrushDisabled"] = BorderBrush;

        resources["TextControlBackground"] = InputBackground;
        resources["TextControlBackgroundPointerOver"] = InputBackground;
        resources["TextControlBackgroundFocused"] = InputBackground;
        resources["TextControlBackgroundDisabled"] = DisabledBackground;
        resources["TextControlForeground"] = Foreground;
        resources["TextControlForegroundPointerOver"] = Foreground;
        resources["TextControlForegroundFocused"] = Foreground;
        resources["TextControlForegroundDisabled"] = DisabledForeground;
        resources["TextControlBorderBrush"] = BorderBrush;
        resources["TextControlBorderBrushPointerOver"] = SecondaryForeground;
        resources["TextControlBorderBrushFocused"] = AccentBrush;
        resources["TextControlBorderBrushDisabled"] = BorderBrush;
        resources["TextControlPlaceholderForeground"] = SecondaryForeground;
        resources["TextControlPlaceholderForegroundPointerOver"] = SecondaryForeground;
        resources["TextControlPlaceholderForegroundFocused"] = SecondaryForeground;

        resources["ToolTipBackground"] = SurfaceElevated;
        resources["ToolTipBorderBrush"] = BorderBrush;
        resources["ToolTipForeground"] = Foreground;

        resources["ContextMenuBackground"] = SurfaceElevated;
        resources["ContextMenuBorderBrush"] = BorderBrush;
        resources["ContextMenuBorderThickness"] = new Thickness(1);
        resources["ContextMenuCornerRadius"] = new CornerRadius(10);
        resources["ContextMenuPadding"] = new Thickness(4);
        resources["MenuFlyoutPresenterBackground"] = SurfaceElevated;
        resources["MenuFlyoutPresenterBorderBrush"] = BorderBrush;
        resources["MenuFlyoutPresenterBorderThickness"] = new Thickness(1);
        resources["MenuFlyoutPresenterCornerRadius"] = new CornerRadius(10);
        resources["MenuFlyoutPresenterPadding"] = new Thickness(4);

        resources["MenuItemBackground"] = Brushes.Transparent;
        resources["MenuItemBackgroundPointerOver"] = AccentHoverBrush;
        resources["MenuItemBackgroundPressed"] = AccentBrush;
        resources["MenuItemBackgroundSelected"] = AccentHoverBrush;
        resources["MenuItemBackgroundDisabled"] = DisabledBackground;
        resources["MenuItemForeground"] = Foreground;
        resources["MenuItemForegroundPointerOver"] = AccentForeground;
        resources["MenuItemForegroundPressed"] = AccentForeground;
        resources["MenuItemForegroundSelected"] = AccentForeground;
        resources["MenuItemForegroundDisabled"] = DisabledForeground;
        resources["MenuItemBorderBrush"] = Brushes.Transparent;
        resources["MenuItemBorderBrushPointerOver"] = Brushes.Transparent;
        resources["MenuItemBorderBrushPressed"] = Brushes.Transparent;
        resources["MenuItemBorderBrushDisabled"] = Brushes.Transparent;
        resources["MenuItemIconForeground"] = Foreground;
        resources["MenuItemIconForegroundPointerOver"] = AccentForeground;
        resources["MenuItemIconForegroundPressed"] = AccentForeground;
        resources["MenuItemIconForegroundDisabled"] = DisabledForeground;
        resources["MenuItemSubmenuIndicatorForeground"] = SecondaryForeground;
        resources["MenuItemSubmenuIndicatorForegroundPointerOver"] = AccentForeground;
        resources["MenuItemSubmenuIndicatorForegroundPressed"] = AccentForeground;
        resources["MenuItemSubmenuIndicatorForegroundDisabled"] = DisabledForeground;
        resources["MenuItemPadding"] = new Thickness(10, 6);
        resources["MenuItemCornerRadius"] = new CornerRadius(6);
        resources["MenuItemSeparatorFill"] = BorderBrush;

        resources["ComboBoxBackground"] = InputBackground;
        resources["ComboBoxBackgroundPointerOver"] = InputBackground;
        resources["ComboBoxBackgroundPressed"] = InputBackground;
        resources["ComboBoxBackgroundDisabled"] = DisabledBackground;
        resources["ComboBoxForeground"] = Foreground;
        resources["ComboBoxForegroundPointerOver"] = Foreground;
        resources["ComboBoxForegroundPressed"] = Foreground;
        resources["ComboBoxForegroundDisabled"] = DisabledForeground;
        resources["ComboBoxBorderBrush"] = BorderBrush;
        resources["ComboBoxBorderBrushPointerOver"] = SecondaryForeground;
        resources["ComboBoxBorderBrushPressed"] = AccentBrush;
        resources["ComboBoxDropDownBackground"] = SurfaceElevated;
        resources["ComboBoxDropDownBorderBrush"] = BorderBrush;
        resources["ComboBoxDropDownForeground"] = Foreground;
        resources["ComboBoxItemBackgroundPointerOver"] = AccentHoverBrush;
        resources["ComboBoxItemBackgroundSelected"] = AccentBrush;
        resources["ComboBoxItemBackgroundSelectedPointerOver"] = AccentHoverBrush;
        resources["ComboBoxItemForeground"] = Foreground;
        resources["ComboBoxItemForegroundPointerOver"] = AccentForeground;
        resources["ComboBoxItemForegroundSelected"] = AccentForeground;
        resources["ComboBoxDropDownGlyphForeground"] = SecondaryForeground;

        resources["CheckBoxForegroundUnchecked"] = Foreground;
        resources["CheckBoxForegroundUncheckedPointerOver"] = Foreground;
        resources["CheckBoxForegroundChecked"] = Foreground;
        resources["CheckBoxForegroundCheckedPointerOver"] = Foreground;
        resources["CheckBoxCheckBackgroundFillUnchecked"] = InputBackground;
        resources["CheckBoxCheckBackgroundFillUncheckedPointerOver"] = InputBackground;
        resources["CheckBoxCheckBackgroundFillChecked"] = AccentBrush;
        resources["CheckBoxCheckBackgroundFillCheckedPointerOver"] = AccentHoverBrush;
        resources["CheckBoxCheckBackgroundStrokeUnchecked"] = BorderBrush;
        resources["CheckBoxCheckBackgroundStrokeUncheckedPointerOver"] = AccentHoverBrush;
        resources["CheckBoxCheckBackgroundStrokeChecked"] = AccentBrush;
        resources["CheckBoxCheckBackgroundStrokeCheckedPointerOver"] = AccentHoverBrush;
        resources["CheckBoxCheckGlyphForegroundChecked"] = AccentForeground;
        resources["CheckBoxCheckGlyphForegroundCheckedPointerOver"] = AccentForeground;

        resources["ListBoxBackground"] = SurfaceBackground;
        resources["ListBoxForeground"] = Foreground;
        resources["ListBoxItemBackgroundPointerOver"] = AccentHoverBrush;
        resources["ListBoxItemBackgroundSelected"] = AccentBrush;
        resources["ListBoxItemBackgroundSelectedPointerOver"] = AccentHoverBrush;
        resources["ListBoxItemForeground"] = Foreground;
        resources["ListBoxItemForegroundPointerOver"] = AccentForeground;
        resources["ListBoxItemForegroundSelected"] = AccentForeground;

        resources["SystemControlHighlightListLowBrush"] = AccentHoverBrush;
        resources["SystemControlHighlightListMediumBrush"] = AccentHoverStrongBrush;
        resources["SystemControlHighlightListAccentLowBrush"] = AccentBrush;
        resources["SystemControlHighlightListAccentMediumBrush"] = AccentHoverBrush;
        resources["SystemControlHighlightListAccentHighBrush"] = AccentHoverStrongBrush;
        resources["SystemControlHighlightAltBaseHighBrush"] = AccentForeground;

        resources["ButtonSpinnerBackground"] = InputBackground;
        resources["ButtonSpinnerForeground"] = Foreground;
        resources["ButtonSpinnerBorderBrush"] = BorderBrush;

        resources["ScrollBarPanningThumbBackground"] = AccentBrush;
        resources["ScrollBarThumbBackgroundColor"] = Color.Parse("#E8A4C0");
        resources["ScrollBarThumbFillPointerOver"] = AccentHoverBrush;
        resources["ScrollBarThumbFillPressed"] = AccentHoverStrongBrush;
        resources["ScrollBarThumbFillDisabled"] = DisabledForeground;
        resources["ScrollBarTrackFill"] = InputBackground;
        resources["ScrollBarTrackFillPointerOver"] = InputBackground;
        resources["ScrollBarTrackStroke"] = Brushes.Transparent;
        resources["ScrollBarTrackStrokePointerOver"] = Brushes.Transparent;
        resources["ScrollBarButtonArrowForeground"] = SecondaryForeground;
        resources["ScrollBarButtonArrowForegroundPointerOver"] = AccentBrush;
        resources["ScrollBarButtonArrowForegroundPressed"] = AccentHoverBrush;
        resources["ScrollBarButtonArrowForegroundDisabled"] = DisabledForeground;
        resources["ScrollBarButtonBackgroundPointerOver"] = SurfaceElevated;
        resources["ScrollBarButtonBackgroundPressed"] = SurfaceBackground;
        resources["ScrollViewerScrollBarsSeparatorBackground"] = InputBackground;
    }

    private static void ApplyStyles(Application app)
    {
        app.Styles.Add(new Style(x => x.OfType<TextBlock>())
        {
            Setters =
            {
                new Setter(TextBlock.FontSizeProperty, FontSizeBody)
            }
        });

        app.Styles.Add(new Style(x => x.OfType<SelectableTextBlock>())
        {
            Setters =
            {
                new Setter(SelectableTextBlock.FontSizeProperty, FontSizeBody)
            }
        });

        app.Styles.Add(new Style(x => x.OfType<TextBox>())
        {
            Setters =
            {
                new Setter(TextBox.FontSizeProperty, FontSizeBody)
            }
        });

        app.Styles.Add(new Style(x => x.OfType<Button>())
        {
            Setters =
            {
                new Setter(Button.FontSizeProperty, FontSizeSecondary)
            }
        });

        app.Styles.Add(new Style(x => x.OfType<CheckBox>())
        {
            Setters =
            {
                new Setter(CheckBox.FontSizeProperty, FontSizeBody)
            }
        });

        app.Styles.Add(new Style(x => x.OfType<ComboBox>())
        {
            Setters =
            {
                new Setter(ComboBox.FontSizeProperty, FontSizeBody)
            }
        });

        app.Styles.Add(new Style(x => x.OfType<ScrollViewer>())
        {
            Setters =
            {
                new Setter(ScrollViewer.AllowAutoHideProperty, false)
            }
        });

        app.Styles.Add(new Style(x => x.OfType<TextBox>().Class(":focus").Template().Name("PART_BorderElement"))
        {
            Setters =
            {
                new Setter(Border.BorderBrushProperty, AccentBrush),
                new Setter(Border.BorderThicknessProperty, new Thickness(1))
            }
        });

        app.Styles.Add(new Style(x => x.OfType<Button>().Class("primary"))
        {
            Setters =
            {
                new Setter(Button.BackgroundProperty, AccentBrush),
                new Setter(Button.ForegroundProperty, AccentForeground),
                new Setter(Button.BorderBrushProperty, AccentBrush)
            }
        });

        app.Styles.Add(new Style(x => x.OfType<MenuItem>())
        {
            Setters =
            {
                new Setter(MenuItem.BackgroundProperty, Brushes.Transparent),
                new Setter(MenuItem.ForegroundProperty, Foreground),
                new Setter(MenuItem.BorderBrushProperty, Brushes.Transparent),
                new Setter(MenuItem.BorderThicknessProperty, new Thickness(0)),
                new Setter(MenuItem.PaddingProperty, new Thickness(10, 6)),
                new Setter(MenuItem.CornerRadiusProperty, new CornerRadius(6))
            }
        });

        app.Styles.Add(new Style(x => x.OfType<MenuItem>().Class(":pointerover"))
        {
            Setters =
            {
                new Setter(MenuItem.BackgroundProperty, AccentHoverBrush),
                new Setter(MenuItem.ForegroundProperty, AccentForeground)
            }
        });

        app.Styles.Add(new Style(x => x.OfType<MenuItem>().Class(":pressed"))
        {
            Setters =
            {
                new Setter(MenuItem.BackgroundProperty, AccentBrush),
                new Setter(MenuItem.ForegroundProperty, AccentForeground)
            }
        });

        app.Styles.Add(new Style(x => x.OfType<MenuItem>().Class(":selected"))
        {
            Setters =
            {
                new Setter(MenuItem.BackgroundProperty, AccentHoverBrush),
                new Setter(MenuItem.ForegroundProperty, AccentForeground)
            }
        });

        app.Styles.Add(new Style(x => x.OfType<MenuItem>().Class(":disabled"))
        {
            Setters =
            {
                new Setter(MenuItem.BackgroundProperty, DisabledBackground),
                new Setter(MenuItem.ForegroundProperty, DisabledForeground)
            }
        });
    }

    private static IBrush CreateBrush(string hex)
    {
        return new SolidColorBrush(Color.Parse(hex));
    }
}
