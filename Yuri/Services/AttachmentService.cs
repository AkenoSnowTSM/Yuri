using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Yuri.Localization;
using Yuri.Models;

namespace Yuri.Services;

public readonly record struct AttachmentLoadResult(Attachment? Attachment, string? Error);

public static class AttachmentService
{
    public const long MaxImageBytes = 20 * 1024 * 1024;
    public const long MaxTextBytes = 2 * 1024 * 1024;
    public const long MaxMentionTextBytes = 64 * 1024;
    public const long MaxMentionTotalTextBytes = 128 * 1024;
    public const int MaxAttachments = 10;

    private static readonly Dictionary<string, string> ImageMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif"
    };

    public static readonly string[] ImagePatterns =
    {
        "*.png", "*.jpg", "*.jpeg", "*.webp", "*.gif"
    };

    public static readonly string[] TextPatterns =
    {
        "*.txt", "*.md", "*.markdown", "*.cs", "*.json", "*.py", "*.xml", "*.csv", "*.log",
        "*.js", "*.jsx", "*.ts", "*.tsx", "*.html", "*.htm", "*.css", "*.scss", "*.yml", "*.yaml",
        "*.toml", "*.ini", "*.cfg", "*.conf", "*.sql", "*.sh", "*.bat", "*.cmd", "*.ps1",
        "*.java", "*.c", "*.h", "*.cpp", "*.hpp", "*.go", "*.rs", "*.php", "*.rb", "*.kt",
        "*.swift", "*.vue", "*.svelte", "*.csproj", "*.sln", "*.slnx", "*.props", "*.targets"
    };

    public static bool IsImageExtension(string fileName)
    {
        return ImageMimeTypes.ContainsKey(Path.GetExtension(fileName));
    }

    public static bool TryGetImageMimeType(string fileName, out string mimeType)
    {
        return ImageMimeTypes.TryGetValue(Path.GetExtension(fileName), out mimeType!);
    }

    public static bool LooksLikeImage(byte[] data, string extension)
    {
        if (data.Length < 4) return false;

        return extension.ToLowerInvariant() switch
        {
            ".png" => data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47,
            ".jpg" or ".jpeg" => data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF,
            ".gif" => data[0] == 'G' && data[1] == 'I' && data[2] == 'F' && data[3] == '8',
            ".webp" => data.Length >= 12
                        && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F'
                        && data[8] == 'W' && data[9] == 'E' && data[10] == 'B' && data[11] == 'P',
            _ => false
        };
    }

    public static async Task<AttachmentLoadResult> LoadFileAsync(
        IStorageFile file,
        CancellationToken ct = default)
    {
        var fileName = string.IsNullOrWhiteSpace(file.Name) ? "file" : file.Name.Trim();
        var extension = Path.GetExtension(fileName);
        var isImage = ImageMimeTypes.TryGetValue(extension, out var imageMime);
        var limit = isImage ? MaxImageBytes : MaxTextBytes;

        try
        {
            await using var stream = await file.OpenReadAsync();
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            long total = 0;

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var read = await stream.ReadAsync(chunk, ct);
                if (read == 0) break;

                total += read;
                if (total > limit)
                {
                    var maxLabel = isImage
                        ? Loc.T("attachment.max_size_image")
                        : Loc.T("attachment.max_size_text");
                    return new AttachmentLoadResult(
                        null,
                        Loc.F("attachment.error.too_large", fileName, maxLabel));
                }

                buffer.Write(chunk, 0, read);
            }

            var data = buffer.ToArray();
            if (data.Length == 0)
                return new AttachmentLoadResult(null, Loc.F("attachment.error.empty", fileName));

            if (isImage)
            {
                if (!LooksLikeImage(data, extension))
                    return new AttachmentLoadResult(null, Loc.F("attachment.error.invalid_image", fileName));

                return new AttachmentLoadResult(
                    new Attachment
                    {
                        Kind = AttachmentKind.Image,
                        FileName = fileName,
                        MimeType = imageMime!,
                        Size = data.LongLength,
                        Data = data
                    },
                    null);
            }

            var text = Attachment.DecodeText(data);
            if (text is null)
            {
                return new AttachmentLoadResult(
                    null,
                    Loc.F("attachment.error.unsupported", fileName));
            }

            return new AttachmentLoadResult(
                new Attachment
                {
                    Kind = AttachmentKind.Text,
                    FileName = fileName,
                    MimeType = "text/plain",
                    Size = data.LongLength,
                    Data = data
                },
                null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new AttachmentLoadResult(null, Loc.F("attachment.error.read_failed", fileName, ex.Message));
        }
    }

    public static Attachment CreateFromBitmap(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, new PngBitmapEncoderOptions());
        var data = stream.ToArray();

        return new Attachment
        {
            Kind = AttachmentKind.Image,
            FileName = $"screenshot-{DateTime.Now:yyyyMMdd-HHmmssfff}.png",
            MimeType = "image/png",
            Size = data.LongLength,
            Data = data
        };
    }

    public static bool HasImages(Message message)
    {
        return message.Attachments.Any(attachment => attachment.IsImage);
    }

    public static string BuildUserText(Message message)
    {
        if (message.Attachments.Count == 0 && message.References.Count == 0) return message.Content;

        var builder = new StringBuilder(message.Content);
        var textAttachments = message.Attachments.Where(attachment => !attachment.IsImage).ToList();
        foreach (var attachment in textAttachments)
        {
            var content = attachment.GetText();
            var fence = BuildFence(content);
            var language = GetLanguage(attachment.FileName);

            AppendBlockSeparator(builder);
            builder.Append(Loc.F("attachment.user_text_prefix", attachment.FileName));
            builder.Append(fence).Append(language).Append('\n');
            builder.Append(content);
            if (content.Length > 0 && content[^1] != '\n') builder.Append('\n');
            builder.Append(fence);
        }

        AppendReferenceContext(builder, message);
        return builder.ToString();
    }

    public static int EstimateContentLength(Message message)
    {
        var length = message.Content.Length;
        foreach (var attachment in message.Attachments)
            length += EstimateAttachmentLength(attachment);

        length += EstimateReferencesLength(message);
        return length;
    }

    public static int EstimateReferencesLength(Message message)
    {
        if (message.References.Count == 0) return 0;

        var length = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in message.References)
        {
            if (string.IsNullOrWhiteSpace(reference.Path)) continue;
            if (!string.IsNullOrWhiteSpace(reference.Mention)
                && !message.Content.Contains(reference.Mention, StringComparison.OrdinalIgnoreCase))
                continue;

            var path = reference.Path.Trim();
            if (!seen.Add(path)) continue;

            length += path.Length + 80;
            try
            {
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 0 && info.Length <= MaxMentionTextBytes)
                    length += (int)info.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Only path metadata is counted when file information is unavailable.
            }
        }

        return length;
    }

    private static void AppendReferenceContext(StringBuilder builder, Message message)
    {
        if (message.References.Count == 0) return;

        var entries = new List<(MessageReference Reference, string Path)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in message.References)
        {
            if (string.IsNullOrWhiteSpace(reference.Path)) continue;
            if (!string.IsNullOrWhiteSpace(reference.Mention)
                && !message.Content.Contains(reference.Mention, StringComparison.OrdinalIgnoreCase))
                continue;

            var path = reference.Path.Trim();
            if (seen.Add(path))
                entries.Add((reference, path));
        }

        if (entries.Count == 0) return;

        AppendBlockSeparator(builder);
        builder.Append(Loc.T("mention.context_header"));

        long totalTextBytes = 0;
        foreach (var (reference, path) in entries)
        {
            builder.Append('\n');
            if (Directory.Exists(path))
            {
                builder.Append(Loc.F("mention.context_directory", path));
                continue;
            }

            if (!File.Exists(path))
            {
                builder.Append(Loc.F("mention.context_missing", path));
                continue;
            }

            FileInfo info;
            try
            {
                info = new FileInfo(path);
                builder.Append(Loc.F("mention.context_file", path, FormatFileSize(info.Length)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                builder.Append(Loc.F("mention.context_file", path, FormatFileSize(0)));
                continue;
            }

            if (info.Length <= 0
                || info.Length > MaxMentionTextBytes
                || totalTextBytes >= MaxMentionTotalTextBytes)
                continue;

            try
            {
                var data = File.ReadAllBytes(path);
                var content = Attachment.DecodeText(data);
                if (content is null) continue;

                totalTextBytes += data.Length;
                var fence = BuildFence(content);
                var language = GetLanguage(path);
                builder.Append('\n');
                builder.Append(Loc.F("mention.file_content_prefix", path));
                builder.Append('\n').Append(fence).Append(language).Append('\n');
                builder.Append(content);
                if (content.Length > 0 && content[^1] != '\n') builder.Append('\n');
                builder.Append(fence);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // File metadata is already included; content is optional.
            }
        }
    }

    private static void AppendBlockSeparator(StringBuilder builder)
    {
        if (builder.Length == 0) return;
        if (builder[^1] != '\n') builder.Append('\n');
        builder.Append('\n');
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024)
            return Loc.F("attachment.size_b", bytes);
        if (bytes < 1024 * 1024)
            return Loc.F("attachment.size_kb", bytes / 1024.0);
        return Loc.F("attachment.size_mb", bytes / (1024.0 * 1024.0));
    }

    public static int EstimateAttachmentLength(Attachment attachment)
    {
        return attachment.IsImage ? 4000 : attachment.Data.Length;
    }

    public static bool IsVisionUnsupportedError(int statusCode, string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return false;

        var lower = body.ToLowerInvariant();
        if (!lower.Contains("image") && !lower.Contains("vision") && !lower.Contains("multimodal"))
            return false;

        return lower.Contains("not support")
               || lower.Contains("unsupported")
               || lower.Contains("does not support")
               || lower.Contains("doesn't support")
               || lower.Contains("no support")
               || lower.Contains("invalid")
               || lower.Contains("unknown")
               || lower.Contains("cannot")
               || lower.Contains("expected a string")
               || lower.Contains("image_url");
    }

    private static string BuildFence(string content)
    {
        var longestRun = 0;
        var currentRun = 0;
        foreach (var ch in content)
        {
            if (ch == '`')
            {
                currentRun++;
                if (currentRun > longestRun) longestRun = currentRun;
            }
            else
            {
                currentRun = 0;
            }
        }

        var length = Math.Max(3, longestRun + 1);
        return new string('`', length);
    }

    private static string GetLanguage(string fileName)
    {
        return Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".cs" => "csharp",
            ".csproj" or ".props" or ".targets" or ".xml" => "xml",
            ".json" => "json",
            ".py" => "python",
            ".js" => "javascript",
            ".jsx" => "jsx",
            ".ts" => "typescript",
            ".tsx" => "tsx",
            ".html" or ".htm" => "html",
            ".css" => "css",
            ".scss" => "scss",
            ".md" or ".markdown" => "markdown",
            ".yml" or ".yaml" => "yaml",
            ".toml" => "toml",
            ".ini" or ".cfg" or ".conf" => "ini",
            ".sql" => "sql",
            ".sh" => "bash",
            ".ps1" => "powershell",
            ".bat" or ".cmd" => "batch",
            ".java" => "java",
            ".c" or ".h" => "c",
            ".cpp" or ".hpp" => "cpp",
            ".go" => "go",
            ".rs" => "rust",
            ".php" => "php",
            ".rb" => "ruby",
            ".kt" => "kotlin",
            ".swift" => "swift",
            ".vue" => "vue",
            ".svelte" => "svelte",
            ".csv" => "csv",
            ".log" or ".txt" => "text",
            _ => ""
        };
    }
}
