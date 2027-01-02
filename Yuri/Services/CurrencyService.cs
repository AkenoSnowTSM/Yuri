using System;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Yuri.Storage;

namespace Yuri.Services;

public enum CurrencyCode
{
    Rub,
    Usd,
    Eur
}

public readonly record struct CurrencyRates(
    decimal RubPerUsd,
    decimal RubPerEur,
    DateTime FetchedAtUtc,
    bool IsFallback)
{
    // Запасной курс используется только если нет кэша и не удалось получить курс из сети.
    public static CurrencyRates Fallback { get; } = new(85m, 95m, DateTime.MinValue, true);
}

public static class CurrencySettings
{
    public const string Rub = "rub";
    public const string Usd = "usd";
    public const string Eur = "eur";

    public static string Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return Rub;

        var trimmed = code.Trim();
        if (trimmed.Equals(Usd, StringComparison.OrdinalIgnoreCase))
            return Usd;
        if (trimmed.Equals(Eur, StringComparison.OrdinalIgnoreCase))
            return Eur;
        return Rub;
    }

    public static CurrencyCode ToCode(string? code)
    {
        return Normalize(code) switch
        {
            Usd => CurrencyCode.Usd,
            Eur => CurrencyCode.Eur,
            _ => CurrencyCode.Rub
        };
    }
}

public static class CurrencyFormatter
{
    public static decimal ConvertFromRub(decimal costRub, CurrencyCode currency, CurrencyRates rates)
    {
        return currency switch
        {
            CurrencyCode.Usd => rates.RubPerUsd > 0m ? costRub / rates.RubPerUsd : costRub,
            CurrencyCode.Eur => rates.RubPerEur > 0m ? costRub / rates.RubPerEur : costRub,
            _ => costRub
        };
    }

    public static string Format(decimal costRub, CurrencyCode currency, CurrencyRates rates)
    {
        var value = ConvertFromRub(costRub, currency, rates);
        if (value < 0m) value = 0m;

        var number = FormatNumber(value);
        return currency switch
        {
            CurrencyCode.Usd => "$" + number,
            CurrencyCode.Eur => "€" + number,
            _ => number + " ₽"
        };
    }

    private static string FormatNumber(decimal value)
    {
        if (value >= 100m)
            return value.ToString("0.#", CultureInfo.InvariantCulture);
        if (value >= 0.01m)
            return value.ToString("0.00", CultureInfo.InvariantCulture);
        if (value > 0m)
            return value.ToString("0.0000", CultureInfo.InvariantCulture);
        return "0.00";
    }
}

/// <summary>
/// Курсы валют для отображения стоимости. Стоимость в чатах хранится в рублях (как отдаёт RouterAI),
/// поэтому конвертация выполняется только при отображении.
/// </summary>
public sealed class CurrencyRateService
{
    private const string CacheFileName = "currency_rates.json";
    private const string CbrRatesUrl = "https://www.cbr-xml-daily.ru/daily_json.js";
    private const string ErApiRatesUrl = "https://open.er-api.com/v6/latest/RUB";
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(12);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(1);

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    private readonly string _cachePath;
    private int _refreshInFlight;
    private DateTime _lastAttemptUtc = DateTime.MinValue;

    public CurrencyRateService(string? cachePath = null)
    {
        _cachePath = cachePath ?? Path.Combine(AppPaths.DataDirectory, CacheFileName);
        Rates = CurrencyRates.Fallback;
        LoadCache();
    }

    public CurrencyRates Rates { get; private set; }

    public bool IsStale => (Rates.IsFallback || DateTime.UtcNow - Rates.FetchedAtUtc > CacheLifetime)
                           && DateTime.UtcNow - _lastAttemptUtc > RetryInterval;

    public event Action? RatesChanged;

