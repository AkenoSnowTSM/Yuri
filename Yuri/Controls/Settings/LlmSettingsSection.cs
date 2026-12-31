using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Yuri.Localization;
using Yuri.Models;
using Yuri.Models.Settings;
using Yuri.Services;
using static Yuri.Styles.AppTheme;

namespace Yuri.Controls.Settings;

public class LlmSettingsSection : ISettingsCategory
{
    private const double LabelFontSize = FontSizeBody;
    private const double FieldSpacing = 4;
    private const double GroupSpacing = 12;
    private const double FieldWidth = 260;

    private readonly LlmSettings _settings;
    private readonly RouterAiModelsService _modelsService = new();

    private TextBox _baseUrlBox = null!;
    private TextBox _apiKeyBox = null!;
    private Button _revealKeyButton = null!;
    private Button _checkKeyButton = null!;
    private TextBlock _keyStatusText = null!;

    private ListBox _profileList = null!;
    private Button _duplicateProfileButton = null!;
    private Button _deleteProfileButton = null!;
    private Button _activateProfileButton = null!;
    private TextBlock _profilesStatusText = null!;

    private TextBox _displayNameBox = null!;
    private TextBox _modelIdBox = null!;
    private Button _loadProvidersButton = null!;
    private TextBlock _providersStatusText = null!;
    private StackPanel _providersPanel = null!;

    private TextBox _orderBox = null!;
    private TextBox _onlyBox = null!;
    private TextBox _ignoreBox = null!;
    private CheckBox _allowFallbacksBox = null!;
    private TextBox _countryBox = null!;

    private NumericUpDown _contextLimitBox = null!;
    private NumericUpDown _maxTokensBox = null!;
    private NumericUpDown _temperatureBox = null!;
    private CheckBox _supportsVisionBox = null!;
    private TextBox _systemPromptBox = null!;

    private bool _suppressSelectionChanged;
    private bool _loadingProfile;
    private int _selectedIndex = -1;

    public string Title => Loc.T("settings.llm.title");
    public string Icon => "⚙";

    public LlmSettingsSection(LlmSettings settings)
    {
        _settings = settings;
    }

    public Control CreateView()
    {
        var root = new StackPanel { Spacing = GroupSpacing };

        root.Children.Add(CreateApiGroup());
        root.Children.Add(CreateProfilesGroup());
        root.Children.Add(CreateEditorGroup());

        var initialIndex = _settings.Models.FindIndex(profile => profile.Id == _settings.ActiveModelProfileId);
        SelectProfileIndex(initialIndex >= 0 ? initialIndex : 0);
        return root;
    }

