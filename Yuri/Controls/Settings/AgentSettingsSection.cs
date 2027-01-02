using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Yuri.Localization;
using Yuri.Models;
using Yuri.Models.Settings;
using Yuri.Services;
using Yuri.Services.Agent;
using static Yuri.Styles.AppTheme;

namespace Yuri.Controls.Settings;

public class AgentSettingsSection : ISettingsCategory
{
    private const double FieldSpacing = 4;
    private const double GroupSpacing = 12;

    private static readonly (string Name, string DescriptionKey)[] ToolRows =
    {
        (AgentToolNames.ListFiles, "settings.agent.tool.list_files"),
        (AgentToolNames.ReadFile, "settings.agent.tool.read_file"),
        (AgentToolNames.SearchText, "settings.agent.tool.search_text"),
        (AgentToolNames.ReadSkill, "settings.agent.tool.read_skill"),
        (AgentToolNames.WriteFile, "settings.agent.tool.write_file"),
        (AgentToolNames.EditFile, "settings.agent.tool.edit_file"),
        (AgentToolNames.DeleteFile, "settings.agent.tool.delete_file"),
        (AgentToolNames.GetFileInfo, "settings.agent.tool.get_file_info"),
        (AgentToolNames.CreateDirectory, "settings.agent.tool.create_directory"),
        (AgentToolNames.DeleteDirectory, "settings.agent.tool.delete_directory"),
        (AgentToolNames.CopyDirectory, "settings.agent.tool.copy_directory"),
        (AgentToolNames.MoveDirectory, "settings.agent.tool.move_directory"),
        (AgentToolNames.CopyFile, "settings.agent.tool.copy_file"),
        (AgentToolNames.MoveFile, "settings.agent.tool.move_file"),
        (AgentToolNames.BatchCreateDirectories, "settings.agent.tool.batch_create_directories"),
        (AgentToolNames.BatchCopyFiles, "settings.agent.tool.batch_copy_files"),
        (AgentToolNames.BatchMoveFiles, "settings.agent.tool.batch_move_files"),
        (AgentToolNames.BatchDeleteFiles, "settings.agent.tool.batch_delete_files"),
        (AgentToolNames.ListArchive, "settings.agent.tool.list_archive"),
        (AgentToolNames.ExtractArchive, "settings.agent.tool.extract_archive"),
        (AgentToolNames.BatchExtractArchive, "settings.agent.tool.batch_extract_archive"),
        (AgentToolNames.CreateArchive, "settings.agent.tool.create_archive"),
        (AgentToolNames.ReadImage, "settings.agent.tool.read_image"),
        (AgentToolNames.FindFiles, "settings.agent.tool.find_files"),
        (AgentToolNames.RunCommand, "settings.agent.tool.run_command"),
        (AgentToolNames.FetchUrl, "settings.agent.tool.fetch_url"),
        (AgentToolNames.WebSearch, "settings.agent.tool.web_search"),
        (AgentToolNames.ReadClipboard, "settings.agent.tool.read_clipboard"),
        (AgentToolNames.WriteClipboard, "settings.agent.tool.write_clipboard"),
        (AgentToolNames.ScreenshotWindow, "settings.agent.tool.screenshot_window"),
        (AgentToolNames.ScreenshotScreen, "settings.agent.tool.screenshot_screen")
    };

    private readonly AgentSettings _settings;
    private readonly Dictionary<string, CheckBox> _manualChecks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CheckBox> _autopilotChecks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CheckBox> _enabledToolChecks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CheckBox> _skillChecks = new(StringComparer.OrdinalIgnoreCase);

    private ComboBox _defaultModeCombo = null!;
    private NumericUpDown _maxToolStepsBox = null!;
    private StackPanel _directoriesPanel = null!;
    private TextBox _directoryInput = null!;
    private TextBlock _directoriesStatus = null!;
    private TextBox _includeBox = null!;
    private TextBox _excludeBox = null!;
    private StackPanel _skillsPanel = null!;
    private TextBlock _skillsStatus = null!;
    private TextBlock _enabledToolsStatus = null!;
    private bool _loadingSkills;

