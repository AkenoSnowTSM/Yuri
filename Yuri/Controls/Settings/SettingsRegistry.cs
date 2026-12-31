using System;
using System.Collections.Generic;
using System.Linq;
using Yuri.Models.Settings;

namespace Yuri.Controls.Settings;

public static class SettingsRegistry
{
    private static readonly List<Func<AppSettings, ISettingsCategory>> Factories = new()
    {
        settings => new GeneralSettingsSection(settings),
        settings => new LlmSettingsSection(settings.Llm),
        settings => new AgentSettingsSection(settings.Agent)
    };

    public static void Register(Func<AppSettings, ISettingsCategory> factory)
    {
        Factories.Add(factory);
    }

    public static IReadOnlyList<ISettingsCategory> CreateCategories(AppSettings settings)
    {
        return Factories.Select(factory => factory(settings)).ToList();
    }
}
