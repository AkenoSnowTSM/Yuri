using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Yuri.Models.Settings;

namespace Yuri.Storage;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string _path;

    public SettingsStore(string? settingsPath = null)
    {
        _path = settingsPath ?? AppPaths.SettingsPath;
    }

    public AppSettings Load()
    {
        AppSettings? settings = null;

        try
        {
            if (File.Exists(_path))
            {
                var json = File.ReadAllText(_path);
                settings = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            settings = null;
        }

        settings ??= new AppSettings();
        Normalize(settings);
        return settings;
    }

    public void Save(AppSettings settings)
    {
        Normalize(settings);

        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = $"{_path}.tmp";
        var json = JsonSerializer.Serialize(settings, SerializerOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _path, overwrite: true);
    }

    public static void Normalize(AppSettings settings)
    {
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
    }
}
