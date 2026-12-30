using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Yuri.Models;
using Yuri.Models.Settings;
using Yuri.Storage;

namespace Yuri.Services.Agent;

public sealed class AgentToolException : Exception
{
    public AgentToolException(string message) : base(message)
    {
    }
}

public sealed class AgentPreparedCall
{
    public string ToolName { get; init; } = "";
    public string TargetPath { get; init; } = "";
    public string RunningText { get; init; } = "";
    public string CompletedText { get; init; } = "";
    public string PreviewText { get; init; } = "";
    public string? Diff { get; init; }
    public int AddedLines { get; init; }
    public int RemovedLines { get; init; }

    internal string? ResolvedPath { get; init; }
    internal string? NewContent { get; init; }
    internal string? OldText { get; init; }
    internal string? NewText { get; init; }
    internal string? Query { get; init; }
    internal string? Glob { get; init; }
    internal string? SkillId { get; init; }
    internal int? StartLine { get; init; }
    internal int? EndLine { get; init; }
    internal int MaxResults { get; init; }
    internal bool Recursive { get; init; }
    internal bool CaseSensitive { get; init; }
    internal bool ReplaceAll { get; init; }
}

public sealed partial class AgentToolExecutor
{
    private const int MaxReadLines = 1000;
    private const int DefaultReadLines = 400;
    private const int MaxSearchResults = 500;
    private const int MaxSearchFileBytes = 1024 * 1024;
    private const int MaxSearchFiles = 4000;
    private const int MaxToolResultChars = 24000;

    private readonly AgentSettings _settings;
    private readonly ChatSession _chat;
    private readonly string? _skillsDirectory;
    private readonly List<string> _allowedDirectories = new();
    private readonly List<string> _allowedFiles = new();
    private readonly List<string> _includePatterns;
    private readonly List<string> _excludePatterns;

    public AgentToolExecutor(AgentSettings settings, ChatSession chat, string? skillsDirectory = null)
    {
        _settings = settings;
        _chat = chat;
        _skillsDirectory = skillsDirectory;

        foreach (var directory in settings.AllowedDirectories.Concat(chat.ExtraDirectories))
            AddNormalizedPath(_allowedDirectories, directory);

        foreach (var file in chat.ExtraFiles)
            AddNormalizedPath(_allowedFiles, file);

        _includePatterns = settings.IncludePatterns
            .Where(pattern => !string.IsNullOrWhiteSpace(pattern))
            .Select(pattern => pattern.Trim())
            .ToList();
        _excludePatterns = settings.ExcludePatterns
            .Concat(chat.ExtraExcludePatterns)
            .Where(pattern => !string.IsNullOrWhiteSpace(pattern))
            .Select(pattern => pattern.Trim())
            .ToList();
    }

    public AgentPreparedCall Prepare(string toolName, string argumentsJson)
    {
        var args = ParseArguments(argumentsJson);
        return toolName switch
        {
            AgentToolNames.ListFiles => PrepareListFiles(args),
            AgentToolNames.ReadFile => PrepareReadFile(args),
            AgentToolNames.SearchText => PrepareSearchText(args),
            AgentToolNames.ReadSkill => PrepareReadSkill(args),
            AgentToolNames.WriteFile => PrepareWriteFile(args),
            AgentToolNames.EditFile => PrepareEditFile(args),
            AgentToolNames.DeleteFile => PrepareDeleteFile(args),
            _ => throw new AgentToolException($"Неизвестный инструмент: {toolName}.")
        };
    }

    public string Execute(AgentPreparedCall prepared, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var result = prepared.ToolName switch
        {
            AgentToolNames.ListFiles => ExecuteListFiles(prepared, ct),
            AgentToolNames.ReadFile => ExecuteReadFile(prepared, ct),
            AgentToolNames.SearchText => ExecuteSearchText(prepared, ct),
            AgentToolNames.ReadSkill => ExecuteReadSkill(prepared),
            AgentToolNames.WriteFile => ExecuteWriteFile(prepared),
            AgentToolNames.EditFile => ExecuteEditFile(prepared),
            AgentToolNames.DeleteFile => ExecuteDeleteFile(prepared),
            _ => throw new AgentToolException($"Неизвестный инструмент: {prepared.ToolName}.")
        };

        return Truncate(result, MaxToolResultChars);
    }

