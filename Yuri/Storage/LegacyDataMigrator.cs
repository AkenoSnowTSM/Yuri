using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Yuri.Localization;
using Yuri.Models;
using Yuri.Models.Settings;

namespace Yuri.Storage;

internal static class LegacyDataMigrator
{
    private static readonly object SyncRoot = new();
    private static bool _migrationChecked;

    public static void MigrateIfNeeded()
    {
        lock (SyncRoot)
        {
            if (_migrationChecked) return;
            _migrationChecked = true;

            try
            {
                MigrateCore(
                    AppPaths.LegacyDatabasePath,
                    AppPaths.LegacySettingsPath,
                    AppPaths.ChatsDirectory,
                    AppPaths.SettingsPath);
            }
            catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or InvalidDataException
                                       or JsonException
                                       or NotSupportedException
                                       or ArgumentException
                                       or FormatException)
            {
                // Повреждённую или недоступную старую базу не удаляем и не роняем приложение.
            }
        }
    }

    internal static void MigrateCore(
        string legacyDatabasePath,
        string legacySettingsPath,
        string chatsDirectory,
        string settingsPath)
    {
        Directory.CreateDirectory(chatsDirectory);
        var settingsDirectory = Path.GetDirectoryName(settingsPath);
        if (!string.IsNullOrEmpty(settingsDirectory))
            Directory.CreateDirectory(settingsDirectory);

        MigrateSettings(legacySettingsPath, settingsPath);

        if (!File.Exists(legacyDatabasePath))
            return;

        var databaseBytes = File.ReadAllBytes(legacyDatabasePath);
        var reader = new LegacySqliteReader(databaseBytes);
        var chats = ReadLegacyChats(reader);
        if (chats.Count > 0)
        {
            var store = new ChatStore(chatsDirectory, migrateLegacy: false);
            var existingIds = new HashSet<Guid>(store.LoadChats().Select(chat => chat.Id));

            foreach (var chat in chats)
            {
                if (existingIds.Contains(chat.Id)) continue;
                store.SaveChat(chat);
                existingIds.Add(chat.Id);
            }
        }

        BackupLegacyDatabase(legacyDatabasePath);
    }

    private static void MigrateSettings(string legacySettingsPath, string settingsPath)
    {
        if (File.Exists(settingsPath) || !File.Exists(legacySettingsPath))
            return;

        try
        {
            var json = File.ReadAllText(legacySettingsPath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonStorage.Options);
            if (settings is null) return;

            SettingsStore.Normalize(settings);
            AtomicFile.WriteAllText(settingsPath, JsonSerializer.Serialize(settings, JsonStorage.Options));
        }
        catch (Exception ex) when (ex is IOException
                                   or UnauthorizedAccessException
                                   or JsonException
                                   or NotSupportedException)
        {
            try
            {
                AtomicFile.WriteAllBytes(settingsPath, File.ReadAllBytes(legacySettingsPath));
            }
            catch (Exception copyEx) when (copyEx is IOException or UnauthorizedAccessException)
            {
                // Настройки останутся старыми, приложение создаст значения по умолчанию.
            }
        }
    }

    private static List<ChatSession> ReadLegacyChats(LegacySqliteReader reader)
    {
        var chatRows = reader.ReadTable("chats")
            .OrderByDescending(row => GetString(row, 3), StringComparer.Ordinal)
            .ToList();

        var chatsById = new Dictionary<Guid, ChatSession>();
        var orderedChats = new List<ChatSession>();

        foreach (var row in chatRows)
        {
            var id = ParseGuid(row.ElementAtOrDefault(0));
            if (id == Guid.Empty) continue;

            var createdAt = DateTime.TryParse(
                GetString(row, 3),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsedCreatedAt)
                ? parsedCreatedAt
                : DateTime.Now;

            var chat = new ChatSession
            {
                Id = id,
                Title = string.IsNullOrWhiteSpace(GetString(row, 1)) ? Loc.T("chat.default_title") : GetString(row, 1),
                IsPinned = GetLong(row, 2) != 0,
                CreatedAt = createdAt,
                UpdatedAt = createdAt
            };

            chatsById[id] = chat;
            orderedChats.Add(chat);
        }

        var messagesById = new Dictionary<long, Message>();
        foreach (var row in reader.ReadTable("messages").OrderBy(row => GetLong(row, 0)))
        {
            var chatId = ParseGuid(row.ElementAtOrDefault(1));
            if (!chatsById.TryGetValue(chatId, out var chat)) continue;

            var message = new Message
            {
                Id = GetLong(row, 0),
                Role = ParseRole(GetString(row, 2)),
                Content = GetString(row, 3),
                Reasoning = row.Length > 4 ? GetString(row, 4) : "",
                ReasoningDurationMs = row.Length > 5 && row[5] is not null ? GetNullableLong(row[5]) : null
            };

            chat.Messages.Add(message);
            messagesById[message.Id] = message;
        }

        foreach (var row in reader.ReadTable("attachments").OrderBy(row => GetLong(row, 0)))
        {
            var messageId = GetLong(row, 1);
            if (!messagesById.TryGetValue(messageId, out var message)) continue;

            var kindValue = GetLong(row, 2);
            var kind = Enum.IsDefined(typeof(AttachmentKind), (int)kindValue)
                ? (AttachmentKind)kindValue
                : AttachmentKind.Text;
            var data = row.Length > 6 && row[6] is byte[] bytes ? bytes : Array.Empty<byte>();
            var size = GetLong(row, 5);
            if (size <= 0 && data.Length > 0)
                size = data.LongLength;

            message.Attachments.Add(new Attachment
            {
                Id = GetLong(row, 0),
                Kind = kind,
                FileName = string.IsNullOrWhiteSpace(GetString(row, 3)) ? "file" : GetString(row, 3),
                MimeType = string.IsNullOrWhiteSpace(GetString(row, 4))
                    ? "application/octet-stream"
                    : GetString(row, 4),
                Size = size,
                Data = data
            });
        }

        return orderedChats;
    }

    private static void BackupLegacyDatabase(string legacyDatabasePath)
    {
        var backupPath = legacyDatabasePath + ".bak";
        if (File.Exists(backupPath))
        {
            backupPath = $"{legacyDatabasePath}.bak.{DateTime.Now:yyyyMMdd-HHmmss}";
        }

        try
        {
            File.Move(legacyDatabasePath, backupPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Если файл занят, оставляем его на месте — данные уже перенесены.
        }
    }

    private static string GetString(object?[] row, int index)
    {
        if (index < 0 || index >= row.Length) return "";
        return row[index] switch
        {
            string value => value,
            byte[] bytes => System.Text.Encoding.UTF8.GetString(bytes),
            null => "",
            _ => Convert.ToString(row[index], CultureInfo.InvariantCulture) ?? ""
        };
    }

    private static long GetLong(object?[] row, int index)
    {
        if (index < 0 || index >= row.Length) return 0;
        return row[index] switch
        {
            long value => value,
            int value => value,
            double value => (long)value,
            string value when long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => 0
        };
    }

    private static long? GetNullableLong(object? value)
    {
        return value switch
        {
            long longValue => longValue,
            int intValue => intValue,
            double doubleValue => (long)doubleValue,
            string text when long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }

    private static Guid ParseGuid(object? value)
    {
        return value switch
        {
            string text when Guid.TryParse(text, out var guid) => guid,
            byte[] bytes when bytes.Length == 16 => new Guid(bytes),
            _ => Guid.Empty
        };
    }

    private static MessageRole ParseRole(string value)
    {
        return Enum.TryParse<MessageRole>(value, ignoreCase: true, out var role)
            ? role
            : MessageRole.Assistant;
    }
}
