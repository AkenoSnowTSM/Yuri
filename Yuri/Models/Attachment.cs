using System;
using System.IO;
using System.Text;
using Yuri.Localization;

namespace Yuri.Models;

public enum AttachmentKind
{
    Image,
    Text
}

public class Attachment
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public long Id { get; set; }
    public AttachmentKind Kind { get; set; }
    public string FileName { get; set; } = "";
    public string MimeType { get; set; } = "application/octet-stream";
    public long Size { get; set; }
    public byte[] Data { get; set; } = Array.Empty<byte>();

    public bool IsImage => Kind == AttachmentKind.Image;

    public string DataUrl => $"data:{MimeType};base64,{Convert.ToBase64String(Data)}";

    public string SizeDisplay
    {
        get
        {
            if (Size < 1024) return Loc.F("attachment.size_b", Size);
            if (Size < 1024 * 1024) return Loc.F("attachment.size_kb", Size / 1024.0);
            return Loc.F("attachment.size_mb", Size / (1024.0 * 1024.0));
        }
    }

    public string GetText()
    {
        if (Data.Length == 0) return "";
        return DecodeText(Data) ?? StrictUtf8.GetString(Data);
    }

    public static string? DecodeText(byte[] data)
    {
        if (data.Length == 0) return "";

        try
        {
            if (data.Length >= 2)
            {
                if (data[0] == 0xFF && data[1] == 0xFE)
                    return Encoding.Unicode.GetString(data, 2, data.Length - 2);
                if (data[0] == 0xFE && data[1] == 0xFF)
                    return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
            }

            var offset = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
            var span = data.AsSpan(offset);
            if (span.IndexOf((byte)0) >= 0) return null;

            return StrictUtf8.GetString(span);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }
}
