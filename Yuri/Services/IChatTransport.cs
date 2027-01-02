using System;
using System.Collections.Generic;
using System.Text;
using Yuri.Models;

namespace Yuri.Services;

public readonly record struct ChatUsage(decimal? CostRub);

public readonly record struct ChatStreamChunk(
    string? Content,
    string? Reasoning,
    ChatToolCall? ToolCall = null,
    ChatUsage? Usage = null)
{
    public static ChatStreamChunk FromContent(string content) => new(content, null);

    public static ChatStreamChunk FromReasoning(string reasoning) => new(null, reasoning);

    public static ChatStreamChunk FromToolCall(ChatToolCall toolCall) => new(null, null, toolCall);

    public static ChatStreamChunk FromUsage(ChatUsage usage) => new(null, null, Usage: usage);
}

public sealed record ChatToolCall(string Id, string Name, string Arguments);

public sealed record ChatToolDefinition(string Name, string Description, string ParametersSchema);

public sealed record ChatRequest(
    IReadOnlyList<Message> History,
    IReadOnlyList<ChatToolDefinition>? Tools = null,
    string? SystemPromptSuffix = null,
    string? SystemReminder = null,
    Action? OnRequestStarting = null);

public interface IChatTransport
{
    IAsyncEnumerable<ChatStreamChunk> SendAsync(
        IReadOnlyList<Message> history,
        CancellationToken ct = default);

    IAsyncEnumerable<ChatStreamChunk> SendAgentAsync(
        ChatRequest request,
        CancellationToken ct = default)
    {
        return SendAsync(request.History, ct);
    }
}
