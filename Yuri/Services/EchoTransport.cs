using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using Yuri.Models;

namespace Yuri.Services;

public class EchoTransport : IChatTransport
{
    public IAsyncEnumerable<ChatStreamChunk> SendAgentAsync(
        ChatRequest request,
        CancellationToken ct = default)
    {
        request.OnRequestStarting?.Invoke();
        return SendAsync(request.History, ct);
    }

    public async IAsyncEnumerable<ChatStreamChunk> SendAsync(
        IReadOnlyList<Message> history,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var last = history.LastOrDefault(message => message.Role == MessageRole.User)?.Content ?? "";
        var response = $"{last}";

        foreach (var chunk in Chunk(response, 3))
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(80, ct);
            yield return ChatStreamChunk.FromContent(chunk);
        }
    }

    private static IEnumerable<string> Chunk(string s, int size)
    {
        for (int i = 0; i < s.Length; i += size)
            yield return s.Substring(i, Math.Min(size, s.Length - i));
    }
}
