using System.Collections.Generic;

namespace Yuri.Models;

public class ModelEndpointInfo
{
    public string Tag { get; init; } = "";
    public string ProviderName { get; init; } = "";
    public IReadOnlyList<string> Countries { get; init; } = System.Array.Empty<string>();
    public string Quantization { get; init; } = "";
    public int? ContextLength { get; init; }
    public string PromptPrice { get; init; } = "";
    public string CompletionPrice { get; init; } = "";
}

public class EndpointsResult
{
    public IReadOnlyList<ModelEndpointInfo> Endpoints { get; init; } = System.Array.Empty<ModelEndpointInfo>();
    public string? Error { get; init; }
    public bool Success => Error is null;
}
