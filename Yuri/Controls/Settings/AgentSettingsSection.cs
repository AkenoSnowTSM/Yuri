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
using Yuri.Models;
using Yuri.Models.Settings;
using Yuri.Services;
using static Yuri.Styles.AppTheme;

namespace Yuri.Controls.Settings;

public class AgentSettingsSection : ISettingsCategory
{
    private const double FieldSpacing = 4;
    private const double GroupSpacing = 12;

    private static readonly (string Name, string Title)[] ToolRows =
    {
        (AgentToolNames.ListFiles, "list_files — список файлов"),
        (AgentToolNames.ReadFile, "read_file — чтение файла"),
        (AgentToolNames.SearchText, "search_text — поиск по тексту"),
        (AgentToolNames.ReadSkill, "read_skill — загрузка навыка"),
        (AgentToolNames.WriteFile, "write_file — создание/перезапись файла"),
        (AgentToolNames.EditFile, "edit_file — редактирование файла"),
        (AgentToolNames.DeleteFile, "delete_file — удаление файла"),
        (AgentToolNames.GetFileInfo, "get_file_info — сведения о файле/папке"),
        (AgentToolNames.CreateDirectory, "create_directory — создание папки"),
        (AgentToolNames.CopyFile, "copy_file — копирование файла"),
        (AgentToolNames.MoveFile, "move_file — перемещение/переименование"),
        (AgentToolNames.BatchCreateDirectories, "batch_create_directories — пакетное создание папок"),
        (AgentToolNames.BatchCopyFiles, "batch_copy_files — пакетное копирование файлов"),
        (AgentToolNames.BatchMoveFiles, "batch_move_files — пакетное перемещение файлов"),
        (AgentToolNames.BatchDeleteFiles, "batch_delete_files — пакетное удаление файлов"),
        (AgentToolNames.ListArchive, "list_archive — просмотр .zip/.7z архива"),
        (AgentToolNames.ExtractArchive, "extract_archive — распаковка .zip/.7z архива"),
        (AgentToolNames.BatchExtractArchive, "batch_extract_archive — пакетная распаковка .zip/.7z"),
        (AgentToolNames.CreateArchive, "create_archive — создание .zip архива"),
        (AgentToolNames.ReadImage, "read_image — чтение изображения"),
        (AgentToolNames.FindFiles, "find_files — поиск файлов по маске"),
        (AgentToolNames.RunCommand, "run_command — выполнение команды терминала"),
        (AgentToolNames.FetchUrl, "fetch_url — загрузка веб-страницы"),
        (AgentToolNames.WebSearch, "web_search — поиск в интернете"),
        (AgentToolNames.ReadClipboard, "read_clipboard — чтение буфера обмена"),
        (AgentToolNames.WriteClipboard, "write_clipboard — запись в буфер обмена")
    };

    private readonly AgentSettings _settings;
    private readonly Dictionary<string, CheckBox> _manualChecks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CheckBox> _autopilotChecks = new(StringComparer.OrdinalIgnoreCase);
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
    private bool _loadingSkills;

