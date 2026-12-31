using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Yuri.Localization;
using Yuri.Models;

namespace Yuri.Services;

public sealed class RouterAiModelsService
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    public async Task<EndpointsResult> GetEndpointsAsync(
        string baseUrl,
        string modelId,
        CancellationToken ct = default)
    {
        var trimmedModelId = modelId.Trim().Trim('/');
        if (string.IsNullOrEmpty(trimmedModelId))
            return new EndpointsResult { Error = Loc.T("router.error.model_id_required") };

        var slashIndex = trimmedModelId.IndexOf('/');
        if (slashIndex <= 0 || slashIndex == trimmedModelId.Length - 1)
        {
            return new EndpointsResult
            {
                Error = Loc.T("router.error.model_format")
            };
        }

        if (!TryBuildUri(baseUrl, $"models/{trimmedModelId}/endpoints", out var uri))
            return new EndpointsResult { Error = Loc.T("router.error.invalid_base_url") };

        try
        {
            using var response = await Http.GetAsync(uri, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new EndpointsResult { Error = Loc.F("router.error.server_status", (int)response.StatusCode) };

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            var endpoints = ParseEndpoints(document.RootElement);
            return new EndpointsResult { Endpoints = endpoints };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or UriFormatException)
        {
            return new EndpointsResult { Error = Loc.F("router.error.load_providers_failed", ex.Message) };
        }
    }

    public async Task<(bool Ok, string Message)> CheckApiKeyAsync(
        string baseUrl,
        string apiKey,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return (false, Loc.T("router.error.api_key_missing"));

        if (!TryBuildUri(baseUrl, "models", out var uri))
            return (false, Loc.T("router.error.invalid_base_url"));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
            using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
                return (true, Loc.T("router.status.key_accepted"));

            return response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => (false, Loc.T("router.error.unauthorized")),
                HttpStatusCode.Forbidden => (false, Loc.T("router.error.forbidden")),
                HttpStatusCode.PaymentRequired => (false, Loc.T("router.error.payment_required")),
                HttpStatusCode.TooManyRequests => (false, Loc.T("router.error.rate_limit")),
                _ => (false, Loc.F("router.error.server_status", (int)response.StatusCode))
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, Loc.F("router.error.network", ex.Message));
        }
    }

    private static bool TryBuildUri(string baseUrl, string relative, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(baseUrl)) return false;

        var normalized = baseUrl.Trim().TrimEnd('/') + "/" + relative;
        return Uri.TryCreate(normalized, UriKind.Absolute, out uri!);
    }

    private static IReadOnlyList<ModelEndpointInfo> ParseEndpoints(JsonElement root)
    {
        var endpointsElement = FindEndpointsArray(root);
        if (endpointsElement is null) return Array.Empty<ModelEndpointInfo>();

        var list = new List<ModelEndpointInfo>();
        foreach (var element in endpointsElement.Value.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object) continue;

            list.Add(new ModelEndpointInfo
            {
                Tag = ReadString(element, "tag") ?? "",
                ProviderName = ReadString(element, "provider_name") ?? "",
                Countries = ReadStringArray(element, "countries"),
                Quantization = ReadString(element, "quantization") ?? "",
                ContextLength = ReadInt(element, "context_length"),
                PromptPrice = ReadPricing(element, "prompt"),
                CompletionPrice = ReadPricing(element, "completion")
            });
        }

        return list;
    }

    private static JsonElement? FindEndpointsArray(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array) return root;

        if (root.ValueKind == JsonValueKind.Object)
        {
            if (TryGetPropertyIgnoreCase(root, "endpoints", out var endpoints)
                && endpoints.ValueKind == JsonValueKind.Array)
            {
                return endpoints;
            }

            if (TryGetPropertyIgnoreCase(root, "data", out var data))
            {
                if (data.ValueKind == JsonValueKind.Array) return data;
                if (data.ValueKind == JsonValueKind.Object
                    && TryGetPropertyIgnoreCase(data, "endpoints", out var nested)
                    && nested.ValueKind == JsonValueKind.Array)
                {
                    return nested;
                }
            }
        }

        return null;
    }

    private static string ReadPricing(JsonElement element, string key)
    {
        if (!TryGetPropertyIgnoreCase(element, "pricing", out var pricing)) return "";
        if (pricing.ValueKind != JsonValueKind.Object) return "";

        return ReadScalarString(pricing, key) ?? "";
    }

    private static string? ReadString(JsonElement element, string name)
    {
        return TryGetPropertyIgnoreCase(element, name, out var value)
            ? ReadScalarString(value)
            : null;
    }

    private static string? ReadScalarString(JsonElement element, string name)
    {
        return TryGetPropertyIgnoreCase(element, name, out var value)
            ? ReadScalarString(value)
            : null;
    }

    private static string? ReadScalarString(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    private static int? ReadInt(JsonElement element, string name)
    {
        if (!TryGetPropertyIgnoreCase(element, name, out var value)) return null;

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
            return number;

        if (value.ValueKind == JsonValueKind.String
            && int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement element, string name)
    {
        if (!TryGetPropertyIgnoreCase(element, name, out var value)) return Array.Empty<string>();

        if (value.ValueKind == JsonValueKind.String)
        {
            var single = value.GetString();
            return string.IsNullOrWhiteSpace(single) ? Array.Empty<string>() : new[] { single };
        }

        if (value.ValueKind != JsonValueKind.Array) return Array.Empty<string>();

        return value.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString() ?? "")
            .Where(item => item.Length > 0)
            .ToArray();
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty(name, out value)) return true;

            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }
}
