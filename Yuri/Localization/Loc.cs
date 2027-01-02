using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace Yuri.Localization;

public static class Loc
{
    public const string EnglishCode = "en";
    public const string RussianCode = "ru";
    public const string DefaultCode = EnglishCode;

    private static readonly Dictionary<string, string> English = Load(EnglishCode);
    private static readonly Dictionary<string, string> Russian = Load(RussianCode);
    private static Dictionary<string, string> _current = English;

    public static string CurrentCode { get; private set; } = EnglishCode;

    public static void SetLanguage(string? code)
    {
        CurrentCode = NormalizeCode(code);
        _current = CurrentCode == RussianCode ? Russian : English;
    }

    public static string NormalizeCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return DefaultCode;

        var trimmed = code.Trim();
        if (trimmed.Equals(RussianCode, StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("russian", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("русский", StringComparison.OrdinalIgnoreCase))
        {
            return RussianCode;
        }

        return EnglishCode;
    }

    public static string T(string key)
    {
        if (_current.TryGetValue(key, out var value))
            return value;

        if (English.TryGetValue(key, out value))
            return value;

        return key;
    }

    public static string F(string key, params object?[] args)
    {
        return string.Format(CultureInfo.InvariantCulture, T(key), args);
    }

    /// <summary>
    /// Возвращает строку с числом в правильной форме: ключи <c>{baseKey}.one/.few/.many</c>
    /// (для английского — <c>.one/.other</c>).
    /// </summary>
    public static string Plural(string baseKey, int count)
    {
        var suffix = CurrentCode == RussianCode ? RussianPluralSuffix(count) : (count == 1 ? "one" : "other");
        return F($"{baseKey}.{suffix}", count);
    }

    private static string RussianPluralSuffix(int count)
    {
        var absolute = count < 0 ? -count : count;
        var mod100 = absolute % 100;
        if (mod100 is >= 11 and <= 19) return "many";

        return (absolute % 10) switch
        {
            1 => "one",
            2 or 3 or 4 => "few",
            _ => "many"
        };
    }

    private static Dictionary<string, string> Load(string code)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = $"Yuri.Localization.{code}.json";

        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
            return new Dictionary<string, string>(StringComparer.Ordinal);

        try
        {
            var strings = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
            return strings is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(strings, StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }
}
