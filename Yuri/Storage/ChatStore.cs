using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Yuri.Localization;
using Yuri.Models;

namespace Yuri.Storage;

public sealed class ChatStore : IDisposable
{
    private const string ChatFileName = "chat.json";
    private const string AttachmentsFolderName = "attachments";

    public static string DataDirectory => AppPaths.DataDirectory;

    public static string ChatsDirectory => AppPaths.ChatsDirectory;

    private readonly string _chatsDirectory;
    private readonly Dictionary<Guid, ChatLocation> _locations = new();
    private readonly Dictionary<Guid, ChatSession> _chatsById = new();
    private readonly Dictionary<long, MessageEntry> _messagesById = new();
    private readonly Dictionary<Attachment, string> _attachmentPaths = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Attachment> _persistedAttachments = new(ReferenceEqualityComparer.Instance);
    private long _nextMessageId = 1;
    private long _nextAttachmentId = 1;
    private bool _disposed;

    public ChatStore() : this(null, migrateLegacy: true)
    {
    }

    public ChatStore(string? chatsDirectory) : this(chatsDirectory, migrateLegacy: false)
    {
    }

    internal ChatStore(string? chatsDirectory, bool migrateLegacy)
    {
        if (migrateLegacy)
            LegacyDataMigrator.MigrateIfNeeded();

        _chatsDirectory = chatsDirectory ?? AppPaths.ChatsDirectory;
        Directory.CreateDirectory(_chatsDirectory);
    }

