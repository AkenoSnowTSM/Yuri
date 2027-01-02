using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Yuri.Localization;
using Yuri.Models;
using Yuri.Models.Settings;

namespace Yuri.Services;

public sealed class OpenAiChatTransport : IChatTransport
{
    private const int CharsPerToken = 4;
    private const int MinCompletionReserve = 512;
    private const int DefaultCompletionReserve = 4096;

    private static readonly HttpClient Http = new()
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private readonly Func<LlmSettings> _settingsProvider;

    public OpenAiChatTransport(Func<LlmSettings> settingsProvider)
    {
        _settingsProvider = settingsProvider;
    }

    public IAsyncEnumerable<ChatStreamChunk> SendAsync(
        IReadOnlyList<Message> history,
        CancellationToken ct = default)
    {
        return SendAgentAsync(new ChatRequest(history), ct);
    }

    public async IAsyncEnumerable<ChatStreamChunk> SendAgentAsync(
        ChatRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var settings = _settingsProvider();
        var profile = settings.GetActiveProfile();

        if (profile is null)
            throw new ChatTransportException(Loc.T("transport.error.no_profile"));

        if (string.IsNullOrWhiteSpace(settings.ApiKey))
            throw new ChatTransportException(Loc.T("transport.error.no_api_key"));

        if (string.IsNullOrWhiteSpace(profile.ModelId))
            throw new ChatTransportException(Loc.T("transport.error.no_model_id"));

        var uri = BuildCompletionsUri(settings.BaseUrl);
        var payload = BuildRequestBody(profile, request);

        using var requestMessage = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        requestMessage.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());
        requestMessage.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        request.OnRequestStarting?.Invoke();

        using var response = await Http.SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var statusCode = (int)response.StatusCode;
            var errorBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var hasImages = request.History.Any(message =>
                AttachmentService.HasImages(message)
                || (request.Tools is { Count: > 0 }
                    && message.ToolSteps.Any(step => !string.IsNullOrWhiteSpace(step.ImagePath))));
            if (hasImages && AttachmentService.IsVisionUnsupportedError(statusCode, errorBody))
            {
                throw new ChatTransportException(
                    Loc.T("transport.error.vision_unsupported"),
                    statusCode,
                    isVisionUnsupported: true);
            }

