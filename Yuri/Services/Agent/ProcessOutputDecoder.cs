using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Yuri.Services.Agent;

internal static class ProcessOutputDecoder
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly UTF8Encoding LenientUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);
    private static readonly Encoding? OemEncoding;
    private static readonly Encoding? AnsiEncoding;

    static ProcessOutputDecoder()
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // Без провайдера кодовых страниц останется только UTF-8.
        }

        OemEncoding = TryGetLegacyEncoding(GetWindowsCodePage(useOem: true));
        AnsiEncoding = TryGetLegacyEncoding(GetWindowsCodePage(useOem: false));
    }

    public static string Decode(byte[] bytes)
    {
        if (bytes.Length == 0)
            return "";

        if (TryDecodeWithBom(bytes, out var bomText))
            return bomText;

        if (TryDecodeUtf16WithoutBom(bytes, out var utf16Text))
            return utf16Text;

        return DecodeLines(bytes);
    }

    private static int GetWindowsCodePage(bool useOem)
    {
        try
        {
            return (int)(useOem ? GetOEMCP() : GetACP());
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            var textInfo = CultureInfo.CurrentCulture.TextInfo;
            return useOem ? textInfo.OEMCodePage : textInfo.ANSICodePage;
        }
    }

    private static Encoding? TryGetLegacyEncoding(int codePage)
    {
        if (codePage <= 0 || codePage == 65001)
            return null;

        try
        {
            return Encoding.GetEncoding(
                codePage,
                EncoderFallback.ReplacementFallback,
                new DecoderReplacementFallback("\uFFFD"));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool TryDecodeWithBom(byte[] bytes, out string text)
    {
        text = "";
        if (bytes.Length >= 4)
        {
            if (bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
            {
                text = Encoding.UTF32.GetString(bytes, 4, bytes.Length - 4);
                return true;
            }

            if (bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
            {
                text = new UTF32Encoding(bigEndian: true, byteOrderMark: true).GetString(bytes, 4, bytes.Length - 4);
                return true;
            }
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            var span = bytes.AsSpan(3);
            text = TryStrictUtf8(span, allowTrimIncompleteTail: true) ?? LenientUtf8.GetString(span);
            return true;
        }

        if (bytes.Length >= 2)
        {
            if (bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                text = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
                return true;
            }

            if (bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                text = Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
                return true;
            }
        }

        return false;
    }

    private static bool TryDecodeUtf16WithoutBom(byte[] bytes, out string text)
    {
        text = "";
        if (bytes.Length < 4)
            return false;

        var evenNulls = 0;
        var oddNulls = 0;
        var nulls = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] != 0) continue;
            nulls++;
            if ((i & 1) == 0) evenNulls++;
            else oddNulls++;
        }

        if (nulls < bytes.Length / 4)
            return false;

        if (oddNulls >= bytes.Length / 8 && oddNulls > evenNulls * 4)
        {
            text = Encoding.Unicode.GetString(bytes);
            return true;
        }

        if (evenNulls >= bytes.Length / 8 && evenNulls > oddNulls * 4)
        {
            text = Encoding.BigEndianUnicode.GetString(bytes);
            return true;
        }

        return false;
    }

    private static string DecodeLines(byte[] bytes)
    {
        var builder = new StringBuilder(bytes.Length);
        var lineStart = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] != (byte)'\n') continue;

            DecodeSegment(bytes.AsSpan(lineStart, i - lineStart + 1), isLastSegment: false, builder);
            lineStart = i + 1;
        }

        if (lineStart < bytes.Length)
            DecodeSegment(bytes.AsSpan(lineStart), isLastSegment: true, builder);

        return builder.ToString();
    }

    private static void DecodeSegment(ReadOnlySpan<byte> segment, bool isLastSegment, StringBuilder builder)
    {
        if (segment.IsEmpty)
            return;

        if (IsAscii(segment))
        {
            builder.Append(Encoding.ASCII.GetString(segment));
            return;
        }

        if (TryStrictUtf8(segment, isLastSegment) is { } utf8)
        {
            builder.Append(utf8);
            return;
        }

        builder.Append(DecodeLegacy(segment));
    }

    private static bool IsAscii(ReadOnlySpan<byte> segment)
    {
        foreach (var value in segment)
        {
            if (value >= 0x80) return false;
        }

        return true;
    }

    private static string? TryStrictUtf8(ReadOnlySpan<byte> segment, bool allowTrimIncompleteTail)
    {
        try
        {
            return StrictUtf8.GetString(segment);
        }
        catch (DecoderFallbackException)
        {
            if (!allowTrimIncompleteTail)
                return null;
        }

        var trim = GetIncompleteUtf8TailLength(segment);
        if (trim <= 0 || trim >= segment.Length)
            return null;

        try
        {
            return StrictUtf8.GetString(segment[..^trim]);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static int GetIncompleteUtf8TailLength(ReadOnlySpan<byte> segment)
    {
        var max = Math.Min(3, segment.Length);
        for (var i = 1; i <= max; i++)
        {
            var value = segment[^i];
            if ((value & 0xC0) == 0x80)
                continue;

            var expected = value switch
            {
                >= 0xC2 and <= 0xDF => 2,
                >= 0xE0 and <= 0xEF => 3,
                >= 0xF0 and <= 0xF4 => 4,
                _ => 0
            };
            if (expected == 0)
                return 0;
            return i < expected ? i : 0;
        }

        return 0;
    }

    private static string DecodeLegacy(ReadOnlySpan<byte> segment)
    {
        if (OemEncoding is null && AnsiEncoding is null)
            return LenientUtf8.GetString(segment);

        if (OemEncoding is null)
            return AnsiEncoding!.GetString(segment);

        if (AnsiEncoding is null || OemEncoding.CodePage == AnsiEncoding.CodePage)
            return OemEncoding.GetString(segment);

        var oemText = OemEncoding.GetString(segment);
        var ansiText = AnsiEncoding.GetString(segment);
        return Score(ansiText) > Score(oemText) ? ansiText : oemText;
    }

    private static int Score(string text)
    {
        var score = 0;
        foreach (var c in text)
        {
            if (c is '\r' or '\n' or '\t')
                continue;
            if (c is >= ' ' and <= '~')
            {
                score++;
                continue;
            }
            if (c is >= 'А' and <= 'я' or 'Ё' or 'ё')
            {
                score += 3;
                continue;
            }
            if (c is >= '\u0400' and <= '\u04FF')
            {
                score -= 2;
                continue;
            }
            if (IsCommonBoxDrawing(c))
            {
                score += 3;
                continue;
            }
            if (c is >= '\u2500' and <= '\u259F')
            {
                score -= 3;
                continue;
            }
            if (c == '\uFFFD' || c < 0x20 || c is >= '\u007F' and <= '\u009F')
            {
                score -= 6;
                continue;
            }
            if (char.IsLetterOrDigit(c))
                score++;
        }

        return score;
    }

    private static bool IsCommonBoxDrawing(char c) =>
        c is '─' or '│' or '┌' or '┐' or '└' or '┘' or '├' or '┤' or '┬' or '┴' or '┼';

    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    [DllImport("kernel32.dll")]
    private static extern uint GetACP();
}
