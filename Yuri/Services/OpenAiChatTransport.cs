using System;
using System.Collections.Generic;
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

    public async IAsyncEnumerable<ChatStreamChunk> SendAsync(
        IReadOnlyList<Message> history,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var settings = _settingsProvider();
        var profile = settings.GetActiveProfile();

        if (profile is null)
            throw new ChatTransportException("Профиль модели не выбран. Откройте Настройки → API и модели.");

        if (string.IsNullOrWhiteSpace(settings.ApiKey))
            throw new ChatTransportException("API-ключ не задан. Откройте Настройки → API и модели и укажите ключ.");

        if (string.IsNullOrWhiteSpace(profile.ModelId))
            throw new ChatTransportException("Model ID не задан. Откройте Настройки → API и модели.");

        var uri = BuildCompletionsUri(settings.BaseUrl);
        var payload = BuildRequestBody(profile, history);

        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var statusCode = (int)response.StatusCode;
            var errorBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var hasImages = history.Any(AttachmentService.HasImages);
            if (hasImages && AttachmentService.IsVisionUnsupportedError(statusCode, errorBody))
            {
                throw new ChatTransportException(
                    "Модель не поддерживает изображения (Vision). Включите поддержку в настройках профиля " +
                    "или уберите изображения из сообщения.",
                    statusCode,
                    isVisionUnsupported: true);
            }

            throw new ChatTransportException(BuildErrorMessage(statusCode, errorBody), statusCode);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null) break;

            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            var data = line["data:".Length..].Trim();
            if (data.Length == 0) continue;
            if (data == "[DONE]") break;

            var delta = TryExtractDelta(data);
            if (!string.IsNullOrEmpty(delta.Reasoning))
                yield return ChatStreamChunk.FromReasoning(delta.Reasoning);
            if (!string.IsNullOrEmpty(delta.Content))
                yield return ChatStreamChunk.FromContent(delta.Content);
        }
    }

    private static Uri BuildCompletionsUri(string baseUrl)
    {
        var normalized = (baseUrl ?? LlmSettings.DefaultBaseUrl).Trim().TrimEnd('/');
        if (!Uri.TryCreate(normalized + "/chat/completions", UriKind.Absolute, out var uri))
            throw new ChatTransportException("Некорректный Base URL в настройках.");

        return uri;
    }

    private static JsonObject BuildRequestBody(ModelProfile profile, IReadOnlyList<Message> history)
    {
        var messages = new JsonArray();

        if (!string.IsNullOrWhiteSpace(profile.SystemPrompt))
        {
            messages.Add(new JsonObject
            {
                ["role"] = "system",
                ["content"] = profile.SystemPrompt
            });
        }

        foreach (var message in SelectHistory(history, profile))
        {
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

        return body;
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
            .Where(message => !string.IsNullOrWhiteSpace(message.Content) || message.Attachments.Count > 0)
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

    private static (string? Content, string? Reasoning) TryExtractDelta(string data)
    {
        try
        {
            using var document = JsonDocument.Parse(data);
            if (!document.RootElement.TryGetProperty("choices", out var choices)) return (null, null);
            if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0) return (null, null);

            var first = choices[0];
            if (!first.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object)
                return (null, null);

            var content = TryGetString(delta, "content");

            var reasoning = TryGetString(delta, "reasoning_content");
            if (string.IsNullOrEmpty(reasoning))
                reasoning = TryGetString(delta, "reasoning");
            if (string.IsNullOrEmpty(reasoning))
                reasoning = TryExtractReasoningDetails(delta);

            return (content, reasoning);
        }
        catch (JsonException)
        {
            return (null, null);
        }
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
            400 => "400: Неверные параметры запроса.",
            401 => "401: Неверный API-ключ. Проверьте ключ в Настройках.",
            402 => "402: Недостаточно средств на балансе.",
            404 => "404: Нет подходящего провайдера под фильтры или модель не найдена.",
            429 => "429: Превышен лимит запросов (rate limit). Попробуйте позже.",
            502 => "502: Провайдер недоступен. Попробуйте позже или выберите другого провайдера.",
            503 => "503: Провайдер недоступен. Попробуйте позже или выберите другого провайдера.",
            _ => $"{statusCode}: Ошибка сервера."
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
