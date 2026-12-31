using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Yuri.Localization;
using Yuri.Models.Settings;
using Yuri.Storage;
using Yuri.Styles;
using static Yuri.Styles.AppTheme;

namespace Yuri.Controls.Settings;

public class SettingsWindow : Window
{
    private const double SidebarWidth = 200;
    private const double WindowWidth = 900;
    private const double WindowHeight = 640;

    private readonly SettingsStore _store;
    private readonly AppSettings _working;
    private readonly List<ISettingsCategory> _categories;
    private readonly List<Button> _categoryButtons = new();
    private readonly Border _contentHost;
    private readonly TextBlock _statusText;
    private Control? _currentView;
    private int _activeCategoryIndex;

    public AppSettings Settings => _working;

    public SettingsWindow(AppSettings settings, SettingsStore store)
    {
        _store = store;
        _working = settings.Clone();
        SettingsStore.Normalize(_working);
        _categories = SettingsRegistry.CreateCategories(_working).ToList();

        Title = Loc.T("settings.window.title");
        AppIcon.Apply(this);
        Width = WindowWidth;
        Height = WindowHeight;
        MinWidth = 640;
        MinHeight = 480;
        Background = WindowBackground;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _contentHost = new Border
        {
            Background = WindowBackground,
            Padding = new Thickness(16),
            Child = new TextBlock { Foreground = AppTheme.Foreground, Text = Loc.T("settings.window.empty") }
        };
        _statusText = new TextBlock
        {
            Foreground = ErrorBrush,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };

        Content = BuildLayout();
        SelectCategory(0);
    }

    private Control BuildLayout()
    {
        var sidebar = BuildSidebar();
        Grid.SetColumn(sidebar, 0);
        Grid.SetColumn(_contentHost, 1);

        var body = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions($"{SidebarWidth},*")
        };
        body.Children.Add(sidebar);
        body.Children.Add(_contentHost);

        var footer = BuildFooter();
        Grid.SetRow(footer, 1);

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto")
        };
        root.Children.Add(body);
        root.Children.Add(footer);
        return root;
    }

    private Control BuildSidebar()
    {
        var panel = new StackPanel { Spacing = 4 };

        for (var i = 0; i < _categories.Count; i++)
        {
            var index = i;
            var category = _categories[i];
            var button = new Button
            {
                Content = $"{category.Icon}  {category.Title}",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 8),
                Background = Brushes.Transparent,
                Foreground = AppTheme.Foreground,
                BorderThickness = new Thickness(0)
            };
            button.Click += (_, _) => SelectCategory(index);
            button.PointerEntered += (_, _) =>
            {
                if (index == _activeCategoryIndex) return;
                button.Background = AccentHoverBrush;
                button.Foreground = AccentForeground;
            };
            button.PointerExited += (_, _) =>
            {
                if (index == _activeCategoryIndex) return;
                button.Background = Brushes.Transparent;
                button.Foreground = AppTheme.Foreground;
            };
            _categoryButtons.Add(button);
            panel.Children.Add(button);
        }

        return new Border
        {
            Background = SurfaceBackground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(8, 12),
            Child = panel
        };
    }

    private Control BuildFooter()
    {
        var cancelButton = new Button { Content = Loc.T("settings.window.cancel") };
        cancelButton.Click += (_, _) => Close(false);

        var saveButton = new Button { Content = Loc.T("settings.window.save") };
        saveButton.Classes.Add("primary");
        saveButton.Click += (_, _) => Save();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        buttons.Children.Add(cancelButton);
        buttons.Children.Add(saveButton);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 12
        };
        Grid.SetColumn(_statusText, 0);
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(_statusText);
        grid.Children.Add(buttons);

        return new Border
        {
            Background = SurfaceBackground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(16, 10),
            Child = grid
        };
    }

    private void SelectCategory(int index)
    {
        if (index < 0 || index >= _categories.Count) return;

        _activeCategoryIndex = index;
        _statusText.Text = "";

        for (var i = 0; i < _categoryButtons.Count; i++)
        {
            var isActive = i == index;
            _categoryButtons[i].Background = isActive ? AccentBrush : Brushes.Transparent;
            _categoryButtons[i].Foreground = isActive ? AccentForeground : AppTheme.Foreground;
        }

        _currentView = _categories[index].CreateView();
        _contentHost.Child = new ScrollViewer
        {
            Content = _currentView,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
    }

    private void Save()
    {
        foreach (var category in _categories)
        {
            if (category.Apply(out var error))
                continue;

            _statusText.Text = error ?? Loc.T("settings.window.check_input");
            return;
        }

        try
        {
            _store.Save(_working);
        }
        catch (Exception ex)
        {
            _statusText.Text = Loc.F("settings.window.save_failed", ex.Message);
            return;
        }

        Close(true);
    }
}
