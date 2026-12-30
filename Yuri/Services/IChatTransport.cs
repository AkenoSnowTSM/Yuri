using System;
using System.Collections.Generic;
using System.Text;
using Yuri.Models;

namespace Yuri.Services;

public readonly record struct ChatStreamChunk(string? Content, string? Reasoning)
{
    public static ChatStreamChunk FromContent(string content) => new(content, null);

    public static ChatStreamChunk FromReasoning(string reasoning) => new(null, reasoning);
}

public interface IChatTransport
{
    IAsyncEnumerable<ChatStreamChunk> SendAsync(
        IReadOnlyList<Message> history,
        CancellationToken ct = default);
}