    public void RefreshIfStale()
    {
        if (!IsStale) return;
        _ = RefreshAsync();
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _refreshInFlight, 1) == 1)
            return;

        try
        {
            _lastAttemptUtc = DateTime.UtcNow;
            var fetched = await TryFetchAsync(ct).ConfigureAwait(false);
            if (fetched is null) return;

            Rates = fetched.Value;
            SaveCache(Rates);
            RatesChanged?.Invoke();
        }
        finally
        {
            Interlocked.Exchange(ref _refreshInFlight, 0);
        }
    }

    private static async Task<CurrencyRates?> TryFetchAsync(CancellationToken ct)
    {
        try
        {
            var cbr = await TryFetchFromCbrAsync(ct).ConfigureAwait(false);
            if (cbr is not null) return cbr;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException
                                   or TaskCanceledException
                                   or JsonException
                                   or IOException)
        {
            // Пробуем запасной источник курсов.
        }

        try
        {
            return await TryFetchFromErApiAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException
                                   or TaskCanceledException
                                   or JsonException
                                   or IOException)
        {
            return null;
        }
    }

    private static async Task<CurrencyRates?> TryFetchFromCbrAsync(CancellationToken ct)
    {
        using var response = await Http.GetAsync(CbrRatesUrl, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;

        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("Valute", out var valute)
            || valute.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var usd = ReadCbrRate(valute, "USD");
        var eur = ReadCbrRate(valute, "EUR");
        if (usd is null or <= 0m || eur is null or <= 0m)
            return null;

        return new CurrencyRates(usd.Value, eur.Value, DateTime.UtcNow, IsFallback: false);
    }

    private static decimal? ReadCbrRate(JsonElement valute, string code)
    {
        if (!valute.TryGetProperty(code, out var entry) || entry.ValueKind != JsonValueKind.Object)
            return null;

        var value = ReadDecimal(entry, "Value");
        var nominal = ReadDecimal(entry, "Nominal");
        if (value is null or <= 0m) return null;
        if (nominal is null or <= 0m) nominal = 1m;

        return value.Value / nominal.Value;
    }

    private static async Task<CurrencyRates?> TryFetchFromErApiAsync(CancellationToken ct)
    {
        using var response = await Http.GetAsync(ErApiRatesUrl, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;

        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("rates", out var rates)
            || rates.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var usd = ReadDecimal(rates, "USD");
        var eur = ReadDecimal(rates, "EUR");
        if (usd is null or <= 0m || eur is null or <= 0m)
            return null;

        return new CurrencyRates(1m / usd.Value, 1m / eur.Value, DateTime.UtcNow, IsFallback: false);
    }

    private static decimal? ReadDecimal(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
            return number;
        if (value.ValueKind == JsonValueKind.String
            && decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private void LoadCache()
    {
        try
        {
            if (!File.Exists(_cachePath)) return;

            var json = File.ReadAllText(_cachePath);
            var dto = JsonSerializer.Deserialize<RatesCacheDto>(json, JsonStorage.Options);
            if (dto is null || dto.RubPerUsd <= 0m || dto.RubPerEur <= 0m) return;

            Rates = new CurrencyRates(dto.RubPerUsd, dto.RubPerEur, dto.FetchedAtUtc, IsFallback: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Rates = CurrencyRates.Fallback;
        }
    }

    private void SaveCache(CurrencyRates rates)
    {
        try
        {
            var dto = new RatesCacheDto
            {
                RubPerUsd = rates.RubPerUsd,
                RubPerEur = rates.RubPerEur,
                FetchedAtUtc = rates.FetchedAtUtc
            };
            AtomicFile.WriteAllText(_cachePath, JsonSerializer.Serialize(dto, JsonStorage.Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Кэш курсов не критичен — при следующем запуске курс запросится снова.
        }
    }

    private sealed class RatesCacheDto
    {
        public decimal RubPerUsd { get; set; }
        public decimal RubPerEur { get; set; }
        public DateTime FetchedAtUtc { get; set; }
    }
}
