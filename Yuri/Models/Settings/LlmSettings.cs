using System;
using System.Collections.Generic;
using System.Linq;

namespace Yuri.Models.Settings;

public class LlmSettings
{
    public const string DefaultBaseUrl = "https://routerai.ru/api/v1";
    public const string DefaultModelId = "deepseek/deepseek-v4.1-flash-1214";

    public string BaseUrl { get; set; } = DefaultBaseUrl;
    public string ApiKey { get; set; } = "";
    public List<ModelProfile> Models { get; set; } = new();
    public Guid? ActiveModelProfileId { get; set; }

    public ModelProfile? GetActiveProfile()
    {
        return Models.FirstOrDefault(profile => profile.Id == ActiveModelProfileId)
            ?? Models.FirstOrDefault();
    }

    public LlmSettings Clone()
    {
        return new LlmSettings
        {
            BaseUrl = BaseUrl,
            ApiKey = ApiKey,
            Models = Models.Select(profile => profile.Clone()).ToList(),
            ActiveModelProfileId = ActiveModelProfileId
        };
    }
}