    public string Title => Loc.T("settings.agent.title");
    public string Icon => "🤖";

    public AgentSettingsSection(AgentSettings settings)
    {
        _settings = settings;
    }

    public Control CreateView()
    {
        SkillService.EnsureDefaultSkills(_settings);

        var root = new StackPanel { Spacing = GroupSpacing };
        root.Children.Add(CreateDefaultsGroup());
        root.Children.Add(CreateStepLimitGroup());
        root.Children.Add(CreateActiveToolsGroup());
        root.Children.Add(CreatePolicyGroup());
        root.Children.Add(CreateDirectoriesGroup());
        root.Children.Add(CreateFiltersGroup());
        root.Children.Add(CreateSkillsGroup());
        return root;
    }

    public bool Apply(out string? error)
    {
        error = null;
        if (_defaultModeCombo is null)
            return true;

        if (_maxToolStepsBox.Value is not decimal stepsValue
            || stepsValue != decimal.Truncate(stepsValue)
            || stepsValue < AgentSettings.MinToolStepsPerResponse
            || stepsValue > AgentSettings.MaxToolStepsPerResponseLimit)
        {
            error = Loc.F(
                "settings.agent.error.max_steps",
                AgentSettings.MinToolStepsPerResponse,
                AgentSettings.MaxToolStepsPerResponseLimit);
            return false;
        }

        _settings.MaxToolStepsPerResponse = (int)stepsValue;

        _settings.DefaultConfirmationMode = _defaultModeCombo.SelectedIndex == 1
            ? AgentConfirmationMode.Autopilot
            : AgentConfirmationMode.Manual;

        _settings.ManualAutoApproveTools = _manualChecks
            .Where(pair => pair.Value.IsChecked == true)
            .Select(pair => pair.Key)
            .ToList();

        _settings.AutopilotConfirmTools = _autopilotChecks
            .Where(pair => pair.Value.IsChecked == true)
            .Select(pair => pair.Key)
            .ToList();

        _settings.IncludePatterns = ParsePatterns(_includeBox.Text);
        _settings.ExcludePatterns = ParsePatterns(_excludeBox.Text);

        _settings.EnabledToolIds = AgentToolNames.All
            .Where(name => _enabledToolChecks.TryGetValue(name, out var check) && check.IsChecked == true)
            .ToList();

        _settings.DefaultSkillIds = _skillChecks
            .Where(pair => pair.Value.IsChecked == true)
            .Select(pair => pair.Key)
            .ToList();
        _settings.DefaultSkillsInitialized = true;
        _settings.PolicyVersion = AgentSettings.CurrentPolicyVersion;

        _settings.AllowedDirectories = _settings.AllowedDirectories
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return true;
    }

    private Control CreateDefaultsGroup()
    {
        _defaultModeCombo = new ComboBox
        {
            MinWidth = 220,
            ItemsSource = new[] { Loc.T("settings.agent.mode.manual"), Loc.T("settings.agent.mode.autopilot") },
            SelectedIndex = _settings.DefaultConfirmationMode == AgentConfirmationMode.Autopilot ? 1 : 0
        };
        AutomationProperties.SetAutomationId(_defaultModeCombo, "Settings.Agent.DefaultConfirmationMode");

        var hint = CreateHint(Loc.T("settings.agent.default.hint"));

        var panel = new StackPanel { Spacing = FieldSpacing };
        panel.Children.Add(CreateLabel(Loc.T("settings.agent.default.label")));
        panel.Children.Add(_defaultModeCombo);
        panel.Children.Add(hint);

        return CreateGroup(Loc.T("settings.agent.default.group"), panel);
    }

    private Control CreateStepLimitGroup()
    {
        var current = Math.Clamp(
            _settings.MaxToolStepsPerResponse,
            AgentSettings.MinToolStepsPerResponse,
            AgentSettings.MaxToolStepsPerResponseLimit);
        _maxToolStepsBox = new NumericUpDown
        {
            Minimum = AgentSettings.MinToolStepsPerResponse,
            Maximum = AgentSettings.MaxToolStepsPerResponseLimit,
            Increment = 1,
            FormatString = "0",
            Value = current,
            Width = 180,
            Background = InputBackground,
            Foreground = Foreground,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1)
        };
        AutomationProperties.SetAutomationId(_maxToolStepsBox, "Settings.Agent.MaxToolStepsPerResponse");

