using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Readers;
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

internal sealed class ArchiveEntryInfo
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    public bool IsDirectory { get; init; }
    public long Length { get; init; }
    public string? LinkTarget { get; init; }
}

internal sealed class OpenedArchive : IDisposable
{
    private readonly ZipArchive? _zip;
    private readonly SevenZipArchive? _sevenZip;
    private readonly List<IArchiveEntry>? _sevenZipEntries;

    public IReadOnlyList<ArchiveEntryInfo> Entries { get; }
    public bool IsSevenZip => _sevenZip is not null;

    private OpenedArchive(
        ZipArchive? zip,
        SevenZipArchive? sevenZip,
        List<IArchiveEntry>? sevenZipEntries,
        List<ArchiveEntryInfo> entries)
    {
        _zip = zip;
        _sevenZip = sevenZip;
        _sevenZipEntries = sevenZipEntries;
        Entries = entries;
    }

    public static OpenedArchive Open(string archivePath)
    {
        if (IsSevenZipPath(archivePath))
            return OpenSevenZip(archivePath);
        if (IsZipPath(archivePath))
            return OpenZip(archivePath);
        throw new AgentToolException("Поддерживаются только .zip и .7z архивы.");
    }

    private static OpenedArchive OpenZip(string archivePath)
    {
        var archive = ZipFile.OpenRead(archivePath);
        try
        {
            var entries = new List<ArchiveEntryInfo>(archive.Entries.Count);
            for (var i = 0; i < archive.Entries.Count; i++)
            {
                var entry = archive.Entries[i];
                var name = entry.FullName ?? "";
                var isDirectory = IsDirectoryName(name);
                entries.Add(new ArchiveEntryInfo
                {
                    Index = i,
                    Name = name,
                    IsDirectory = isDirectory,
                    Length = isDirectory ? 0 : entry.Length,
                    LinkTarget = null
                });
            }

            return new OpenedArchive(archive, null, null, entries);
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    private static OpenedArchive OpenSevenZip(string archivePath)
    {
        var archive = SevenZipArchive.Open(archivePath, new ReaderOptions());
        try
        {
            var entries = new List<ArchiveEntryInfo>();
            var archiveEntries = new List<IArchiveEntry>();
            var index = 0;
            foreach (var entry in archive.Entries)
            {
                var name = entry.Key ?? "";
                var isDirectory = entry.IsDirectory || IsDirectoryName(name);
                if (entry.IsEncrypted)
                    throw new AgentToolException("Зашифрованные .7z архивы не поддерживаются.");

                archiveEntries.Add(entry);
                entries.Add(new ArchiveEntryInfo
                {
                    Index = index,
                    Name = name,
                    IsDirectory = isDirectory,
                    Length = isDirectory ? 0 : Math.Max(0, entry.Size),
                    LinkTarget = string.IsNullOrWhiteSpace(entry.LinkTarget) ? null : entry.LinkTarget
                });
                index++;
            }

            return new OpenedArchive(null, archive, archiveEntries, entries);
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    public Stream OpenEntryStream(int index, string expectedName)
    {
        if (_zip is not null)
        {
            var entry = ResolveZipEntry(index, expectedName);
            return IsDirectoryName(entry.FullName ?? "") ? Stream.Null : entry.Open();
        }

        if (_sevenZipEntries is not null)
        {
            var entry = ResolveSevenZipEntry(index, expectedName);
            return entry.IsDirectory || IsDirectoryName(entry.Key ?? "")
                ? Stream.Null
                : entry.OpenEntryStream();
        }

        throw new AgentToolException("Архив не открыт.");
    }

    private ZipArchiveEntry ResolveZipEntry(int index, string expectedName)
    {
        if (index >= 0 && index < _zip!.Entries.Count)
        {
            var candidate = _zip.Entries[index];
            if (string.IsNullOrEmpty(expectedName)
                || string.Equals(candidate.FullName, expectedName, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        if (!string.IsNullOrEmpty(expectedName))
        {
            var found = _zip!.Entries.FirstOrDefault(entry =>
                string.Equals(entry.FullName, expectedName, StringComparison.Ordinal));
            if (found is not null) return found;
        }

        throw new AgentToolException("Структура архива изменилась во время распаковки.");
    }

    private IArchiveEntry ResolveSevenZipEntry(int index, string expectedName)
    {
        if (_sevenZipEntries is not null && index >= 0 && index < _sevenZipEntries.Count)
        {
            var candidate = _sevenZipEntries[index];
            if (string.IsNullOrEmpty(expectedName)
                || string.Equals(candidate.Key ?? "", expectedName, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        if (_sevenZipEntries is not null && !string.IsNullOrEmpty(expectedName))
        {
            var found = _sevenZipEntries.FirstOrDefault(entry =>
                string.Equals(entry.Key ?? "", expectedName, StringComparison.Ordinal));
            if (found is not null) return found;
        }

        throw new AgentToolException("Структура архива изменилась во время распаковки.");
    }

    public static bool IsSupportedArchiveExtension(string path) =>
        IsZipPath(path) || IsSevenZipPath(path);

    private static bool IsZipPath(string path) =>
        path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    private static bool IsSevenZipPath(string path) =>
        path.EndsWith(".7z", StringComparison.OrdinalIgnoreCase);

    private static bool IsDirectoryName(string name) =>
        name.EndsWith('/') || name.EndsWith('\\');

    public void Dispose()
    {
        _zip?.Dispose();
        _sevenZip?.Dispose();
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
    public string? ImagePath { get; init; }

    internal string? ResolvedPath { get; init; }
    internal string? SecondaryPath { get; init; }
    internal string? NewContent { get; init; }
    internal string? OldText { get; init; }
    internal string? NewText { get; init; }
    internal string? Query { get; init; }
    internal string? Glob { get; init; }
    internal string? SkillId { get; init; }
    internal bool VisionUnsupported { get; init; }
    internal bool Overwrite { get; init; }
    internal bool IsDirectoryOperation { get; init; }
    internal int? StartLine { get; init; }
    internal int? EndLine { get; init; }
    internal int MaxResults { get; init; }
    internal bool Recursive { get; init; }
    internal bool CaseSensitive { get; init; }
    internal bool ReplaceAll { get; init; }
    internal bool UseRegex { get; init; }
    internal int ContextLines { get; init; }
    internal string? FindKind { get; init; }
    internal string? Command { get; init; }
    internal string? Url { get; init; }
    internal int MaxChars { get; init; }
    internal List<AgentArchivePlanEntry>? ArchiveEntries { get; init; }
    internal int ArchiveEntryCount { get; init; }
    internal int ArchiveDirectoryCount { get; init; }
    internal long ArchiveTotalBytes { get; init; }
    internal List<string>? BatchArchives { get; init; }
    internal bool Flatten { get; init; }
    internal bool StripSingleRoot { get; init; }
    internal string? ConflictMode { get; init; }
    internal bool DryRun { get; init; }
    internal List<BatchFileOperationPlan>? BatchFileOperations { get; init; }
    internal bool SkipMissing { get; init; }
}

internal sealed class AgentArchivePlanEntry
{
    public int Index { get; init; }
    public string EntryName { get; init; } = "";
    public string FullPath { get; init; } = "";
    public bool IsDirectory { get; init; }
    public long Length { get; init; }
}

internal sealed class BatchArchiveEntryPlan
{
    public int EntryIndex { get; init; }
    public string EntryName { get; init; } = "";
    public string RelativePath { get; init; } = "";
    public string FullPath { get; init; } = "";
    public bool IsDirectory { get; init; }
    public long Length { get; init; }
}

internal sealed class BatchArchivePlan
{
    public string ArchivePath { get; init; } = "";
    public List<BatchArchiveEntryPlan> Entries { get; } = new();
    public List<string> RootFolders { get; } = new();
    public int RootFileCount { get; set; }
    public int FileCount { get; set; }
    public int DirectoryCount { get; set; }
    public long TotalBytes { get; set; }
    public string? StrippedRoot { get; set; }
}

internal sealed class BatchArchivePreScan
{
    public string ArchivePath { get; init; } = "";
    public string? Error { get; set; }
    public List<ArchiveEntryInfo>? Entries { get; set; }
    public int EntryCount { get; set; }
    public int FileCount { get; set; }
    public int DirectoryCount { get; set; }
    public long TotalBytes { get; set; }
}

internal sealed class BatchArchiveOutcome
{
    public string ArchivePath { get; init; } = "";
    public string? Error { get; set; }
    public string? StrippedRoot { get; set; }
    public List<string> RootFolders { get; } = new();
    public int RootFileCount { get; set; }
    public int FileCount { get; set; }
    public int DirectoryCount { get; set; }
    public long TotalBytes { get; set; }
    public int ProcessedFiles { get; set; }
    public int SkippedFiles { get; set; }
    public int RenamedFiles { get; set; }
    public int ConflictCount { get; set; }
}

internal sealed class BatchFileOperationPlan
{
    public int Index { get; set; }
    public string SourcePath { get; set; } = "";
    public string DestinationPath { get; set; } = "";
    public string RawSource { get; set; } = "";
    public string RawDestination { get; set; } = "";
    public string SourceDisplay { get; set; } = "";
    public string DestinationDisplay { get; set; } = "";
    public bool IsDirectory { get; set; }
    public bool Overwrite { get; set; }
    public string ConflictMode { get; set; } = "error";
    public string? Error { get; set; }
}

internal enum BatchFileOperationStatus
{
    Processed,
    Skipped,
    Error
}

internal sealed class BatchFileOperationOutcome
{
    public BatchFileOperationStatus Status { get; init; }
    public bool Conflict { get; init; }
    public string Message { get; init; } = "";
}

public sealed partial class AgentToolExecutor
{
    private const int MaxReadLines = 1000;
    private const int DefaultReadLines = 400;
    private const int MaxSearchResults = 500;
    private const int MaxSearchFileBytes = 1024 * 1024;
    private const int MaxSearchFiles = 4000;
    private const int MaxToolResultChars = 24000;
    private const int MaxArchiveEntries = 5000;
    private const long MaxArchiveTotalBytes = 512L * 1024 * 1024;
    private const int MaxArchiveListEntries = 1000;
    private const int MaxBatchArchives = 200;
    private const long MaxBatchTotalBytes = 2L * 1024 * 1024 * 1024;
    private const int MaxBatchFileOperations = 500;
    private const int MaxFindEntries = 50000;
    private const int CommandTimeoutSeconds = 60;
    private const int MaxCommandOutputChars = 10000;
    private const int MaxHttpResponseBytes = 2 * 1024 * 1024;

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private readonly AgentSettings _settings;
    private readonly ChatSession _chat;
    private readonly string? _skillsDirectory;
    private readonly bool _supportsVision;
    private readonly Func<string?>? _clipboardReader;
    private readonly Action<string>? _clipboardWriter;
    private readonly List<string> _allowedDirectories = new();
    private readonly List<string> _allowedFiles = new();
    private readonly List<string> _includePatterns;
    private readonly List<string> _excludePatterns;

    public AgentToolExecutor(
        AgentSettings settings,
        ChatSession chat,
        string? skillsDirectory = null,
        bool supportsVision = true,
        Func<string?>? clipboardReader = null,
        Action<string>? clipboardWriter = null)
    {
        _settings = settings;
        _chat = chat;
        _skillsDirectory = skillsDirectory;
        _supportsVision = supportsVision;
        _clipboardReader = clipboardReader;
        _clipboardWriter = clipboardWriter;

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
            AgentToolNames.GetFileInfo => PrepareGetFileInfo(args),
            AgentToolNames.CreateDirectory => PrepareCreateDirectory(args),
            AgentToolNames.CopyFile => PrepareCopyFile(args),
            AgentToolNames.MoveFile => PrepareMoveFile(args),
            AgentToolNames.BatchCreateDirectories => PrepareBatchFileOperations(args, AgentToolNames.BatchCreateDirectories),
            AgentToolNames.BatchCopyFiles => PrepareBatchFileOperations(args, AgentToolNames.BatchCopyFiles),
            AgentToolNames.BatchMoveFiles => PrepareBatchFileOperations(args, AgentToolNames.BatchMoveFiles),
            AgentToolNames.BatchDeleteFiles => PrepareBatchFileOperations(args, AgentToolNames.BatchDeleteFiles),
            AgentToolNames.ListArchive => PrepareListArchive(args),
            AgentToolNames.ExtractArchive => PrepareExtractArchive(args),
            AgentToolNames.BatchExtractArchive => PrepareBatchExtractArchive(args),
            AgentToolNames.CreateArchive => PrepareCreateArchive(args),
            AgentToolNames.ReadImage => PrepareReadImage(args),
            AgentToolNames.FindFiles => PrepareFindFiles(args),
            AgentToolNames.RunCommand => PrepareRunCommand(args),
            AgentToolNames.FetchUrl => PrepareFetchUrl(args),
            AgentToolNames.WebSearch => PrepareWebSearch(args),
            AgentToolNames.ReadClipboard => PrepareReadClipboard(),
            AgentToolNames.WriteClipboard => PrepareWriteClipboard(args),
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
            AgentToolNames.GetFileInfo => ExecuteGetFileInfo(prepared),
            AgentToolNames.CreateDirectory => ExecuteCreateDirectory(prepared),
            AgentToolNames.CopyFile => ExecuteCopyFile(prepared),
            AgentToolNames.MoveFile => ExecuteMoveFile(prepared),
            AgentToolNames.BatchCreateDirectories => ExecuteBatchFileOperations(prepared, ct),
            AgentToolNames.BatchCopyFiles => ExecuteBatchFileOperations(prepared, ct),
            AgentToolNames.BatchMoveFiles => ExecuteBatchFileOperations(prepared, ct),
            AgentToolNames.BatchDeleteFiles => ExecuteBatchFileOperations(prepared, ct),
            AgentToolNames.ListArchive => ExecuteListArchive(prepared),
            AgentToolNames.ExtractArchive => ExecuteExtractArchive(prepared, ct),
            AgentToolNames.BatchExtractArchive => ExecuteBatchExtractArchive(prepared, ct),
            AgentToolNames.CreateArchive => ExecuteCreateArchive(prepared, ct),
            AgentToolNames.ReadImage => ExecuteReadImage(prepared),
            AgentToolNames.FindFiles => ExecuteFindFiles(prepared, ct),
            AgentToolNames.RunCommand => ExecuteRunCommandAsync(prepared, ct).GetAwaiter().GetResult(),
            AgentToolNames.FetchUrl => ExecuteFetchUrlAsync(prepared, ct).GetAwaiter().GetResult(),
            AgentToolNames.WebSearch => ExecuteWebSearchAsync(prepared, ct).GetAwaiter().GetResult(),
            AgentToolNames.ReadClipboard => ExecuteReadClipboard(),
            AgentToolNames.WriteClipboard => ExecuteWriteClipboard(prepared),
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

        EnsureAllowedLocation(target);
        if (!File.Exists(target) && !Directory.Exists(target))
            throw new AgentToolException($"Путь не найден: {target}");

        EnsureAllowed(target, File.Exists(target));

        var glob = GetOptionalString(args, "glob");
        var caseSensitive = GetOptionalBool(args, "case_sensitive", "caseSensitive", false);
        var useRegex = GetOptionalBool(args, "use_regex", "useRegex", false);
        if (useRegex)
            BuildSearchRegex(query, caseSensitive);
        var context = GetOptionalInt(args, "context", "context_lines", "contextLines") ?? 1;
        context = Math.Clamp(context, 0, 5);
        var maxResults = GetOptionalInt(args, "max_results", "maxResults");
        maxResults = maxResults is int value ? Math.Clamp(value, 1, MaxSearchResults) : 100;

        var shortQuery = query.Length > 40 ? query[..39] + "…" : query;
        var targetLabel = Path.GetFileName(Path.TrimEndingDirectorySeparator(target));
        if (string.IsNullOrEmpty(targetLabel)) targetLabel = GetDisplayPath(target);
        var globText = string.IsNullOrWhiteSpace(glob) ? "" : $", маска {glob}";
        var modeText = useRegex ? ", регулярное выражение" : "";

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.SearchText,
            TargetPath = target,
            ResolvedPath = target,
            Query = query,
            Glob = glob,
            CaseSensitive = caseSensitive,
            UseRegex = useRegex,
            ContextLines = context,
            MaxResults = maxResults ?? 100,
            RunningText = $"Ищет «{shortQuery}» в {targetLabel}...",
            CompletedText = $"Поиск «{shortQuery}» в {targetLabel}",
            PreviewText = $"Путь: {GetDisplayPath(target)}\nЗапрос: {query}{globText}{modeText}\n" +
                          $"Учитывать регистр: {(caseSensitive ? "да" : "нет")}\n" +
                          $"Строк контекста: {context}\nМаксимум совпадений: {maxResults}"
        };
    }

    private AgentPreparedCall PrepareFindFiles(JsonElement args)
    {
        var rawPath = GetOptionalString(args, "path", "directory", "folder");
        var target = string.IsNullOrWhiteSpace(rawPath)
            ? GetDefaultRoot()
            : ResolvePath(rawPath);
        EnsureAllowedLocation(target);
        if (!Directory.Exists(target))
        {
            throw new AgentToolException(File.Exists(target)
                ? $"find_files ищет только в директориях, а указан файл: {target}"
                : $"Директория не найдена: {target}");
        }

        EnsureAllowed(target, isFile: false);
        var pattern = GetOptionalString(args, "pattern", "query", "mask", "glob", "name");
        pattern = string.IsNullOrWhiteSpace(pattern) ? "*" : pattern.Trim();
        var kind = (GetOptionalString(args, "kind", "type") ?? "all").Trim().ToLowerInvariant();
        var findKind = kind switch
        {
            "" or "all" or "any" => "all",
            "file" or "files" => "files",
            "dir" or "dirs" or "directory" or "directories" or "folder" or "folders" => "directories",
            _ => throw new AgentToolException("Параметр kind должен быть all, files или directories.")
        };
        var maxResults = GetOptionalInt(args, "max_results", "maxResults", "limit");
        maxResults = maxResults is int value ? Math.Clamp(value, 1, 500) : 100;

        var rootName = Path.GetFileName(Path.TrimEndingDirectorySeparator(target));
        if (string.IsNullOrEmpty(rootName)) rootName = GetDisplayPath(target);
        var kindLabel = findKind switch
        {
            "files" => "файлы",
            "directories" => "папки",
            _ => "файлы и папки"
        };

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.FindFiles,
            TargetPath = target,
            ResolvedPath = target,
            Query = pattern,
            FindKind = findKind,
            MaxResults = maxResults ?? 100,
            RunningText = $"Ищет {kindLabel} по маске «{pattern}» в {rootName}...",
            CompletedText = $"Поиск {kindLabel} «{pattern}» в {rootName}",
            PreviewText = $"Путь: {GetDisplayPath(target)}\nМаска: {pattern}\nТип: {kindLabel}\n" +
                          $"Максимум результатов: {maxResults}"
        };
    }

    private AgentPreparedCall PrepareRunCommand(JsonElement args)
    {
        var command = GetRequiredString(args, "command", "cmd").Trim();
        if (command.Length == 0)
            throw new AgentToolException("Параметр command не может быть пустым.");

        var rawDirectory = GetOptionalString(
            args,
            "working_directory",
            "workingDirectory",
            "cwd",
            "directory",
            "workdir",
            "path");
        var workingDirectory = string.IsNullOrWhiteSpace(rawDirectory)
            ? GetDefaultRoot()
            : ResolvePath(rawDirectory);
        EnsureAllowedLocation(workingDirectory);
        if (File.Exists(workingDirectory))
            throw new AgentToolException($"Рабочая директория указывает на файл: {workingDirectory}");
        if (!Directory.Exists(workingDirectory))
            throw new AgentToolException($"Рабочая директория не найдена: {workingDirectory}");

        EnsureAllowed(workingDirectory, isFile: false);
        var displayDirectory = GetDisplayPath(workingDirectory);
        var previewCommand = command.Length > 4000 ? command[..4000] + "\n… (команда сокращена)" : command;

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.RunCommand,
            TargetPath = workingDirectory,
            ResolvedPath = workingDirectory,
            Command = command,
            RunningText = "Выполняет команду...",
            CompletedText = "Команда выполнена",
            PreviewText = $"Команда:\n{previewCommand}\n\nРабочая директория: {displayDirectory}\n" +
                          $"Таймаут: {CommandTimeoutSeconds} сек."
        };
    }

    private AgentPreparedCall PrepareFetchUrl(JsonElement args)
    {
        var rawUrl = GetRequiredString(args, "url", "link").Trim();
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new AgentToolException("Параметр url должен быть абсолютным http:// или https:// адресом.");
        }

        var maxChars = GetOptionalInt(args, "max_chars", "maxChars", "max_length", "maxLength");
        maxChars = maxChars is int value ? Math.Clamp(value, 1000, 20000) : 12000;
        var host = uri.Host;

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.FetchUrl,
            TargetPath = uri.ToString(),
            ResolvedPath = uri.ToString(),
            Url = uri.ToString(),
            MaxChars = maxChars ?? 12000,
            RunningText = $"Загружает {host}...",
            CompletedText = $"Загружена страница {host}",
            PreviewText = $"URL: {uri}\nЛимит текста: {maxChars} символов"
        };
    }

    private AgentPreparedCall PrepareWebSearch(JsonElement args)
    {
        var query = GetRequiredString(args, "query", "q").Trim();
        if (query.Length == 0)
            throw new AgentToolException("Параметр query не может быть пустым.");

        var maxResults = GetOptionalInt(args, "max_results", "maxResults", "limit");
        maxResults = maxResults is int value ? Math.Clamp(value, 1, 8) : 6;
        var shortQuery = query.Length > 40 ? query[..39] + "…" : query;

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.WebSearch,
            TargetPath = "DuckDuckGo",
            ResolvedPath = null,
            Query = query,
            MaxResults = maxResults ?? 6,
            RunningText = $"Ищет в интернете «{shortQuery}»...",
            CompletedText = $"Поиск в интернете «{shortQuery}»",
            PreviewText = $"Запрос: {query}\nПровайдер: DuckDuckGo (HTML)\nРезультатов: {maxResults}"
        };
    }

    private AgentPreparedCall PrepareReadClipboard()
    {
        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.ReadClipboard,
            TargetPath = "Буфер обмена",
            RunningText = "Читает буфер обмена...",
            CompletedText = "Прочитан буфер обмена",
            PreviewText = "Будет прочитан текст из системного буфера обмена."
        };
    }

    private AgentPreparedCall PrepareWriteClipboard(JsonElement args)
    {
        var text = GetRequiredStringAllowEmpty(args, "text", "content", "value");
        var preview = text.Length > 1000
            ? text[..1000] + $"\n… (ещё {text.Length - 1000} символов)"
            : text;
        if (preview.Length == 0) preview = "(пустой текст)";

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.WriteClipboard,
            TargetPath = "Буфер обмена",
            NewContent = text,
            RunningText = "Записывает в буфер обмена...",
            CompletedText = "Текст записан в буфер обмена",
            PreviewText = $"Будет записано в буфер обмена ({text.Length} символов):\n{preview}"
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

    private AgentPreparedCall PrepareGetFileInfo(JsonElement args)
    {
        var target = ResolvePath(GetRequiredString(args, "path", "file"));
        EnsureAllowedLocation(target);
        var isFile = File.Exists(target);
        var isDirectory = Directory.Exists(target);
        if (!isFile && !isDirectory)
            throw new AgentToolException($"Путь не найден: {target}");

        EnsureAllowed(target, isFile);
        var display = GetDisplayPath(target);
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(target));
        if (string.IsNullOrEmpty(name)) name = display;
        FileSystemInfo info = isFile ? new FileInfo(target) : new DirectoryInfo(target);
        var sizeLabel = isFile ? FormatByteSize(((FileInfo)info).Length) : "—";

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.GetFileInfo,
            TargetPath = target,
            ResolvedPath = target,
            RunningText = $"Получает сведения о {name}...",
            CompletedText = $"Получены сведения о {name}",
            PreviewText = $"Путь: {display}\nТип: {GetFileTypeLabel(target, isDirectory)}\n" +
                          $"Размер: {sizeLabel}\nСоздан: {info.CreationTime:yyyy-MM-dd HH:mm:ss}\n" +
                          $"Изменён: {info.LastWriteTime:yyyy-MM-dd HH:mm:ss}"
        };
    }

    private AgentPreparedCall PrepareCreateDirectory(JsonElement args)
    {
        var target = ResolvePath(GetRequiredString(args, "path"));
        EnsureAllowedLocation(target);
        if (File.Exists(target))
            throw new AgentToolException($"По пути уже существует файл: {target}");
        if (Directory.Exists(target))
            throw new AgentToolException($"Директория уже существует: {target}");

        EnsureAllowed(target, isFile: false);
        var display = GetDisplayPath(target);
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(target));
        if (string.IsNullOrEmpty(name)) name = display;

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.CreateDirectory,
            TargetPath = target,
            ResolvedPath = target,
            RunningText = $"Создаёт папку {name}...",
            CompletedText = $"Создана папка {name}",
            PreviewText = $"Папка: {display}\nБудет создана новая директория (включая недостающие родительские)."
        };
    }

    private AgentPreparedCall PrepareCopyFile(JsonElement args)
    {
        var source = ResolvePath(GetRequiredString(args, "source", "from", "source_path"));
        var destination = ResolvePath(GetRequiredString(args, "destination", "to", "destination_path", "target"));
        EnsureAllowedLocation(source);
        EnsureAllowedLocation(destination);
        if (!File.Exists(source))
            throw new AgentToolException($"Исходный файл не найден: {source}");
        EnsureAllowed(source, isFile: true);
        EnsureAllowed(destination, isFile: true);

        if (Directory.Exists(destination))
            throw new AgentToolException($"Путь назначения указывает на директорию: {destination}");
        if (source.Equals(destination, StringComparison.OrdinalIgnoreCase))
            throw new AgentToolException("Исходный и конечный пути совпадают.");

        var overwrite = GetOptionalBool(args, "overwrite", false);
        if (File.Exists(destination) && !overwrite)
        {
            throw new AgentToolException(
                $"Файл назначения уже существует: {destination}. Укажите overwrite=true для перезаписи.");
        }

        var sourceName = Path.GetFileName(source);
        var size = new FileInfo(source).Length;
        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.CopyFile,
            TargetPath = destination,
            ResolvedPath = source,
            SecondaryPath = destination,
            Overwrite = overwrite,
            RunningText = $"Копирует {sourceName}...",
            CompletedText = $"Скопирован {sourceName}",
            PreviewText = $"Источник: {GetDisplayPath(source)}\nНазначение: {GetDisplayPath(destination)}\n" +
                          $"Размер: {FormatByteSize(size)}\nПерезапись: {(overwrite ? "да" : "нет")}"
        };
    }

