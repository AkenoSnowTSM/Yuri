using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Yuri.Localization;
using Yuri.Models;
using Yuri.Models.Settings;
using Yuri.Services;
using Yuri.Services.Agent;

namespace Yuri.Storage;

public sealed class SettingsStore
{
    private readonly string _path;

    public SettingsStore(string? settingsPath = null)
    {
        _path = settingsPath ?? AppPaths.SettingsPath;
    }

    public AppSettings Load()
    {
        AppSettings? settings = null;
        var loadedFromFile = false;

        try
        {
            if (File.Exists(_path))
            {
                var json = File.ReadAllText(_path);
                settings = JsonSerializer.Deserialize<AppSettings>(json, JsonStorage.Options);
                loadedFromFile = settings is not null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            settings = null;
        }

        // Existing settings without a language field keep the legacy Russian UI;
        // fresh installations default to English.
        if (loadedFromFile && string.IsNullOrWhiteSpace(settings!.Language))
            settings.Language = AppSettings.RussianLanguage;

        settings ??= new AppSettings();
        Normalize(settings);
        return settings;
    }

    public void Save(AppSettings settings)
    {
        Normalize(settings);

        var json = JsonSerializer.Serialize(settings, JsonStorage.Options);
        AtomicFile.WriteAllText(_path, json);
    }

    public static void Normalize(AppSettings settings)
    {
        settings.Language = Loc.NormalizeCode(settings.Language);
        settings.Currency = CurrencySettings.Normalize(settings.Currency);
        settings.Llm ??= new LlmSettings();
        settings.Llm.Models ??= new();

        if (string.IsNullOrWhiteSpace(settings.Llm.BaseUrl))
            settings.Llm.BaseUrl = LlmSettings.DefaultBaseUrl;

        settings.Llm.BaseUrl = settings.Llm.BaseUrl.Trim().TrimEnd('/');

        foreach (var profile in settings.Llm.Models)
        {
            profile.Routing ??= new ProviderRouting();
            profile.Routing.Order ??= new();
            profile.Routing.Only ??= new();
            profile.Routing.Ignore ??= new();
        }

        if (settings.Llm.Models.Count == 0)
        {
            var defaultProfile = new ModelProfile
            {
                DisplayName = "DeepSeek V4.1 Flash",
                ModelId = LlmSettings.DefaultModelId
            };
            settings.Llm.Models.Add(defaultProfile);
            settings.Llm.ActiveModelProfileId = defaultProfile.Id;
        }

        if (settings.Llm.ActiveModelProfileId is null
            || settings.Llm.Models.All(profile => profile.Id != settings.Llm.ActiveModelProfileId))
        {
            settings.Llm.ActiveModelProfileId = settings.Llm.Models[0].Id;
        }

        settings.Agent ??= new AgentSettings();
        settings.Agent.ManualAutoApproveTools ??= AgentToolNames.SafeDefault.ToList();
        settings.Agent.AutopilotConfirmTools ??= new();
        var policyVersion = settings.Agent.PolicyVersion;
        if (policyVersion < 2)
        {
            var addedSafeTools = new[]
            {
                AgentToolNames.GetFileInfo,
                AgentToolNames.ListArchive,
                AgentToolNames.ReadImage
            };
            foreach (var tool in addedSafeTools)
            {
                if (!settings.Agent.ManualAutoApproveTools.Contains(tool, StringComparer.OrdinalIgnoreCase))
                    settings.Agent.ManualAutoApproveTools.Add(tool);
            }
        }

        if (policyVersion < 3)
        {
            var addedSafeTools = new[]
            {
                AgentToolNames.FindFiles,
                AgentToolNames.FetchUrl,
                AgentToolNames.WebSearch,
                AgentToolNames.ReadClipboard
            };
            foreach (var tool in addedSafeTools)
            {
                if (!settings.Agent.ManualAutoApproveTools.Contains(tool, StringComparer.OrdinalIgnoreCase))
                    settings.Agent.ManualAutoApproveTools.Add(tool);
            }

            if (!settings.Agent.AutopilotConfirmTools.Contains(AgentToolNames.RunCommand, StringComparer.OrdinalIgnoreCase))
                settings.Agent.AutopilotConfirmTools.Add(AgentToolNames.RunCommand);
        }

        if (policyVersion < 4)
        {
            var batchPairs = new[]
            {
                (Single: AgentToolNames.MoveFile, Batch: AgentToolNames.BatchMoveFiles),
                (Single: AgentToolNames.CopyFile, Batch: AgentToolNames.BatchCopyFiles),
                (Single: AgentToolNames.DeleteFile, Batch: AgentToolNames.BatchDeleteFiles),
                (Single: AgentToolNames.CreateDirectory, Batch: AgentToolNames.BatchCreateDirectories)
            };
            foreach (var (single, batch) in batchPairs)
            {
                if (settings.Agent.AutopilotConfirmTools.Contains(single, StringComparer.OrdinalIgnoreCase)
                    && !settings.Agent.AutopilotConfirmTools.Contains(batch, StringComparer.OrdinalIgnoreCase))
                {
                    settings.Agent.AutopilotConfirmTools.Add(batch);
                }
            }
        }

        if (policyVersion < 5)
        {
            var directoryPairs = new[]
            {
                (Single: AgentToolNames.DeleteFile, Directory: AgentToolNames.DeleteDirectory),
                (Single: AgentToolNames.CopyFile, Directory: AgentToolNames.CopyDirectory),
                (Single: AgentToolNames.MoveFile, Directory: AgentToolNames.MoveDirectory)
            };
            foreach (var (single, directory) in directoryPairs)
            {
                if (settings.Agent.ManualAutoApproveTools.Contains(single, StringComparer.OrdinalIgnoreCase)
                    && !settings.Agent.ManualAutoApproveTools.Contains(directory, StringComparer.OrdinalIgnoreCase))
                {
                    settings.Agent.ManualAutoApproveTools.Add(directory);
                }

                if (settings.Agent.AutopilotConfirmTools.Contains(single, StringComparer.OrdinalIgnoreCase)
                    && !settings.Agent.AutopilotConfirmTools.Contains(directory, StringComparer.OrdinalIgnoreCase))
                {
                    settings.Agent.AutopilotConfirmTools.Add(directory);
                }
            }
        }

        if (policyVersion < AgentSettings.CurrentPolicyVersion)
            settings.Agent.PolicyVersion = AgentSettings.CurrentPolicyVersion;

        if (settings.Agent.MaxToolStepsPerResponse <= 0)
        {
            settings.Agent.MaxToolStepsPerResponse = AgentSettings.DefaultToolStepsPerResponse;
        }
        else
        {
            settings.Agent.MaxToolStepsPerResponse = Math.Clamp(
                settings.Agent.MaxToolStepsPerResponse,
                AgentSettings.MinToolStepsPerResponse,
                AgentSettings.MaxToolStepsPerResponseLimit);
        }

        settings.Agent.AllowedDirectories ??= new();
        settings.Agent.IncludePatterns ??= new();
        settings.Agent.ExcludePatterns ??= new()
        {
            ".git",
            "bin",
            "obj",
            "node_modules",
            ".env"
        };
        settings.Agent.DefaultSkillIds ??= new();
        settings.Agent.EnabledToolIds = AgentToolAvailability.Normalize(settings.Agent.EnabledToolIds);

        settings.Agent.AllowedDirectories = settings.Agent.AllowedDirectories
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        settings.Agent.IncludePatterns = settings.Agent.IncludePatterns
            .Where(pattern => !string.IsNullOrWhiteSpace(pattern))
            .Select(pattern => pattern.Trim())
            .ToList();
        settings.Agent.ExcludePatterns = settings.Agent.ExcludePatterns
            .Where(pattern => !string.IsNullOrWhiteSpace(pattern))
            .Select(pattern => pattern.Trim())
            .ToList();
        settings.Agent.DefaultSkillIds = settings.Agent.DefaultSkillIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
