using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Yuri.Localization;
using Yuri.Models.Settings;
using static Yuri.Styles.AppTheme;

namespace Yuri.Controls.Settings;

public class GeneralSettingsSection : ISettingsCategory
{
    private const double FieldSpacing = 4;
    private const double GroupSpacing = 12;

    private readonly AppSettings _settings;
    private ComboBox _languageCombo = null!;

    public string Title => Loc.T("settings.general.title");
    public string Icon => "🌐";

    public GeneralSettingsSection(AppSettings settings)
    {
        _settings = settings;
    }

    public Control CreateView()
    {
        var root = new StackPanel { Spacing = GroupSpacing };

        _languageCombo = new ComboBox
        {
            ItemsSource = new[] { "English", "Русский" },
            SelectedIndex = Loc.NormalizeCode(_settings.Language) == Loc.RussianCode ? 1 : 0,
            Background = InputBackground,
            Foreground = Foreground,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1),
            MinWidth = 200
        };
        AutomationProperties.SetAutomationId(_languageCombo, "Settings.Language");

        var panel = new StackPanel { Spacing = FieldSpacing };
        panel.Children.Add(CreateLabel(Loc.T("settings.general.label")));
        panel.Children.Add(_languageCombo);
        panel.Children.Add(CreateHint(Loc.T("settings.general.hint")));

        root.Children.Add(CreateGroup(Loc.T("settings.general.group"), panel));
        return root;
    }

    public bool Apply(out string? error)
    {
        error = null;
        if (_languageCombo is null)
            return true;

        _settings.Language = _languageCombo.SelectedIndex == 1
            ? AppSettings.RussianLanguage
            : AppSettings.EnglishLanguage;
        return true;
    }

    private static TextBlock CreateLabel(string text)
    {
        return new TextBlock
        {
            Text = text,
            Foreground = SecondaryForeground,
            FontSize = FontSizeBody
        };
    }

    private static TextBlock CreateHint(string text)
    {
        return new TextBlock
        {
            Text = text,
            Foreground = SecondaryForeground,
            FontSize = FontSizeBody,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        };
    }

    private static Control CreateGroup(string title, Control content)
    {
        var header = new TextBlock
        {
            Text = title,
            Foreground = Foreground,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        };

        var panel = new StackPanel();
        panel.Children.Add(header);
        panel.Children.Add(content);

        return new Border
        {
            Background = SurfaceBackground,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Child = panel
        };
    }
}