    private AgentPreparedCall PrepareMoveFile(JsonElement args)
    {
        var source = ResolvePath(GetRequiredString(args, "source", "from", "source_path"));
        var destination = ResolvePath(GetRequiredString(args, "destination", "to", "destination_path", "target"));
        EnsureAllowedLocation(source);
        var isFile = File.Exists(source);
        var isDirectory = Directory.Exists(source);
        if (!isFile && !isDirectory)
            throw new AgentToolException($"Исходный путь не найден: {source}");

        EnsureAllowed(source, isFile);
        if (isDirectory && IsAllowedRootDirectory(source))
            throw new AgentToolException("Нельзя перемещать корневую разрешённую директорию.");
        EnsureAllowedLocation(destination);
        EnsureAllowed(destination, isFile);
        if (source.Equals(destination, StringComparison.OrdinalIgnoreCase))
            throw new AgentToolException("Исходный и конечный пути совпадают.");

        if (isDirectory)
        {
            if (IsUnderDirectory(destination, source))
                throw new AgentToolException("Нельзя переместить папку внутрь самой себя.");
            if (File.Exists(destination) || Directory.Exists(destination))
                throw new AgentToolException($"Папка назначения уже существует: {destination}");
        }
        else if (File.Exists(destination) && !GetOptionalBool(args, "overwrite", false))
        {
            throw new AgentToolException(
                $"Файл назначения уже существует: {destination}. Укажите overwrite=true для перезаписи.");
        }

        var overwrite = !isDirectory && GetOptionalBool(args, "overwrite", false);
        var sourceName = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
        if (string.IsNullOrEmpty(sourceName)) sourceName = GetDisplayPath(source);

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.MoveFile,
            TargetPath = destination,
            ResolvedPath = source,
            SecondaryPath = destination,
            Overwrite = overwrite,
            IsDirectoryOperation = isDirectory,
            RunningText = $"{(isDirectory ? "Перемещает папку" : "Перемещает файл")} {sourceName}...",
            CompletedText = $"{(isDirectory ? "Перемещена папка" : "Перемещён файл")} {sourceName}",
            PreviewText = $"Источник: {GetDisplayPath(source)}\nНазначение: {GetDisplayPath(destination)}\n" +
                          $"Тип: {(isDirectory ? "Папка" : "Файл")}\nПерезапись: {(overwrite ? "да" : "нет")}"
        };
    }

    private AgentPreparedCall PrepareBatchFileOperations(JsonElement args, string toolName)
    {
        var elements = GetBatchOperationElements(args);
        if (elements.Count == 0)
            throw new AgentToolException("Не указаны операции для пакетного выполнения.");
        if (elements.Count > MaxBatchFileOperations)
        {
            throw new AgentToolException(
                $"Слишком много операций в одном вызове: {elements.Count}. Максимум — {MaxBatchFileOperations}; " +
                "разбейте на части.");
        }

        var dryRun = GetOptionalBool(args, "dry_run", "dryRun", false);
        var conflictMode = toolName == AgentToolNames.BatchDeleteFiles
            ? "error"
            : ParseBatchFileConflictMode(args, "error");
        if (toolName is AgentToolNames.BatchMoveFiles or AgentToolNames.BatchCopyFiles
            && string.IsNullOrWhiteSpace(GetOptionalString(args, "conflict"))
            && GetOptionalBool(args, "overwrite", false))
        {
            conflictMode = "overwrite";
        }

        var skipMissing = toolName == AgentToolNames.BatchDeleteFiles
            && (GetOptionalBool(args, "skip_missing", "skipMissing", false)
                || GetOptionalBool(args, "ignore_missing", "ignoreMissing", false));

        var plans = new List<BatchFileOperationPlan>(elements.Count);
        for (var i = 0; i < elements.Count; i++)
            plans.Add(BuildBatchFileOperationPlan(toolName, i + 1, elements[i], conflictMode));

        var invalidCount = plans.Count(plan => plan.Error is not null);
        var preview = new StringBuilder();
        preview.AppendLine($"Операций: {plans.Count}");
        preview.AppendLine($"dry_run: {(dryRun ? "да" : "нет")}");
        if (toolName == AgentToolNames.BatchDeleteFiles)
            preview.AppendLine($"skip_missing: {(skipMissing ? "да" : "нет")}");
        else
            preview.AppendLine($"conflict: {conflictMode}");
        if (invalidCount > 0)
            preview.AppendLine($"Ошибок валидации: {invalidCount}");
        preview.AppendLine("Операции:");
        foreach (var plan in plans.Take(20))
        {
            var line = $"{plan.Index}. {DescribeBatchFileOperation(plan, toolName)}";
            if (plan.Error is not null)
                line += $" — ошибка: {plan.Error}";
            preview.AppendLine(line);
        }

        if (plans.Count > 20)
            preview.AppendLine($"… ещё {plans.Count - 20}");
        if (dryRun)
            preview.AppendLine("Режим dry_run: изменения не вносятся, только проверка и план.");
        else
            preview.AppendLine(
                "Внимание: изменения будут внесены в файловую систему; существующие пути " +
                "обрабатываются по правилу conflict.");

        var targetPath = plans.Count == 1
            ? (string.IsNullOrEmpty(plans[0].DestinationDisplay)
                ? plans[0].SourceDisplay
                : plans[0].DestinationDisplay)
            : "";

        return new AgentPreparedCall
        {
            ToolName = toolName,
            TargetPath = targetPath,
            BatchFileOperations = plans,
            ConflictMode = conflictMode,
            DryRun = dryRun,
            SkipMissing = skipMissing,
            RunningText = GetBatchFileRunningText(toolName, plans.Count, dryRun),
            CompletedText = GetBatchFileCompletedText(toolName, plans.Count, dryRun),
            PreviewText = preview.ToString().TrimEnd()
        };
    }

    private static string ParseBatchFileConflictMode(JsonElement args, string fallback)
    {
        var conflictMode = (GetOptionalString(args, "conflict") ?? fallback).Trim().ToLowerInvariant();
        if (conflictMode.Length == 0) conflictMode = fallback;
        if (conflictMode is not ("error" or "skip" or "overwrite" or "rename"))
        {
            throw new AgentToolException(
                "Параметр conflict должен быть одним из: error, skip, overwrite, rename.");
        }

        return conflictMode;
    }

    private static List<JsonElement> GetBatchOperationElements(JsonElement args)
    {
        foreach (var name in new[] { "operations", "items", "ops", "paths" })
        {
            if (!args.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.Null) continue;
            if (value.ValueKind != JsonValueKind.Array)
                throw new AgentToolException($"Параметр {name} должен быть массивом операций.");

            var list = new List<JsonElement>();
            foreach (var item in value.EnumerateArray())
                list.Add(item);
            return list;
        }

        throw new AgentToolException("Не указан массив operations (список операций).");
    }

    private BatchFileOperationPlan BuildBatchFileOperationPlan(
        string toolName,
        int index,
        JsonElement element,
        string defaultConflictMode)
    {
        var plan = new BatchFileOperationPlan { Index = index, ConflictMode = defaultConflictMode };
        try
        {
            switch (toolName)
            {
                case AgentToolNames.BatchMoveFiles:
                case AgentToolNames.BatchCopyFiles:
                {
                    if (element.ValueKind != JsonValueKind.Object)
                        throw new AgentToolException("Операция должна быть объектом с полями source и destination.");

                    plan.RawSource = (GetOptionalString(element, "source", "from", "source_path") ?? "").Trim();
                    plan.RawDestination = (GetOptionalString(element, "destination", "to", "destination_path", "target") ?? "").Trim();
                    plan.Overwrite = GetOptionalBool(element, "overwrite", false);
                    plan.ConflictMode = plan.Overwrite ? "overwrite" : defaultConflictMode;
                    if (plan.RawSource.Length == 0)
                        throw new AgentToolException("Не указан обязательный параметр source.");
                    if (plan.RawDestination.Length == 0)
                        throw new AgentToolException("Не указан обязательный параметр destination.");

                    var source = ResolvePath(plan.RawSource);
                    var destination = ResolvePath(plan.RawDestination);
                    var sourceFileName = Path.GetFileName(source);
                    var destinationIsFolderHint = plan.RawDestination.EndsWith('\\')
                                                 || plan.RawDestination.EndsWith('/');

                    if (toolName == AgentToolNames.BatchCopyFiles)
                    {
                        if (Directory.Exists(destination) || destinationIsFolderHint)
                        {
                            if (File.Exists(destination))
                                throw new AgentToolException($"Путь назначения указывает на файл, а не на директорию: {destination}");
                            if (string.IsNullOrEmpty(sourceFileName))
                                throw new AgentToolException($"Не удалось определить имя файла источника: {source}");
                            destination = Path.Combine(destination, sourceFileName);
                        }
                    }
                    else
                    {
                        var sourceIsFile = File.Exists(source);
                        if (sourceIsFile && (Directory.Exists(destination) || destinationIsFolderHint))
                        {
                            if (File.Exists(destination))
                                throw new AgentToolException($"Путь назначения указывает на файл, а не на директорию: {destination}");
                            if (string.IsNullOrEmpty(sourceFileName))
                                throw new AgentToolException($"Не удалось определить имя файла источника: {source}");
                            destination = Path.Combine(destination, sourceFileName);
                        }
                    }

                    plan.SourcePath = source;
                    plan.DestinationPath = destination;
                    plan.SourceDisplay = GetDisplayPath(source);
                    plan.DestinationDisplay = GetDisplayPath(destination);

                    if (toolName == AgentToolNames.BatchCopyFiles)
                    {
                        EnsureAllowedLocation(source);
                        EnsureAllowedLocation(destination);
                        if (!File.Exists(source))
                            throw new AgentToolException($"Исходный файл не найден: {source}");
                        EnsureAllowed(source, isFile: true);
                        EnsureAllowed(destination, isFile: true);
                        if (Directory.Exists(destination))
                            throw new AgentToolException($"Путь назначения указывает на директорию: {destination}");
                        if (source.Equals(destination, StringComparison.OrdinalIgnoreCase))
                            throw new AgentToolException("Исходный и конечный пути совпадают.");
                        plan.IsDirectory = false;
                    }
                    else
                    {
                        EnsureAllowedLocation(source);
                        var isFile = File.Exists(source);
                        var isDirectory = Directory.Exists(source);
                        if (!isFile && !isDirectory)
                            throw new AgentToolException($"Исходный путь не найден: {source}");
                        EnsureAllowed(source, isFile);
                        if (isDirectory && IsAllowedRootDirectory(source))
                            throw new AgentToolException("Нельзя перемещать корневую разрешённую директорию.");
                        EnsureAllowedLocation(destination);
                        EnsureAllowed(destination, isFile);
                        if (source.Equals(destination, StringComparison.OrdinalIgnoreCase))
                            throw new AgentToolException("Исходный и конечный пути совпадают.");
                        if (isDirectory && IsUnderDirectory(destination, source))
                            throw new AgentToolException("Нельзя переместить папку внутрь самой себя.");
                        if (!isDirectory && Directory.Exists(destination))
                            throw new AgentToolException($"Путь назначения указывает на директорию: {destination}");
                        plan.IsDirectory = isDirectory;
                    }
                    break;
                }
                case AgentToolNames.BatchCreateDirectories:
                case AgentToolNames.BatchDeleteFiles:
                {
                    string rawPath;
                    if (element.ValueKind == JsonValueKind.String)
                        rawPath = (element.GetString() ?? "").Trim();
                    else if (element.ValueKind == JsonValueKind.Object)
                        rawPath = (GetOptionalString(element, "path", "file", "directory", "target") ?? "").Trim();
                    else
                        throw new AgentToolException("Операция должна быть объектом с полем path или строкой пути.");

                    plan.RawSource = rawPath;
                    if (rawPath.Length == 0)
                        throw new AgentToolException("Не указан обязательный параметр path.");

                    var target = ResolvePath(rawPath);
                    plan.SourcePath = target;
                    plan.SourceDisplay = GetDisplayPath(target);
                    EnsureAllowedLocation(target);
                    if (toolName == AgentToolNames.BatchCreateDirectories)
                    {
                        EnsureAllowed(target, isFile: false);
                        plan.IsDirectory = true;
                    }
                    else
                    {
                        if (Directory.Exists(target))
                            throw new AgentToolException("delete_file удаляет только файлы, не директории.");
                        EnsureAllowed(target, isFile: true);
                    }
                    break;
                }
                default:
                    throw new AgentToolException($"Неизвестный пакетный инструмент: {toolName}.");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            plan.Error = ex is AgentToolException ? ex.Message : $"ошибка: {ex.Message}";
            if (string.IsNullOrEmpty(plan.SourceDisplay))
                plan.SourceDisplay = plan.RawSource;
            if (string.IsNullOrEmpty(plan.DestinationDisplay))
                plan.DestinationDisplay = plan.RawDestination;
        }

        return plan;
    }

    private static string DescribeBatchFileOperation(BatchFileOperationPlan plan, string toolName)
    {
        var source = string.IsNullOrEmpty(plan.SourceDisplay) ? plan.RawSource : plan.SourceDisplay;
        if (string.IsNullOrEmpty(source)) source = "(путь не указан)";
        if (toolName is AgentToolNames.BatchMoveFiles or AgentToolNames.BatchCopyFiles)
        {
            var destination = string.IsNullOrEmpty(plan.DestinationDisplay)
                ? plan.RawDestination
                : plan.DestinationDisplay;
            if (string.IsNullOrEmpty(destination)) destination = "(путь не указан)";
            var verb = toolName == AgentToolNames.BatchMoveFiles ? "переместить" : "скопировать";
            var kind = plan.IsDirectory ? "папку" : "файл";
            return $"{verb} {kind}: {source} → {destination}";
        }

        return toolName switch
        {
            AgentToolNames.BatchDeleteFiles => $"удалить файл: {source}",
            AgentToolNames.BatchCreateDirectories => $"создать папку: {source}",
            _ => source
        };
    }

    private static string GetBatchFileRunningText(string toolName, int count, bool dryRun)
    {
        if (dryRun) return $"Анализирует {count} операций...";
        return toolName switch
        {
            AgentToolNames.BatchMoveFiles => $"Пакетно перемещает {count} операций...",
            AgentToolNames.BatchCopyFiles => $"Пакетно копирует {count} операций...",
            AgentToolNames.BatchDeleteFiles => $"Пакетно удаляет {count} операций...",
            AgentToolNames.BatchCreateDirectories => $"Пакетно создаёт папки: {count}...",
            _ => $"Выполняет {count} операций..."
        };
    }

    private static string GetBatchFileCompletedText(string toolName, int count, bool dryRun)
    {
        if (dryRun) return $"Проанализировано операций: {count}";
        return toolName switch
        {
            AgentToolNames.BatchMoveFiles => $"Пакетное перемещение завершено: {count} операций",
            AgentToolNames.BatchCopyFiles => $"Пакетное копирование завершено: {count} операций",
            AgentToolNames.BatchDeleteFiles => $"Пакетное удаление завершено: {count} операций",
            AgentToolNames.BatchCreateDirectories => $"Пакетное создание папок завершено: {count} операций",
            _ => $"Пакетная операция завершена: {count}"
        };
    }

    private AgentPreparedCall PrepareListArchive(JsonElement args)
    {
        var target = ResolvePath(GetRequiredString(args, "path", "archive", "file"));
        EnsureAllowedLocation(target);
        if (!File.Exists(target))
            throw new AgentToolException($"Архив не найден: {target}");
        EnsureAllowed(target, isFile: true);
        EnsureSupportedArchiveExtension(target);

        var name = Path.GetFileName(target);
        var size = new FileInfo(target).Length;
        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.ListArchive,
            TargetPath = target,
            ResolvedPath = target,
            RunningText = $"Просматривает архив {name}...",
            CompletedText = $"Просмотрен архив {name}",
            PreviewText = $"Архив: {GetDisplayPath(target)}\nРазмер: {FormatByteSize(size)}\n" +
                          "Содержимое будет показано без распаковки."
        };
    }

    private AgentPreparedCall PrepareExtractArchive(JsonElement args)
    {
        var archivePath = ResolvePath(GetRequiredString(args, "path", "archive", "file"));
        EnsureAllowedLocation(archivePath);
        if (!File.Exists(archivePath))
            throw new AgentToolException($"Архив не найден: {archivePath}");
        EnsureAllowed(archivePath, isFile: true);
        EnsureSupportedArchiveExtension(archivePath);

        var rawDestination = GetOptionalString(args, "destination", "target", "to");
        string destination;
        if (string.IsNullOrWhiteSpace(rawDestination))
        {
            var directory = Path.GetDirectoryName(archivePath) ?? "";
            destination = Path.Combine(directory, Path.GetFileNameWithoutExtension(archivePath));
        }
        else
        {
            destination = ResolvePath(rawDestination);
        }

        EnsureAllowedLocation(destination);
        EnsureAllowed(destination, isFile: false);
        if (File.Exists(destination))
            throw new AgentToolException($"Путь назначения указывает на файл: {destination}");
        var destinationRoot = Path.GetFullPath(destination);
        var overwrite = GetOptionalBool(args, "overwrite", false);
        var entries = new List<AgentArchivePlanEntry>();
        var fileCount = 0;
        var directoryCount = 0;
        long totalBytes = 0;

        try
        {
            using var archive = OpenedArchive.Open(archivePath);
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                if (!string.IsNullOrWhiteSpace(entry.LinkTarget))
                {
                    throw new AgentToolException(
                        "Архив содержит символическую ссылку; распаковка таких архивов не поддерживается.");
                }

                var isDirectory = entry.IsDirectory;
                if (!TryResolveArchiveEntryTarget(destinationRoot, entry.Name, out var fullPath))
                {
                    throw new AgentToolException(
                        $"Архив содержит недопустимый путь (Zip Slip): {entry.Name}");
                }

                if (fullPath.Equals(destinationRoot, StringComparison.OrdinalIgnoreCase))
                    continue;

                EnsureAllowed(fullPath, isFile: !isDirectory);
                var length = isDirectory ? 0 : entry.Length;
                if (entries.Count >= MaxArchiveEntries)
                {
                    throw new AgentToolException(
                        $"В архиве слишком много элементов (максимум {MaxArchiveEntries}).");
                }

                if (isDirectory)
                {
                    directoryCount++;
                }
                else
                {
                    fileCount++;
                    totalBytes += length;
                }

                if (totalBytes > MaxArchiveTotalBytes)
                {
                    throw new AgentToolException(
                        $"Суммарный размер распакованных файлов превышает {FormatByteSize(MaxArchiveTotalBytes)}.");
                }

                if (!overwrite)
                {
                    if (File.Exists(fullPath))
                        throw new AgentToolException(
                            $"Файл уже существует: {fullPath}. Укажите overwrite=true для перезаписи.");
                    if (isDirectory && File.Exists(fullPath))
                        throw new AgentToolException($"По пути папки существует файл: {fullPath}");
                }

                entries.Add(new AgentArchivePlanEntry
                {
                    Index = entry.Index,
                    EntryName = entry.Name,
                    FullPath = fullPath,
                    IsDirectory = isDirectory,
                    Length = length
                });
            }
        }
        catch (InvalidDataException ex)
        {
            throw new AgentToolException($"Не удалось открыть архив: {ex.Message}");
        }
        catch (EndOfStreamException ex)
        {
            throw new AgentToolException($"Не удалось открыть архив: {ex.Message}");
        }
        catch (SharpCompressException ex)
        {
            throw new AgentToolException($"Не удалось открыть архив: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException($"Не удалось прочитать архив: {ex.Message}");
        }

        var archiveName = Path.GetFileName(archivePath);
        var preview = new StringBuilder();
        preview.AppendLine($"Архив: {GetDisplayPath(archivePath)}");
        preview.AppendLine($"Назначение: {GetDisplayPath(destinationRoot)}");
        preview.AppendLine($"Файлов: {fileCount}, папок: {directoryCount}");
        preview.AppendLine($"Общий размер: {FormatByteSize(totalBytes)}");
        preview.AppendLine($"Перезапись: {(overwrite ? "да" : "нет")}");
        if (entries.Count > 0)
        {
            preview.AppendLine("Содержимое:");
            foreach (var entry in entries.Take(20))
                preview.AppendLine($"  {entry.EntryName}");
            if (entries.Count > 20)
                preview.AppendLine($"  … ещё {entries.Count - 20}");
        }

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.ExtractArchive,
            TargetPath = destinationRoot,
            ResolvedPath = archivePath,
            SecondaryPath = destinationRoot,
            Overwrite = overwrite,
            ArchiveEntries = entries,
            ArchiveEntryCount = fileCount,
            ArchiveDirectoryCount = directoryCount,
            ArchiveTotalBytes = totalBytes,
            RunningText = $"Распаковывает {archiveName}...",
            CompletedText = $"Распакован {archiveName}",
            PreviewText = preview.ToString().TrimEnd()
        };
    }

    private AgentPreparedCall PrepareBatchExtractArchive(JsonElement args)
    {
        var rawDestination = GetRequiredString(args, "destination", "target", "to");
        var destination = ResolvePath(rawDestination);
        EnsureAllowedLocation(destination);
        if (File.Exists(destination))
            throw new AgentToolException($"Путь назначения указывает на файл: {destination}");
        EnsureAllowed(destination, isFile: false);
        var destinationRoot = Path.GetFullPath(destination);

        var flatten = GetOptionalBool(args, "flatten", false);
        var stripSingleRoot = GetOptionalBool(args, "strip_single_root", "stripSingleRoot", true);
        var dryRun = GetOptionalBool(args, "dry_run", "dryRun", false);
        var conflictMode = (GetOptionalString(args, "conflict") ?? "skip").Trim().ToLowerInvariant();
        if (conflictMode.Length == 0) conflictMode = "skip";
        if (conflictMode is not ("skip" or "overwrite" or "rename" or "error"))
        {
            throw new AgentToolException(
                "Параметр conflict должен быть одним из: skip, overwrite, rename, error.");
        }

        var archives = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddArchive(string path)
        {
            if (seen.Add(path))
                archives.Add(path);
        }

        var explicitArchives = GetStringList(args, "archives", "archive", "files");
        var rawSourceDir = GetOptionalString(args, "source_dir", "sourceDir", "directory", "path");
        if (explicitArchives.Count == 0 && string.IsNullOrWhiteSpace(rawSourceDir))
            throw new AgentToolException("Укажите source_dir или archives (хотя бы один .zip или .7z архив).");

        var rawPattern = GetOptionalString(args, "pattern");
        var hasCustomPattern = !string.IsNullOrWhiteSpace(rawPattern);
        var pattern = hasCustomPattern ? rawPattern!.Trim() : "";
        var patternLabel = hasCustomPattern ? pattern : "*.zip, *.7z";
        string? sourceDir = null;
        if (!string.IsNullOrWhiteSpace(rawSourceDir))
        {
            sourceDir = ResolvePath(rawSourceDir);
            EnsureAllowedLocation(sourceDir);
            if (File.Exists(sourceDir))
                throw new AgentToolException($"source_dir указывает на файл, а не на папку: {sourceDir}");
            if (!Directory.Exists(sourceDir))
                throw new AgentToolException($"Папка с архивами не найдена: {sourceDir}");
            EnsureAllowed(sourceDir, isFile: false);

            var root = FindContainingRoot(sourceDir) ?? sourceDir;
            var entries = new List<string>();
            EnumerateEntries(sourceDir, recursive: false, root, entries, MaxFindEntries, CancellationToken.None);
            foreach (var entry in entries)
            {
                if (Directory.Exists(entry)) continue;
                if (!OpenedArchive.IsSupportedArchiveExtension(entry)) continue;
                if (!IsIncluded(entry, root)) continue;
                var relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
                if (hasCustomPattern && !MatchesGlobFilter(relative, Path.GetFileName(entry), pattern)) continue;
                AddArchive(Path.GetFullPath(entry));
            }
        }

        foreach (var rawArchive in explicitArchives)
        {
            if (string.IsNullOrWhiteSpace(rawArchive)) continue;
            var archivePath = ResolvePath(rawArchive);
            EnsureAllowedLocation(archivePath);
            EnsureAllowed(archivePath, isFile: true);
            AddArchive(archivePath);
        }

        if (archives.Count == 0)
        {
            throw new AgentToolException(sourceDir is not null
                ? $"В папке {GetDisplayPath(sourceDir)} не найдено .zip или .7z архивов " +
                  (hasCustomPattern ? $"по маске «{pattern}»." : ".")
                : "Не указаны архивы для распаковки.");
        }

        if (archives.Count > MaxBatchArchives)
        {
            throw new AgentToolException(
                $"Слишком много архивов в одном вызове: {archives.Count}. Максимум — {MaxBatchArchives}; " +
                "разбейте распаковку на части.");
        }

        var preview = new StringBuilder();
        preview.AppendLine($"Архивов: {archives.Count}");
        preview.AppendLine($"Назначение: {GetDisplayPath(destinationRoot)}");
        preview.AppendLine($"flatten: {(flatten ? "да" : "нет")}");
        preview.AppendLine($"strip_single_root: {(stripSingleRoot ? "да" : "нет")}");
        preview.AppendLine($"conflict: {conflictMode}");
        preview.AppendLine($"dry_run: {(dryRun ? "да" : "нет")}");
        if (sourceDir is not null)
            preview.AppendLine($"source_dir: {GetDisplayPath(sourceDir)} (маска {patternLabel})");
        preview.AppendLine("Архивы:");
        foreach (var archive in archives.Take(20))
            preview.AppendLine($"  {GetDisplayPath(archive)}");
        if (archives.Count > 20)
            preview.AppendLine($"  … ещё {archives.Count - 20}");
        if (dryRun)
        {
            preview.AppendLine("Режим dry_run: файлы записываться не будут, только анализ и план.");
        }
        else
        {
            preview.AppendLine(
                "Внимание: будет выполнена распаковка в целевую папку; существующие файлы " +
                "обрабатываются по правилу conflict.");
        }

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.BatchExtractArchive,
            TargetPath = destinationRoot,
            ResolvedPath = destinationRoot,
            BatchArchives = archives,
            Flatten = flatten,
            StripSingleRoot = stripSingleRoot,
            ConflictMode = conflictMode,
            DryRun = dryRun,
            RunningText = dryRun
                ? $"Анализирует {archives.Count} архивов..."
                : $"Распаковывает {archives.Count} архивов...",
            CompletedText = dryRun
                ? $"Проанализировано архивов: {archives.Count}"
                : $"Пакетная распаковка завершена: {archives.Count}",
            PreviewText = preview.ToString().TrimEnd()
        };
    }

    private AgentPreparedCall PrepareCreateArchive(JsonElement args)
    {
        var archivePath = ResolvePath(GetRequiredString(args, "archive", "path", "destination", "output"));
        if (!archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            archivePath += ".zip";
        EnsureAllowedLocation(archivePath);
        EnsureAllowed(archivePath, isFile: true);
        if (Directory.Exists(archivePath))
            throw new AgentToolException($"Путь архива указывает на директорию: {archivePath}");

        var overwrite = GetOptionalBool(args, "overwrite", false);
        if (File.Exists(archivePath) && !overwrite)
        {
            throw new AgentToolException(
                $"Архив уже существует: {archivePath}. Укажите overwrite=true для перезаписи.");
        }

        var sources = GetStringList(args, "sources", "source");
        if (sources.Count == 0)
            throw new AgentToolException("Укажите хотя бы один файл или папку в параметре sources.");

        var entries = new List<AgentArchivePlanEntry>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileCount = 0;
        var directoryCount = 0;
        long totalBytes = 0;

        foreach (var rawSource in sources)
        {
            var source = ResolvePath(rawSource);
            EnsureAllowedLocation(source);
            if (File.Exists(source))
            {
                EnsureAllowed(source, isFile: true);
                if (source.Equals(archivePath, StringComparison.OrdinalIgnoreCase))
                    throw new AgentToolException("Нельзя упаковать архив сам в себя.");
                var length = new FileInfo(source).Length;
                AddArchivePlanEntry(
                    entries,
                    seenNames,
                    Path.GetFileName(source),
                    source,
                    isDirectory: false,
                    length,
                    ref fileCount,
                    ref directoryCount,
                    ref totalBytes);
            }
            else if (Directory.Exists(source))
            {
                EnsureAllowed(source, isFile: false);
                if (IsUnderDirectory(archivePath, source))
                    throw new AgentToolException("Архив нельзя создавать внутри упаковываемой папки.");
                var rootName = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
                if (string.IsNullOrEmpty(rootName)) rootName = "root";
                AddArchivePlanEntry(
                    entries,
                    seenNames,
                    rootName + "/",
                    source,
                    isDirectory: true,
                    length: 0,
                    ref fileCount,
                    ref directoryCount,
                    ref totalBytes);
                EnumerateArchiveSources(
                    source,
                    rootName,
                    entries,
                    seenNames,
                    ref fileCount,
                    ref directoryCount,
                    ref totalBytes);
            }
            else
            {
                throw new AgentToolException($"Исходный путь не найден: {source}");
            }
        }

        var archiveName = Path.GetFileName(archivePath);
        var preview = new StringBuilder();
        preview.AppendLine($"Архив: {GetDisplayPath(archivePath)}");
        preview.AppendLine($"Элементов: {fileCount} файлов, {directoryCount} папок");
        preview.AppendLine($"Общий размер: {FormatByteSize(totalBytes)}");
        preview.AppendLine($"Перезапись: {(overwrite ? "да" : "нет")}");
        preview.AppendLine("Будет упаковано:");
        foreach (var entry in entries.Take(20))
            preview.AppendLine($"  {entry.EntryName}");
        if (entries.Count > 20)
            preview.AppendLine($"  … ещё {entries.Count - 20}");

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.CreateArchive,
            TargetPath = archivePath,
            ResolvedPath = archivePath,
            Overwrite = overwrite,
            ArchiveEntries = entries,
            ArchiveEntryCount = fileCount,
            ArchiveDirectoryCount = directoryCount,
            ArchiveTotalBytes = totalBytes,
            RunningText = $"Создаёт архив {archiveName}...",
            CompletedText = $"Создан архив {archiveName}",
            PreviewText = preview.ToString().TrimEnd()
        };
    }

    private AgentPreparedCall PrepareReadImage(JsonElement args)
    {
        var target = ResolvePath(GetRequiredString(args, "path", "file", "image"));
        EnsureAllowedLocation(target);
        if (Directory.Exists(target))
            throw new AgentToolException($"Путь указывает на директорию: {target}");
        if (!File.Exists(target))
            throw new AgentToolException($"Файл не найден: {target}");
        EnsureAllowed(target, isFile: true);

        if (!AttachmentService.TryGetImageMimeType(target, out var mime))
        {
            throw new AgentToolException(
                "Формат изображения не поддерживается. Доступны: .png, .jpg, .jpeg, .webp, .gif.");
        }

        long length;
        try
        {
            length = new FileInfo(target).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException($"Не удалось получить доступ к изображению: {ex.Message}");
        }

        if (length <= 0)
            throw new AgentToolException("Файл изображения пуст.");
        if (length > AttachmentService.MaxImageBytes)
        {
            throw new AgentToolException(
                $"Изображение слишком большое ({FormatByteSize(length)}). Максимум: " +
                $"{FormatByteSize(AttachmentService.MaxImageBytes)}.");
        }

        if (!LooksLikeImageFile(target))
            throw new AgentToolException($"Файл не является корректным изображением: {target}");

        var name = Path.GetFileName(target);
        var display = GetDisplayPath(target);
        if (!_supportsVision)
        {
            return new AgentPreparedCall
            {
                ToolName = AgentToolNames.ReadImage,
                TargetPath = target,
                ResolvedPath = target,
                VisionUnsupported = true,
                RunningText = $"Читает изображение {name}...",
                CompletedText = $"Изображение {name} не передано (Vision отключён)",
                PreviewText = $"Файл: {display}\nТип: {mime}\nРазмер: {FormatByteSize(length)}\n" +
                              "Модель не поддерживает просмотр изображений (Vision отключён в настройках профиля)."
            };
        }

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.ReadImage,
            TargetPath = target,
            ResolvedPath = target,
            ImagePath = target,
            RunningText = $"Читает изображение {name}...",
            CompletedText = $"Прочитано изображение {name}",
            PreviewText = $"Файл: {display}\nТип: {mime}\nРазмер: {FormatByteSize(length)}\n" +
                          "Изображение будет передано модели."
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
        var regex = prepared.UseRegex ? BuildSearchRegex(query, prepared.CaseSensitive) : null;
        var contextLines = Math.Clamp(prepared.ContextLines, 0, 5);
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
                if (!string.IsNullOrWhiteSpace(prepared.Glob))
                {
                    var relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
                    if (!MatchesGlobFilter(relative, Path.GetFileName(entry), prepared.Glob))
                        continue;
                }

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
                bool matched;
                if (regex is not null)
                {
                    try
                    {
                        matched = regex.IsMatch(lines[i]);
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        throw new AgentToolException("Превышен таймаут выполнения регулярного выражения.");
                    }
                }
                else
                {
                    matched = lines[i].IndexOf(query, comparison) >= 0;
                }

                if (!matched) continue;

                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (contextLines > 0)
                {
                    var start = Math.Max(0, i - contextLines);
                    var end = Math.Min(lines.Length - 1, i + contextLines);
                    for (var j = start; j <= end; j++)
                    {
                        builder.Append(j == i ? "" : "  ")
                            .Append(relative).Append(':').Append(j + 1).Append(": ")
                            .AppendLine(TruncateSearchLine(lines[j]));
                    }

                    builder.AppendLine();
                }
                else
                {
                    builder.Append(relative).Append(':').Append(i + 1).Append(": ")
                        .AppendLine(TruncateSearchLine(lines[i]));
                }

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

    private static string TruncateSearchLine(string line)
    {
        return line.Length > 240 ? line[..239] + "…" : line;
    }

    private static Regex BuildSearchRegex(string pattern, bool caseSensitive)
    {
        try
        {
            var options = RegexOptions.CultureInvariant
                          | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
            return new Regex(pattern, options, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException ex)
        {
            throw new AgentToolException($"Некорректное регулярное выражение: {ex.Message}");
        }
    }

    private static bool MatchesGlobFilter(string relative, string fileName, string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return true;
        var normalized = pattern.Trim().Replace('\\', '/');
        if (!normalized.Contains('/'))
            return GlobMatch(fileName, normalized);

        if (GlobMatch(relative, normalized)) return true;
        if (normalized.StartsWith("**/", StringComparison.Ordinal)
            && GlobMatch(relative, normalized[3..]))
        {
            return true;
        }

        return GlobMatch(relative, "**/" + normalized.TrimStart('/'));
    }

    private static bool MatchesFindPattern(string relative, string fileName, string pattern)
    {
        if (pattern is "*" or "**" or "**/*") return true;
        var normalized = pattern.Replace('\\', '/').Trim();
        if (normalized.Length == 0) return true;

        var hasWildcard = normalized.IndexOfAny(new[] { '*', '?' }) >= 0;
        if (!hasWildcard)
        {
            if (normalized.Contains('/'))
                return relative.Contains(normalized.Trim('/'), StringComparison.OrdinalIgnoreCase);
            return fileName.Contains(normalized, StringComparison.OrdinalIgnoreCase)
                   || relative.Contains(normalized, StringComparison.OrdinalIgnoreCase);
        }

        if (normalized.Contains('/'))
        {
            if (GlobMatch(relative, normalized)) return true;
            if (normalized.StartsWith("**/", StringComparison.Ordinal)
                && GlobMatch(relative, normalized[3..]))
            {
                return true;
            }

            return GlobMatch(relative, "**/" + normalized.TrimStart('/'));
        }

        return GlobMatch(fileName, normalized) || GlobMatch(relative, normalized);
    }

    private string ExecuteFindFiles(AgentPreparedCall prepared, CancellationToken ct)
    {
        var target = prepared.ResolvedPath!;
        var root = FindContainingRoot(target) ?? target;
        var pattern = string.IsNullOrWhiteSpace(prepared.Query) ? "*" : prepared.Query!;
        var kind = prepared.FindKind ?? "all";
        var maxResults = prepared.MaxResults <= 0 ? 100 : prepared.MaxResults;

        var entries = new List<string>();
        EnumerateEntries(target, recursive: true, root, entries, MaxFindEntries, ct);

        var builder = new StringBuilder();
        var count = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            var isDirectory = Directory.Exists(entry);
            if (isDirectory && kind == "files") continue;
            if (!isDirectory && kind == "directories") continue;
            if (!isDirectory && !IsIncluded(entry, root)) continue;

            var relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
            var fileName = Path.GetFileName(entry);
            if (!MatchesFindPattern(relative, fileName, pattern)) continue;

            builder.Append(relative);
            if (isDirectory) builder.Append('/');
            builder.AppendLine();
            count++;
            if (count >= maxResults)
            {
                builder.AppendLine($"… (показано не более {maxResults} результатов; уточните маску или путь)");
                break;
            }
        }

        if (count == 0)
            return $"Ничего не найдено по маске «{pattern}» в {GetDisplayPath(target)}.";
        return builder.ToString().TrimEnd();
    }

    private string ExecuteReadClipboard()
    {
        if (_clipboardReader is null)
            throw new AgentToolException("Буфер обмена недоступен в текущем окружении.");

        string? text;
        try
        {
            text = _clipboardReader();
        }
        catch (AgentToolException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new AgentToolException($"Не удалось прочитать буфер обмена: {ex.Message}");
        }

        if (string.IsNullOrEmpty(text))
            return "Буфер обмена пуст или не содержит текста.";

        const int maxChars = 20000;
        var content = text.Length > maxChars
            ? text[..maxChars] + "\n… (текст сокращён)"
            : text;
        return $"Текст из буфера обмена ({text.Length} символов):\n{content}";
    }

    private string ExecuteWriteClipboard(AgentPreparedCall prepared)
    {
        if (_clipboardWriter is null)
            throw new AgentToolException("Буфер обмена недоступен в текущем окружении.");

        var text = prepared.NewContent ?? "";
        try
        {
            _clipboardWriter(text);
        }
        catch (AgentToolException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new AgentToolException($"Не удалось записать в буфер обмена: {ex.Message}");
        }

        return $"Текст записан в буфер обмена ({text.Length} символов).";
    }

    private async Task<string> ExecuteRunCommandAsync(AgentPreparedCall prepared, CancellationToken ct)
    {
        var command = prepared.Command ?? "";
        var workingDirectory = prepared.ResolvedPath!;
        ct.ThrowIfCancellationRequested();

        var startInfo = new ProcessStartInfo
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        if (OperatingSystem.IsWindows())
        {
            var comSpec = Environment.GetEnvironmentVariable("ComSpec");
            startInfo.FileName = string.IsNullOrWhiteSpace(comSpec) ? "cmd.exe" : comSpec;
            startInfo.Arguments = $"/d /s /c \"{command}\"";
        }
        else
        {
            startInfo.FileName = "/bin/bash";
            startInfo.ArgumentList.Add("-lc");
            startInfo.ArgumentList.Add(command);
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
                throw new AgentToolException("Не удалось запустить процесс команды.");
        }
        catch (AgentToolException)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            throw new AgentToolException($"Не удалось запустить команду: {ex.Message}");
        }

        try
        {
            process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            // Поток ввода может быть уже закрыт процессом.
        }

        var stdout = new ProcessOutputCollector(MaxCommandOutputChars);
        var stderr = new ProcessOutputCollector(MaxCommandOutputChars);
        var stdoutTask = stdout.ReadAsync(process.StandardOutput);
        var stderrTask = stderr.ReadAsync(process.StandardError);
        var timedOut = false;

        using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(CommandTimeoutSeconds));
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                timedOut = !ct.IsCancellationRequested;
                TryKillProcessTree(process);
                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException(ct);
            }
        }

        try
        {
            await Task.WhenAny(
                Task.WhenAll(stdoutTask, stderrTask),
                Task.Delay(1500)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Потоки уже закрыты после завершения процесса.
        }

        if (ct.IsCancellationRequested)
            throw new OperationCanceledException(ct);

        var exitCode = -1;
        if (!timedOut)
        {
            try
            {
                exitCode = process.ExitCode;
            }
            catch (InvalidOperationException)
            {
                exitCode = -1;
            }
        }

        var builder = new StringBuilder();
        if (timedOut)
            builder.AppendLine($"Команда прервана по таймауту ({CommandTimeoutSeconds} сек).");
        builder.AppendLine($"exit_code: {exitCode}");

        var stdoutText = stdout.GetText().TrimEnd('\r', '\n');
        builder.AppendLine("stdout:");
        if (stdoutText.Length > 0)
            builder.AppendLine(stdoutText);
        else
            builder.AppendLine("(пусто)");
        if (stdout.Truncated)
            builder.AppendLine($"… (stdout обрезан до {MaxCommandOutputChars} символов)");

        var stderrText = stderr.GetText().TrimEnd('\r', '\n');
        builder.AppendLine("stderr:");
        if (stderrText.Length > 0)
            builder.AppendLine(stderrText);
        else
            builder.AppendLine("(пусто)");
        if (stderr.Truncated)
            builder.AppendLine($"… (stderr обрезан до {MaxCommandOutputChars} символов)");

        return builder.ToString().TrimEnd();
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException
                                   or System.ComponentModel.Win32Exception
                                   or NotSupportedException
                                   or IOException)
        {
            try
            {
                process.Kill();
            }
            catch (Exception inner) when (inner is InvalidOperationException
                                          or System.ComponentModel.Win32Exception
                                          or NotSupportedException
                                          or IOException)
            {
                // Процесс уже завершился.
            }
        }
    }

    private sealed class ProcessOutputCollector
    {
        private readonly object _sync = new();
        private readonly StringBuilder _builder = new();
        private readonly int _maxChars;

        public ProcessOutputCollector(int maxChars)
        {
            _maxChars = maxChars;
        }

        public bool Truncated { get; private set; }

        public async Task ReadAsync(StreamReader reader)
        {
            var buffer = new char[2048];
            try
            {
                while (true)
                {
                    var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false);
                    if (read <= 0) break;

                    lock (_sync)
                    {
                        var remaining = _maxChars - _builder.Length;
                        if (remaining > 0)
                        {
                            var take = Math.Min(remaining, read);
                            _builder.Append(buffer, 0, take);
                            if (take < read) Truncated = true;
                        }
                        else
                        {
                            Truncated = true;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                // Поток закрыт после завершения или принудительной остановки процесса.
            }
        }

        public string GetText()
        {
            lock (_sync)
                return _builder.ToString();
        }
    }

    private static readonly TimeSpan HtmlRegexTimeout = TimeSpan.FromSeconds(2);

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "Accept",
            "text/html,application/xhtml+xml,application/xml;q=0.9,text/plain;q=0.8,*/*;q=0.5");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "ru-RU,ru;q=0.9,en;q=0.8");
        return client;
    }

    private async Task<string> ExecuteFetchUrlAsync(AgentPreparedCall prepared, CancellationToken ct)
    {
        var url = prepared.Url!;
        var maxChars = prepared.MaxChars > 0 ? prepared.MaxChars : 12000;
        var (body, contentType, finalUrl) = await HttpGetTextAsync(url, MaxHttpResponseBytes, ct)
            .ConfigureAwait(false);

        var mediaType = contentType.Split(';')[0].Trim();
        var isHtml = mediaType.Contains("html", StringComparison.OrdinalIgnoreCase)
                     || mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase)
                     || (mediaType.Length == 0 && LooksLikeHtml(body));

        string text;
        if (isHtml)
        {
            try
            {
                text = HtmlToReadableText(body, finalUrl);
            }
            catch (RegexMatchTimeoutException)
            {
                throw new AgentToolException("Не удалось очистить HTML: превышен таймаут обработки страницы.");
            }
        }
        else
        {
            text = body.Trim();
        }

        if (text.Length == 0)
            text = "(страница не содержит читаемого текста)";
        if (text.Length > maxChars)
            text = text[..maxChars] + "\n… (текст сокращён)";

        var builder = new StringBuilder();
        builder.AppendLine($"URL: {finalUrl}");
        if (!string.IsNullOrWhiteSpace(contentType))
            builder.AppendLine($"Content-Type: {contentType}");
        builder.AppendLine();
        builder.Append(text);
        return builder.ToString().TrimEnd();
    }

    private async Task<string> ExecuteWebSearchAsync(AgentPreparedCall prepared, CancellationToken ct)
    {
        var query = prepared.Query ?? "";
        var maxResults = Math.Clamp(prepared.MaxResults <= 0 ? 6 : prepared.MaxResults, 1, 8);
        var url = "https://html.duckduckgo.com/html/?q=" + Uri.EscapeDataString(query);
        var (body, _, _) = await HttpGetTextAsync(url, MaxHttpResponseBytes, ct).ConfigureAwait(false);

        List<(string Title, string Url, string Snippet)> results;
        try
        {
            results = ParseDuckDuckGoResults(body, maxResults);
        }
        catch (RegexMatchTimeoutException)
        {
            throw new AgentToolException("Не удалось разобрать результаты поиска: превышен таймаут обработки.");
        }

        if (results.Count == 0)
            return $"По запросу «{query}» результаты не найдены.";

        var builder = new StringBuilder();
        for (var i = 0; i < results.Count; i++)
        {
            var result = results[i];
            builder.Append(i + 1).Append(". ").AppendLine(result.Title);
            builder.Append("   ").AppendLine(result.Url);
            if (!string.IsNullOrWhiteSpace(result.Snippet))
                builder.Append("   ").AppendLine(result.Snippet);
            if (i < results.Count - 1)
                builder.AppendLine();
        }

        return builder.ToString().TrimEnd();
    }

    private static async Task<(string Body, string ContentType, string FinalUrl)> HttpGetTextAsync(
        string url,
        int maxBytes,
        CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await SharedHttpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new AgentToolException(
                    $"HTTP-запрос вернул ошибку {(int)response.StatusCode} ({response.ReasonPhrase}).");
            }

            var contentType = response.Content.Headers.ContentType?.ToString() ?? "";
            var charset = response.Content.Headers.ContentType?.CharSet;
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var bytes = await ReadLimitedBytesAsync(stream, maxBytes, ct).ConfigureAwait(false);
            var body = DecodeHttpBody(bytes, charset);
            var finalUrl = response.RequestMessage?.RequestUri?.ToString() ?? url;
            return (body, contentType, finalUrl);
        }
        catch (AgentToolException)
        {
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            throw new AgentToolException($"Превышен таймаут загрузки: {url}");
        }
        catch (HttpRequestException ex)
        {
            throw new AgentToolException($"Не удалось загрузить {url}: {ex.Message}");
        }
        catch (IOException ex)
        {
            throw new AgentToolException($"Ошибка чтения ответа {url}: {ex.Message}");
        }
    }

    private static async Task<byte[]> ReadLimitedBytesAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        var total = 0;
        while (total < maxBytes)
        {
            var read = await stream
                .ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, maxBytes - total)), ct)
                .ConfigureAwait(false);
            if (read <= 0) break;
            memory.Write(buffer, 0, read);
            total += read;
        }

        return memory.ToArray();
    }

    private static string DecodeHttpBody(byte[] bytes, string? charset)
    {
        if (!string.IsNullOrWhiteSpace(charset))
        {
            var name = charset.Trim().Trim('"');
            try
            {
                return Encoding.GetEncoding(name).GetString(bytes);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                // Неизвестная кодировка — используем автоопределение.
            }
        }

        var decoded = Attachment.DecodeText(bytes);
        return decoded ?? Encoding.UTF8.GetString(bytes);
    }

    private static bool LooksLikeHtml(string body)
    {
        var trimmed = body.TrimStart();
        return trimmed.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("<html", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("<head", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("<body", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("<div", StringComparison.OrdinalIgnoreCase);
    }

    private static string HtmlToReadableText(string html, string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";

        var text = Regex.Replace(html, "<!--.*?-->", " ", RegexOptions.Singleline, HtmlRegexTimeout);
        text = Regex.Replace(
            text,
            @"<(script|style|noscript|svg|template|head)\b[^>]*>.*?</\1\s*>",
            " ",
            RegexOptions.IgnoreCase | RegexOptions.Singleline,
            HtmlRegexTimeout);

        text = Regex.Replace(
            text,
            @"<a\b(?<attrs>[^>]*)>(?<text>.*?)</a>",
            match =>
            {
                var inner = CleanHtmlFragment(match.Groups["text"].Value);
                if (inner.Length == 0) return "";
                var attrs = match.Groups["attrs"].Value;
                var hrefMatch = Regex.Match(
                    attrs,
                    @"href\s*=\s*(?:""(?<u>[^""]*)""|'(?<u>[^']*)'|(?<u>[^\s>]+))",
                    RegexOptions.IgnoreCase,
                    HtmlRegexTimeout);
                if (!hrefMatch.Success) return inner;

                var href = WebUtility.HtmlDecode(hrefMatch.Groups["u"].Value).Trim();
                if (href.Length == 0
                    || href.StartsWith('#')
                    || href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
                {
                    return inner;
                }

                return $"[{inner}]({ResolveRelativeUrl(href, baseUrl)})";
            },
            RegexOptions.IgnoreCase | RegexOptions.Singleline,
            HtmlRegexTimeout);

        text = Regex.Replace(
            text,
            @"<h[1-6]\b[^>]*>(.*?)</h[1-6]\s*>",
            match => "\n\n" + CleanHtmlFragment(match.Groups[1].Value) + "\n\n",
            RegexOptions.IgnoreCase | RegexOptions.Singleline,
            HtmlRegexTimeout);
        text = Regex.Replace(text, @"<li\b[^>]*>", "\n- ", RegexOptions.IgnoreCase, HtmlRegexTimeout);
        text = Regex.Replace(text, @"</li\s*>", "\n", RegexOptions.IgnoreCase, HtmlRegexTimeout);
        text = Regex.Replace(text, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase, HtmlRegexTimeout);
        text = Regex.Replace(
            text,
            @"</?(?:p|div|section|article|header|footer|main|aside|nav|tr|table|ul|ol|pre|blockquote|figure|figcaption|form|fieldset)\b[^>]*>",
            "\n",
            RegexOptions.IgnoreCase,
            HtmlRegexTimeout);
        text = Regex.Replace(text, @"</?(?:td|th)\b[^>]*>", " | ", RegexOptions.IgnoreCase, HtmlRegexTimeout);
        text = Regex.Replace(text, @"<[^>]+>", " ", RegexOptions.Singleline, HtmlRegexTimeout);
        text = WebUtility.HtmlDecode(text);

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var output = new List<string>();
        var pendingBlank = false;
        foreach (var rawLine in lines)
        {
            var line = Regex.Replace(rawLine, @"[ \t\f\v\u00A0]+", " ").Trim();
            if (line.Length == 0)
            {
                if (output.Count > 0) pendingBlank = true;
                continue;
            }

            if (pendingBlank && output.Count > 0)
                output.Add("");
            pendingBlank = false;
            output.Add(line);
        }

        return string.Join("\n", output).Trim();
    }

    private static string ResolveRelativeUrl(string href, string? baseUrl)
    {
        if (href.StartsWith("//", StringComparison.Ordinal))
            return "https:" + href;
        if (Uri.TryCreate(href, UriKind.Absolute, out _))
            return href;
        if (!string.IsNullOrWhiteSpace(baseUrl)
            && Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri)
            && Uri.TryCreate(baseUri, href, out var resolved))
        {
            return resolved.ToString();
        }

        return href;
    }

    private static string CleanHtmlFragment(string html)
    {
        var withoutTags = Regex.Replace(
            html,
            @"<[^>]+>",
            " ",
            RegexOptions.Singleline,
            HtmlRegexTimeout);
        var decoded = WebUtility.HtmlDecode(withoutTags);
        return Regex.Replace(decoded, @"\s+", " ", RegexOptions.None, HtmlRegexTimeout).Trim();
    }

    private static List<(string Title, string Url, string Snippet)> ParseDuckDuckGoResults(
        string html,
        int maxResults)
    {
        var results = new List<(string Title, string Url, string Snippet)>();
        var snippets = new List<(int Index, string Text)>();

        foreach (Match match in Regex.Matches(
                     html,
                     @"<(?:a|div|td|span)\b[^>]*class\s*=\s*(?:""[^""]*result__snippet[^""]*""|'[^']*result__snippet[^']*')[^>]*>.*?</(?:a|div|td|span)>",
                     RegexOptions.IgnoreCase | RegexOptions.Singleline,
                     HtmlRegexTimeout))
        {
            var openEnd = match.Value.IndexOf('>');
            var closeStart = match.Value.LastIndexOf("</", StringComparison.Ordinal);
            if (openEnd < 0 || closeStart <= openEnd) continue;
            var inner = match.Value[(openEnd + 1)..closeStart];
            var snippet = CleanHtmlFragment(inner);
            if (snippet.Length > 0)
                snippets.Add((match.Index, snippet));
        }

        var snippetIndex = 0;
        foreach (Match match in Regex.Matches(
                     html,
                     @"<a\b(?<attrs>[^>]*)>(?<text>.*?)</a>",
                     RegexOptions.IgnoreCase | RegexOptions.Singleline,
                     HtmlRegexTimeout))
        {
            var attrs = match.Groups["attrs"].Value;
            if (attrs.IndexOf("result__a", StringComparison.OrdinalIgnoreCase) < 0) continue;

            var hrefMatch = Regex.Match(
                attrs,
                @"href\s*=\s*(?:""(?<u>[^""]*)""|'(?<u>[^']*)'|(?<u>[^\s>]+))",
                RegexOptions.IgnoreCase,
                HtmlRegexTimeout);
            if (!hrefMatch.Success) continue;

            var url = ResolveDuckDuckGoUrl(hrefMatch.Groups["u"].Value);
            if (string.IsNullOrWhiteSpace(url)) continue;

            var title = CleanHtmlFragment(match.Groups["text"].Value);
            if (title.Length == 0) title = url;

            while (snippetIndex < snippets.Count && snippets[snippetIndex].Index < match.Index)
                snippetIndex++;

            var snippetText = "";
            if (snippetIndex < snippets.Count)
            {
                snippetText = snippets[snippetIndex].Text;
                snippetIndex++;
            }

            if (snippetText.Length > 300)
                snippetText = snippetText[..299] + "…";

            results.Add((title, url, snippetText));
            if (results.Count >= maxResults) break;
        }

        return results;
    }

    private static string ResolveDuckDuckGoUrl(string href)
    {
        var value = WebUtility.HtmlDecode(href).Trim();
        if (value.Length == 0) return "";
        if (value.StartsWith("//", StringComparison.Ordinal))
            value = "https:" + value;

        if (Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Host.EndsWith("duckduckgo.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.StartsWith("/l/", StringComparison.OrdinalIgnoreCase))
        {
            var query = uri.Query.TrimStart('?');
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                if (!pair[..eq].Equals("uddg", StringComparison.OrdinalIgnoreCase)) continue;

                var raw = pair[(eq + 1)..];
                try
                {
                    var decoded = Uri.UnescapeDataString(raw.Replace("+", "%20"));
                    if (decoded.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                        || decoded.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        return decoded;
                    }
                }
                catch (Exception ex) when (ex is UriFormatException or ArgumentException)
                {
                    // Некорректная ссылка редиректа — вернём исходный адрес.
                }
            }
        }

        return value;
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

    private string ExecuteGetFileInfo(AgentPreparedCall prepared)
    {
        var target = prepared.ResolvedPath!;
        var isFile = File.Exists(target);
        var isDirectory = Directory.Exists(target);
        if (!isFile && !isDirectory)
            throw new AgentToolException($"Путь больше не существует: {target}");

        EnsureAllowed(target, isFile);
        FileSystemInfo info = isFile ? new FileInfo(target) : new DirectoryInfo(target);
        var builder = new StringBuilder();
        builder.AppendLine($"Путь: {GetDisplayPath(target)}");
        builder.AppendLine($"Тип: {GetFileTypeLabel(target, isDirectory)}");
        if (isFile)
        {
            var length = ((FileInfo)info).Length;
            builder.AppendLine($"Размер: {FormatByteSize(length)} ({length} байт)");
        }
        else
        {
            builder.AppendLine("Размер: — (папка)");
            try
            {
                var count = Directory.EnumerateFileSystemEntries(target).Count();
                builder.AppendLine($"Элементов: {count}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Количество элементов недоступно — не критично.
            }
        }

        builder.AppendLine($"Создан: {info.CreationTime:yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine($"Изменён: {info.LastWriteTime:yyyy-MM-dd HH:mm:ss}");
        return builder.ToString().TrimEnd();
    }

    private string ExecuteCreateDirectory(AgentPreparedCall prepared)
    {
        var target = prepared.ResolvedPath!;
        try
        {
            Directory.CreateDirectory(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException($"Не удалось создать папку: {ex.Message}");
        }

        return $"Папка создана: {GetDisplayPath(target)}";
    }

    private string ExecuteCopyFile(AgentPreparedCall prepared)
    {
        var source = prepared.ResolvedPath!;
        var destination = prepared.SecondaryPath!;
        try
        {
            if (File.Exists(destination) && !prepared.Overwrite)
                throw new AgentToolException($"Файл назначения уже существует: {destination}");
            var directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.Copy(source, destination, prepared.Overwrite);
            var size = new FileInfo(destination).Length;
            return $"Файл скопирован: {GetDisplayPath(source)} → {GetDisplayPath(destination)}\n" +
                   $"Размер: {FormatByteSize(size)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException($"Не удалось скопировать файл: {ex.Message}");
        }
    }

    private string ExecuteMoveFile(AgentPreparedCall prepared)
    {
        var source = prepared.ResolvedPath!;
        var destination = prepared.SecondaryPath!;
        try
        {
            var isDirectory = prepared.IsDirectoryOperation || Directory.Exists(source);
            var directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            if (isDirectory)
            {
                if (File.Exists(destination) || Directory.Exists(destination))
                    throw new AgentToolException($"Папка назначения уже существует: {destination}");
                Directory.Move(source, destination);
                return $"Папка перемещена: {GetDisplayPath(source)} → {GetDisplayPath(destination)}";
            }

            if (File.Exists(destination) && !prepared.Overwrite)
                throw new AgentToolException($"Файл назначения уже существует: {destination}");
            File.Move(source, destination, prepared.Overwrite);
            return $"Файл перемещён: {GetDisplayPath(source)} → {GetDisplayPath(destination)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException($"Не удалось переместить: {ex.Message}");
        }
    }

    private string ExecuteBatchFileOperations(AgentPreparedCall prepared, CancellationToken ct)
    {
        var plans = prepared.BatchFileOperations ?? new List<BatchFileOperationPlan>();
        if (plans.Count == 0)
            throw new AgentToolException("Не указаны операции для пакетного выполнения.");
        if (plans.Count > MaxBatchFileOperations)
        {
            throw new AgentToolException(
                $"Слишком много операций в одном вызове: {plans.Count}. Максимум — {MaxBatchFileOperations}; " +
                "разбейте на части.");
        }

        var toolName = prepared.ToolName;
        var conflictMode = prepared.ConflictMode ?? "error";
        var dryRun = prepared.DryRun;
        var skipMissing = prepared.SkipMissing;
        var outcomes = new List<BatchFileOperationOutcome>(plans.Count);
        var plannedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var simulatedDeleted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var plan in plans)
        {
            ct.ThrowIfCancellationRequested();
            BatchFileOperationOutcome outcome;
            if (plan.Error is not null)
            {
                outcome = BatchError($"{DescribeBatchFileOperation(plan, toolName)} — {plan.Error}");
            }
            else
            {
                try
                {
                    outcome = toolName switch
                    {
                        AgentToolNames.BatchMoveFiles => ApplyBatchMoveFile(toolName, plan, dryRun, plannedTargets, ct),
                        AgentToolNames.BatchCopyFiles => ApplyBatchCopyFile(toolName, plan, dryRun, plannedTargets, ct),
                        AgentToolNames.BatchDeleteFiles => ApplyBatchDeleteFile(toolName, plan, dryRun, skipMissing, simulatedDeleted, ct),
                        AgentToolNames.BatchCreateDirectories => ApplyBatchCreateDirectory(toolName, plan, dryRun, plannedTargets, ct),
                        _ => throw new AgentToolException($"Неизвестный пакетный инструмент: {toolName}.")
                    };
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    outcome = BatchError(
                        $"{DescribeBatchFileOperation(plan, toolName)} — " +
                        $"{(ex is AgentToolException ? ex.Message : $"ошибка: {ex.Message}")}");
                }
            }

            outcomes.Add(outcome);
        }

        return FormatBatchFileResult(toolName, outcomes, conflictMode, dryRun, skipMissing);
    }

    private BatchFileOperationOutcome ApplyBatchMoveFile(
        string toolName,
        BatchFileOperationPlan plan,
        bool dryRun,
        HashSet<string> plannedTargets,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var source = plan.SourcePath;
        var destination = plan.DestinationPath;
        var isDirectory = plan.IsDirectory;
        var desc = DescribeBatchFileOperation(plan, toolName);
        var sourceExists = isDirectory ? Directory.Exists(source) : File.Exists(source);
        if (!sourceExists)
            return BatchError($"{desc} — исходный путь не найден: {GetDisplayPath(source)}");

        EnsureAllowedLocation(source);
        EnsureAllowed(source, isFile: !isDirectory);
        if (isDirectory && IsAllowedRootDirectory(source))
            return BatchError($"{desc} — нельзя перемещать корневую разрешённую директорию.");
        EnsureAllowedLocation(destination);
        EnsureAllowed(destination, isFile: !isDirectory);
        if (source.Equals(destination, StringComparison.OrdinalIgnoreCase))
            return BatchError($"{desc} — исходный и конечный пути совпадают.");
        if (isDirectory && IsUnderDirectory(destination, source))
            return BatchError($"{desc} — нельзя переместить папку внутрь самой себя.");
        if (!isDirectory && Directory.Exists(destination))
            return BatchError($"{desc} — путь назначения указывает на директорию: {GetDisplayPath(destination)}");

        var mode = plan.ConflictMode;
        var destinationExists = File.Exists(destination)
                                || Directory.Exists(destination)
                                || plannedTargets.Contains(destination);
        if (destinationExists)
        {
            if (mode == "skip")
            {
                return BatchSkipped(
                    $"{desc} — пропущено: путь назначения уже существует: {GetDisplayPath(destination)} (conflict=skip).",
                    conflict: true);
            }

            if (mode == "overwrite")
            {
                if (isDirectory || Directory.Exists(destination))
                {
                    return BatchError(
                        $"{desc} — конфликт: существующую папку нельзя перезаписать при перемещении (conflict=overwrite).");
                }

                if (dryRun)
                {
                    plannedTargets.Add(destination);
                    return BatchProcessed(
                        $"{desc} — будет перезаписан файл назначения (conflict=overwrite).",
                        conflict: true);
                }

                EnsureParentDirectory(destination);
                File.Move(source, destination, overwrite: true);
                plannedTargets.Add(destination);
                return BatchProcessed(
                    $"{desc} — файл перемещён с перезаписью (conflict=overwrite).",
                    conflict: true);
            }

            if (mode == "rename")
            {
                var unique = GetUniqueBatchFileTargetPath(destination, isDirectory, plannedTargets);
                if (dryRun)
                {
                    plannedTargets.Add(unique);
                    return BatchProcessed(
                        $"{desc} — конфликт: будет перемещено с новым именем: {GetDisplayPath(unique)} (conflict=rename).",
                        conflict: true);
                }

                EnsureParentDirectory(unique);
                if (isDirectory) Directory.Move(source, unique);
                else File.Move(source, unique, overwrite: false);
                plannedTargets.Add(unique);
                return BatchProcessed(
                    $"{desc} — перемещено с новым именем: {GetDisplayPath(unique)} (conflict=rename).",
                    conflict: true);
            }

            return BatchError(
                $"{desc} — конфликт: путь назначения уже существует: {GetDisplayPath(destination)} (conflict=error).");
        }

        if (dryRun)
        {
            plannedTargets.Add(destination);
            return BatchProcessed($"{desc} — будет выполнено.");
        }

        EnsureParentDirectory(destination);
        if (isDirectory) Directory.Move(source, destination);
        else File.Move(source, destination, overwrite: false);
        plannedTargets.Add(destination);
        return BatchProcessed($"{desc} — {(isDirectory ? "папка перемещена" : "файл перемещён")}.");
    }

    private BatchFileOperationOutcome ApplyBatchCopyFile(
        string toolName,
        BatchFileOperationPlan plan,
        bool dryRun,
        HashSet<string> plannedTargets,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var source = plan.SourcePath;
        var destination = plan.DestinationPath;
        var desc = DescribeBatchFileOperation(plan, toolName);
        if (!File.Exists(source))
            return BatchError($"{desc} — исходный файл не найден: {GetDisplayPath(source)}");

        EnsureAllowedLocation(source);
        EnsureAllowed(source, isFile: true);
        EnsureAllowedLocation(destination);
        EnsureAllowed(destination, isFile: true);
        if (Directory.Exists(destination))
            return BatchError($"{desc} — путь назначения указывает на директорию: {GetDisplayPath(destination)}");
        if (source.Equals(destination, StringComparison.OrdinalIgnoreCase))
            return BatchError($"{desc} — исходный и конечный пути совпадают.");

        var mode = plan.ConflictMode;
        var destinationExists = File.Exists(destination) || plannedTargets.Contains(destination);
        if (destinationExists)
        {
            if (mode == "skip")
            {
                return BatchSkipped(
                    $"{desc} — пропущено: файл назначения уже существует: {GetDisplayPath(destination)} (conflict=skip).",
                    conflict: true);
            }

            if (mode == "overwrite")
            {
                if (dryRun)
                {
                    plannedTargets.Add(destination);
                    return BatchProcessed(
                        $"{desc} — будет перезаписан файл назначения (conflict=overwrite).",
                        conflict: true);
                }

                EnsureParentDirectory(destination);
                CopyFileWithCancellation(source, destination, overwrite: true, ct);
                plannedTargets.Add(destination);
                return BatchProcessed(
                    $"{desc} — файл скопирован с перезаписью (conflict=overwrite).",
                    conflict: true);
            }

            if (mode == "rename")
            {
                var unique = GetUniqueBatchFileTargetPath(destination, isDirectory: false, plannedTargets);
                if (dryRun)
                {
                    plannedTargets.Add(unique);
                    return BatchProcessed(
                        $"{desc} — конфликт: будет скопировано с новым именем: {GetDisplayPath(unique)} (conflict=rename).",
                        conflict: true);
                }

                EnsureParentDirectory(unique);
                CopyFileWithCancellation(source, unique, overwrite: false, ct);
                plannedTargets.Add(unique);
                return BatchProcessed(
                    $"{desc} — скопировано с новым именем: {GetDisplayPath(unique)} (conflict=rename).",
                    conflict: true);
            }

            return BatchError(
                $"{desc} — конфликт: файл назначения уже существует: {GetDisplayPath(destination)} (conflict=error).");
        }

        if (dryRun)
        {
            plannedTargets.Add(destination);
            return BatchProcessed($"{desc} — будет выполнено.");
        }

        EnsureParentDirectory(destination);
        CopyFileWithCancellation(source, destination, overwrite: false, ct);
        plannedTargets.Add(destination);
        return BatchProcessed($"{desc} — файл скопирован.");
    }

    private BatchFileOperationOutcome ApplyBatchDeleteFile(
        string toolName,
        BatchFileOperationPlan plan,
        bool dryRun,
        bool skipMissing,
        HashSet<string> simulatedDeleted,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var target = plan.SourcePath;
        var desc = DescribeBatchFileOperation(plan, toolName);
        EnsureAllowedLocation(target);
        if (Directory.Exists(target))
            return BatchError($"{desc} — delete_file удаляет только файлы, не директории.");
        EnsureAllowed(target, isFile: true);

        if (!File.Exists(target) || simulatedDeleted.Contains(target))
        {
            if (skipMissing)
            {
                return BatchSkipped(
                    $"{desc} — пропущено: файл не найден: {GetDisplayPath(target)} (skip_missing).");
            }

            return BatchError($"{desc} — файл не найден: {GetDisplayPath(target)}");
        }

        if (dryRun)
        {
            simulatedDeleted.Add(target);
            return BatchProcessed($"{desc} — будет удалён.");
        }

        File.Delete(target);
        simulatedDeleted.Add(target);
        return BatchProcessed($"{desc} — файл удалён.");
    }

    private BatchFileOperationOutcome ApplyBatchCreateDirectory(
        string toolName,
        BatchFileOperationPlan plan,
        bool dryRun,
        HashSet<string> plannedTargets,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var target = plan.SourcePath;
        var desc = DescribeBatchFileOperation(plan, toolName);
        EnsureAllowedLocation(target);
        EnsureAllowed(target, isFile: false);

        var directoryExists = Directory.Exists(target) || plannedTargets.Contains(target);
        var fileExists = File.Exists(target);
        var mode = plan.ConflictMode;
        if (directoryExists || fileExists)
        {
            if (mode == "skip")
            {
                return BatchSkipped(
                    $"{desc} — пропущено: путь уже существует: {GetDisplayPath(target)} (conflict=skip).",
                    conflict: true);
            }

            if (mode == "rename")
            {
                var unique = GetUniqueBatchFileTargetPath(target, isDirectory: true, plannedTargets);
                if (dryRun)
                {
                    plannedTargets.Add(unique);
                    return BatchProcessed(
                        $"{desc} — конфликт: будет создана папка с новым именем: {GetDisplayPath(unique)} (conflict=rename).",
                        conflict: true);
                }

                Directory.CreateDirectory(unique);
                plannedTargets.Add(unique);
                return BatchProcessed(
                    $"{desc} — создана папка с новым именем: {GetDisplayPath(unique)} (conflict=rename).",
                    conflict: true);
            }

            if (mode == "overwrite")
            {
                if (fileExists)
                {
                    return BatchError(
                        $"{desc} — конфликт: по пути уже существует файл, нельзя создать папку: " +
                        $"{GetDisplayPath(target)} (conflict=overwrite).");
                }

                plannedTargets.Add(target);
                if (dryRun)
                {
                    return BatchProcessed(
                        $"{desc} — папка уже существует, будет оставлена без изменений (conflict=overwrite).",
                        conflict: true);
                }

                Directory.CreateDirectory(target);
                return BatchProcessed(
                    $"{desc} — папка уже существует, оставлена без изменений (conflict=overwrite).",
                    conflict: true);
            }

            return BatchError(
                $"{desc} — конфликт: путь уже существует: {GetDisplayPath(target)} (conflict=error).");
        }

        if (dryRun)
        {
            plannedTargets.Add(target);
            return BatchProcessed($"{desc} — будет создана.");
        }

        try
        {
            Directory.CreateDirectory(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException($"Не удалось создать папку: {ex.Message}");
        }

        plannedTargets.Add(target);
        return BatchProcessed($"{desc} — папка создана.");
    }

    private static void EnsureParentDirectory(string destination)
    {
        var directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
    }

    private static void CopyFileWithCancellation(
        string source,
        string destination,
        bool overwrite,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(destination) ?? "";
        var tempPath = Path.Combine(
            directory,
            $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                CopyStreamWithCancellation(input, output, ct);
            }

            ct.ThrowIfCancellationRequested();
            if (!overwrite && (File.Exists(destination) || Directory.Exists(destination)))
                throw new IOException($"Файл назначения уже существует: {destination}");

            File.Move(tempPath, destination, overwrite);
            tempPath = "";
        }
        finally
        {
            if (tempPath.Length > 0)
            {
                try
                {
                    if (File.Exists(tempPath)) File.Delete(tempPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Временный файл не удалось удалить — не критично.
                }
            }
        }
    }

    private static string GetUniqueBatchFileTargetPath(
        string fullPath,
        bool isDirectory,
        HashSet<string> plannedTargets)
    {
        fullPath = Path.TrimEndingDirectorySeparator(fullPath);
        var directory = Path.GetDirectoryName(fullPath) ?? "";
        var fileName = Path.GetFileName(fullPath);
        var stem = isDirectory ? fileName : Path.GetFileNameWithoutExtension(fileName);
        var extension = isDirectory ? "" : Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(stem)) stem = "file";
        for (var i = 1; i <= 10000; i++)
        {
            var candidate = Path.Combine(directory, $"{stem} ({i}){extension}");
            if (!File.Exists(candidate)
                && !Directory.Exists(candidate)
                && !plannedTargets.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new AgentToolException($"Не удалось подобрать уникальное имя для {fullPath}.");
    }

    private static BatchFileOperationOutcome BatchError(string message) =>
        new() { Status = BatchFileOperationStatus.Error, Message = message };

    private static BatchFileOperationOutcome BatchSkipped(string message, bool conflict = false) =>
        new() { Status = BatchFileOperationStatus.Skipped, Conflict = conflict, Message = message };

    private static BatchFileOperationOutcome BatchProcessed(string message, bool conflict = false) =>
        new() { Status = BatchFileOperationStatus.Processed, Conflict = conflict, Message = message };

    private static string FormatBatchFileResult(
        string toolName,
        IReadOnlyList<BatchFileOperationOutcome> outcomes,
        string conflictMode,
        bool dryRun,
        bool skipMissing)
    {
        var processed = outcomes.Count(outcome => outcome.Status == BatchFileOperationStatus.Processed);
        var skipped = outcomes.Count(outcome => outcome.Status == BatchFileOperationStatus.Skipped);
        var errors = outcomes.Count(outcome => outcome.Status == BatchFileOperationStatus.Error);
        var conflicts = outcomes.Count(outcome => outcome.Conflict);

        var builder = new StringBuilder();
        builder.AppendLine(GetBatchFileOperationTitle(toolName));
        if (dryRun)
            builder.AppendLine("Режим dry_run: изменения не вносились, показан только план.");
        builder.AppendLine(
            $"Операций: {outcomes.Count} (успешно: {processed}, пропущено: {skipped}, " +
            $"ошибок: {errors}, конфликтов: {conflicts})");
        if (toolName == AgentToolNames.BatchDeleteFiles)
            builder.AppendLine($"skip_missing: {(skipMissing ? "да" : "нет")}");
        else
            builder.AppendLine($"Правило конфликтов: {conflictMode}");
        builder.AppendLine();

        for (var i = 0; i < outcomes.Count; i++)
        {
            var outcome = outcomes[i];
            var label = outcome.Status switch
            {
                BatchFileOperationStatus.Processed => dryRun ? "ПЛАН" : "OK",
                BatchFileOperationStatus.Skipped => "ПРОПУЩЕНО",
                _ => "ОШИБКА"
            };
            builder.AppendLine($"{i + 1}. {label}: {outcome.Message}");
        }

        return builder.ToString().TrimEnd();
    }

    private static string GetBatchFileOperationTitle(string toolName) => toolName switch
    {
        AgentToolNames.BatchMoveFiles => "Пакетное перемещение файлов",
        AgentToolNames.BatchCopyFiles => "Пакетное копирование файлов",
        AgentToolNames.BatchDeleteFiles => "Пакетное удаление файлов",
        AgentToolNames.BatchCreateDirectories => "Пакетное создание папок",
        _ => "Пакетная файловая операция"
    };

    private string ExecuteListArchive(AgentPreparedCall prepared)
    {
        var target = prepared.ResolvedPath!;
        try
        {
            using var archive = OpenedArchive.Open(target);
            var entries = archive.Entries;
            var lines = new List<string>();
            long totalBytes = 0;
            var shown = 0;
            foreach (var entry in entries)
            {
                if (shown >= MaxArchiveListEntries)
                {
                    lines.Add($"… (показано не более {MaxArchiveListEntries} элементов)");
                    break;
                }

                if (entry.IsDirectory)
                {
                    lines.Add($"{entry.Name} (папка)");
                }
                else
                {
                    totalBytes += entry.Length;
                    lines.Add(FormatEntry(entry.Name, entry.Length));
                }

                shown++;
            }

            if (lines.Count == 0)
                return $"Архив {GetDisplayPath(target)} пуст.";

            var builder = new StringBuilder();
            builder.AppendLine($"Архив: {GetDisplayPath(target)}");
            builder.AppendLine($"Элементов: {entries.Count}, общий размер: {FormatByteSize(totalBytes)}");
            foreach (var line in lines)
                builder.AppendLine(line);
            return builder.ToString().TrimEnd();
        }
        catch (InvalidDataException ex)
        {
            throw new AgentToolException($"Не удалось открыть архив: {ex.Message}");
        }
        catch (EndOfStreamException ex)
        {
            throw new AgentToolException($"Не удалось открыть архив: {ex.Message}");
        }
        catch (SharpCompressException ex)
        {
            throw new AgentToolException($"Не удалось открыть архив: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException($"Не удалось прочитать архив: {ex.Message}");
        }
    }

    private string ExecuteExtractArchive(AgentPreparedCall prepared, CancellationToken ct)
    {
        var archivePath = prepared.ResolvedPath!;
        var destinationRoot = prepared.SecondaryPath!;
        var entries = prepared.ArchiveEntries ?? new List<AgentArchivePlanEntry>();
        try
        {
            Directory.CreateDirectory(destinationRoot);
            using var archive = OpenedArchive.Open(archivePath);
            var extractedFiles = 0;
            var extractedDirectories = 0;

            foreach (var plan in entries)
            {
                ct.ThrowIfCancellationRequested();
                if (plan.IsDirectory)
                {
                    Directory.CreateDirectory(plan.FullPath);
                    extractedDirectories++;
                    continue;
                }

                if (!prepared.Overwrite && File.Exists(plan.FullPath))
                    throw new AgentToolException($"Файл уже существует: {plan.FullPath}");

                var directory = Path.GetDirectoryName(plan.FullPath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);
                using var input = archive.OpenEntryStream(plan.Index, plan.EntryName);
                using var output = new FileStream(
                    plan.FullPath,
                    prepared.Overwrite ? FileMode.Create : FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None);
                CopyStreamWithCancellation(input, output, ct);
                extractedFiles++;
            }

            return $"Архив распакован: {GetDisplayPath(archivePath)} → {GetDisplayPath(destinationRoot)}\n" +
                   $"Файлов: {extractedFiles}, папок: {extractedDirectories}";
        }
        catch (InvalidDataException ex)
        {
            throw new AgentToolException($"Не удалось распаковать архив: {ex.Message}");
        }
        catch (EndOfStreamException ex)
        {
            throw new AgentToolException($"Не удалось открыть архив: {ex.Message}");
        }
        catch (SharpCompressException ex)
        {
            throw new AgentToolException($"Не удалось распаковать архив: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException($"Не удалось распаковать архив: {ex.Message}");
        }
    }

    private string ExecuteBatchExtractArchive(AgentPreparedCall prepared, CancellationToken ct)
    {
        var archivePaths = prepared.BatchArchives ?? new List<string>();
        var destinationRoot = prepared.ResolvedPath!;
        var flatten = prepared.Flatten;
        var stripSingleRoot = prepared.StripSingleRoot;
        var conflictMode = prepared.ConflictMode ?? "skip";
        var dryRun = prepared.DryRun;

        if (archivePaths.Count == 0)
            throw new AgentToolException("Не указаны архивы для пакетной распаковки.");
        if (archivePaths.Count > MaxBatchArchives)
        {
            throw new AgentToolException(
                $"Слишком много архивов в одном вызове: {archivePaths.Count}. Максимум — {MaxBatchArchives}; " +
                "разбейте распаковку на части.");
        }

        var preScans = new List<BatchArchivePreScan>(archivePaths.Count);
        long batchTotalBytes = 0;
        foreach (var archivePath in archivePaths)
        {
            ct.ThrowIfCancellationRequested();
            var scan = PreScanBatchArchive(archivePath, ct);
            preScans.Add(scan);
            if (scan.Error is not null) continue;

            batchTotalBytes += scan.TotalBytes;
            if (batchTotalBytes > MaxBatchTotalBytes)
            {
                throw new AgentToolException(
                    $"Суммарный размер архивов в батче превышает {FormatByteSize(MaxBatchTotalBytes)}. " +
                    "Разбейте распаковку на части.");
            }
        }

        var outcomes = new List<BatchArchiveOutcome>(preScans.Count);
        var plannedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var destinationCreated = false;

        foreach (var scan in preScans)
        {
            ct.ThrowIfCancellationRequested();
            var outcome = new BatchArchiveOutcome
            {
                ArchivePath = scan.ArchivePath,
                FileCount = scan.FileCount,
                DirectoryCount = scan.DirectoryCount,
                TotalBytes = scan.TotalBytes
            };

            if (scan.Error is not null)
            {
                outcome.Error = scan.Error;
                outcomes.Add(outcome);
                continue;
            }

            try
            {
                var plan = BuildBatchArchivePlan(
                    scan,
                    destinationRoot,
                    flatten,
                    stripSingleRoot,
                    ct);
                outcome.FileCount = plan.FileCount;
                outcome.DirectoryCount = plan.DirectoryCount;
                outcome.TotalBytes = plan.TotalBytes;
                outcome.StrippedRoot = plan.StrippedRoot;
                outcome.RootFolders.AddRange(plan.RootFolders);
                outcome.RootFileCount = plan.RootFileCount;

                if (!dryRun && plan.Entries.Count > 0 && !destinationCreated)
                {
                    Directory.CreateDirectory(destinationRoot);
                    destinationCreated = true;
                }

                ApplyBatchArchivePlan(
                    plan,
                    destinationRoot,
                    conflictMode,
                    dryRun,
                    plannedTargets,
                    outcome,
                    ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                outcome.Error = ex is AgentToolException ? ex.Message : $"ошибка: {ex.Message}";
            }

            outcomes.Add(outcome);
        }

        return FormatBatchExtractResult(
            outcomes,
            destinationRoot,
            flatten,
            stripSingleRoot,
            conflictMode,
            dryRun,
            batchTotalBytes);
    }

    private BatchArchivePreScan PreScanBatchArchive(string archivePath, CancellationToken ct)
    {
        var result = new BatchArchivePreScan { ArchivePath = archivePath };
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(archivePath))
            {
                result.Error = "архив не найден";
                return result;
            }

            if (!OpenedArchive.IsSupportedArchiveExtension(archivePath))
            {
                result.Error = "поддерживаются только .zip и .7z архивы";
                return result;
            }

            using var archive = OpenedArchive.Open(archivePath);
            var entries = new List<ArchiveEntryInfo>(archive.Entries.Count);
            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(entry.Name)) continue;
                if (!string.IsNullOrWhiteSpace(entry.LinkTarget))
                {
                    result.Error = "архив содержит символическую ссылку; распаковка не поддерживается";
                    return result;
                }

                result.EntryCount++;
                if (result.EntryCount > MaxArchiveEntries)
                {
                    result.Error = $"слишком много элементов в архиве (максимум {MaxArchiveEntries})";
                    return result;
                }

                if (entry.IsDirectory)
                {
                    result.DirectoryCount++;
                }
                else
                {
                    result.FileCount++;
                    result.TotalBytes += entry.Length;
                    if (result.TotalBytes > MaxArchiveTotalBytes)
                    {
                        result.Error =
                            $"суммарный размер распакованных файлов превышает {FormatByteSize(MaxArchiveTotalBytes)}";
                        return result;
                    }
                }

                entries.Add(entry);
            }

            result.Entries = entries;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AgentToolException ex)
        {
            result.Error = ex.Message;
        }
        catch (InvalidDataException ex)
        {
            result.Error = $"не удалось открыть архив: {ex.Message}";
        }
        catch (EndOfStreamException ex)
        {
            result.Error = $"не удалось открыть архив: {ex.Message}";
        }
        catch (SharpCompressException ex)
        {
            result.Error = $"не удалось открыть архив: {ex.Message}";
        }
        catch (Exception ex)
        {
            result.Error = $"не удалось прочитать архив: {ex.Message}";
        }

        return result;
    }

    private BatchArchivePlan BuildBatchArchivePlan(
        BatchArchivePreScan scan,
        string destinationRoot,
        bool flatten,
        bool stripSingleRoot,
        CancellationToken ct)
    {
        var archivePath = scan.ArchivePath;
        var sourceEntries = scan.Entries ?? new List<ArchiveEntryInfo>();
        var tempEntries = new List<(int Index, string Name, string[] Segments, bool IsDirectory, long Length)>();
        var rootSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rootFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rootFileCount = 0;
        var hasFile = false;
        var hasRootFile = false;

        foreach (var entry in sourceEntries)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(entry.Name)) continue;
            if (!string.IsNullOrWhiteSpace(entry.LinkTarget))
            {
                throw new AgentToolException(
                    "Архив содержит символическую ссылку; распаковка таких архивов не поддерживается.");
            }

            if (!TryGetArchiveEntrySegments(entry.Name, out var segments))
            {
                throw new AgentToolException(
                    $"Архив содержит недопустимый путь (Zip Slip): {entry.Name}");
            }

            var isDirectory = entry.IsDirectory;
            if (tempEntries.Count >= MaxArchiveEntries)
            {
                throw new AgentToolException(
                    $"В архиве слишком много элементов (максимум {MaxArchiveEntries}).");
            }

            rootSet.Add(segments[0]);
            if (isDirectory || segments.Length > 1)
                rootFolders.Add(segments[0]);
            else
                rootFileCount++;
            if (!isDirectory)
            {
                hasFile = true;
                if (segments.Length == 1) hasRootFile = true;
            }

            tempEntries.Add((entry.Index, entry.Name, segments, isDirectory, isDirectory ? 0 : entry.Length));
        }

        var plan = new BatchArchivePlan { ArchivePath = archivePath };
        plan.RootFolders.AddRange(rootFolders.OrderBy(folder => folder, StringComparer.OrdinalIgnoreCase));
        plan.RootFileCount = rootFileCount;
        if (!flatten && stripSingleRoot && hasFile && !hasRootFile && rootSet.Count == 1)
            plan.StrippedRoot = rootSet.First();

        foreach (var item in tempEntries)
        {
            ct.ThrowIfCancellationRequested();
            if (item.IsDirectory && flatten) continue;

            string[] relativeSegments;
            if (flatten)
            {
                relativeSegments = new[] { item.Segments[^1] };
            }
            else if (plan.StrippedRoot is not null)
            {
                if (item.Segments.Length <= 1)
                {
                    if (item.IsDirectory) continue;
                    relativeSegments = item.Segments;
                }
                else
                {
                    relativeSegments = item.Segments.Skip(1).ToArray();
                }
            }
            else
            {
                relativeSegments = item.Segments;
            }

            if (relativeSegments.Length == 0) continue;
            var relativePath = string.Join('/', relativeSegments);
            if (!TryResolveArchiveEntryTarget(destinationRoot, relativePath, out var fullPath))
            {
                throw new AgentToolException(
                    $"Архив содержит недопустимый путь (Zip Slip): {item.Name}");
            }

            if (fullPath.Equals(destinationRoot, StringComparison.OrdinalIgnoreCase))
                continue;

            EnsureAllowed(fullPath, isFile: !item.IsDirectory);
            if (plan.Entries.Count >= MaxArchiveEntries)
            {
                throw new AgentToolException(
                    $"В архиве слишком много элементов (максимум {MaxArchiveEntries}).");
            }

            if (item.IsDirectory)
            {
                plan.DirectoryCount++;
            }
            else
            {
                plan.FileCount++;
                plan.TotalBytes += item.Length;
                if (plan.TotalBytes > MaxArchiveTotalBytes)
                {
                    throw new AgentToolException(
                        $"Суммарный размер распакованных файлов превышает {FormatByteSize(MaxArchiveTotalBytes)}.");
                }
            }

            plan.Entries.Add(new BatchArchiveEntryPlan
            {
                EntryIndex = item.Index,
                EntryName = item.Name,
                RelativePath = relativePath,
                FullPath = fullPath,
                IsDirectory = item.IsDirectory,
                Length = item.Length
            });
        }

        return plan;
    }

    private void ApplyBatchArchivePlan(
        BatchArchivePlan plan,
        string destinationRoot,
        string conflictMode,
        bool dryRun,
        HashSet<string> plannedTargets,
        BatchArchiveOutcome outcome,
        CancellationToken ct)
    {
        if (conflictMode == "error")
        {
            var localTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in plan.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.IsDirectory)
                {
                    if (File.Exists(entry.FullPath))
                    {
                        throw new AgentToolException(
                            $"По пути папки существует файл: {GetDisplayPath(entry.FullPath)}");
                    }

                    if (!localTargets.Add(entry.FullPath))
                    {
                        throw new AgentToolException(
                            $"Конфликт имён: {GetDisplayPath(entry.FullPath)} уже существует (conflict=error).");
                    }

                    continue;
                }

                if (File.Exists(entry.FullPath)
                    || Directory.Exists(entry.FullPath)
                    || plannedTargets.Contains(entry.FullPath)
                    || !localTargets.Add(entry.FullPath))
                {
                    throw new AgentToolException(
                        $"Конфликт имён: {GetDisplayPath(entry.FullPath)} уже существует (conflict=error).");
                }
            }
        }

        OpenedArchive? archive = null;
        try
        {
            if (!dryRun)
                archive = OpenedArchive.Open(plan.ArchivePath);

            foreach (var entryPlan in plan.Entries)
            {
                ct.ThrowIfCancellationRequested();

                if (entryPlan.IsDirectory)
                {
                    if (File.Exists(entryPlan.FullPath))
                    {
                        if (conflictMode == "skip")
                        {
                            outcome.SkippedFiles++;
                            outcome.ConflictCount++;
                            continue;
                        }

                        throw new AgentToolException(
                            $"По пути папки существует файл: {GetDisplayPath(entryPlan.FullPath)}");
                    }

                    if (!dryRun)
                        Directory.CreateDirectory(entryPlan.FullPath);
                    continue;
                }

                var target = entryPlan.FullPath;
                var isConflict = File.Exists(target) || Directory.Exists(target) || plannedTargets.Contains(target);
                if (isConflict)
                {
                    outcome.ConflictCount++;
                    if (conflictMode == "skip")
                    {
                        outcome.SkippedFiles++;
                        plannedTargets.Add(target);
                        continue;
                    }

                    if (conflictMode == "rename")
                    {
                        target = GetUniqueBatchTargetPath(target, plannedTargets);
                        outcome.RenamedFiles++;
                    }
                    else if (conflictMode == "overwrite")
                    {
                        if (Directory.Exists(target))
                        {
                            throw new AgentToolException(
                                $"По пути файла находится папка: {GetDisplayPath(target)}");
                        }
                    }
                    else
                    {
                        throw new AgentToolException(
                            $"Конфликт имён: {GetDisplayPath(target)} уже существует (conflict=error).");
                    }
                }

                if (!dryRun)
                {
                    var directory = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(directory))
                        Directory.CreateDirectory(directory);

                    using var input = archive!.OpenEntryStream(entryPlan.EntryIndex, entryPlan.EntryName);
                    var mode = isConflict && conflictMode == "overwrite" ? FileMode.Create : FileMode.CreateNew;
                    using var output = new FileStream(target, mode, FileAccess.Write, FileShare.None);
                    CopyStreamWithCancellation(input, output, ct);
                }

                plannedTargets.Add(target);
                outcome.ProcessedFiles++;
            }
        }
        finally
        {
            archive?.Dispose();
        }
    }

    private static string GetUniqueBatchTargetPath(string fullPath, HashSet<string> plannedTargets)
    {
        var directory = Path.GetDirectoryName(fullPath) ?? "";
        var name = Path.GetFileNameWithoutExtension(fullPath);
        var extension = Path.GetExtension(fullPath);
        for (var i = 1; i <= 10000; i++)
        {
            var candidate = Path.Combine(directory, $"{name} ({i}){extension}");
            if (!File.Exists(candidate)
                && !Directory.Exists(candidate)
                && !plannedTargets.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new AgentToolException($"Не удалось подобрать уникальное имя для {fullPath}.");
    }

    private static void CopyStreamWithCancellation(Stream input, Stream output, CancellationToken ct)
    {
        var buffer = new byte[81920];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var read = input.Read(buffer, 0, buffer.Length);
            if (read <= 0) break;
            output.Write(buffer, 0, read);
        }
    }

    private string FormatBatchExtractResult(
        IReadOnlyList<BatchArchiveOutcome> outcomes,
        string destinationRoot,
        bool flatten,
        bool stripSingleRoot,
        string conflictMode,
        bool dryRun,
        long totalBytes)
    {
        var successCount = outcomes.Count(outcome => outcome.Error is null);
        var errorCount = outcomes.Count - successCount;
        var processed = outcomes.Sum(outcome => outcome.ProcessedFiles);
        var skipped = outcomes.Sum(outcome => outcome.SkippedFiles);
        var renamed = outcomes.Sum(outcome => outcome.RenamedFiles);
        var conflicts = outcomes.Sum(outcome => outcome.ConflictCount);

        var builder = new StringBuilder();
        if (dryRun)
            builder.AppendLine("Режим dry_run: изменения не вносились, показан только план.");
        builder.AppendLine($"Обработано архивов: {outcomes.Count} (успешно: {successCount}, ошибок: {errorCount})");
        builder.AppendLine(dryRun
            ? $"Файлов (план): {processed}, пропущено: {skipped}, переименовано: {renamed}, конфликтов: {conflicts}"
            : $"Файлов распаковано: {processed}, пропущено: {skipped}, переименовано: {renamed}, конфликтов: {conflicts}");
        builder.AppendLine($"Назначение: {GetDisplayPath(destinationRoot)}");
        builder.AppendLine(
            $"Флаги: flatten={(flatten ? "true" : "false")}, " +
            $"strip_single_root={(stripSingleRoot ? "true" : "false")}, conflict={conflictMode}");
        builder.AppendLine($"Общий размер файлов: {FormatByteSize(totalBytes)}");
        builder.AppendLine("По архивам:");

        foreach (var outcome in outcomes)
        {
            var name = GetDisplayPath(outcome.ArchivePath);
            if (outcome.Error is not null)
            {
                builder.AppendLine($"✕ {name} — ошибка: {outcome.Error}");
                continue;
            }

            var details = new StringBuilder();
            details.Append(dryRun ? "к плану: " : "распаковано: ").Append(outcome.ProcessedFiles);
            if (outcome.SkippedFiles > 0)
                details.Append(", пропущено: ").Append(outcome.SkippedFiles);
            if (outcome.RenamedFiles > 0)
                details.Append(", переименовано: ").Append(outcome.RenamedFiles);
            if (outcome.ConflictCount > 0)
                details.Append(", конфликтов: ").Append(outcome.ConflictCount);
            details.Append(", файлов в архиве: ").Append(outcome.FileCount);
            if (outcome.StrippedRoot is not null)
            {
                details.Append($", срезана корневая папка «{outcome.StrippedRoot}»");
            }
            else
            {
                if (outcome.RootFolders.Count > 0)
                {
                    details.Append(", корневые папки: ")
                        .Append(string.Join(", ", outcome.RootFolders.Take(5)));
                    if (outcome.RootFolders.Count > 5)
                        details.Append($" и ещё {outcome.RootFolders.Count - 5}");
                }
                if (outcome.RootFileCount > 0)
                    details.Append(", файлов в корне: ").Append(outcome.RootFileCount);
            }
            builder.AppendLine($"• {name} — {details}");
        }

        return builder.ToString().TrimEnd();
    }

    private string ExecuteCreateArchive(AgentPreparedCall prepared, CancellationToken ct)
    {
        var archivePath = prepared.ResolvedPath!;
        var entries = prepared.ArchiveEntries ?? new List<AgentArchivePlanEntry>();
        var created = false;
        try
        {
            var directory = Path.GetDirectoryName(archivePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var mode = prepared.Overwrite ? FileMode.Create : FileMode.CreateNew;
            using var stream = new FileStream(archivePath, mode, FileAccess.Write, FileShare.None);
            created = true;
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
            var count = 0;

            foreach (var plan in entries)
            {
                ct.ThrowIfCancellationRequested();
                if (plan.IsDirectory)
                {
                    archive.CreateEntry(plan.EntryName, CompressionLevel.Optimal);
                    count++;
                    continue;
                }

                if (!File.Exists(plan.FullPath))
                    throw new AgentToolException($"Файл не найден: {plan.FullPath}");
                var entry = archive.CreateEntry(plan.EntryName, CompressionLevel.Optimal);
                try
                {
                    entry.LastWriteTime = File.GetLastWriteTime(plan.FullPath);
                }
                catch (ArgumentOutOfRangeException)
                {
                    // ZIP не поддерживает даты вне диапазона 1980–2107.
                }

                using var input = File.OpenRead(plan.FullPath);
                using var output = entry.Open();
                input.CopyTo(output);
                count++;
            }

            var size = new FileInfo(archivePath).Length;
            return $"Архив создан: {GetDisplayPath(archivePath)}\n" +
                   $"Элементов: {count}, размер: {FormatByteSize(size)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (created && !prepared.Overwrite)
            {
                try
                {
                    if (File.Exists(archivePath)) File.Delete(archivePath);
                }
                catch (Exception cleanupEx) when (cleanupEx is IOException or UnauthorizedAccessException)
                {
                    // Не удалось удалить частично созданный архив.
                }
            }

            throw new AgentToolException($"Не удалось создать архив: {ex.Message}");
        }
    }

    private string ExecuteReadImage(AgentPreparedCall prepared)
    {
        var target = prepared.ResolvedPath!;
        var display = GetDisplayPath(target);
        if (prepared.VisionUnsupported || !_supportsVision)
        {
            return "Модель не поддерживает просмотр изображений (Vision отключён в настройках активного профиля). " +
                   $"Файл «{display}» не передан модели.";
        }

        try
        {
            var info = new FileInfo(target);
            if (!info.Exists)
                throw new AgentToolException($"Файл не найден: {target}");
            if (info.Length <= 0)
                throw new AgentToolException("Файл изображения пуст.");
            if (info.Length > AttachmentService.MaxImageBytes)
                throw new AgentToolException($"Изображение слишком большое: {FormatByteSize(info.Length)}.");
            if (!AttachmentService.TryGetImageMimeType(target, out var mime))
                throw new AgentToolException("Формат изображения не поддерживается.");

            var data = File.ReadAllBytes(target);
            if (!AttachmentService.LooksLikeImage(data, Path.GetExtension(target)))
                throw new AgentToolException("Файл не является корректным изображением.");

            return $"Изображение прочитано: {display}\nТип: {mime}\n" +
                   $"Размер: {FormatByteSize(data.Length)}\nИзображение передано модели для анализа.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException($"Не удалось прочитать изображение: {ex.Message}");
        }
    }

    private static string FormatByteSize(long size)
    {
        if (size < 1024) return $"{size} Б";
        if (size < 1024L * 1024) return $"{size / 1024.0:0.#} КБ";
        if (size < 1024L * 1024 * 1024) return $"{size / (1024.0 * 1024):0.#} МБ";
        return $"{size / (1024.0 * 1024 * 1024):0.#} ГБ";
    }

    private static string GetFileTypeLabel(string path, bool isDirectory)
    {
        if (isDirectory) return "Папка";
        if (AttachmentService.TryGetImageMimeType(path, out var mime))
            return $"Изображение ({mime})";
        var extension = Path.GetExtension(path);
        if (string.IsNullOrWhiteSpace(extension)) return "Файл";
        if (extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)) return "Архив ZIP";
        if (extension.Equals(".7z", StringComparison.OrdinalIgnoreCase)) return "Архив 7Z";
        return $"Файл ({extension.TrimStart('.').ToUpperInvariant()})";
    }

    private static void EnsureSupportedArchiveExtension(string path)
    {
        if (!OpenedArchive.IsSupportedArchiveExtension(path))
            throw new AgentToolException("Поддерживаются только .zip и .7z архивы.");
    }

    private static bool LooksLikeImageFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var buffer = new byte[16];
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read < buffer.Length)
                Array.Resize(ref buffer, read);
            return AttachmentService.LooksLikeImage(buffer, Path.GetExtension(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private bool IsAllowedRootDirectory(string path)
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return _allowedDirectories.Any(directory =>
            string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)),
                normalized,
                StringComparison.OrdinalIgnoreCase));
    }

    private static List<string> GetStringList(JsonElement args, params string[] names)
    {
        var result = new List<string>();
        foreach (var name in names)
        {
            if (!args.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String) continue;
                    var text = item.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                        result.Add(text);
                }
            }
            else if (value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                    result.Add(text);
            }

            if (result.Count > 0) break;
        }

        return result;
    }

    private static bool TryGetArchiveEntrySegments(string entryName, out string[] segments)
    {
        segments = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(entryName)) return false;

        var normalized = entryName.Replace('\\', '/');
        if (normalized.StartsWith('/') || Path.IsPathRooted(normalized)) return false;
        if (normalized.Length >= 2 && normalized[1] == ':') return false;

        var parts = normalized
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(segment => segment != ".")
            .ToArray();
        if (parts.Length == 0) return false;
        if (parts.Any(segment => segment == "..")) return false;

        segments = parts;
        return true;
    }

    private static bool TryResolveArchiveEntryTarget(string destinationRoot, string entryName, out string fullPath)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(entryName)) return false;
        var normalized = entryName.Replace('\\', '/');
        if (normalized.StartsWith('/') || Path.IsPathRooted(normalized)) return false;
        if (normalized.Length >= 2 && normalized[1] == ':') return false;

        var segments = normalized
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(segment => segment != ".")
            .ToArray();
        if (segments.Length == 0) return false;
        if (segments.Any(segment => segment == "..")) return false;

        try
        {
            var combined = Path.Combine(
                destinationRoot,
                string.Join(Path.DirectorySeparatorChar, segments));
            var resolved = Path.GetFullPath(combined);
            if (!IsUnderDirectory(resolved, destinationRoot)) return false;
            fullPath = resolved;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static void AddArchivePlanEntry(
        List<AgentArchivePlanEntry> entries,
        HashSet<string> seenNames,
        string entryName,
        string fullPath,
        bool isDirectory,
        long length,
        ref int fileCount,
        ref int directoryCount,
        ref long totalBytes)
    {
        if (entries.Count >= MaxArchiveEntries)
            throw new AgentToolException($"В архиве слишком много элементов (максимум {MaxArchiveEntries}).");

        var normalizedName = entryName.Replace('\\', '/');
        if (isDirectory && !normalizedName.EndsWith('/'))
            normalizedName += "/";
        if (!seenNames.Add(normalizedName))
            throw new AgentToolException($"Дублирующееся имя в архиве: {normalizedName}");

        if (isDirectory)
        {
            directoryCount++;
        }
        else
        {
            fileCount++;
            totalBytes += length;
            if (totalBytes > MaxArchiveTotalBytes)
            {
                throw new AgentToolException(
                    $"Суммарный размер файлов превышает {FormatByteSize(MaxArchiveTotalBytes)}.");
            }
        }

        entries.Add(new AgentArchivePlanEntry
        {
            EntryName = normalizedName,
            FullPath = fullPath,
            IsDirectory = isDirectory,
            Length = length
        });
    }

    private void EnumerateArchiveSources(
        string directory,
        string entryPrefix,
        List<AgentArchivePlanEntry> entries,
        HashSet<string> seenNames,
        ref int fileCount,
        ref int directoryCount,
        ref long totalBytes)
    {
        List<string> children;
        try
        {
            children = Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException($"Не удалось прочитать папку {GetDisplayPath(directory)}: {ex.Message}");
        }

        foreach (var child in children)
        {
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(child);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
            var root = FindContainingRoot(child) ?? directory;
            if (IsExcluded(child, root)) continue;

            var childName = Path.GetFileName(child);
            var entryName = entryPrefix + "/" + childName;
            if (Directory.Exists(child))
            {
                AddArchivePlanEntry(
                    entries,
                    seenNames,
                    entryName + "/",
                    child,
                    isDirectory: true,
                    length: 0,
                    ref fileCount,
                    ref directoryCount,
                    ref totalBytes);
                EnumerateArchiveSources(
                    child,
                    entryName,
                    entries,
                    seenNames,
                    ref fileCount,
                    ref directoryCount,
                    ref totalBytes);
            }
            else if (File.Exists(child))
            {
                if (!IsIncluded(child, root)) continue;
                long length;
                try
                {
                    length = new FileInfo(child).Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                AddArchivePlanEntry(
                    entries,
                    seenNames,
                    entryName,
                    child,
                    isDirectory: false,
                    length,
                    ref fileCount,
                    ref directoryCount,
                    ref totalBytes);
            }
        }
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
        var relativeRoot = EnsureAllowedLocation(fullPath);
        if (isFile && _includePatterns.Count > 0 && !IsIncluded(fullPath, relativeRoot))
        {
            throw new AgentToolException(
                $"Файл не соответствует правилам включения — {fullPath}");
        }
    }

    private string EnsureAllowedLocation(string fullPath)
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

        return relativeRoot;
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
