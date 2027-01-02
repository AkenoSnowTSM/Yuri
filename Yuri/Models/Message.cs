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
    public List<ReasoningSegment> ReasoningSegments { get; } = new();
    public List<Attachment> Attachments { get; } = new();
    public List<MessageReference> References { get; } = new();
    public List<AgentToolStep> ToolSteps { get; } = new();
    public int ApiRequests { get; set; }
    public decimal? CostRub { get; set; }
}

public sealed class ReasoningSegment
{
    public int Round { get; set; }
    public string Text { get; set; } = "";
    public long? DurationMs { get; set; }

    public ReasoningSegment Clone()
    {
        return new ReasoningSegment
        {
            Round = Round,
            Text = Text,
            DurationMs = DurationMs
        };
    }
}

public sealed class MessageReference
{
    public string Path { get; set; } = "";
    public bool IsDirectory { get; set; }
    public string Mention { get; set; } = "";

    public MessageReference Clone()
    {
        return new MessageReference
        {
            Path = Path,
            IsDirectory = IsDirectory,
            Mention = Mention
        };
    }
}
