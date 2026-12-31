using System;
using Yuri.Localization;

namespace Yuri.Models.Settings;

public class ModelProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string DisplayName { get; set; } = Loc.T("profile.default_name");
    public string ModelId { get; set; } = "";
    public ProviderRouting Routing { get; set; } = new();
    public int ContextLimit { get; set; } = 100000;
    public int? MaxCompletionTokens { get; set; }
    public double Temperature { get; set; } = 0.7;
    public bool SupportsVision { get; set; } = true;
    public string? SystemPrompt { get; set; }

    public ModelProfile Clone()
    {
        return new ModelProfile
        {
            Id = Id,
            DisplayName = DisplayName,
            ModelId = ModelId,
            Routing = Routing.Clone(),
            ContextLimit = ContextLimit,
            MaxCompletionTokens = MaxCompletionTokens,
            Temperature = Temperature,
            SupportsVision = SupportsVision,
            SystemPrompt = SystemPrompt
        };
    }

    public ModelProfile Duplicate()
    {
        var copy = Clone();
        copy.Id = Guid.NewGuid();
        copy.DisplayName = Loc.F("profile.copy_name", DisplayName);
        return copy;
    }
}
