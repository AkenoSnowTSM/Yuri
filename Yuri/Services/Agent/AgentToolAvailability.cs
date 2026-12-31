using System;
using System.Collections.Generic;
using System.Linq;
using Yuri.Models;
using Yuri.Models.Settings;

namespace Yuri.Services.Agent;

/// <summary>
/// Определяет эффективный набор инструментов агента с учётом глобальных
/// настроек приложения и локальных переопределений конкретного чата.
/// </summary>
public static class AgentToolAvailability
{
    public static List<string> Normalize(IEnumerable<string>? toolIds)
    {
        if (toolIds is null)
            return AgentToolNames.All.ToList();

        var requested = new HashSet<string>(
            toolIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()),
            StringComparer.OrdinalIgnoreCase);

        return AgentToolNames.All.Where(requested.Contains).ToList();
    }

    public static List<string> GetGlobalToolIds(AgentSettings settings)
        => Normalize(settings.EnabledToolIds);

    public static List<string> GetEffectiveToolIds(ChatSession chat, AgentSettings settings)
        => chat.EnabledToolIds is not null
            ? Normalize(chat.EnabledToolIds)
            : Normalize(settings.EnabledToolIds);

    public static bool IsEnabled(string toolName, ChatSession chat, AgentSettings settings)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return false;

        var effective = GetEffectiveToolIds(chat, settings);
        return effective.Contains(toolName, StringComparer.OrdinalIgnoreCase);
    }
}
