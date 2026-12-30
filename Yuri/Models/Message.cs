using System;
using System.Collections.Generic;
using System.Text;

namespace Yuri.Models;

public enum MessageRole { User, Assistant, System }

public class Message
{
    public long Id { get; set; }
    public MessageRole Role { get; init; }
    public string Content { get; set; } = "";
    public string? FinalContent { get; set; }
    public string Reasoning { get; set; } = "";
    public long? ReasoningDurationMs { get; set; }
    public List<Attachment> Attachments { get; } = new();
    public List<AgentToolStep> ToolSteps { get; } = new();
}
