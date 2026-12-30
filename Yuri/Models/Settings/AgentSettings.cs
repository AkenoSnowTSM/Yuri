using System.Collections.Generic;
using System.Linq;
using Yuri.Models;

namespace Yuri.Models.Settings;

public class AgentSettings
{
    public const int CurrentPolicyVersion = 3;

    public int PolicyVersion { get; set; } = 1;

    public AgentConfirmationMode DefaultConfirmationMode { get; set; } = AgentConfirmationMode.Manual;

    /// <summary>
    /// Инструменты, которые в ручном режиме выполняются без подтверждения.
    /// </summary>
    public List<string> ManualAutoApproveTools { get; set; } = AgentToolNames.SafeDefault.ToList();

    /// <summary>
    /// Инструменты, которые в режиме автопилота всё равно требуют подтверждения.
    /// </summary>
    public List<string> AutopilotConfirmTools { get; set; } = new()
    {
        AgentToolNames.RunCommand
    };

    public List<string> AllowedDirectories { get; set; } = new();
    public List<string> IncludePatterns { get; set; } = new();
    public List<string> ExcludePatterns { get; set; } = new()
    {
        ".git",
        "bin",
        "obj",
        "node_modules",
        ".env"
    };

    public List<string> DefaultSkillIds { get; set; } = new();
    public bool DefaultSkillsInitialized { get; set; }

    public AgentSettings Clone()
    {
        return new AgentSettings
        {
            PolicyVersion = PolicyVersion,
            DefaultConfirmationMode = DefaultConfirmationMode,
            ManualAutoApproveTools = ManualAutoApproveTools.ToList(),
            AutopilotConfirmTools = AutopilotConfirmTools.ToList(),
            AllowedDirectories = AllowedDirectories.ToList(),
            IncludePatterns = IncludePatterns.ToList(),
            ExcludePatterns = ExcludePatterns.ToList(),
            DefaultSkillIds = DefaultSkillIds.ToList(),
            DefaultSkillsInitialized = DefaultSkillsInitialized
        };
    }
}