            throw new ChatTransportException(BuildErrorMessage(statusCode, errorBody), statusCode);
        }

        string? generationId = null;
        if (response.Headers.TryGetValues("X-Generation-Id", out var generationIdValues))
            generationId = generationIdValues.FirstOrDefault();

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var toolAccumulators = new SortedDictionary<int, ToolCallAccumulator>();
        string? responseId = null;
        decimal? streamCostRub = null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null) break;

            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            var data = line["data:".Length..].Trim();
            if (data.Length == 0) continue;
            if (data == "[DONE]") break;

            var chunk = TryParseChunk(data);
            if (!string.IsNullOrWhiteSpace(chunk.Id))
                responseId = chunk.Id;
            if (chunk.CostRub is decimal chunkCost)
                streamCostRub = chunkCost;

            if (chunk.ToolCalls is not null)
            {
                foreach (var toolDelta in chunk.ToolCalls)
                    AccumulateToolCall(toolAccumulators, toolDelta);
            }

            if (!string.IsNullOrEmpty(chunk.Reasoning))
                yield return ChatStreamChunk.FromReasoning(chunk.Reasoning);
            if (!string.IsNullOrEmpty(chunk.Content))
                yield return ChatStreamChunk.FromContent(chunk.Content);
        }

        foreach (var (index, accumulator) in toolAccumulators)
        {
            if (string.IsNullOrWhiteSpace(accumulator.Name))
                continue;

            var id = string.IsNullOrWhiteSpace(accumulator.Id)
                ? $"call_{index}"
                : accumulator.Id;
            var arguments = accumulator.Arguments.ToString();
            if (string.IsNullOrWhiteSpace(arguments))
                arguments = "{}";

            yield return ChatStreamChunk.FromToolCall(new ChatToolCall(id, accumulator.Name, arguments));
        }

        var costRub = streamCostRub;
        if (costRub is null)
        {
            var lookupId = string.IsNullOrWhiteSpace(generationId) ? responseId : generationId;
            if (!string.IsNullOrWhiteSpace(lookupId))
                costRub = await TryFetchGenerationCostAsync(settings, lookupId!, ct).ConfigureAwait(false);
        }

        if (costRub is not null)
            yield return ChatStreamChunk.FromUsage(new ChatUsage(costRub));
    }

    private static void AccumulateToolCall(
        IDictionary<int, ToolCallAccumulator> accumulators,
        ToolCallDelta delta)
    {
        if (!accumulators.TryGetValue(delta.Index, out var accumulator))
        {
            accumulator = new ToolCallAccumulator();
            accumulators[delta.Index] = accumulator;
        }

        if (!string.IsNullOrEmpty(delta.Id))
            accumulator.Id = delta.Id;
        if (!string.IsNullOrEmpty(delta.Name) && accumulator.Name.Length == 0)
            accumulator.Name = delta.Name;
        if (!string.IsNullOrEmpty(delta.Arguments))
            accumulator.Arguments.Append(delta.Arguments);
    }

    private sealed class ToolCallAccumulator
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public StringBuilder Arguments { get; } = new();
    }

    private static Uri BuildCompletionsUri(string baseUrl)
    {
        var normalized = (baseUrl ?? LlmSettings.DefaultBaseUrl).Trim().TrimEnd('/');
        if (!Uri.TryCreate(normalized + "/chat/completions", UriKind.Absolute, out var uri))
            throw new ChatTransportException(Loc.T("transport.error.invalid_base_url"));

        return uri;
    }

    private static JsonObject BuildRequestBody(ModelProfile profile, ChatRequest request)
    {
        var history = request.History;
        var messages = new JsonArray();

        var systemPrompt = profile.SystemPrompt;
        if (!string.IsNullOrWhiteSpace(request.SystemPromptSuffix))
        {
            systemPrompt = string.IsNullOrWhiteSpace(systemPrompt)
                ? request.SystemPromptSuffix
                : systemPrompt.TrimEnd() + "\n\n" + request.SystemPromptSuffix;
        }

        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            messages.Add(new JsonObject
            {
                ["role"] = "system",
                ["content"] = systemPrompt
            });
        }

        var includeToolHistory = request.Tools is { Count: > 0 };

        foreach (var message in SelectHistory(history, profile))
        {
            if (message.Role == MessageRole.Assistant && message.ToolSteps.Count > 0)
            {
                if (includeToolHistory)
                {
                    AppendAssistantToolSteps(messages, message, profile);
                    continue;
                }

                if (string.IsNullOrWhiteSpace(message.Content))
                    continue;
            }

            var text = message.Role == MessageRole.User
                ? AttachmentService.BuildUserText(message)
                : message.Content;

            var images = message.Role == MessageRole.User
                ? message.Attachments.Where(attachment => attachment.IsImage).ToList()
                : new List<Attachment>();

            JsonNode content;
            if (images.Count == 0)
            {
                content = JsonValue.Create(text);
            }
            else
            {
                var parts = new JsonArray();
                if (!string.IsNullOrEmpty(text))
                {
                    parts.Add(new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = text
                    });
                }

                foreach (var image in images)
                {
                    parts.Add(new JsonObject
                    {
                        ["type"] = "image_url",
                        ["image_url"] = new JsonObject
                        {
                            ["url"] = image.DataUrl
                        }
                    });
                }

                content = parts;
            }

            messages.Add(new JsonObject
            {
                ["role"] = ToApiRole(message.Role),
                ["content"] = content
            });
        }

        if (!string.IsNullOrWhiteSpace(request.SystemReminder))
        {
            messages.Add(new JsonObject
            {
                ["role"] = "system",
                ["content"] = request.SystemReminder
            });
        }

        var body = new JsonObject
        {
            ["model"] = CleanModelId(profile.ModelId),
            ["messages"] = messages,
            ["stream"] = true,
            ["temperature"] = Math.Clamp(profile.Temperature, 0, 2)
        };

        if (profile.MaxCompletionTokens is int maxTokens && maxTokens > 0)
            body["max_tokens"] = maxTokens;

        if (profile.Routing.HasConstraints())
            body["provider"] = BuildProviderRouting(profile.Routing);

        if (request.Tools is { Count: > 0 })
        {
            var tools = new JsonArray();
            foreach (var tool in request.Tools)
            {
                JsonNode parameters;
                try
                {
                    parameters = JsonNode.Parse(tool.ParametersSchema)
                                 ?? new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
                }
                catch (JsonException)
                {
                    parameters = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
                }

                tools.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = tool.Name,
                        ["description"] = tool.Description,
                        ["parameters"] = parameters
                    }
                });
            }

            body["tools"] = tools;
            body["tool_choice"] = "auto";
        }

        return body;
    }

    private static void AppendAssistantToolSteps(JsonArray messages, Message message, ModelProfile profile)
    {
        var isNewFormat = message.FinalContent is not null
                          || message.ToolSteps.Any(step => step.ContentBefore is not null);
        var rounds = message.ToolSteps
            .GroupBy(step => step.Round)
            .OrderBy(group => group.Key);

        foreach (var round in rounds)
        {
            var steps = round.ToList();
            var roundContent = isNewFormat
                ? steps.FirstOrDefault(step => step.ContentBefore is not null)?.ContentBefore ?? ""
                : "";
            var toolCalls = new JsonArray();
            for (var i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                var id = string.IsNullOrWhiteSpace(step.Id)
                    ? $"call_{message.Id}_{round.Key}_{i}"
                    : step.Id;
                var arguments = NormalizeToolArguments(step.Arguments);

                toolCalls.Add(new JsonObject
                {
                    ["id"] = id,
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = step.Name,
                        ["arguments"] = arguments
                    }
                });
            }

            messages.Add(new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = roundContent,
                ["tool_calls"] = toolCalls
            });

            for (var i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                var id = string.IsNullOrWhiteSpace(step.Id)
                    ? $"call_{message.Id}_{round.Key}_{i}"
                    : step.Id;
                var result = string.IsNullOrWhiteSpace(step.Result)
                    ? Loc.T("transport.tool_empty_result")
                    : step.Result;

                messages.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = id,
                    ["content"] = result
                });
            }

            foreach (var step in steps)
                AppendReadImageResult(messages, step, profile);
        }

        if (isNewFormat)
        {
            if (!string.IsNullOrWhiteSpace(message.FinalContent))
            {
                messages.Add(new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = message.FinalContent
                });
            }
        }
        else if (!string.IsNullOrWhiteSpace(message.Content))
        {
            messages.Add(new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = message.Content
            });
        }
    }

    private static void AppendReadImageResult(JsonArray messages, AgentToolStep step, ModelProfile profile)
    {
        if (!profile.SupportsVision) return;
        if (step.Status != AgentToolStatus.Completed) return;
        if (!string.Equals(step.Name, AgentToolNames.ReadImage, StringComparison.OrdinalIgnoreCase)) return;
        if (string.IsNullOrWhiteSpace(step.ImagePath)) return;

        var path = step.ImagePath!;
        try
        {
            if (!File.Exists(path)) return;
            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > AttachmentService.MaxImageBytes) return;
            if (!AttachmentService.TryGetImageMimeType(path, out var mime)) return;
            var data = File.ReadAllBytes(path);
            if (!AttachmentService.LooksLikeImage(data, Path.GetExtension(path))) return;

            var parts = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = Loc.F("transport.image_read_prefix", step.TargetPath ?? path)
                },
                new JsonObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject
                    {
                        ["url"] = $"data:{mime};base64,{Convert.ToBase64String(data)}"
                    }
                }
            };
            messages.Add(new JsonObject
            {
                ["role"] = "user",
                ["content"] = parts
            });
        }
        catch (Exception ex) when (ex is IOException
                                   or UnauthorizedAccessException
                                   or ArgumentException
                                   or NotSupportedException)
        {
            // Файл изображения мог быть перемещён или удалён — история всё равно остаётся валидной.
        }
    }

    private static string NormalizeToolArguments(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments)) return "{}";
        try
        {
            using var _ = JsonDocument.Parse(arguments);
            return arguments;
        }
        catch (JsonException)
        {
            return "{}";
        }
    }

    private static string CleanModelId(string modelId)
    {
        var trimmed = modelId.Trim();
        var atIndex = trimmed.IndexOf('@');
        return atIndex > 0 ? trimmed[..atIndex].Trim() : trimmed;
    }

    private static string ToApiRole(MessageRole role)
    {
        return role switch
        {
            MessageRole.User => "user",
            MessageRole.System => "system",
            _ => "assistant"
        };
    }

    private static List<Message> SelectHistory(IReadOnlyList<Message> history, ModelProfile profile)
    {
        var filtered = history
            .Where(message => !string.IsNullOrWhiteSpace(message.Content)
                              || message.Attachments.Count > 0
                              || message.References.Count > 0
                              || message.ToolSteps.Count > 0)
            .ToList();

        if (filtered.Count == 0) return filtered;

        var contextLimit = profile.ContextLimit > 0 ? profile.ContextLimit : 100000;
        var reserve = profile.MaxCompletionTokens is int max && max > 0
            ? Math.Min(max, contextLimit / 2)
            : Math.Min(DefaultCompletionReserve, Math.Max(MinCompletionReserve, contextLimit / 4));
        var availableTokens = Math.Max(1, contextLimit - reserve);
        var budgetChars = availableTokens * CharsPerToken;

        var lengths = filtered.Select(AttachmentService.EstimateContentLength).ToList();
        var totalChars = lengths.Sum();
        var removeCount = 0;
        while (filtered.Count - removeCount > 1 && totalChars > budgetChars)
        {
            totalChars -= lengths[removeCount];
            removeCount++;
        }

        if (removeCount > 0)
            filtered.RemoveRange(0, removeCount);

        return filtered;
    }

    private static JsonObject BuildProviderRouting(ProviderRouting routing)
    {
        var provider = new JsonObject();

        var order = CleanTags(routing.Order);
        if (order.Count > 0)
            provider["order"] = new JsonArray(order.Select(tag => (JsonNode)tag).ToArray());

        var only = CleanTags(routing.Only);
        if (only.Count > 0)
            provider["only"] = new JsonArray(only.Select(tag => (JsonNode)tag).ToArray());

        var ignore = CleanTags(routing.Ignore);
        if (ignore.Count > 0)
            provider["ignore"] = new JsonArray(ignore.Select(tag => (JsonNode)tag).ToArray());

        if (!routing.AllowFallbacks)
            provider["allow_fallbacks"] = false;

        if (!string.IsNullOrWhiteSpace(routing.Country))
            provider["country"] = routing.Country.Trim().ToLowerInvariant();

        return provider;
    }

    private static List<string> CleanTags(List<string> tags)
    {
        return tags
            .Select(tag => tag.Trim())
            .Where(tag => tag.Length > 0)
            .ToList();
    }

    private static readonly string[] ReasoningDetailTextProperties =
    {
        "text", "summary", "content", "reasoning"
    };

    private readonly record struct ToolCallDelta(int Index, string? Id, string? Name, string? Arguments);

    private readonly record struct ChunkInfo(
        string? Content,
        string? Reasoning,
        IReadOnlyList<ToolCallDelta>? ToolCalls,
        string? Id,
        decimal? CostRub);

    private static ChunkInfo TryParseChunk(string data)
    {
        try
        {
            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return default;

            var id = TryGetString(root, "id");
            var costRub = TryExtractUsageCost(root);

            if (!root.TryGetProperty("choices", out var choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
            {
                return new ChunkInfo(null, null, null, id, costRub);
            }

            var first = choices[0];
            if (first.ValueKind != JsonValueKind.Object
                || !first.TryGetProperty("delta", out var delta)
                || delta.ValueKind != JsonValueKind.Object)
            {
                return new ChunkInfo(null, null, null, id, costRub);
            }

            var content = TryGetString(delta, "content");

            var reasoning = TryGetString(delta, "reasoning_content");
            if (string.IsNullOrEmpty(reasoning))
                reasoning = TryGetString(delta, "reasoning");
            if (string.IsNullOrEmpty(reasoning))
                reasoning = TryExtractReasoningDetails(delta);

            var toolCalls = TryExtractToolCallDeltas(delta);
            return new ChunkInfo(content, reasoning, toolCalls, id, costRub);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static decimal? TryExtractUsageCost(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
            return null;

        return TryReadDecimal(usage, "cost") ?? TryReadDecimal(usage, "total_cost");
    }

    private static decimal? TryReadDecimal(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
            return number;
        if (value.ValueKind == JsonValueKind.String
            && decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return null;
    }

    private static async Task<decimal?> TryFetchGenerationCostAsync(
        LlmSettings settings,
        string generationId,
        CancellationToken ct)
    {
        var normalized = (settings.BaseUrl ?? LlmSettings.DefaultBaseUrl).Trim().TrimEnd('/');
        var url = normalized + "/generation?id=" + Uri.EscapeDataString(generationId);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));

            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;

            var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                var nested = TryReadDecimal(data, "total_cost");
                if (nested is not null) return nested;
            }

            return TryReadDecimal(root, "total_cost");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException
                                   or TaskCanceledException
                                   or OperationCanceledException
                                   or JsonException
                                   or IOException)
        {
            return null;
        }
    }

    private static List<ToolCallDelta> TryExtractToolCallDeltas(JsonElement delta)
    {
        var result = new List<ToolCallDelta>();
        if (!delta.TryGetProperty("tool_calls", out var toolCalls)
            || toolCalls.ValueKind != JsonValueKind.Array)
            return result;

        var position = 0;
        foreach (var item in toolCalls.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                position++;
                continue;
            }

            var index = position;
            if (item.TryGetProperty("index", out var indexElement)
                && indexElement.ValueKind == JsonValueKind.Number
                && indexElement.TryGetInt32(out var parsedIndex))
            {
                index = parsedIndex;
            }

            var id = TryGetString(item, "id");
            string? name = null;
            string? arguments = null;
            if (item.TryGetProperty("function", out var function)
                && function.ValueKind == JsonValueKind.Object)
            {
                name = TryGetString(function, "name");
                arguments = TryGetString(function, "arguments");
            }

            result.Add(new ToolCallDelta(index, id, name, arguments));
            position++;
        }

        return result;
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value)) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static string? TryExtractReasoningDetails(JsonElement delta)
    {
        if (!delta.TryGetProperty("reasoning_details", out var details)) return null;

        if (details.ValueKind == JsonValueKind.String)
            return details.GetString();

        if (details.ValueKind != JsonValueKind.Array) return null;

        var builder = new StringBuilder();
        foreach (var item in details.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                builder.Append(item.GetString());
                continue;
            }

            if (item.ValueKind != JsonValueKind.Object) continue;

            foreach (var propertyName in ReasoningDetailTextProperties)
            {
                var text = TryGetString(item, propertyName);
                if (string.IsNullOrEmpty(text)) continue;

                builder.Append(text);
                break;
            }
        }

        return builder.Length > 0 ? builder.ToString() : null;
    }

    private static string BuildErrorMessage(int statusCode, string body)
    {
        var details = TryExtractErrorMessage(body);

        var message = statusCode switch
        {
            400 => Loc.T("transport.error.http_400"),
            401 => Loc.T("transport.error.http_401"),
            402 => Loc.T("transport.error.http_402"),
            404 => Loc.T("transport.error.http_404"),
            429 => Loc.T("transport.error.http_429"),
            502 => Loc.T("transport.error.http_502"),
            503 => Loc.T("transport.error.http_503"),
            _ => Loc.F("transport.error.http_generic", statusCode)
        };

        return string.IsNullOrWhiteSpace(details) ? message : $"{message} {details}";
    }

    private static string? TryExtractErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            if (root.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.String) return error.GetString();
                if (error.ValueKind == JsonValueKind.Object
                    && error.TryGetProperty("message", out var nestedMessage)
                    && nestedMessage.ValueKind == JsonValueKind.String)
                {
                    return nestedMessage.GetString();
                }
            }

            if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
                return message.GetString();
        }
        catch (JsonException)
        {
            // тело не JSON — вернём как есть, если оно короткое
        }

        var trimmed = body.Trim();
        return trimmed.Length <= 300 ? trimmed : null;
    }
}