    public bool Apply(out string? error)
    {
        error = null;
        if (_baseUrlBox is null)
            return true;

        SaveEditorToProfile();

        var baseUrl = _baseUrlBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            error = Loc.T("settings.llm.error.base_url_required");
            return false;
        }

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            error = Loc.T("settings.llm.error.base_url_invalid");
            return false;
        }

        _settings.BaseUrl = baseUrl.TrimEnd('/');
        _settings.ApiKey = _apiKeyBox.Text?.Trim() ?? "";

        if (_settings.Models.Count == 0)
        {
            error = Loc.T("settings.llm.error.profile_required");
            return false;
        }

        if (_settings.ActiveModelProfileId is null
            || _settings.Models.All(profile => profile.Id != _settings.ActiveModelProfileId))
        {
            _settings.ActiveModelProfileId = _settings.Models[0].Id;
        }

        return true;
    }

    private Control CreateApiGroup()
    {
        _baseUrlBox = CreateTextBox(_settings.BaseUrl);
        AutomationProperties.SetAutomationId(_baseUrlBox, "Settings.BaseUrl");
        _apiKeyBox = CreateTextBox(_settings.ApiKey);
        AutomationProperties.SetAutomationId(_apiKeyBox, "Settings.ApiKey");
        _apiKeyBox.PasswordChar = '●';
        _apiKeyBox.Watermark = "sk-...";

        _revealKeyButton = new Button { Content = Loc.T("settings.llm.show") };
        _revealKeyButton.Click += (_, _) => ToggleKeyVisibility();

        _checkKeyButton = new Button { Content = Loc.T("settings.llm.check_key") };
        _checkKeyButton.Click += async (_, _) => await CheckKeyAsync();

        var keyRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            ColumnSpacing = 6
        };
        Grid.SetColumn(_apiKeyBox, 0);
        Grid.SetColumn(_revealKeyButton, 1);
        Grid.SetColumn(_checkKeyButton, 2);
        keyRow.Children.Add(_apiKeyBox);
        keyRow.Children.Add(_revealKeyButton);
        keyRow.Children.Add(_checkKeyButton);

        _keyStatusText = CreateStatusText();

        var panel = new StackPanel { Spacing = FieldSpacing };
        panel.Children.Add(CreateLabel("Base URL"));
        panel.Children.Add(_baseUrlBox);
        panel.Children.Add(CreateLabel("API Key"));
        panel.Children.Add(keyRow);
        panel.Children.Add(_keyStatusText);

        return CreateGroup(Loc.T("settings.llm.group.connection"), panel);
    }

    private Control CreateProfilesGroup()
    {
        _profileList = new ListBox
        {
            MaxHeight = 140,
            Background = InputBackground,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1)
        };
        _profileList.SelectionChanged += (_, _) =>
        {
            if (_suppressSelectionChanged) return;
            if (_profileList.SelectedIndex < 0) return;
            if (_profileList.SelectedIndex == _selectedIndex) return;

            SaveEditorToProfile();
            SelectProfileIndex(_profileList.SelectedIndex);
        };

        var addButton = new Button { Content = Loc.T("settings.llm.add") };
        addButton.Click += (_, _) => AddProfile();

        _duplicateProfileButton = new Button { Content = Loc.T("settings.llm.duplicate") };
        _duplicateProfileButton.Click += (_, _) => DuplicateProfile();

        _deleteProfileButton = new Button { Content = Loc.T("settings.llm.delete") };
        _deleteProfileButton.Click += (_, _) => DeleteProfile();

        _activateProfileButton = new Button { Content = Loc.T("settings.llm.activate") };
        _activateProfileButton.Click += (_, _) => ActivateSelectedProfile();

        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(addButton);
        buttons.Children.Add(_duplicateProfileButton);
        buttons.Children.Add(_deleteProfileButton);
        buttons.Children.Add(_activateProfileButton);
        foreach (var child in buttons.Children)
        {
            if (child is Button button)
                button.Margin = new Thickness(0, 0, 6, 6);
        }

        _profilesStatusText = CreateStatusText();

        var panel = new StackPanel { Spacing = FieldSpacing };
        panel.Children.Add(_profileList);
        panel.Children.Add(buttons);
        panel.Children.Add(_profilesStatusText);

        return CreateGroup(Loc.T("settings.llm.group.profiles"), panel);
    }

    private Control CreateEditorGroup()
    {
        _displayNameBox = CreateTextBox("");
        AutomationProperties.SetAutomationId(_displayNameBox, "Settings.DisplayName");
        _modelIdBox = CreateTextBox("");
        AutomationProperties.SetAutomationId(_modelIdBox, "Settings.ModelId");
        _modelIdBox.Watermark = "author/model";

        _loadProvidersButton = new Button { Content = Loc.T("settings.llm.load_providers") };
        _loadProvidersButton.Click += async (_, _) => await LoadProvidersAsync();

        var modelIdRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 6
        };
        Grid.SetColumn(_modelIdBox, 0);
        Grid.SetColumn(_loadProvidersButton, 1);
        modelIdRow.Children.Add(_modelIdBox);
        modelIdRow.Children.Add(_loadProvidersButton);

        _providersStatusText = CreateStatusText();
        _providersPanel = new StackPanel { Spacing = 4 };

        _orderBox = CreateTextBox("");
        AutomationProperties.SetAutomationId(_orderBox, "Settings.Order");
        _orderBox.Watermark = "byteplus, deepinfra";
        _onlyBox = CreateTextBox("");
        AutomationProperties.SetAutomationId(_onlyBox, "Settings.Only");
        _onlyBox.Watermark = "deepinfra";
        _ignoreBox = CreateTextBox("");
        AutomationProperties.SetAutomationId(_ignoreBox, "Settings.Ignore");
        _ignoreBox.Watermark = "openai";
        _allowFallbacksBox = new CheckBox { Content = Loc.T("settings.llm.allow_fallbacks"), IsChecked = true };
        AutomationProperties.SetAutomationId(_allowFallbacksBox, "Settings.AllowFallbacks");
        _countryBox = CreateTextBox("");
        AutomationProperties.SetAutomationId(_countryBox, "Settings.Country");
        _countryBox.Watermark = "ru";

        _contextLimitBox = CreateNumericUpDown(1, 10_000_000, 1000, 0);
        AutomationProperties.SetAutomationId(_contextLimitBox, "Settings.ContextLimit");
        _maxTokensBox = CreateNumericUpDown(0, 10_000_000, 256, 0);
        AutomationProperties.SetAutomationId(_maxTokensBox, "Settings.MaxTokens");
        _temperatureBox = CreateNumericUpDown(0, 2, 0.1m, 2);
        AutomationProperties.SetAutomationId(_temperatureBox, "Settings.Temperature");

        _supportsVisionBox = new CheckBox
        {
            Content = Loc.T("settings.llm.supports_vision"),
            IsChecked = true
        };
        AutomationProperties.SetAutomationId(_supportsVisionBox, "Settings.SupportsVision");

        _systemPromptBox = CreateTextBox("");
        AutomationProperties.SetAutomationId(_systemPromptBox, "Settings.SystemPrompt");
        _systemPromptBox.AcceptsReturn = true;
        _systemPromptBox.TextWrapping = TextWrapping.Wrap;
        _systemPromptBox.MinHeight = 80;

        var routingPanel = new StackPanel { Spacing = FieldSpacing };
        routingPanel.Children.Add(CreateLabel(Loc.T("settings.llm.label.order")));
        routingPanel.Children.Add(_orderBox);
        routingPanel.Children.Add(CreateLabel(Loc.T("settings.llm.label.only")));
        routingPanel.Children.Add(_onlyBox);
        routingPanel.Children.Add(CreateLabel(Loc.T("settings.llm.label.ignore")));
        routingPanel.Children.Add(_ignoreBox);
        routingPanel.Children.Add(_allowFallbacksBox);
        routingPanel.Children.Add(CreateLabel(Loc.T("settings.llm.label.country")));
        routingPanel.Children.Add(_countryBox);

        var numericRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            ColumnSpacing = 10
        };

        var contextPanel = CreateNumericField(Loc.T("settings.llm.label.context_limit"), _contextLimitBox);
        var maxTokensPanel = CreateNumericField(Loc.T("settings.llm.label.max_tokens"), _maxTokensBox);
        var temperaturePanel = CreateNumericField(Loc.T("settings.llm.label.temperature"), _temperatureBox);
        Grid.SetColumn(contextPanel, 0);
        Grid.SetColumn(maxTokensPanel, 1);
        Grid.SetColumn(temperaturePanel, 2);
        numericRow.Children.Add(contextPanel);
        numericRow.Children.Add(maxTokensPanel);
        numericRow.Children.Add(temperaturePanel);

        var panel = new StackPanel { Spacing = FieldSpacing };
        panel.Children.Add(CreateLabel(Loc.T("settings.llm.label.display_name")));
        panel.Children.Add(_displayNameBox);
        panel.Children.Add(CreateLabel("Model ID"));
        panel.Children.Add(modelIdRow);
        panel.Children.Add(_providersStatusText);
        panel.Children.Add(_providersPanel);
        panel.Children.Add(CreateSubHeader(Loc.T("settings.llm.label.routing")));
        panel.Children.Add(routingPanel);
        panel.Children.Add(numericRow);
        panel.Children.Add(_supportsVisionBox);
        panel.Children.Add(CreateLabel(Loc.T("settings.llm.label.system_prompt")));
        panel.Children.Add(_systemPromptBox);

        return CreateGroup(Loc.T("settings.llm.group.editor"), panel);
    }

    private void ToggleKeyVisibility()
    {
        var revealed = !_apiKeyBox.RevealPassword;
        _apiKeyBox.RevealPassword = revealed;
        _revealKeyButton.Content = revealed ? Loc.T("settings.llm.hide") : Loc.T("settings.llm.show");
    }

    private async Task CheckKeyAsync()
    {
        _checkKeyButton.IsEnabled = false;
        _keyStatusText.Foreground = SecondaryForeground;
        _keyStatusText.Text = Loc.T("settings.llm.status.checking");

        try
        {
            var (ok, message) = await _modelsService.CheckApiKeyAsync(
                _baseUrlBox.Text ?? "",
                _apiKeyBox.Text ?? "",
                CancellationToken.None);
            _keyStatusText.Foreground = ok ? AccentBrush : ErrorBrush;
            _keyStatusText.Text = message;
        }
        finally
        {
            _checkKeyButton.IsEnabled = true;
        }
    }

    private async Task LoadProvidersAsync()
    {
        _loadProvidersButton.IsEnabled = false;
        _providersPanel.Children.Clear();
        _providersStatusText.Foreground = SecondaryForeground;
        _providersStatusText.Text = Loc.T("settings.llm.status.loading_providers");

        try
        {
            var result = await _modelsService.GetEndpointsAsync(
                _baseUrlBox.Text ?? "",
                _modelIdBox.Text ?? "",
                CancellationToken.None);

            if (!result.Success)
            {
                _providersStatusText.Foreground = ErrorBrush;
                _providersStatusText.Text = result.Error;
                return;
            }

            if (result.Endpoints.Count == 0)
            {
                _providersStatusText.Foreground = SecondaryForeground;
                _providersStatusText.Text = Loc.T("settings.llm.status.no_providers");
                return;
            }

            _providersStatusText.Foreground = AccentBrush;
            _providersStatusText.Text = Loc.F("settings.llm.status.providers_found", result.Endpoints.Count);

            foreach (var endpoint in result.Endpoints)
                _providersPanel.Children.Add(CreateProviderRow(endpoint));
        }
        finally
        {
            _loadProvidersButton.IsEnabled = true;
        }
    }

    private Control CreateProviderRow(ModelEndpointInfo endpoint)
    {
        var countries = endpoint.Countries.Count > 0 ? string.Join(",", endpoint.Countries) : "—";
        var quantization = string.IsNullOrWhiteSpace(endpoint.Quantization) ? "—" : endpoint.Quantization;
        var context = endpoint.ContextLength?.ToString() ?? "—";
        var promptPrice = string.IsNullOrWhiteSpace(endpoint.PromptPrice) ? "—" : endpoint.PromptPrice;
        var completionPrice = string.IsNullOrWhiteSpace(endpoint.CompletionPrice) ? "—" : endpoint.CompletionPrice;

        var info = new TextBlock
        {
            Foreground = Foreground,
            FontSize = FontSizeBody,
            TextWrapping = TextWrapping.Wrap,
            Text = Loc.F(
                "settings.llm.provider_info",
                endpoint.Tag,
                endpoint.ProviderName,
                countries,
                quantization,
                context,
                promptPrice,
                completionPrice)
        };

        var orderButton = CreateSmallButton("→ Order", () => AppendTag(_orderBox, endpoint.Tag));
        var onlyButton = CreateSmallButton("→ Only", () => AppendTag(_onlyBox, endpoint.Tag));
        var ignoreButton = CreateSmallButton("→ Ignore", () => AppendTag(_ignoreBox, endpoint.Tag));
        var contextButton = CreateSmallButton(Loc.T("settings.llm.use_context"), () =>
        {
            if (endpoint.ContextLength is int length && length > 0)
                _contextLimitBox.Value = length;
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };
        buttons.Children.Add(orderButton);
        buttons.Children.Add(onlyButton);
        buttons.Children.Add(ignoreButton);
        buttons.Children.Add(contextButton);

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8
        };
        Grid.SetColumn(info, 0);
        Grid.SetColumn(buttons, 1);
        row.Children.Add(info);
        row.Children.Add(buttons);

        return new Border
        {
            Background = SurfaceElevated,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6),
            Child = row
        };
    }

    private static Button CreateSmallButton(string text, Action onClick)
    {
        var button = new Button
        {
            Content = text,
            FontSize = FontSizeSecondary,
            Padding = new Thickness(7, 4)
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private static void AppendTag(TextBox box, string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return;

        var tags = ParseTags(box.Text);
        if (!tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            tags.Add(tag);

        box.Text = string.Join(", ", tags);
    }

    private void AddProfile()
    {
        SaveEditorToProfile();

        var profile = new ModelProfile { DisplayName = Loc.T("profile.default_name"), ModelId = "" };
        _settings.Models.Add(profile);
        _profilesStatusText.Text = "";
        SelectProfileIndex(_settings.Models.Count - 1);
    }

    private void DuplicateProfile()
    {
        SaveEditorToProfile();

        var index = _selectedIndex;
        if (index < 0 || index >= _settings.Models.Count) return;

        var copy = _settings.Models[index].Duplicate();
        _settings.Models.Insert(index + 1, copy);
        _profilesStatusText.Text = "";
        SelectProfileIndex(index + 1);
    }

    private void DeleteProfile()
    {
        SaveEditorToProfile();

        var index = _selectedIndex;
        if (index < 0 || index >= _settings.Models.Count) return;

        if (_settings.Models.Count <= 1)
        {
            _profilesStatusText.Foreground = ErrorBrush;
            _profilesStatusText.Text = Loc.T("settings.llm.status.last_profile");
            return;
        }

        var removed = _settings.Models[index];
        _settings.Models.RemoveAt(index);
        if (_settings.ActiveModelProfileId == removed.Id)
            _settings.ActiveModelProfileId = _settings.Models[0].Id;

        _profilesStatusText.Text = "";
        var newIndex = Math.Min(index, _settings.Models.Count - 1);
        SelectProfileIndex(newIndex);
    }

    private void ActivateSelectedProfile()
    {
        SaveEditorToProfile();

        var index = _selectedIndex;
        if (index < 0 || index >= _settings.Models.Count) return;

        _settings.ActiveModelProfileId = _settings.Models[index].Id;
        _profilesStatusText.Foreground = AccentBrush;
        _profilesStatusText.Text = Loc.T("settings.llm.status.profile_activated");
        SelectProfileIndex(index);
    }

    private void SelectProfileIndex(int index)
    {
        if (index < 0 || index >= _settings.Models.Count) return;

        _selectedIndex = index;
        _loadingProfile = true;
        try
        {
            RefreshProfileList(index);
            LoadProfileToEditor(_settings.Models[index]);
        }
        finally
        {
            _loadingProfile = false;
        }
    }

    private void RefreshProfileList(int selectedIndex)
    {
        _suppressSelectionChanged = true;
        try
        {
            var items = _settings.Models
                .Select(profile =>
                {
                    var marker = profile.Id == _settings.ActiveModelProfileId ? "★ " : "";
                    var modelId = string.IsNullOrWhiteSpace(profile.ModelId) ? Loc.T("settings.llm.model_id_missing") : profile.ModelId;
                    return $"{marker}{profile.DisplayName} — {modelId}";
                })
                .ToList();

            _profileList.ItemsSource = items;
            _profileList.SelectedIndex = selectedIndex;
        }
        finally
        {
            _suppressSelectionChanged = false;
        }
    }

    private void LoadProfileToEditor(ModelProfile profile)
    {
        _displayNameBox.Text = profile.DisplayName;
        _modelIdBox.Text = profile.ModelId;
        _orderBox.Text = string.Join(", ", profile.Routing.Order);
        _onlyBox.Text = string.Join(", ", profile.Routing.Only);
        _ignoreBox.Text = string.Join(", ", profile.Routing.Ignore);
        _allowFallbacksBox.IsChecked = profile.Routing.AllowFallbacks;
        _countryBox.Text = profile.Routing.Country ?? "";
        _contextLimitBox.Value = profile.ContextLimit;
        _maxTokensBox.Value = profile.MaxCompletionTokens ?? 0;
        _temperatureBox.Value = (decimal)profile.Temperature;
        _supportsVisionBox.IsChecked = profile.SupportsVision;
        _systemPromptBox.Text = profile.SystemPrompt ?? "";
        _providersPanel.Children.Clear();
        _providersStatusText.Text = "";
    }

    private void SaveEditorToProfile()
    {
        if (_loadingProfile) return;

        var index = _selectedIndex;
        if (index < 0 || index >= _settings.Models.Count) return;

        var profile = _settings.Models[index];
        profile.DisplayName = string.IsNullOrWhiteSpace(_displayNameBox.Text)
            ? Loc.T("settings.llm.untitled")
            : _displayNameBox.Text!.Trim();
        profile.ModelId = _modelIdBox.Text?.Trim() ?? "";
        profile.Routing.Order = ParseTags(_orderBox.Text);
        profile.Routing.Only = ParseTags(_onlyBox.Text);
        profile.Routing.Ignore = ParseTags(_ignoreBox.Text);
        profile.Routing.AllowFallbacks = _allowFallbacksBox.IsChecked ?? true;
        profile.Routing.Country = string.IsNullOrWhiteSpace(_countryBox.Text)
            ? null
            : _countryBox.Text!.Trim().ToLowerInvariant();

        profile.ContextLimit = ToInt(_contextLimitBox.Value, 100000);
        var maxTokens = ToInt(_maxTokensBox.Value, 0);
        profile.MaxCompletionTokens = maxTokens > 0 ? maxTokens : null;
        profile.Temperature = (double)(_temperatureBox.Value ?? 0.7m);
        profile.SupportsVision = _supportsVisionBox.IsChecked ?? true;
        profile.SystemPrompt = string.IsNullOrWhiteSpace(_systemPromptBox.Text)
            ? null
            : _systemPromptBox.Text!.Trim();
    }

    private static List<string> ParseTags(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<string>();

        return text
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(tag => tag.Length > 0)
            .ToList();
    }

    private static int ToInt(decimal? value, int fallback)
    {
        if (value is null) return fallback;
        return (int)Math.Round(value.Value);
    }

    private static TextBox CreateTextBox(string text)
    {
        return new TextBox
        {
            Text = text,
            Background = InputBackground,
            Foreground = Foreground,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1),
            CaretBrush = AccentBrush,
            SelectionBrush = AccentBrush,
            SelectionForegroundBrush = AccentForeground
        };
    }

    private static NumericUpDown CreateNumericUpDown(decimal minimum, decimal maximum, decimal increment, int decimals)
    {
        return new NumericUpDown
        {
            Minimum = minimum,
            Maximum = maximum,
            Increment = increment,
            FormatString = decimals > 0 ? "0." + new string('0', decimals) : "0",
            Background = InputBackground,
            Foreground = Foreground,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1)
        };
    }

    private static TextBlock CreateLabel(string text)
    {
        return new TextBlock
        {
            Text = text,
            Foreground = SecondaryForeground,
            FontSize = LabelFontSize
        };
    }

    private static TextBlock CreateSubHeader(string text)
    {
        return new TextBlock
        {
            Text = text,
            Foreground = Foreground,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 8, 0, 2)
        };
    }

    private static TextBlock CreateStatusText()
    {
        return new TextBlock
        {
            Foreground = SecondaryForeground,
            FontSize = FontSizeBody,
            TextWrapping = TextWrapping.Wrap
        };
    }

    private static Control CreateNumericField(string label, Control input)
    {
        var panel = new StackPanel { Spacing = FieldSpacing, Width = FieldWidth };
        panel.Children.Add(CreateLabel(label));
        panel.Children.Add(input);
        return panel;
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