    public List<ChatSession> LoadChats()
    {
        ThrowIfDisposed();
        ResetState();

        var candidates = new List<ChatFileCandidate>();

        foreach (var directory in Directory.EnumerateDirectories(_chatsDirectory))
        {
            var chatFile = FindChatFileInDirectory(directory);
            if (chatFile is null) continue;

            candidates.Add(new ChatFileCandidate(
                chatFile,
                IsFolderLayout: true,
                File.GetLastWriteTimeUtc(chatFile)));
        }

        foreach (var file in Directory.EnumerateFiles(_chatsDirectory, "*.json", SearchOption.TopDirectoryOnly))
        {
            candidates.Add(new ChatFileCandidate(
                file,
                IsFolderLayout: false,
                File.GetLastWriteTimeUtc(file)));
        }

        var selected = new Dictionary<Guid, LoadedChat>();
        foreach (var candidate in candidates.OrderBy(candidate => candidate.LastWriteTimeUtc))
        {
            var loaded = TryLoadChat(candidate);
            if (loaded is null) continue;

            if (!selected.TryGetValue(loaded.Chat.Id, out var existing)
                || candidate.LastWriteTimeUtc >= existing.LastWriteTimeUtc)
            {
                selected[loaded.Chat.Id] = loaded;
            }
        }

        var ordered = selected.Values
            .OrderByDescending(loaded => loaded.Chat.UpdatedAt)
            .ThenByDescending(loaded => loaded.Chat.CreatedAt)
            .ThenBy(loaded => loaded.Chat.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        foreach (var loaded in ordered)
            RegisterLoadedChat(loaded);

        return ordered.Select(loaded => loaded.Chat).ToList();
    }

    public void SaveChat(ChatSession chat)
    {
        ThrowIfDisposed();

        var location = GetOrCreateLocation(chat);
        Directory.CreateDirectory(location.Directory);

        var previousMessageIds = _messagesById
            .Where(pair => pair.Value.ChatId == chat.Id)
            .Select(pair => pair.Key)
            .ToList();
        foreach (var messageId in previousMessageIds)
            _messagesById.Remove(messageId);

        var dto = new ChatFileDto
        {
            Id = chat.Id,
            Title = chat.Title,
            IsPinned = chat.IsPinned,
            CreatedAt = chat.CreatedAt,
            UpdatedAt = chat.UpdatedAt == default ? chat.CreatedAt : chat.UpdatedAt,
            Mode = chat.Mode,
            ConfirmationMode = chat.ConfirmationMode,
            ExtraDirectories = chat.ExtraDirectories.ToList(),
            ExtraFiles = chat.ExtraFiles.ToList(),
            ExtraExcludePatterns = chat.ExtraExcludePatterns.ToList(),
            EnabledSkillIds = chat.EnabledSkillIds?.ToList(),
            EnabledToolIds = chat.EnabledToolIds?.ToList(),
            TotalApiRequests = chat.TotalApiRequests,
            TotalCostRub = chat.TotalCostRub,
            Messages = new List<MessageFileDto>()
        };

        foreach (var message in chat.Messages)
        {
            EnsureMessageId(message);
            _messagesById[message.Id] = new MessageEntry(chat.Id, message);

            var messageDto = new MessageFileDto
            {
                Id = message.Id,
                Role = message.Role.ToString(),
                Content = message.Content,
                FinalContent = message.FinalContent,
                Reasoning = message.Reasoning,
                ReasoningDurationMs = message.ReasoningDurationMs,
                ReasoningSegments = message.ReasoningSegments.Count > 0
                    ? message.ReasoningSegments.Select(segment => segment.Clone()).ToList()
                    : null,
                Attachments = new List<AttachmentFileDto>(),
                References = message.References.Count > 0
                    ? message.References.Select(reference => reference.Clone()).ToList()
                    : null,
                ToolSteps = message.ToolSteps.Count > 0
                    ? message.ToolSteps.Select(step => step.Clone()).ToList()
                    : null,
                ApiRequests = message.ApiRequests,
                CostRub = message.CostRub
            };

            foreach (var attachment in message.Attachments)
            {
                EnsureAttachmentId(attachment);
                var relativePath = GetAttachmentRelativePath(chat, location, attachment);
                var fullPath = ResolveSafePath(location.Directory, relativePath)
                    ?? throw new InvalidOperationException(Loc.T("storage.error.invalid_attachment_path"));

                if (attachment.Data.Length > 0 && !_persistedAttachments.Contains(attachment))
                {
                    AtomicFile.WriteAllBytes(fullPath, attachment.Data);
                    _persistedAttachments.Add(attachment);
                }

                _attachmentPaths[attachment] = relativePath;
                messageDto.Attachments.Add(new AttachmentFileDto
                {
                    Id = attachment.Id,
                    Kind = attachment.Kind.ToString(),
                    FileName = attachment.FileName,
                    MimeType = attachment.MimeType,
                    Size = attachment.Size > 0 ? attachment.Size : attachment.Data.LongLength,
                    File = relativePath
                });
            }

            dto.Messages.Add(messageDto);
        }

        var json = JsonSerializer.Serialize(dto, JsonStorage.Options);
        AtomicFile.WriteAllText(location.FilePath, json);

        _locations[chat.Id] = location;
        _chatsById[chat.Id] = chat;
    }

    public void DeleteChat(Guid chatId)
    {
        if (_disposed) return;

        var chat = _chatsById.TryGetValue(chatId, out var loadedChat) ? loadedChat : null;
        var location = _locations.TryGetValue(chatId, out var knownLocation) ? knownLocation : null;

        var attachmentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (chat is not null)
        {
            foreach (var message in chat.Messages)
            {
                _messagesById.Remove(message.Id);
                foreach (var attachment in message.Attachments)
                {
                    var fullPath = GetAttachmentFullPath(chatId, attachment);
                    if (fullPath is not null)
                        attachmentPaths.Add(fullPath);
                    _attachmentPaths.Remove(attachment);
                    _persistedAttachments.Remove(attachment);
                }
            }
        }

        _chatsById.Remove(chatId);
        _locations.Remove(chatId);

        if (location is not null)
        {
            if (location.IsFolderLayout)
            {
                var directory = Path.GetDirectoryName(location.FilePath);
                if (!string.IsNullOrEmpty(directory)
                    && IsUnderDirectory(directory, _chatsDirectory)
                    && Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            else
            {
                TryDeleteFile(location.FilePath);
                DeleteUnreferencedFiles(attachmentPaths);
            }
        }
    }

    public void AddMessage(ChatSession chat, Message message)
    {
        ThrowIfDisposed();

        EnsureMessageId(message);
        chat.UpdatedAt = DateTime.Now;
        _messagesById[message.Id] = new MessageEntry(chat.Id, message);
        SaveChat(chat);
    }

    public void UpdateMessage(Message message)
    {
        if (_disposed) return;

        if (!_messagesById.TryGetValue(message.Id, out var entry))
        {
            var chat = _chatsById.Values.FirstOrDefault(candidate =>
                candidate.Messages.Any(candidateMessage => ReferenceEquals(candidateMessage, message)));
            if (chat is null) return;

            entry = new MessageEntry(chat.Id, message);
            _messagesById[message.Id] = entry;
        }

        if (_chatsById.TryGetValue(entry.ChatId, out var owningChat))
        {
            owningChat.UpdatedAt = DateTime.Now;
            SaveChat(owningChat);
        }
    }

    public void DeleteMessage(Message message)
    {
        if (_disposed || message.Id == 0) return;
        DeleteMessages(new[] { message.Id });
    }

    public void DeleteMessages(IEnumerable<long> messageIds)
    {
        if (_disposed) return;

        var entries = new List<(long Id, MessageEntry Entry)>();
        foreach (var id in messageIds.Distinct())
        {
            if (_messagesById.TryGetValue(id, out var entry))
                entries.Add((id, entry));
        }

        if (entries.Count == 0) return;

        var affectedChats = new HashSet<Guid>();
        var attachmentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (id, entry) in entries)
        {
            affectedChats.Add(entry.ChatId);
            _messagesById.Remove(id);

            foreach (var attachment in entry.Message.Attachments)
            {
                var fullPath = GetAttachmentFullPath(entry.ChatId, attachment);
                if (fullPath is not null)
                    attachmentPaths.Add(fullPath);
                _attachmentPaths.Remove(attachment);
                _persistedAttachments.Remove(attachment);
            }
        }

        foreach (var chatId in affectedChats)
        {
            if (_chatsById.TryGetValue(chatId, out var chat))
            {
                chat.UpdatedAt = DateTime.Now;
                SaveChat(chat);
            }
        }

        DeleteUnreferencedFiles(attachmentPaths);
    }

    public ChatSession CreateBranch(ChatSession sourceChat, int messageCount, string title)
    {
        ThrowIfDisposed();

        var count = Math.Clamp(messageCount, 0, sourceChat.Messages.Count);
        var branch = new ChatSession
        {
            Id = Guid.NewGuid(),
            Title = title,
            IsPinned = false,
            CreatedAt = DateTime.Now,
            UpdatedAt = DateTime.Now,
            Mode = sourceChat.Mode,
            ConfirmationMode = sourceChat.ConfirmationMode,
            ExtraDirectories = sourceChat.ExtraDirectories.ToList(),
            ExtraFiles = sourceChat.ExtraFiles.ToList(),
            ExtraExcludePatterns = sourceChat.ExtraExcludePatterns.ToList(),
            EnabledSkillIds = sourceChat.EnabledSkillIds?.ToList(),
            EnabledToolIds = sourceChat.EnabledToolIds?.ToList()
        };

        for (var i = 0; i < count; i++)
        {
            var source = sourceChat.Messages[i];
            var copy = new Message
            {
                Role = source.Role,
                Content = source.Content,
                FinalContent = source.FinalContent,
                Reasoning = source.Reasoning,
                ReasoningDurationMs = source.ReasoningDurationMs,
                ApiRequests = source.ApiRequests,
                CostRub = source.CostRub
            };

            // Ветка получает статистику только скопированных сообщений: счётчики чата
            // пересчитываются как сумма по сообщениям ветки.
            branch.TotalApiRequests += source.ApiRequests;
            if (source.CostRub is decimal sourceCost)
                branch.TotalCostRub = (branch.TotalCostRub ?? 0m) + sourceCost;

            foreach (var attachment in source.Attachments)
            {
                copy.Attachments.Add(new Attachment
                {
                    Kind = attachment.Kind,
                    FileName = attachment.FileName,
                    MimeType = attachment.MimeType,
                    Size = attachment.Size,
                    Data = (byte[])attachment.Data.Clone()
                });
            }

            foreach (var reference in source.References)
                copy.References.Add(reference.Clone());

            foreach (var segment in source.ReasoningSegments)
                copy.ReasoningSegments.Add(segment.Clone());

            foreach (var step in source.ToolSteps)
                copy.ToolSteps.Add(step.Clone());

            branch.Messages.Add(copy);
        }

        try
        {
            SaveChat(branch);
        }
        catch
        {
            var directory = Path.Combine(_chatsDirectory, branch.Id.ToString());
            if (IsUnderDirectory(directory, _chatsDirectory) && Directory.Exists(directory))
                TryDeleteDirectory(directory);
            throw;
        }

        return branch;
    }

    public void Dispose()
    {
        _disposed = true;
    }

    private LoadedChat? TryLoadChat(ChatFileCandidate candidate)
    {
        try
        {
            var json = File.ReadAllText(candidate.FilePath);
            var dto = JsonSerializer.Deserialize<ChatFileDto>(json, JsonStorage.Options);
            if (dto is null) return null;

            var chat = new ChatSession
            {
                Id = dto.Id == Guid.Empty ? Guid.NewGuid() : dto.Id,
                Title = string.IsNullOrWhiteSpace(dto.Title) ? Loc.T("chat.default_title") : dto.Title,
                IsPinned = dto.IsPinned,
                CreatedAt = dto.CreatedAt == default
                    ? candidate.LastWriteTimeUtc.ToLocalTime()
                    : dto.CreatedAt,
                UpdatedAt = dto.UpdatedAt != default
                    ? dto.UpdatedAt
                    : (dto.CreatedAt != default ? dto.CreatedAt : candidate.LastWriteTimeUtc.ToLocalTime()),
                Mode = dto.Mode,
                ConfirmationMode = dto.ConfirmationMode,
                ExtraDirectories = (dto.ExtraDirectories ?? new List<string>())
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .ToList(),
                ExtraFiles = (dto.ExtraFiles ?? new List<string>())
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .ToList(),
                ExtraExcludePatterns = (dto.ExtraExcludePatterns ?? new List<string>())
                    .Where(pattern => !string.IsNullOrWhiteSpace(pattern))
                    .ToList(),
                EnabledSkillIds = dto.EnabledSkillIds?.ToList(),
                EnabledToolIds = dto.EnabledToolIds?.ToList(),
                TotalApiRequests = dto.TotalApiRequests ?? 0,
                TotalCostRub = dto.TotalCostRub
            };

            var baseDirectory = Path.GetDirectoryName(candidate.FilePath) ?? _chatsDirectory;
            var attachmentPaths = new Dictionary<Attachment, string>(ReferenceEqualityComparer.Instance);

            foreach (var messageDto in dto.Messages ?? new List<MessageFileDto>())
            {
                var message = new Message
                {
                    Id = messageDto.Id,
                    Role = ParseRole(messageDto.Role),
                    Content = messageDto.Content ?? "",
                    FinalContent = messageDto.FinalContent,
                    Reasoning = messageDto.Reasoning ?? "",
                    ReasoningDurationMs = messageDto.ReasoningDurationMs,
                    ApiRequests = messageDto.ApiRequests ?? 0,
                    CostRub = messageDto.CostRub
                };

                foreach (var reference in messageDto.References ?? new List<MessageReference>())
                {
                    if (string.IsNullOrWhiteSpace(reference.Path)) continue;
                    message.References.Add(reference.Clone());
                }

                foreach (var segment in messageDto.ReasoningSegments ?? new List<ReasoningSegment>())
                {
                    if (string.IsNullOrWhiteSpace(segment.Text)) continue;
                    message.ReasoningSegments.Add(segment);
                }

                foreach (var step in messageDto.ToolSteps ?? new List<AgentToolStep>())
                    message.ToolSteps.Add(step);

                foreach (var attachmentDto in messageDto.Attachments ?? new List<AttachmentFileDto>())
                {
                    var relativePath = string.IsNullOrWhiteSpace(attachmentDto.File)
                        ? BuildDefaultRelativePath(
                            candidate.IsFolderLayout,
                            chat.Id,
                            attachmentDto.Id,
                            attachmentDto.FileName ?? "")
                        : NormalizeRelativePath(attachmentDto.File);

                    var fullPath = ResolveSafePath(baseDirectory, relativePath);
                    if (fullPath is null)
                    {
                        relativePath = BuildDefaultRelativePath(
                            candidate.IsFolderLayout,
                            chat.Id,
                            attachmentDto.Id,
                            attachmentDto.FileName ?? "");
                        fullPath = ResolveSafePath(baseDirectory, relativePath);
                    }

                    var data = Array.Empty<byte>();
                    if (fullPath is not null && File.Exists(fullPath))
                    {
                        try
                        {
                            data = File.ReadAllBytes(fullPath);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            data = Array.Empty<byte>();
                        }
                    }

                    var fileName = string.IsNullOrWhiteSpace(attachmentDto.FileName)
                        ? Path.GetFileName(relativePath)
                        : attachmentDto.FileName;

                    var attachment = new Attachment
                    {
                        Id = attachmentDto.Id,
                        Kind = ParseAttachmentKind(attachmentDto.Kind),
                        FileName = string.IsNullOrWhiteSpace(fileName) ? "file" : fileName,
                        MimeType = string.IsNullOrWhiteSpace(attachmentDto.MimeType)
                            ? "application/octet-stream"
                            : attachmentDto.MimeType,
                        Size = data.Length > 0 ? data.LongLength : attachmentDto.Size,
                        Data = data
                    };

                    message.Attachments.Add(attachment);
                    attachmentPaths[attachment] = relativePath;
                }

                chat.Messages.Add(message);
            }

            return new LoadedChat(chat, candidate.FilePath, candidate.IsFolderLayout, attachmentPaths, candidate.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is IOException
                                   or UnauthorizedAccessException
                                   or JsonException
                                   or NotSupportedException
                                   or ArgumentException
                                   or FormatException)
        {
            return null;
        }
    }

    private void RegisterLoadedChat(LoadedChat loaded)
    {
        var chat = loaded.Chat;
        _chatsById[chat.Id] = chat;
        _locations[chat.Id] = new ChatLocation(loaded.FilePath, loaded.IsFolderLayout);

        foreach (var message in chat.Messages)
        {
            EnsureMessageId(message);
            _messagesById[message.Id] = new MessageEntry(chat.Id, message);

            foreach (var attachment in message.Attachments)
            {
                EnsureAttachmentId(attachment);
                if (loaded.AttachmentPaths.TryGetValue(attachment, out var relativePath))
                {
                    _attachmentPaths[attachment] = relativePath;
                    if (attachment.Data.Length > 0)
                        _persistedAttachments.Add(attachment);
                }
            }
        }
    }

    private void ResetState()
    {
        _locations.Clear();
        _chatsById.Clear();
        _messagesById.Clear();
        _attachmentPaths.Clear();
        _persistedAttachments.Clear();
        _nextMessageId = 1;
        _nextAttachmentId = 1;
    }

    private ChatLocation GetOrCreateLocation(ChatSession chat)
    {
        if (_locations.TryGetValue(chat.Id, out var location))
            return location;

        var directory = Path.Combine(_chatsDirectory, chat.Id.ToString());
        return new ChatLocation(Path.Combine(directory, ChatFileName), IsFolderLayout: true);
    }

    private string GetAttachmentRelativePath(ChatSession chat, ChatLocation location, Attachment attachment)
    {
        if (_attachmentPaths.TryGetValue(attachment, out var existing)
            && !string.IsNullOrWhiteSpace(existing))
        {
            return NormalizeRelativePath(existing);
        }

        return BuildDefaultRelativePath(
            location.IsFolderLayout,
            chat.Id,
            attachment.Id,
            attachment.FileName);
    }

    private string? GetAttachmentFullPath(Guid chatId, Attachment attachment)
    {
        if (!_attachmentPaths.TryGetValue(attachment, out var relativePath)) return null;
        if (!_locations.TryGetValue(chatId, out var location)) return null;
        return ResolveSafePath(location.Directory, relativePath);
    }

    private void DeleteUnreferencedFiles(IEnumerable<string> candidatePaths)
    {
        var stillReferenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chat in _chatsById.Values)
        {
            if (!_locations.TryGetValue(chat.Id, out var location)) continue;

            foreach (var message in chat.Messages)
            {
                foreach (var attachment in message.Attachments)
                {
                    if (!_attachmentPaths.TryGetValue(attachment, out var relativePath)) continue;
                    var fullPath = ResolveSafePath(location.Directory, relativePath);
                    if (fullPath is not null)
                        stillReferenced.Add(fullPath);
                }
            }
        }

        foreach (var path in candidatePaths)
        {
            if (!stillReferenced.Contains(path))
                TryDeleteFile(path);
        }
    }

    private void EnsureMessageId(Message message)
    {
        if (message.Id <= 0
            || (_messagesById.TryGetValue(message.Id, out var existing)
                && !ReferenceEquals(existing.Message, message)))
        {
            message.Id = _nextMessageId++;
            return;
        }

        if (message.Id >= _nextMessageId)
            _nextMessageId = message.Id + 1;
    }

    private void EnsureAttachmentId(Attachment attachment)
    {
        if (attachment.Id <= 0)
            attachment.Id = _nextAttachmentId++;

        if (attachment.Id >= _nextAttachmentId)
            _nextAttachmentId = attachment.Id + 1;
    }

    private static string? FindChatFileInDirectory(string directory)
    {
        var preferred = Path.Combine(directory, ChatFileName);
        if (File.Exists(preferred)) return preferred;

        try
        {
            return Directory
                .EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string BuildDefaultRelativePath(bool folderLayout, Guid chatId, long attachmentId, string fileName)
    {
        var safeName = SanitizeFileName(fileName);
        var prefix = attachmentId > 0 ? $"{attachmentId}_" : "";
        return folderLayout
            ? $"{AttachmentsFolderName}/{prefix}{safeName}"
            : $"{AttachmentsFolderName}/{chatId:N}/{prefix}{safeName}";
    }

    private static string SanitizeFileName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(name)) return "file";

        var invalidChars = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(name.Length);
        foreach (var ch in name)
            builder.Append(invalidChars.Contains(ch) ? '_' : ch);

        var result = builder.ToString().Trim();
        if (result.Length == 0 || result is "." or "..")
            return "file";

        if (result.Length > 120)
        {
            var extension = Path.GetExtension(result);
            if (extension.Length > 20) extension = "";
            result = result[..(120 - extension.Length)] + extension;
        }

        return result;
    }

    private static string NormalizeRelativePath(string path)
    {
        return path.Replace('\\', '/').TrimStart('/');
    }

    private static string? ResolveSafePath(string baseDirectory, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
            return null;

        var baseFull = Path.GetFullPath(baseDirectory);
        var fullPath = Path.GetFullPath(Path.Combine(
            baseFull,
            relativePath.Replace('/', Path.DirectorySeparatorChar)));

        var prefix = baseFull.EndsWith(Path.DirectorySeparatorChar)
            ? baseFull
            : baseFull + Path.DirectorySeparatorChar;

        return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? fullPath
            : null;
    }

    private static bool IsUnderDirectory(string path, string directory)
    {
        var fullPath = Path.GetFullPath(path);
        var fullDirectory = Path.GetFullPath(directory);
        var prefix = fullDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? fullDirectory
            : fullDirectory + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Файл может быть занят другим процессом — не роняем приложение.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Каталог может быть занят другим процессом — не роняем приложение.
        }
    }

    private static MessageRole ParseRole(string? value)
    {
        return Enum.TryParse<MessageRole>(value, ignoreCase: true, out var role)
            ? role
            : MessageRole.Assistant;
    }

    private static AttachmentKind ParseAttachmentKind(string? value)
    {
        return Enum.TryParse<AttachmentKind>(value, ignoreCase: true, out var kind)
            ? kind
            : AttachmentKind.Text;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(ChatStore));
    }