    private AgentPreparedCall PrepareListFiles(JsonElement args)
    {
        var rawPath = GetOptionalString(args, "path");
        var target = string.IsNullOrWhiteSpace(rawPath)
            ? GetDefaultRoot()
            : ResolvePath(rawPath);

        if (!Directory.Exists(target) && !File.Exists(target))
            throw new AgentToolException($"Путь не найден: {target}");

        var isFile = File.Exists(target);
        EnsureAllowed(target, isFile);
        var recursive = GetOptionalBool(args, "recursive", false);
        var fileName = Path.GetFileName(target);
        var display = GetDisplayPath(target);

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.ListFiles,
            TargetPath = target,
            ResolvedPath = target,
            Recursive = recursive,
            RunningText = $"Просматривает {fileName}...",
            CompletedText = isFile ? $"Просмотрен файл {fileName}" : $"Просмотрен список: {fileName}",
            PreviewText = $"Путь: {display}\nРекурсивно: {(recursive ? "да" : "нет")}"
        };
    }

    private AgentPreparedCall PrepareReadFile(JsonElement args)
    {
        var rawPath = GetRequiredString(args, "path");
        var target = ResolvePath(rawPath);
        if (!File.Exists(target))
            throw new AgentToolException($"Файл не найден: {target}");

        EnsureAllowed(target, isFile: true);
        EnsureTextFileAccessible(target);

        var start = GetOptionalInt(args, "start_line", "startLine", "start");
        var end = GetOptionalInt(args, "end_line", "endLine", "end");
        if (start is int startValue && startValue < 1)
            throw new AgentToolException("start_line должен быть больше или равен 1.");
        if (start is int s && end is int e && e < s)
            throw new AgentToolException("end_line не может быть меньше start_line.");

        var fileName = Path.GetFileName(target);
        var rangeText = start is int from
            ? end is int to ? $" (строки {from}–{to})" : $" (с строки {from})"
            : "";

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.ReadFile,
            TargetPath = target,
            ResolvedPath = target,
            StartLine = start,
            EndLine = end,
            RunningText = $"Читает {fileName}{rangeText}...",
            CompletedText = $"Прочитан {fileName}{rangeText}",
            PreviewText = $"Файл: {target}" + (rangeText.Length > 0 ? $"\nДиапазон:{rangeText}" : "")
        };
    }

    private AgentPreparedCall PrepareSearchText(JsonElement args)
    {
        var query = GetRequiredString(args, "query");
        if (string.IsNullOrEmpty(query))
            throw new AgentToolException("Параметр query не может быть пустым.");

        var rawPath = GetOptionalString(args, "path");
        var target = string.IsNullOrWhiteSpace(rawPath)
            ? GetDefaultRoot()
            : ResolvePath(rawPath);

        if (!File.Exists(target) && !Directory.Exists(target))
            throw new AgentToolException($"Путь не найден: {target}");

        EnsureAllowed(target, File.Exists(target));

        var glob = GetOptionalString(args, "glob");
        var caseSensitive = GetOptionalBool(args, "case_sensitive", "caseSensitive", false);
        var maxResults = GetOptionalInt(args, "max_results", "maxResults");
        maxResults = maxResults is int value ? Math.Clamp(value, 1, MaxSearchResults) : 100;

        var shortQuery = query.Length > 40 ? query[..39] + "…" : query;
        var targetLabel = Path.GetFileName(target);
        var globText = string.IsNullOrWhiteSpace(glob) ? "" : $", маска {glob}";

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.SearchText,
            TargetPath = target,
            ResolvedPath = target,
            Query = query,
            Glob = glob,
            CaseSensitive = caseSensitive,
            MaxResults = maxResults ?? 100,
            RunningText = $"Ищет «{shortQuery}» в {targetLabel}...",
            CompletedText = $"Поиск «{shortQuery}» в {targetLabel}",
            PreviewText = $"Путь: {GetDisplayPath(target)}\nЗапрос: {query}{globText}\n" +
                          $"Учитывать регистр: {(caseSensitive ? "да" : "нет")}\nМаксимум совпадений: {maxResults}"
        };
    }

    private AgentPreparedCall PrepareReadSkill(JsonElement args)
    {
        var id = GetRequiredString(args, "id").Trim();
        if (id.Length == 0)
            throw new AgentToolException("Параметр id не может быть пустым.");

        var enabledIds = SkillService.GetEffectiveSkillIds(_chat, _settings)
            .Where(enabled => !string.IsNullOrWhiteSpace(enabled))
            .Select(enabled => enabled.Trim())
            .ToList();

        var normalizedId = id.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? id[..^3] : id;
        if (!enabledIds.Contains(normalizedId, StringComparer.OrdinalIgnoreCase))
        {
            var available = enabledIds.Count == 0
                ? "нет подключённых навыков"
                : "доступные: " + string.Join(", ", enabledIds);
            throw new AgentToolException($"Навык «{id}» не подключён в этом чате ({available}).");
        }

        var skill = SkillService.FindSkill(normalizedId, _skillsDirectory)
                    ?? throw new AgentToolException($"Файл навыка «{normalizedId}» не найден.");

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.ReadSkill,
            TargetPath = skill.FilePath,
            ResolvedPath = skill.FilePath,
            SkillId = skill.Id,
            RunningText = $"Загружает навык «{skill.Name}»...",
            CompletedText = $"Загружен навык «{skill.Name}»",
            PreviewText = $"Навык: {skill.Name} ({skill.Id}.md)\n{skill.FilePath}"
        };
    }

    private AgentPreparedCall PrepareWriteFile(JsonElement args)
    {
        var rawPath = GetRequiredString(args, "path");
        var content = GetRequiredStringAllowEmpty(args, "content");
        var target = ResolvePath(rawPath);

        if (Directory.Exists(target))
            throw new AgentToolException($"Путь указывает на директорию: {target}");
        EnsureAllowed(target, isFile: true);

        var oldContent = "";
        var existed = File.Exists(target);
        if (existed)
        {
            EnsureTextFileAccessible(target);
            oldContent = ReadAllText(target);
        }

        var diff = TextDiff.Compute(oldContent, content);
        var fileName = Path.GetFileName(target);

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.WriteFile,
            TargetPath = target,
            ResolvedPath = target,
            NewContent = content,
            OldText = oldContent,
            Diff = diff.DiffText,
            AddedLines = diff.AddedLines,
            RemovedLines = diff.RemovedLines,
            RunningText = $"Записывает {fileName}...",
            CompletedText = $"Записан {fileName}",
            PreviewText = diff.DiffText.Length > 0
                ? diff.DiffText
                : existed
                    ? $"Файл: {target}\nСодержимое не изменится."
                    : $"Файл: {target}\nФайл будет создан (пустой)."
        };
    }

    private AgentPreparedCall PrepareEditFile(JsonElement args)
    {
        var rawPath = GetRequiredString(args, "path");
        var oldText = GetRequiredString(args, "old_text", "oldText");
        var newText = GetRequiredStringAllowEmpty(args, "new_text", "newText");
        var replaceAll = GetOptionalBool(args, "replace_all", "replaceAll", false);

        if (oldText.Length == 0)
            throw new AgentToolException("Параметр old_text не может быть пустым.");

        var target = ResolvePath(rawPath);
        if (!File.Exists(target))
            throw new AgentToolException($"Файл не найден: {target}");

        EnsureAllowed(target, isFile: true);
        EnsureTextFileAccessible(target);
        var oldContent = ReadAllText(target);

        var occurrences = CountOccurrences(oldContent, oldText);
        if (occurrences == 0)
            throw new AgentToolException("Указанный old_text не найден в файле.");
        if (occurrences > 1 && !replaceAll)
        {
            throw new AgentToolException(
                $"Текст old_text встречается {occurrences} раз(а). Уточните фрагмент или включите replace_all.");
        }

        var newContent = replaceAll
            ? oldContent.Replace(oldText, newText, StringComparison.Ordinal)
            : ReplaceFirst(oldContent, oldText, newText);
        if (newContent == oldContent)
            throw new AgentToolException("Новое содержимое совпадает с исходным.");

        var diff = TextDiff.Compute(oldContent, newContent);
        var fileName = Path.GetFileName(target);

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.EditFile,
            TargetPath = target,
            ResolvedPath = target,
            OldText = oldContent,
            NewContent = newContent,
            Diff = diff.DiffText,
            AddedLines = diff.AddedLines,
            RemovedLines = diff.RemovedLines,
            ReplaceAll = replaceAll,
            RunningText = $"Редактирует {fileName}...",
            CompletedText = $"Изменён {fileName}",
            PreviewText = diff.DiffText
        };
    }

    private AgentPreparedCall PrepareDeleteFile(JsonElement args)
    {
        var rawPath = GetRequiredString(args, "path");
        var target = ResolvePath(rawPath);
        if (Directory.Exists(target))
            throw new AgentToolException("delete_file удаляет только файлы, не директории.");
        if (!File.Exists(target))
            throw new AgentToolException($"Файл не найден: {target}");

        EnsureAllowed(target, isFile: true);

        var oldContent = "";
        try
        {
            if (IsProbablyTextFile(target))
                oldContent = ReadAllText(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or AgentToolException)
        {
            oldContent = "";
        }

        var diff = TextDiff.Compute(oldContent, "");
        var fileName = Path.GetFileName(target);

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.DeleteFile,
            TargetPath = target,
            ResolvedPath = target,
            Diff = diff.DiffText,
            AddedLines = 0,
            RemovedLines = diff.RemovedLines,
            RunningText = $"Удаляет {fileName}...",
            CompletedText = $"Удалён {fileName}",
            PreviewText = diff.DiffText.Length > 0
                ? diff.DiffText
                : $"Файл: {target}\nФайл будет удалён."
        };
    }

    private string ExecuteListFiles(AgentPreparedCall prepared, CancellationToken ct)
    {
        var target = prepared.ResolvedPath!;
        var builder = new StringBuilder();
        var count = 0;

        if (File.Exists(target))
        {
            var info = new FileInfo(target);
            return FormatEntry(GetDisplayPath(target), info.Length);
        }

        var root = FindContainingRoot(target) ?? target;
        var entries = new List<string>();
        EnumerateEntries(target, prepared.Recursive, root, entries, 500, ct);

        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            var isDirectory = Directory.Exists(entry);
            if (!isDirectory && !IsIncluded(entry, root)) continue;

            var relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
            if (isDirectory)
            {
                builder.Append(relative).AppendLine("/");
            }
            else
            {
                long size = 0;
                try
                {
                    size = new FileInfo(entry).Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Размер недоступен — покажем без него.
                }

                builder.AppendLine(FormatEntry(relative, size));
            }

            count++;
            if (count >= 500)
            {
                builder.AppendLine("… (список сокращён, показано не более 500 элементов)");
                break;
            }
        }

        if (count == 0)
            return $"В директории {GetDisplayPath(target)} нет доступных файлов.";

        return builder.ToString().TrimEnd();
    }

    private void EnumerateEntries(
        string directory,
        bool recursive,
        string root,
        List<string> results,
        int maxEntries,
        CancellationToken ct)
    {
        if (results.Count >= maxEntries) return;

        List<string> children;
        try
        {
            children = Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (directory.Equals(root, StringComparison.OrdinalIgnoreCase))
                throw new AgentToolException($"Не удалось прочитать директорию: {ex.Message}");
            return;
        }

        foreach (var entry in children)
        {
            ct.ThrowIfCancellationRequested();
            if (results.Count >= maxEntries) return;
            if (IsExcluded(entry, root)) continue;

            results.Add(entry);
            if (recursive && Directory.Exists(entry))
                EnumerateEntries(entry, true, root, results, maxEntries, ct);
        }
    }

    private string ExecuteReadFile(AgentPreparedCall prepared, CancellationToken ct)
    {
        var target = prepared.ResolvedPath!;
        var text = ReadAllText(target);
        var lines = SplitLines(text);
        var start = prepared.StartLine ?? 1;
        var end = prepared.EndLine ?? Math.Min(lines.Length, start + DefaultReadLines - 1);
        if (start > lines.Length)
            return $"Файл {GetDisplayPath(target)} содержит только {lines.Length} строк.";

        end = Math.Min(end, lines.Length);
        var maxEnd = Math.Min(end, start + MaxReadLines - 1);
        var builder = new StringBuilder();
        for (var i = start; i <= maxEnd; i++)
        {
            ct.ThrowIfCancellationRequested();
            builder.Append(i).Append(": ").AppendLine(lines[i - 1]);
        }

        if (maxEnd < end || (prepared.StartLine is null && prepared.EndLine is null && lines.Length > maxEnd))
        {
            builder.AppendLine($"… (показаны строки {start}–{maxEnd} из {lines.Length})");
        }

        return builder.ToString().TrimEnd();
    }

    private string ExecuteSearchText(AgentPreparedCall prepared, CancellationToken ct)
    {
        var target = prepared.ResolvedPath!;
        var root = FindContainingRoot(target) ?? (File.Exists(target) ? Path.GetDirectoryName(target)! : target);
        var query = prepared.Query ?? "";
        var comparison = prepared.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var maxResults = prepared.MaxResults <= 0 ? 100 : prepared.MaxResults;
        var files = new List<string>();

        if (File.Exists(target))
        {
            files.Add(target);
        }
        else
        {
            var entries = new List<string>();
            EnumerateEntries(target, recursive: true, root, entries, MaxSearchFiles * 2, ct);
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                if (Directory.Exists(entry)) continue;
                if (IsExcluded(entry, root)) continue;
                if (!IsIncluded(entry, root)) continue;
                if (!string.IsNullOrWhiteSpace(prepared.Glob)
                    && !GlobMatch(Path.GetFileName(entry), prepared.Glob))
                    continue;
                files.Add(entry);
                if (files.Count >= MaxSearchFiles) break;
            }
        }

        var builder = new StringBuilder();
        var matches = 0;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(file)) continue;
            if (!IsProbablyTextFile(file)) continue;

            long length;
            try
            {
                length = new FileInfo(file).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (length > MaxSearchFileBytes) continue;

            string[] lines;
            try
            {
                lines = SplitLines(File.ReadAllText(file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            for (var i = 0; i < lines.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (lines[i].IndexOf(query, comparison) < 0) continue;

                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                var lineText = lines[i].Length > 240 ? lines[i][..239] + "…" : lines[i];
                builder.Append(relative).Append(':').Append(i + 1).Append(": ").AppendLine(lineText);
                matches++;
                if (matches >= maxResults)
                {
                    builder.AppendLine($"… (показано не более {maxResults} совпадений)");
                    return builder.ToString().TrimEnd();
                }
            }
        }

        if (matches == 0)
            return $"Совпадений не найдено: «{query}».";
        return builder.ToString().TrimEnd();
    }

    private string ExecuteReadSkill(AgentPreparedCall prepared)
    {
        var skill = SkillService.FindSkill(prepared.SkillId ?? "", _skillsDirectory)
                    ?? throw new AgentToolException("Файл навыка не найден.");
        return skill.Content;
    }

    private string ExecuteWriteFile(AgentPreparedCall prepared)
    {
        var target = prepared.ResolvedPath!;
        var content = prepared.NewContent ?? "";
        var directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        AtomicFile.WriteAllText(target, content);
        return $"Файл записан: {GetDisplayPath(target)}\nСтрок: {SplitLines(content).Length}, " +
               $"добавлено: {prepared.AddedLines}, удалено: {prepared.RemovedLines}";
    }

    private string ExecuteEditFile(AgentPreparedCall prepared)
    {
        var target = prepared.ResolvedPath!;
        AtomicFile.WriteAllText(target, prepared.NewContent ?? "");
        return $"Файл изменён: {GetDisplayPath(target)}\nДобавлено строк: {prepared.AddedLines}, " +
               $"удалено строк: {prepared.RemovedLines}";
    }

    private string ExecuteDeleteFile(AgentPreparedCall prepared)
    {
        var target = prepared.ResolvedPath!;
        File.Delete(target);
        return $"Файл удалён: {GetDisplayPath(target)}";
    }

    private string GetDefaultRoot()
    {
        if (_allowedDirectories.Count > 0)
            return _allowedDirectories[0];

        if (_allowedFiles.Count > 0)
            return _allowedFiles[0];

        throw new AgentToolException(
            "Не заданы разрешённые директории. Добавьте рабочую папку в Настройках → Агент и навыки " +
            "или в контексте текущего чата.");
    }

    private List<string> GetResolutionRoots()
    {
        var roots = new List<string>(_allowedDirectories);
        foreach (var file in _allowedFiles)
        {
            var directory = Path.GetDirectoryName(file);
            if (!string.IsNullOrWhiteSpace(directory)
                && !roots.Contains(directory, StringComparer.OrdinalIgnoreCase))
            {
                roots.Add(directory);
            }
        }

        return roots;
    }

    private string ResolvePath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            throw new AgentToolException("Путь не указан.");

        var trimmed = rawPath.Trim().Trim('"');
        try
        {
            if (Path.IsPathRooted(trimmed))
                return Path.GetFullPath(trimmed);

            var roots = GetResolutionRoots();
            if (roots.Count == 0)
                GetDefaultRoot();

            string? fallback = null;
            foreach (var root in roots)
            {
                var candidate = Path.GetFullPath(Path.Combine(root, trimmed));
                fallback ??= candidate;
                if (File.Exists(candidate) || Directory.Exists(candidate))
                    return candidate;
            }

            return fallback!;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new AgentToolException($"Некорректный путь: {rawPath}");
        }
    }

    private void EnsureAllowed(string fullPath, bool isFile)
    {
        var root = FindContainingRoot(fullPath);
        var exactAllowedFile = _allowedFiles.Contains(fullPath, StringComparer.OrdinalIgnoreCase);
        if (root is null && !exactAllowedFile)
        {
            throw new AgentToolException(
                $"Доступ запрещён: путь вне разрешённых директорий — {fullPath}");
        }

        var relativeRoot = root ?? Path.GetDirectoryName(fullPath) ?? fullPath;
        var relativePath = Path.GetRelativePath(relativeRoot, fullPath);
        foreach (var pattern in _excludePatterns)
        {
            if (MatchesPathPattern(fullPath, relativePath, pattern))
            {
                throw new AgentToolException(
                    $"Доступ запрещён: путь попадает под исключение «{pattern}» — {fullPath}");
            }
        }

        if (isFile && _includePatterns.Count > 0 && !IsIncluded(fullPath, relativeRoot))
        {
            throw new AgentToolException(
                $"Файл не соответствует правилам включения — {fullPath}");
        }
    }

    private bool IsIncluded(string fullPath, string root)
    {
        if (_includePatterns.Count == 0) return true;
        var relative = Path.GetRelativePath(root, fullPath);
        return _includePatterns.Any(pattern => MatchesPathPattern(fullPath, relative, pattern));
    }

    private bool IsExcluded(string fullPath, string root)
    {
        var relative = Path.GetRelativePath(root, fullPath);
        return _excludePatterns.Any(pattern => MatchesPathPattern(fullPath, relative, pattern));
    }

    private string? FindContainingRoot(string fullPath)
    {
        string? best = null;
        foreach (var directory in _allowedDirectories)
        {
            if (!IsUnderDirectory(fullPath, directory)) continue;
            if (best is null || directory.Length > best.Length)
                best = directory;
        }

        return best;
    }

    private string GetDisplayPath(string fullPath)
    {
        var root = FindContainingRoot(fullPath);
        if (root is null)
        {
            var exactFile = _allowedFiles.FirstOrDefault(file =>
                string.Equals(file, fullPath, StringComparison.OrdinalIgnoreCase));
            if (exactFile is not null)
                return Path.GetFileName(exactFile);
            return fullPath;
        }

        var relative = Path.GetRelativePath(root, fullPath);
        return relative == "." ? Path.GetFileName(root) : relative.Replace('\\', '/');
    }

    private static void AddNormalizedPath(List<string> list, string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return;
        try
        {
            var full = Path.GetFullPath(rawPath.Trim());
            full = Path.TrimEndingDirectorySeparator(full);
            if (!list.Contains(full, StringComparer.OrdinalIgnoreCase))
                list.Add(full);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Некорректный путь в настройках игнорируем.
        }
    }

    private static bool IsUnderDirectory(string path, string directory)
    {
        var fullPath = Path.GetFullPath(path);
        var fullDirectory = Path.GetFullPath(directory);
        if (fullPath.Equals(fullDirectory, StringComparison.OrdinalIgnoreCase))
            return true;

        var prefix = fullDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? fullDirectory
            : fullDirectory + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesPathPattern(string fullPath, string relativePath, string pattern)
    {
        var normalizedPattern = pattern.Replace('\\', '/').Trim();
        if (normalizedPattern.Length == 0) return false;

        var relative = relativePath.Replace('\\', '/').TrimStart('/');
        if (relative == ".") relative = "";
        var full = fullPath.Replace('\\', '/');
        var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var hasWildcard = normalizedPattern.IndexOfAny(new[] { '*', '?' }) >= 0;
        var hasSlash = normalizedPattern.Contains('/');

        if (!hasWildcard)
        {
            if (hasSlash)
            {
                var normalized = normalizedPattern.TrimStart('/');
                return relative.Equals(normalized, StringComparison.OrdinalIgnoreCase)
                       || relative.StartsWith(normalized + "/", StringComparison.OrdinalIgnoreCase)
                       || full.Equals(normalizedPattern, StringComparison.OrdinalIgnoreCase)
                       || full.StartsWith(normalizedPattern.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);
            }

            return segments.Any(segment => segment.Equals(normalizedPattern, StringComparison.OrdinalIgnoreCase));
        }

        if (hasSlash)
        {
            if (GlobMatch(relative, normalizedPattern)) return true;
            if (normalizedPattern.StartsWith("**/", StringComparison.Ordinal)
                && GlobMatch(relative, normalizedPattern[3..]))
                return true;
            return GlobMatch(full, "**/" + normalizedPattern.TrimStart('/'))
                   || GlobMatch(full, normalizedPattern);
        }

        var fileName = Path.GetFileName(relative);
        if (GlobMatch(fileName, normalizedPattern)) return true;
        return segments.Any(segment => GlobMatch(segment, normalizedPattern));
    }

    private static bool GlobMatch(string text, string pattern)
    {
        try
        {
            var regex = "^" + GlobToRegex(pattern) + "$";
            return Regex.IsMatch(text, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string GlobToRegex(string pattern)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < pattern.Length; i++)
        {
            var ch = pattern[i];
            if (ch == '*')
            {
                if (i + 1 < pattern.Length && pattern[i + 1] == '*')
                {
                    i++;
                    if (i + 1 < pattern.Length && pattern[i + 1] == '/')
                    {
                        i++;
                        builder.Append("(?:.*/)?");
                    }
                    else
                    {
                        builder.Append(".*");
                    }
                }
                else
                {
                    builder.Append("[^/]*");
                }
            }
            else if (ch == '?')
            {
                builder.Append("[^/]");
            }
            else
            {
                builder.Append(Regex.Escape(ch.ToString()));
            }
        }

        return builder.ToString();
    }

    private static JsonElement ParseArguments(string argumentsJson)
    {
        try
        {
            var json = string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson;
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });

            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new AgentToolException("Аргументы инструмента должны быть JSON-объектом.");

            return document.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new AgentToolException($"Некорректные аргументы инструмента: {ex.Message}");
        }
    }

    private static string GetRequiredString(JsonElement args, params string[] names)
    {
        return GetRequiredStringCore(args, allowEmpty: false, names);
    }

    private static string GetRequiredStringAllowEmpty(JsonElement args, params string[] names)
    {
        return GetRequiredStringCore(args, allowEmpty: true, names);
    }

    private static string GetRequiredStringCore(JsonElement args, bool allowEmpty, params string[] names)
    {
        var value = GetOptionalString(args, names);
        if (value is null)
            throw new AgentToolException($"Не указан обязательный параметр {names[0]}.");

        if (!allowEmpty && value.Length == 0)
            throw new AgentToolException($"Параметр {names[0]} не может быть пустым.");

        return value;
    }

    private static string? GetOptionalString(JsonElement args, params string[] names)
    {
        foreach (var name in names)
        {
            if (!args.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.String) return value.GetString() ?? "";
            if (value.ValueKind == JsonValueKind.Null) return null;
            return value.ToString();
        }

        return null;
    }

    private static int? GetOptionalInt(JsonElement args, params string[] names)
    {
        foreach (var name in names)
        {
            if (!args.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
                return number;
            if (value.ValueKind == JsonValueKind.String
                && int.TryParse(value.GetString(), out var parsed))
                return parsed;
        }

        return null;
    }

    private static bool GetOptionalBool(JsonElement args, string name, bool fallback)
    {
        if (!args.TryGetProperty(name, out var value)) return fallback;
        return ParseBool(value, fallback);
    }

    private static bool GetOptionalBool(JsonElement args, string name, string alias, bool fallback)
    {
        if (args.TryGetProperty(name, out var value)) return ParseBool(value, fallback);
        if (args.TryGetProperty(alias, out value)) return ParseBool(value, fallback);
        return fallback;
    }

    private static bool ParseBool(JsonElement value, bool fallback)
    {
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(value.GetString(), out var parsed) => parsed,
            _ => fallback
        };
    }

    private static void EnsureTextFileAccessible(string path)
    {
        try
        {
            var length = new FileInfo(path).Length;
            if (length > 8 * 1024 * 1024)
                throw new AgentToolException("Файл слишком большой для чтения инструментом (более 8 МБ).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException($"Не удалось получить доступ к файлу: {ex.Message}");
        }
    }

    private static string ReadAllText(string path)
    {
        try
        {
            var data = File.ReadAllBytes(path);
            var text = Attachment.DecodeText(data);
            if (text is null)
                throw new AgentToolException("Файл не является текстовым (бинарные данные или неподдерживаемая кодировка).");
            return text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException($"Не удалось прочитать файл: {ex.Message}");
        }
    }

    private static bool IsProbablyTextFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxSearchFileBytes) return false;
            if (info.Length == 0) return true;

            using var stream = File.OpenRead(path);
            var buffer = new byte[Math.Min(4096, (int)Math.Min(info.Length, 4096))];
            var read = stream.Read(buffer, 0, buffer.Length);
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] == 0) return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string[] SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<string>();
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (normalized.EndsWith('\n'))
            normalized = normalized[..^1];
        return normalized.Length == 0 ? Array.Empty<string>() : normalized.Split('\n');
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while (true)
        {
            index = text.IndexOf(value, index, StringComparison.Ordinal);
            if (index < 0) return count;
            count++;
            index += value.Length;
        }
    }

    private static string ReplaceFirst(string text, string oldValue, string newValue)
    {
        var index = text.IndexOf(oldValue, StringComparison.Ordinal);
        if (index < 0) return text;
        return string.Concat(
            text.AsSpan(0, index),
            newValue,
            text.AsSpan(index + oldValue.Length));
    }

    private static string FormatEntry(string path, long size)
    {
        if (size < 1024) return $"{path} ({size} Б)";
        if (size < 1024 * 1024) return $"{path} ({size / 1024.0:0.#} КБ)";
        return $"{path} ({size / (1024.0 * 1024.0):0.#} МБ)";
    }

    private static string Truncate(string value, int maxChars)
    {
        if (value.Length <= maxChars) return value;
        var cut = Math.Max(0, maxChars - 40);
        return value[..cut] + "\n… (результат сокращён)";
    }
}
