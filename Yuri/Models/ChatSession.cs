using System;
using System.Collections.Generic;
using Yuri.Localization;

namespace Yuri.Models;

public class ChatSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = Loc.T("chat.default_title");
    public List<Message> Messages { get; } = new();
    public bool IsPinned { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    public AgentMode Mode { get; set; } = AgentMode.Chat;
    public AgentConfirmationMode ConfirmationMode { get; set; } = AgentConfirmationMode.Manual;
    public List<string> ExtraDirectories { get; set; } = new();
    public List<string> ExtraFiles { get; set; } = new();
    public List<string> ExtraExcludePatterns { get; set; } = new();
    public List<string>? EnabledSkillIds { get; set; }
    public List<string>? EnabledToolIds { get; set; }

    public int TotalApiRequests { get; set; }
    public decimal? TotalCostRub { get; set; }
}