    private sealed record ChatLocation(string FilePath, bool IsFolderLayout)
    {
        public string Directory => Path.GetDirectoryName(FilePath) ?? "";
    }

    private sealed record ChatFileCandidate(string FilePath, bool IsFolderLayout, DateTime LastWriteTimeUtc);

    private sealed record LoadedChat(
        ChatSession Chat,
        string FilePath,
        bool IsFolderLayout,
        Dictionary<Attachment, string> AttachmentPaths,
        DateTime LastWriteTimeUtc);

    private readonly record struct MessageEntry(Guid ChatId, Message Message);
}

internal sealed class ChatFileDto
{
    public Guid Id { get; set; }
    public string Title { get; set; } = Loc.T("chat.default_title");
    public bool IsPinned { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public AgentMode Mode { get; set; } = AgentMode.Chat;
    public AgentConfirmationMode ConfirmationMode { get; set; } = AgentConfirmationMode.Manual;
    public List<string>? ExtraDirectories { get; set; } = new();
    public List<string>? ExtraFiles { get; set; } = new();
    public List<string>? ExtraExcludePatterns { get; set; } = new();
    public List<string>? EnabledSkillIds { get; set; }
    public List<string>? EnabledToolIds { get; set; }
    public int? TotalApiRequests { get; set; }
    public decimal? TotalCostRub { get; set; }
    public List<MessageFileDto>? Messages { get; set; } = new();
}

internal sealed class MessageFileDto
{
    public long Id { get; set; }
    public string Role { get; set; } = "Assistant";
    public string Content { get; set; } = "";
    public string? FinalContent { get; set; }
    public string Reasoning { get; set; } = "";
    public long? ReasoningDurationMs { get; set; }
    public List<ReasoningSegment>? ReasoningSegments { get; set; }
    public List<AttachmentFileDto>? Attachments { get; set; } = new();
    public List<MessageReference>? References { get; set; } = new();
    public List<AgentToolStep>? ToolSteps { get; set; } = new();
    public int? ApiRequests { get; set; }
    public decimal? CostRub { get; set; }
}

internal sealed class AttachmentFileDto
{
    public long Id { get; set; }
    public string Kind { get; set; } = "Text";
    public string FileName { get; set; } = "";
    public string MimeType { get; set; } = "application/octet-stream";
    public long Size { get; set; }
    public string File { get; set; } = "";
}
