using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Yuri.Models;

namespace Yuri.Storage;

public sealed class ChatStore : IDisposable
{
    public static string DataDirectory => AppPaths.DataDirectory;

    public static string DatabasePath => AppPaths.DatabasePath;

    private readonly SqliteConnection _connection;
    private bool _disposed;

    public ChatStore(string? databasePath = null)
    {
        var path = databasePath ?? DatabasePath;
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            ForeignKeys = true
        }.ToString());
        _connection.Open();
        EnsureSchema();
    }

    public List<ChatSession> LoadChats()
    {
        var chats = new Dictionary<Guid, ChatSession>();
        var ordered = new List<ChatSession>();

        using (var command = _connection.CreateCommand())
        {
            command.CommandText =
                "SELECT id, title, is_pinned, created_at FROM chats ORDER BY created_at DESC;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!Guid.TryParse(reader.GetString(0), out var id)) continue;

                var chat = new ChatSession
                {
                    Id = id,
                    Title = reader.GetString(1),
                    IsPinned = reader.GetInt64(2) != 0,
                    CreatedAt = DateTime.Parse(
                        reader.GetString(3),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind)
                };
                chats[id] = chat;
                ordered.Add(chat);
            }
        }

        var messagesById = new Dictionary<long, Message>();
        using (var command = _connection.CreateCommand())
        {
            command.CommandText =
                "SELECT chat_id, id, role, content, reasoning, reasoning_duration_ms FROM messages ORDER BY id;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!Guid.TryParse(reader.GetString(0), out var chatId)) continue;
                if (!chats.TryGetValue(chatId, out var chat)) continue;

                var message = new Message
                {
                    Id = reader.GetInt64(1),
                    Role = ParseRole(reader.GetString(2)),
                    Content = reader.GetString(3),
                    Reasoning = reader.IsDBNull(4) ? "" : reader.GetString(4),
                    ReasoningDurationMs = reader.IsDBNull(5) ? null : reader.GetInt64(5)
                };
                chat.Messages.Add(message);
                messagesById[message.Id] = message;
            }
        }

        if (messagesById.Count > 0)
        {
            using var command = _connection.CreateCommand();
            command.CommandText =
                "SELECT id, message_id, kind, file_name, mime_type, size, data FROM attachments ORDER BY id;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var messageId = reader.GetInt64(1);
                if (!messagesById.TryGetValue(messageId, out var message)) continue;

                message.Attachments.Add(new Attachment
                {
                    Id = reader.GetInt64(0),
                    Kind = (AttachmentKind)reader.GetInt32(2),
                    FileName = reader.GetString(3),
                    MimeType = reader.GetString(4),
                    Size = reader.GetInt64(5),
                    Data = (byte[])reader[6]
                });
            }
        }

        return ordered;
    }

    public void SaveChat(ChatSession chat)
    {
        SaveChat(chat, null);
    }

    private void SaveChat(ChatSession chat, SqliteTransaction? transaction)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO chats (id, title, is_pinned, created_at)
            VALUES ($id, $title, $is_pinned, $created_at)
            ON CONFLICT(id) DO UPDATE SET
                title = excluded.title,
                is_pinned = excluded.is_pinned;
            """;
        command.Parameters.AddWithValue("$id", chat.Id.ToString());
        command.Parameters.AddWithValue("$title", chat.Title);
        command.Parameters.AddWithValue("$is_pinned", chat.IsPinned ? 1 : 0);
        command.Parameters.AddWithValue(
            "$created_at",
            chat.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    public void DeleteChat(Guid chatId)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "DELETE FROM chats WHERE id = $id;";
        command.Parameters.AddWithValue("$id", chatId.ToString());
        command.ExecuteNonQuery();
    }

    public void AddMessage(ChatSession chat, Message message)
    {
        InsertMessage(chat.Id, message, null);
    }

    private void InsertMessage(Guid chatId, Message message, SqliteTransaction? transaction)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "INSERT INTO messages (chat_id, role, content, reasoning, reasoning_duration_ms) " +
            "VALUES ($chat_id, $role, $content, $reasoning, $reasoning_duration_ms) RETURNING id;";
        command.Parameters.AddWithValue("$chat_id", chatId.ToString());
        command.Parameters.AddWithValue("$role", message.Role.ToString());
        command.Parameters.AddWithValue("$content", message.Content);
        command.Parameters.AddWithValue("$reasoning", message.Reasoning);
        command.Parameters.AddWithValue("$reasoning_duration_ms", (object?)message.ReasoningDurationMs ?? DBNull.Value);
        message.Id = Convert.ToInt64(command.ExecuteScalar());

        foreach (var attachment in message.Attachments)
            InsertAttachment(message.Id, attachment, transaction);
    }

    private void InsertAttachment(long messageId, Attachment attachment, SqliteTransaction? transaction)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "INSERT INTO attachments (message_id, kind, file_name, mime_type, size, data) " +
            "VALUES ($message_id, $kind, $file_name, $mime_type, $size, $data) RETURNING id;";
        command.Parameters.AddWithValue("$message_id", messageId);
        command.Parameters.AddWithValue("$kind", (int)attachment.Kind);
        command.Parameters.AddWithValue("$file_name", attachment.FileName);
        command.Parameters.AddWithValue("$mime_type", attachment.MimeType);
        command.Parameters.AddWithValue("$size", attachment.Size);
        command.Parameters.AddWithValue("$data", attachment.Data);
        attachment.Id = Convert.ToInt64(command.ExecuteScalar());
    }

    public void UpdateMessage(Message message)
    {
        if (_disposed) return;

        using var command = _connection.CreateCommand();
        command.CommandText =
            "UPDATE messages SET content = $content, reasoning = $reasoning, " +
            "reasoning_duration_ms = $reasoning_duration_ms WHERE id = $id;";
        command.Parameters.AddWithValue("$id", message.Id);
        command.Parameters.AddWithValue("$content", message.Content);
        command.Parameters.AddWithValue("$reasoning", message.Reasoning);
        command.Parameters.AddWithValue("$reasoning_duration_ms", (object?)message.ReasoningDurationMs ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    public void DeleteMessage(Message message)
    {
        if (_disposed || message.Id == 0) return;
        DeleteMessages(new[] { message.Id });
    }

    public void DeleteMessages(IEnumerable<long> messageIds)
    {
        if (_disposed) return;

        var ids = messageIds.Where(id => id > 0).Distinct().ToList();
        if (ids.Count == 0) return;

        using var transaction = _connection.BeginTransaction();
        try
        {
            foreach (var id in ids)
            {
                using (var attachmentCommand = _connection.CreateCommand())
                {
                    attachmentCommand.Transaction = transaction;
                    attachmentCommand.CommandText = "DELETE FROM attachments WHERE message_id = $id;";
                    attachmentCommand.Parameters.AddWithValue("$id", id);
                    attachmentCommand.ExecuteNonQuery();
                }

                using var messageCommand = _connection.CreateCommand();
                messageCommand.Transaction = transaction;
                messageCommand.CommandText = "DELETE FROM messages WHERE id = $id;";
                messageCommand.Parameters.AddWithValue("$id", id);
                messageCommand.ExecuteNonQuery();
            }

            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public ChatSession CreateBranch(ChatSession sourceChat, int messageCount, string title)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(ChatStore));

        var count = Math.Clamp(messageCount, 0, sourceChat.Messages.Count);
        var branch = new ChatSession
        {
            Id = Guid.NewGuid(),
            Title = title,
            IsPinned = false,
            CreatedAt = DateTime.Now
        };

        using var transaction = _connection.BeginTransaction();
        try
        {
            SaveChat(branch, transaction);
            for (var i = 0; i < count; i++)
            {
                var copy = CloneMessage(sourceChat.Messages[i]);
                InsertMessage(branch.Id, copy, transaction);
                branch.Messages.Add(copy);
            }

            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }

        return branch;
    }

    private static Message CloneMessage(Message source)
    {
        var copy = new Message
        {
            Role = source.Role,
            Content = source.Content,
            Reasoning = source.Reasoning,
            ReasoningDurationMs = source.ReasoningDurationMs
        };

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

        return copy;
    }

    public void Dispose()
    {
        if (_disposed) return;

        _disposed = true;
        _connection.Dispose();
    }

    private void EnsureSchema()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS chats (
                id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                is_pinned INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS messages (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                chat_id TEXT NOT NULL,
                role TEXT NOT NULL,
                content TEXT NOT NULL,
                reasoning TEXT NOT NULL DEFAULT '',
                reasoning_duration_ms INTEGER NULL,
                FOREIGN KEY (chat_id) REFERENCES chats(id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS idx_messages_chat_id ON messages(chat_id);

            CREATE TABLE IF NOT EXISTS attachments (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                message_id INTEGER NOT NULL,
                kind INTEGER NOT NULL,
                file_name TEXT NOT NULL,
                mime_type TEXT NOT NULL,
                size INTEGER NOT NULL,
                data BLOB NOT NULL,
                FOREIGN KEY (message_id) REFERENCES messages(id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS idx_attachments_message_id ON attachments(message_id);
            """;
        command.ExecuteNonQuery();
        EnsureMessageColumns();
    }

    private void EnsureMessageColumns()
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var command = _connection.CreateCommand())
        {
            command.CommandText = "PRAGMA table_info(messages);";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                columns.Add(reader.GetString(1));
        }

        if (!columns.Contains("reasoning"))
            ExecuteNonQuery("ALTER TABLE messages ADD COLUMN reasoning TEXT NOT NULL DEFAULT '';");

        if (!columns.Contains("reasoning_duration_ms"))
            ExecuteNonQuery("ALTER TABLE messages ADD COLUMN reasoning_duration_ms INTEGER NULL;");
    }

    private void ExecuteNonQuery(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static MessageRole ParseRole(string value)
    {
        return Enum.TryParse<MessageRole>(value, out var role) ? role : MessageRole.Assistant;
    }
}