        var panel = new StackPanel { Spacing = FieldSpacing };
        panel.Children.Add(CreateLabel(Loc.T("settings.agent.steps.label")));
        panel.Children.Add(_maxToolStepsBox);
        panel.Children.Add(CreateHint(Loc.F(
            "settings.agent.steps.hint",
            AgentSettings.MinToolStepsPerResponse,
            AgentSettings.MaxToolStepsPerResponseLimit,
            AgentSettings.DefaultToolStepsPerResponse)));

        return CreateGroup(Loc.T("settings.agent.steps.group"), panel);
    }

    private Control CreateActiveToolsGroup()
    {
        var enabledSet = new HashSet<string>(
            AgentToolAvailability.Normalize(_settings.EnabledToolIds),
            StringComparer.OrdinalIgnoreCase);
        var panel = new StackPanel { Spacing = 8 };

        _enabledToolsStatus = CreateHint("");
        void UpdateStatus()
        {
            var enabledCount = _enabledToolChecks.Values.Count(check => check.IsChecked == true);
            _enabledToolsStatus.Text = Loc.F("settings.agent.tools.count", enabledCount, _enabledToolChecks.Count);
        }

        var enableAllButton = new Button
        {
            Content = Loc.T("settings.agent.tools.enable_all"),
            FontSize = FontSizeSecondary,
            Padding = new Thickness(9, 4)
        };
        AutomationProperties.SetAutomationId(enableAllButton, "Settings.Agent.EnableAllTools");
        enableAllButton.Click += (_, _) =>
        {
            foreach (var check in _enabledToolChecks.Values)
                check.IsChecked = true;
            UpdateStatus();
        };

        var disableAllButton = new Button
        {
            Content = Loc.T("settings.agent.tools.disable_all"),
            FontSize = FontSizeSecondary,
            Padding = new Thickness(9, 4)
        };
        AutomationProperties.SetAutomationId(disableAllButton, "Settings.Agent.DisableAllTools");
        disableAllButton.Click += (_, _) =>
        {
            foreach (var check in _enabledToolChecks.Values)
                check.IsChecked = false;
            UpdateStatus();
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };
        buttons.Children.Add(enableAllButton);
        buttons.Children.Add(disableAllButton);

        panel.Children.Add(buttons);
        panel.Children.Add(_enabledToolsStatus);

        foreach (var category in AgentToolCatalog.Categories)
        {
            var categoryPanel = new StackPanel { Spacing = 3 };
            categoryPanel.Children.Add(new TextBlock
            {
                Text = Loc.T(category.TitleKey),
                Foreground = SecondaryForeground,
                FontSize = FontSizeBody,
                FontWeight = FontWeight.SemiBold
            });

            foreach (var toolId in category.ToolIds)
            {
                var check = new CheckBox
                {
                    IsChecked = enabledSet.Contains(toolId),
                    Content = $"{AgentPolicy.GetToolTitle(toolId)} ({toolId})",
                    Foreground = Foreground,
                    FontSize = FontSizeBody
                };
                AutomationProperties.SetAutomationId(check, $"Settings.Agent.EnabledTool.{toolId}");
                AutomationProperties.SetName(check, toolId);
                check.IsCheckedChanged += (_, _) => UpdateStatus();
                _enabledToolChecks[toolId] = check;
                categoryPanel.Children.Add(check);
            }

            panel.Children.Add(categoryPanel);
        }

        UpdateStatus();
        panel.Children.Add(CreateHint(Loc.T("settings.agent.tools.hint")));
        return CreateGroup(Loc.T("settings.agent.tools.group"), panel);
    }

    private Control CreatePolicyGroup()
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,150,150"),
            RowDefinitions = new RowDefinitions("Auto"),
            ColumnSpacing = 8,
            RowSpacing = 6
        };

        AddPolicyCell(grid, 0, 0, CreateHeader(Loc.T("settings.agent.policy.tool")));
        AddPolicyCell(grid, 1, 0, CreateHeader(Loc.T("settings.agent.policy.manual")));
        AddPolicyCell(grid, 2, 0, CreateHeader(Loc.T("settings.agent.policy.autopilot")));

        var rowIndex = 1;
        foreach (var (name, descriptionKey) in ToolRows)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

            var label = new TextBlock
            {
                Text = $"{name} — {Loc.T(descriptionKey)}",
                Foreground = Foreground,
                FontSize = FontSizeBody,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };

            var manualCheck = new CheckBox
            {
                IsChecked = _settings.ManualAutoApproveTools.Contains(name, StringComparer.OrdinalIgnoreCase),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetAutomationId(manualCheck, $"Settings.Agent.Manual.{name}");
            AutomationProperties.SetName(manualCheck, Loc.F("settings.agent.policy.manual_name", name));

            var autopilotCheck = new CheckBox
            {
                IsChecked = _settings.AutopilotConfirmTools.Contains(name, StringComparer.OrdinalIgnoreCase),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetAutomationId(autopilotCheck, $"Settings.Agent.Autopilot.{name}");
            AutomationProperties.SetName(autopilotCheck, Loc.F("settings.agent.policy.autopilot_name", name));

            _manualChecks[name] = manualCheck;
            _autopilotChecks[name] = autopilotCheck;

            AddPolicyCell(grid, 0, rowIndex, label);
            AddPolicyCell(grid, 1, rowIndex, manualCheck);
            AddPolicyCell(grid, 2, rowIndex, autopilotCheck);
            rowIndex++;
        }

        var hint = CreateHint(Loc.T("settings.agent.policy.hint"));

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(grid);
        panel.Children.Add(hint);

        return CreateGroup(Loc.T("settings.agent.policy.group"), panel);
    }

    private Control CreateDirectoriesGroup()
    {
        _directoriesPanel = new StackPanel { Spacing = 4 };
        RefreshDirectories();

        _directoryInput = CreateTextBox("");
        _directoryInput.PlaceholderText = @"C:\Projects\MyApp";
        AutomationProperties.SetAutomationId(_directoryInput, "Settings.Agent.DirectoryInput");

        var addButton = new Button { Content = Loc.T("settings.agent.add") };
        AutomationProperties.SetAutomationId(addButton, "Settings.Agent.AddDirectory");
        addButton.Click += (_, _) => AddDirectoryFromInput();

        var browseButton = new Button { Content = Loc.T("settings.agent.browse") };
        AutomationProperties.SetAutomationId(browseButton, "Settings.Agent.BrowseDirectory");
        browseButton.Click += async (_, _) => await BrowseDirectoryAsync(browseButton);

        var inputRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            ColumnSpacing = 6
        };
        Grid.SetColumn(_directoryInput, 0);
        Grid.SetColumn(addButton, 1);
        Grid.SetColumn(browseButton, 2);
        inputRow.Children.Add(_directoryInput);
        inputRow.Children.Add(addButton);
        inputRow.Children.Add(browseButton);

        _directoriesStatus = CreateHint("");

        var panel = new StackPanel { Spacing = FieldSpacing };
        panel.Children.Add(CreateLabel(Loc.T("settings.agent.directories.label")));
        panel.Children.Add(_directoriesPanel);
        panel.Children.Add(inputRow);
        panel.Children.Add(_directoriesStatus);

        return CreateGroup(Loc.T("settings.agent.directories.group"), panel);
    }

    private Control CreateFiltersGroup()
    {
        _includeBox = CreateTextBox(string.Join(Environment.NewLine, _settings.IncludePatterns));
        _includeBox.AcceptsReturn = true;
        _includeBox.TextWrapping = TextWrapping.Wrap;
        _includeBox.MinHeight = 64;
        _includeBox.PlaceholderText = Loc.T("settings.agent.filters.include_placeholder");
        AutomationProperties.SetAutomationId(_includeBox, "Settings.Agent.IncludePatterns");

        _excludeBox = CreateTextBox(string.Join(Environment.NewLine, _settings.ExcludePatterns));
        _excludeBox.AcceptsReturn = true;
        _excludeBox.TextWrapping = TextWrapping.Wrap;
        _excludeBox.MinHeight = 80;
        _excludeBox.PlaceholderText = ".git\nbin\nobj\nnode_modules\n.env";
        AutomationProperties.SetAutomationId(_excludeBox, "Settings.Agent.ExcludePatterns");

        var panel = new StackPanel { Spacing = FieldSpacing };
        panel.Children.Add(CreateLabel(Loc.T("settings.agent.filters.include_label")));
        panel.Children.Add(_includeBox);
        panel.Children.Add(CreateLabel(Loc.T("settings.agent.filters.exclude_label")));
        panel.Children.Add(_excludeBox);
        panel.Children.Add(CreateHint(Loc.T("settings.agent.filters.hint")));

        return CreateGroup(Loc.T("settings.agent.filters.group"), panel);
    }

    private Control CreateSkillsGroup()
    {
        var openFolderButton = new Button { Content = Loc.T("settings.agent.skills.open_folder") };
        AutomationProperties.SetAutomationId(openFolderButton, "Settings.Agent.OpenSkillsFolder");
        openFolderButton.Click += (_, _) => OpenSkillsFolder();

        var refreshButton = new Button { Content = Loc.T("settings.agent.skills.refresh") };
        AutomationProperties.SetAutomationId(refreshButton, "Settings.Agent.RefreshSkills");
        refreshButton.Click += (_, _) => RefreshSkills(GetCheckedSkillIds());

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };
        buttons.Children.Add(openFolderButton);
        buttons.Children.Add(refreshButton);

        _skillsPanel = new StackPanel { Spacing = 6 };
        _skillsStatus = CreateHint("");

        var panel = new StackPanel { Spacing = FieldSpacing };
        panel.Children.Add(CreateLabel(Loc.F("settings.agent.skills.folder", SkillService.SkillsDirectory)));
        panel.Children.Add(buttons);
        panel.Children.Add(_skillsStatus);
        panel.Children.Add(_skillsPanel);
        panel.Children.Add(CreateHint(Loc.T("settings.agent.skills.hint")));

        RefreshSkills(_settings.DefaultSkillIds.ToHashSet(StringComparer.OrdinalIgnoreCase));
        return CreateGroup(Loc.T("settings.agent.skills.group"), panel);
    }

    private void RefreshDirectories()
    {
        _directoriesPanel.Children.Clear();

        if (_settings.AllowedDirectories.Count == 0)
        {
            _directoriesPanel.Children.Add(CreateHint(Loc.T("settings.agent.directories.empty")));
            return;
        }

        foreach (var directory in _settings.AllowedDirectories.ToList())
        {
            var pathText = new TextBlock
            {
                Text = directory,
                Foreground = Foreground,
                FontSize = FontSizeBody,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };

            var removeButton = new Button
            {
                Content = "✕",
                FontSize = FontSizeSecondary,
                Padding = new Thickness(8, 2),
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetAutomationId(removeButton, $"Settings.Agent.RemoveDirectory.{directory}");
            AutomationProperties.SetName(removeButton, Loc.F("settings.agent.directories.remove_name", directory));
            removeButton.Click += (_, _) =>
            {
                _settings.AllowedDirectories.Remove(directory);
                RefreshDirectories();
            };

            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 8
            };
            Grid.SetColumn(pathText, 0);
            Grid.SetColumn(removeButton, 1);
            row.Children.Add(pathText);
            row.Children.Add(removeButton);

            _directoriesPanel.Children.Add(new Border
            {
                Background = InputBackground,
                BorderBrush = BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 4),
                Child = row
            });
        }
    }

    private void AddDirectoryFromInput()
    {
        var raw = _directoryInput.Text?.Trim() ?? "";
        if (raw.Length == 0)
        {
            _directoriesStatus.Foreground = ErrorBrush;
            _directoriesStatus.Text = Loc.T("settings.agent.directories.error.empty");
            return;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(raw);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            _directoriesStatus.Foreground = ErrorBrush;
            _directoriesStatus.Text = Loc.T("settings.agent.directories.error.invalid");
            return;
        }

        if (!Directory.Exists(fullPath))
        {
            _directoriesStatus.Foreground = ErrorBrush;
            _directoriesStatus.Text = Loc.T("settings.agent.directories.error.not_found");
            return;
        }

        AddDirectory(fullPath);
    }

    private void AddDirectory(string fullPath)
    {
        if (_settings.AllowedDirectories.Any(existing =>
                string.Equals(existing, fullPath, StringComparison.OrdinalIgnoreCase)))
        {
            _directoriesStatus.Foreground = SecondaryForeground;
            _directoriesStatus.Text = Loc.T("settings.agent.directories.error.duplicate");
            return;
        }

        _settings.AllowedDirectories.Add(fullPath);
        _directoryInput.Text = "";
        _directoriesStatus.Text = "";
        RefreshDirectories();
    }

    private async System.Threading.Tasks.Task BrowseDirectoryAsync(Button source)
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(source);
            if (topLevel?.StorageProvider is null) return;

            var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Loc.T("settings.agent.directories.picker_title"),
                AllowMultiple = false
            });

            var folder = folders.FirstOrDefault();
            var localPath = folder?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(localPath)) return;

            AddDirectory(Path.GetFullPath(localPath));
        }
        catch (Exception ex)
        {
            _directoriesStatus.Foreground = ErrorBrush;
            _directoriesStatus.Text = Loc.F("settings.agent.directories.picker_failed", ex.Message);
        }
    }

    private void RefreshSkills(HashSet<string>? checkedIds)
    {
        if (_loadingSkills) return;
        _loadingSkills = true;
        try
        {
            var skills = SkillService.LoadSkills();
            var selected = checkedIds ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            _skillsPanel.Children.Clear();
            _skillChecks.Clear();

            if (skills.Count == 0)
            {
                _skillsStatus.Text = Loc.T("settings.agent.skills.empty");
                return;
            }

            _skillsStatus.Text = Loc.F("settings.agent.skills.count", skills.Count);
            foreach (var skill in skills)
            {
                var check = new CheckBox
                {
                    IsChecked = selected.Contains(skill.Id),
                    Content = string.IsNullOrWhiteSpace(skill.Description)
                        ? skill.Name
                        : $"{skill.Name} — {skill.Description}",
                    Foreground = Foreground,
                    FontSize = FontSizeBody,
                    VerticalAlignment = VerticalAlignment.Top
                };
                AutomationProperties.SetAutomationId(check, $"Settings.Agent.Skill.{skill.Id}");
                AutomationProperties.SetName(check, Loc.F("settings.agent.skills.default_name", skill.Name));
                ToolTip.SetTip(check, $"{skill.Id}.md\n{skill.FilePath}");

                _skillChecks[skill.Id] = check;
                _skillsPanel.Children.Add(check);
            }
        }
        finally
        {
            _loadingSkills = false;
        }
    }

    private HashSet<string> GetCheckedSkillIds()
    {
        return _skillChecks
            .Where(pair => pair.Value.IsChecked == true)
            .Select(pair => pair.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private void OpenSkillsFolder()
    {
        try
        {
            Directory.CreateDirectory(SkillService.SkillsDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = SkillService.SkillsDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _skillsStatus.Foreground = ErrorBrush;
            _skillsStatus.Text = Loc.F("settings.agent.skills.open_failed", ex.Message);
        }
    }

    private static List<string> ParsePatterns(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<string>();

        return text
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(pattern => pattern.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static TextBlock CreateHeader(string text)
    {
        return new TextBlock
        {
            Text = text,
            Foreground = SecondaryForeground,
            FontSize = FontSizeSmall,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
    }

    private static void AddPolicyCell(Grid grid, int column, int row, Control control)
    {
        Grid.SetColumn(control, column);
        Grid.SetRow(control, row);
        grid.Children.Add(control);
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
            FontSize = FontSizeSmall,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.9
        };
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