    public string Title => "Агент и навыки";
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
            error = $"Максимум шагов инструментов должен быть целым числом от " +
                    $"{AgentSettings.MinToolStepsPerResponse} до {AgentSettings.MaxToolStepsPerResponseLimit}.";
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
            ItemsSource = new[] { "Ручной", "Автопилот" },
            SelectedIndex = _settings.DefaultConfirmationMode == AgentConfirmationMode.Autopilot ? 1 : 0
        };
        AutomationProperties.SetAutomationId(_defaultModeCombo, "Settings.Agent.DefaultConfirmationMode");

        var hint = CreateHint(
            "Профиль подтверждений для новых чатов. В каждом чате его можно переключить отдельно.");

        var panel = new StackPanel { Spacing = FieldSpacing };
        panel.Children.Add(CreateLabel("Режим подтверждений по умолчанию"));
        panel.Children.Add(_defaultModeCombo);
        panel.Children.Add(hint);

        return CreateGroup("Режим по умолчанию", panel);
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
        panel.Children.Add(CreateLabel("Максимум шагов инструментов на один ответ"));
        panel.Children.Add(_maxToolStepsBox);
        panel.Children.Add(CreateHint(
            $"Допустимо от {AgentSettings.MinToolStepsPerResponse} до {AgentSettings.MaxToolStepsPerResponseLimit} шагов " +
            $"(по умолчанию {AgentSettings.DefaultToolStepsPerResponse}). При достижении 80% лимита модель получит " +
            "системное напоминание подвести промежуточный итог."));

        return CreateGroup("Лимит шагов инструментов", panel);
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

        AddPolicyCell(grid, 0, 0, CreateHeader("Инструмент"));
        AddPolicyCell(grid, 1, 0, CreateHeader("Ручной: без подтверждения"));
        AddPolicyCell(grid, 2, 0, CreateHeader("Автопилот: спрашивать"));

        var rowIndex = 1;
        foreach (var (name, title) in ToolRows)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

            var label = new TextBlock
            {
                Text = title,
                Foreground = Foreground,
                FontSize = 12,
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
            AutomationProperties.SetName(manualCheck, $"Ручной режим: {name} без подтверждения");

            var autopilotCheck = new CheckBox
            {
                IsChecked = _settings.AutopilotConfirmTools.Contains(name, StringComparer.OrdinalIgnoreCase),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetAutomationId(autopilotCheck, $"Settings.Agent.Autopilot.{name}");
            AutomationProperties.SetName(autopilotCheck, $"Автопилот: подтверждать {name}");

            _manualChecks[name] = manualCheck;
            _autopilotChecks[name] = autopilotCheck;

            AddPolicyCell(grid, 0, rowIndex, label);
            AddPolicyCell(grid, 1, rowIndex, manualCheck);
            AddPolicyCell(grid, 2, rowIndex, autopilotCheck);
            rowIndex++;
        }

        var hint = CreateHint(
            "В ручном режиме отмеченные инструменты выполняются сразу, остальные спрашивают подтверждение. " +
            "В автопилоте всё выполняется автоматически, кроме отмеченных инструментов.");

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(grid);
        panel.Children.Add(hint);

        return CreateGroup("Политика подтверждений", panel);
    }

    private Control CreateDirectoriesGroup()
    {
        _directoriesPanel = new StackPanel { Spacing = 4 };
        RefreshDirectories();

        _directoryInput = CreateTextBox("");
        _directoryInput.PlaceholderText = @"C:\Projects\MyApp";
        AutomationProperties.SetAutomationId(_directoryInput, "Settings.Agent.DirectoryInput");

        var addButton = new Button { Content = "Добавить" };
        AutomationProperties.SetAutomationId(addButton, "Settings.Agent.AddDirectory");
        addButton.Click += (_, _) => AddDirectoryFromInput();

        var browseButton = new Button { Content = "Выбрать папку…" };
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
        panel.Children.Add(CreateLabel("Разрешённые рабочие директории"));
        panel.Children.Add(_directoriesPanel);
        panel.Children.Add(inputRow);
        panel.Children.Add(_directoriesStatus);

        return CreateGroup("Рабочие директории", panel);
    }

    private Control CreateFiltersGroup()
    {
        _includeBox = CreateTextBox(string.Join(Environment.NewLine, _settings.IncludePatterns));
        _includeBox.AcceptsReturn = true;
        _includeBox.TextWrapping = TextWrapping.Wrap;
        _includeBox.MinHeight = 64;
        _includeBox.PlaceholderText = "Пусто — разрешить все файлы. Например: src/**, *.cs";
        AutomationProperties.SetAutomationId(_includeBox, "Settings.Agent.IncludePatterns");

        _excludeBox = CreateTextBox(string.Join(Environment.NewLine, _settings.ExcludePatterns));
        _excludeBox.AcceptsReturn = true;
        _excludeBox.TextWrapping = TextWrapping.Wrap;
        _excludeBox.MinHeight = 80;
        _excludeBox.PlaceholderText = ".git\nbin\nobj\nnode_modules\n.env";
        AutomationProperties.SetAutomationId(_excludeBox, "Settings.Agent.ExcludePatterns");

        var panel = new StackPanel { Spacing = FieldSpacing };
        panel.Children.Add(CreateLabel("Правила включения (маски, по одному на строке)"));
        panel.Children.Add(_includeBox);
        panel.Children.Add(CreateLabel("Правила исключения (маски и имена папок, по одному на строке)"));
        panel.Children.Add(_excludeBox);
        panel.Children.Add(CreateHint(
            "Поддерживаются маски * и ?. Исключения применяются и к глобальным, и к локальным путям чата."));

        return CreateGroup("Фильтры путей", panel);
    }

    private Control CreateSkillsGroup()
    {
        var openFolderButton = new Button { Content = "Открыть папку" };
        AutomationProperties.SetAutomationId(openFolderButton, "Settings.Agent.OpenSkillsFolder");
        openFolderButton.Click += (_, _) => OpenSkillsFolder();

        var refreshButton = new Button { Content = "Обновить список" };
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
        panel.Children.Add(CreateLabel($"Папка навыков: {SkillService.SkillsDirectory}"));
        panel.Children.Add(buttons);
        panel.Children.Add(_skillsStatus);
        panel.Children.Add(_skillsPanel);
        panel.Children.Add(CreateHint(
            "Навыки хранятся как .md файлы. Отмеченные навыки активны по умолчанию для новых чатов; " +
            "в конкретном чате их можно включить или отключить отдельно."));

        RefreshSkills(_settings.DefaultSkillIds.ToHashSet(StringComparer.OrdinalIgnoreCase));
        return CreateGroup("Навыки (Skills)", panel);
    }

    private void RefreshDirectories()
    {
        _directoriesPanel.Children.Clear();

        if (_settings.AllowedDirectories.Count == 0)
        {
            _directoriesPanel.Children.Add(CreateHint("Пока нет разрешённых директорий. Добавьте хотя бы одну папку."));
            return;
        }

        foreach (var directory in _settings.AllowedDirectories.ToList())
        {
            var pathText = new TextBlock
            {
                Text = directory,
                Foreground = Foreground,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };

            var removeButton = new Button
            {
                Content = "✕",
                FontSize = 11,
                Padding = new Thickness(8, 2),
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetAutomationId(removeButton, $"Settings.Agent.RemoveDirectory.{directory}");
            AutomationProperties.SetName(removeButton, $"Удалить директорию {directory}");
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
            _directoriesStatus.Text = "Укажите путь к директории.";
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
            _directoriesStatus.Text = "Некорректный путь.";
            return;
        }

        if (!Directory.Exists(fullPath))
        {
            _directoriesStatus.Foreground = ErrorBrush;
            _directoriesStatus.Text = "Директория не найдена.";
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
            _directoriesStatus.Text = "Эта директория уже добавлена.";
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
                Title = "Выберите рабочую директорию",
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
            _directoriesStatus.Text = $"Не удалось выбрать папку: {ex.Message}";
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
                _skillsStatus.Text = "Навыки не найдены. Добавьте .md файлы в папку навыков.";
                return;
            }

            _skillsStatus.Text = $"Доступно навыков: {skills.Count}";
            foreach (var skill in skills)
            {
                var check = new CheckBox
                {
                    IsChecked = selected.Contains(skill.Id),
                    Content = string.IsNullOrWhiteSpace(skill.Description)
                        ? skill.Name
                        : $"{skill.Name} — {skill.Description}",
                    Foreground = Foreground,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Top
                };
                AutomationProperties.SetAutomationId(check, $"Settings.Agent.Skill.{skill.Id}");
                AutomationProperties.SetName(check, $"Навык по умолчанию: {skill.Name}");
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
            _skillsStatus.Text = $"Не удалось открыть папку: {ex.Message}";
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
            FontSize = 11,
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
            FontSize = 12
        };
    }

    private static TextBlock CreateHint(string text)
    {
        return new TextBlock
        {
            Text = text,
            Foreground = SecondaryForeground,
            FontSize = 11,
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
