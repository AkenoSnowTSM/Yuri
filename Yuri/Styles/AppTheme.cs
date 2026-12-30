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
    public static readonly IBrush UserBubbleBackground = AccentBrush;
    public static readonly IBrush AssistantBubbleBackground = SurfaceElevated;
    public static readonly IBrush CodeBlockBackground = CreateBrush("#1B1B21");
    public static readonly IBrush CodeBlockHeaderBackground = CreateBrush("#25252C");
    public static readonly IBrush InlineCodeBackground = CreateBrush("#2A2A32");
    public static readonly IBrush BlockquoteBackground = CreateBrush("#2B2B32");
    public static readonly IBrush LinkBrush = AccentBrush;
    public static readonly IBrush LinkHoverBrush = AccentHoverBrush;
    public static readonly FontFamily CodeFontFamily = new("Cascadia Mono, Consolas, Courier New");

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
    }

    private static void ApplyStyles(Application app)
    {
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
    }

    private static IBrush CreateBrush(string hex)
    {
        return new SolidColorBrush(Color.Parse(hex));
    }
}
