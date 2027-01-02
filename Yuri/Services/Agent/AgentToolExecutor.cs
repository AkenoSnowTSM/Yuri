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
using Yuri.Localization;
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
        throw new AgentToolException(Loc.T("exec.1"));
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
                    throw new AgentToolException(Loc.T("exec.2"));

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

        throw new AgentToolException(Loc.T("exec.3"));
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

        throw new AgentToolException(Loc.T("exec.4"));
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

        throw new AgentToolException(Loc.T("exec.4"));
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
    internal FileMutation? Mutation { get; init; }
    internal IntPtr WindowHandle { get; init; }
    internal string? WindowTitle { get; init; }
    internal string? WindowProcessName { get; init; }
    internal int WindowProcessId { get; init; }
    internal string? WindowQuery { get; init; }
    internal string? ProcessQuery { get; init; }
    internal int MaxImageWidth { get; init; }
    internal int MaxImageHeight { get; init; }
    public string? SnapshotId { get; set; }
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
    public const int MaxScreenshotsPerResponse = 10;
    private const int MaxScreenshotWidth = 1920;
    private const int MaxScreenshotHeight = 1080;
    private const int MinScreenshotDimension = 64;

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private readonly AgentSettings _settings;
    private readonly ChatSession _chat;
    private readonly string? _skillsDirectory;
    private readonly bool _supportsVision;
    private readonly Func<string?>? _clipboardReader;
    private readonly Action<string>? _clipboardWriter;
    private readonly IFileSnapshotRecorder? _snapshotRecorder;
    private readonly List<string> _allowedDirectories = new();
    private readonly List<string> _allowedFiles = new();
    private readonly List<string> _includePatterns;
    private readonly List<string> _excludePatterns;
    private int _screenshotCount;

    public AgentToolExecutor(
        AgentSettings settings,
        ChatSession chat,
        string? skillsDirectory = null,
        bool supportsVision = true,
        Func<string?>? clipboardReader = null,
        Action<string>? clipboardWriter = null,
        IFileSnapshotRecorder? snapshotRecorder = null)
    {
        _settings = settings;
        _chat = chat;
        _skillsDirectory = skillsDirectory;
        _supportsVision = supportsVision;
        _clipboardReader = clipboardReader;
        _clipboardWriter = clipboardWriter;
        _snapshotRecorder = snapshotRecorder;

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
            AgentToolNames.DeleteDirectory => PrepareDeleteDirectory(args),
            AgentToolNames.CopyDirectory => PrepareCopyDirectory(args),
            AgentToolNames.MoveDirectory => PrepareMoveDirectory(args),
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
            AgentToolNames.ScreenshotWindow => PrepareScreenshotWindow(args),
            AgentToolNames.ScreenshotScreen => PrepareScreenshotScreen(args),
            _ => throw new AgentToolException(Loc.F("exec.5", toolName))
        };
    }

    public string Execute(AgentPreparedCall prepared, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        CaptureSnapshot(prepared);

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
            AgentToolNames.DeleteDirectory => ExecuteDeleteDirectory(prepared),
            AgentToolNames.CopyDirectory => ExecuteCopyDirectory(prepared, ct),
            AgentToolNames.MoveDirectory => ExecuteMoveDirectory(prepared),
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
            AgentToolNames.ScreenshotWindow => ExecuteScreenshotWindow(prepared),
            AgentToolNames.ScreenshotScreen => ExecuteScreenshotScreen(prepared),
            _ => throw new AgentToolException(Loc.F("exec.5", prepared.ToolName))
        };

        return Truncate(result, MaxToolResultChars);
    }

    private void CaptureSnapshot(AgentPreparedCall prepared)
    {
        if (_snapshotRecorder is null || prepared.Mutation is null || prepared.DryRun)
            return;

        try
        {
            var snapshot = _snapshotRecorder.Capture(prepared.Mutation);
            prepared.SnapshotId = snapshot.Id;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new AgentToolException(Loc.F("snapshot.error.capture_failed", ex.Message));
        }
    }

    private AgentPreparedCall PrepareListFiles(JsonElement args)
    {
        var rawPath = GetOptionalString(args, "path");
        var target = string.IsNullOrWhiteSpace(rawPath)
            ? GetDefaultRoot()
            : ResolvePath(rawPath);

        if (!Directory.Exists(target) && !File.Exists(target))
            throw new AgentToolException(Loc.F("exec.6", target));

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
            RunningText = Loc.F("exec.7", fileName),
            CompletedText = isFile ? Loc.F("exec.8", fileName) : Loc.F("exec.9", fileName),
            PreviewText = Loc.F("exec.10", display, (recursive ? Loc.T("exec.391") : Loc.T("exec.392")))
        };
    }

    private AgentPreparedCall PrepareReadFile(JsonElement args)
    {
        var rawPath = GetRequiredString(args, "path");
        var target = ResolvePath(rawPath);
        if (!File.Exists(target))
            throw new AgentToolException(Loc.F("exec.11", target));

        EnsureAllowed(target, isFile: true);
        EnsureTextFileAccessible(target);

        var start = GetOptionalInt(args, "start_line", "startLine", "start");
        var end = GetOptionalInt(args, "end_line", "endLine", "end");
        if (start is int startValue && startValue < 1)
            throw new AgentToolException(Loc.T("exec.12"));
        if (start is int s && end is int e && e < s)
            throw new AgentToolException(Loc.T("exec.13"));

        var fileName = Path.GetFileName(target);
        var rangeText = start is int from
            ? end is int to ? Loc.F("exec.14", from, to) : Loc.F("exec.15", from)
            : "";

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.ReadFile,
            TargetPath = target,
            ResolvedPath = target,
            StartLine = start,
            EndLine = end,
            RunningText = Loc.F("exec.16", fileName, rangeText),
            CompletedText = Loc.F("exec.17", fileName, rangeText),
            PreviewText = Loc.F("exec.18", target) + (rangeText.Length > 0 ? Loc.F("exec.19", rangeText) : "")
        };
    }

    private AgentPreparedCall PrepareSearchText(JsonElement args)
    {
        var query = GetRequiredString(args, "query");
        if (string.IsNullOrEmpty(query))
            throw new AgentToolException(Loc.T("exec.20"));

        var rawPath = GetOptionalString(args, "path");
        var target = string.IsNullOrWhiteSpace(rawPath)
            ? GetDefaultRoot()
            : ResolvePath(rawPath);

        EnsureAllowedLocation(target);
        if (!File.Exists(target) && !Directory.Exists(target))
            throw new AgentToolException(Loc.F("exec.6", target));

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
        var globText = string.IsNullOrWhiteSpace(glob) ? "" : Loc.F("exec.21", glob);
        var modeText = useRegex ? Loc.T("exec.22") : "";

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
            RunningText = Loc.F("exec.23", shortQuery, targetLabel),
            CompletedText = Loc.F("exec.24", shortQuery, targetLabel),
            PreviewText = Loc.F("exec.25", GetDisplayPath(target), query, globText, modeText) +
                          Loc.F("exec.26", (caseSensitive ? Loc.T("exec.391") : Loc.T("exec.392"))) +
                          Loc.F("exec.27", context, maxResults)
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
                ? Loc.F("exec.28", target)
                : Loc.F("exec.29", target));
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
            _ => throw new AgentToolException(Loc.T("exec.30"))
        };
        var maxResults = GetOptionalInt(args, "max_results", "maxResults", "limit");
        maxResults = maxResults is int value ? Math.Clamp(value, 1, 500) : 100;

        var rootName = Path.GetFileName(Path.TrimEndingDirectorySeparator(target));
        if (string.IsNullOrEmpty(rootName)) rootName = GetDisplayPath(target);
        var kindLabel = findKind switch
        {
            "files" => Loc.T("exec.31"),
            "directories" => Loc.T("exec.32"),
            _ => Loc.T("exec.33")
        };

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.FindFiles,
            TargetPath = target,
            ResolvedPath = target,
            Query = pattern,
            FindKind = findKind,
            MaxResults = maxResults ?? 100,
            RunningText = Loc.F("exec.34", kindLabel, pattern, rootName),
            CompletedText = Loc.F("exec.35", kindLabel, pattern, rootName),
            PreviewText = Loc.F("exec.36", GetDisplayPath(target), pattern, kindLabel) +
                          Loc.F("exec.37", maxResults)
        };
    }

    private AgentPreparedCall PrepareRunCommand(JsonElement args)
    {
        var command = GetRequiredString(args, "command", "cmd").Trim();
        if (command.Length == 0)
            throw new AgentToolException(Loc.T("exec.38"));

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
            throw new AgentToolException(Loc.F("exec.39", workingDirectory));
        if (!Directory.Exists(workingDirectory))
            throw new AgentToolException(Loc.F("exec.40", workingDirectory));

        EnsureAllowed(workingDirectory, isFile: false);
        var displayDirectory = GetDisplayPath(workingDirectory);
        var previewCommand = command.Length > 4000 ? command[..4000] + Loc.T("exec.41") : command;

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.RunCommand,
            TargetPath = workingDirectory,
            ResolvedPath = workingDirectory,
            Command = command,
            RunningText = Loc.T("exec.42"),
            CompletedText = Loc.T("exec.43"),
            PreviewText = Loc.F("exec.44", previewCommand, displayDirectory) +
                          Loc.F("exec.45", CommandTimeoutSeconds)
        };
    }

    private AgentPreparedCall PrepareFetchUrl(JsonElement args)
    {
        var rawUrl = GetRequiredString(args, "url", "link").Trim();
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new AgentToolException(Loc.T("exec.46"));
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
            RunningText = Loc.F("exec.47", host),
            CompletedText = Loc.F("exec.48", host),
            PreviewText = Loc.F("exec.49", uri, maxChars)
        };
    }

    private AgentPreparedCall PrepareWebSearch(JsonElement args)
    {
        var query = GetRequiredString(args, "query", "q").Trim();
        if (query.Length == 0)
            throw new AgentToolException(Loc.T("exec.20"));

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
            RunningText = Loc.F("exec.50", shortQuery),
            CompletedText = Loc.F("exec.51", shortQuery),
            PreviewText = Loc.F("exec.52", query, maxResults)
        };
    }

    private AgentPreparedCall PrepareReadClipboard()
    {
        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.ReadClipboard,
            TargetPath = Loc.T("exec.53"),
            RunningText = Loc.T("exec.54"),
            CompletedText = Loc.T("exec.55"),
            PreviewText = Loc.T("exec.56")
        };
    }

    private AgentPreparedCall PrepareWriteClipboard(JsonElement args)
    {
        var text = GetRequiredStringAllowEmpty(args, "text", "content", "value");
        var preview = text.Length > 1000
            ? text[..1000] + Loc.F("exec.57", text.Length - 1000)
            : text;
        if (preview.Length == 0) preview = Loc.T("exec.58");

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.WriteClipboard,
            TargetPath = Loc.T("exec.53"),
            NewContent = text,
            RunningText = Loc.T("exec.59"),
            CompletedText = Loc.T("exec.60"),
            PreviewText = Loc.F("exec.61", text.Length, preview)
        };
    }

    private AgentPreparedCall PrepareScreenshotWindow(JsonElement args)
    {
        var windowQuery = (GetOptionalString(args, "window", "title", "name") ?? "").Trim();
        var processQuery = (GetOptionalString(args, "process", "process_name", "app") ?? "").Trim();
        if (windowQuery.Length == 0 && processQuery.Length == 0)
            throw new AgentToolException(Loc.T("exec.394"));

        if (!ScreenCaptureService.IsSupported)
            throw new AgentToolException(Loc.T("exec.393"));

        var match = ResolveWindow(windowQuery, processQuery);
        if (match.IsMinimized)
            throw new AgentToolException(Loc.F("exec.397", DescribeWindow(match)));

        var maxWidth = ClampScreenshotDimension(GetOptionalInt(args, "max_width", "width"), MaxScreenshotWidth);
        var maxHeight = ClampScreenshotDimension(GetOptionalInt(args, "max_height", "height"), MaxScreenshotHeight);
        var displayTitle = match.Title.Length > 0 ? match.Title : match.ProcessName;

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.ScreenshotWindow,
            TargetPath = DescribeWindow(match),
            WindowHandle = match.Handle,
            WindowTitle = match.Title,
            WindowProcessName = match.ProcessName,
            WindowProcessId = match.ProcessId,
            WindowQuery = windowQuery,
            ProcessQuery = processQuery,
            MaxImageWidth = maxWidth,
            MaxImageHeight = maxHeight,
            RunningText = Loc.F("exec.398", displayTitle),
            CompletedText = Loc.F("exec.399", displayTitle),
            PreviewText = Loc.F("exec.402", displayTitle, match.ProcessName, match.ProcessId, AppPaths.ScreenshotsDirectory)
        };
    }

    private AgentPreparedCall PrepareScreenshotScreen(JsonElement args)
    {
        if (!ScreenCaptureService.IsSupported)
            throw new AgentToolException(Loc.T("exec.393"));

        var maxWidth = ClampScreenshotDimension(GetOptionalInt(args, "max_width", "width"), MaxScreenshotWidth);
        var maxHeight = ClampScreenshotDimension(GetOptionalInt(args, "max_height", "height"), MaxScreenshotHeight);

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.ScreenshotScreen,
            TargetPath = Loc.T("exec.404"),
            MaxImageWidth = maxWidth,
            MaxImageHeight = maxHeight,
            RunningText = Loc.T("exec.400"),
            CompletedText = Loc.T("exec.401"),
            PreviewText = Loc.F("exec.403", AppPaths.ScreenshotsDirectory)
        };
    }

    private static WindowMatch ResolveWindow(string windowQuery, string processQuery)
    {
        var matches = ScreenCaptureService.FindWindows(windowQuery, processQuery);
        if (matches.Count > 0)
            return matches[0];

        throw new AgentToolException(BuildWindowNotFoundError(windowQuery, processQuery));
    }

    private static string BuildWindowNotFoundError(string windowQuery, string processQuery)
    {
        var query = windowQuery.Length > 0 && processQuery.Length > 0
            ? $"{windowQuery} / {processQuery}"
            : (windowQuery.Length > 0 ? windowQuery : processQuery);
        var titles = ScreenCaptureService.GetVisibleWindowTitles(10);
        if (titles.Count == 0)
            return Loc.F("exec.396", query);

        return Loc.F("exec.395", query, string.Join("; ", titles));
    }

    private static string DescribeWindow(WindowMatch match)
    {
        if (match.Title.Length == 0)
            return match.ProcessName;
        return Loc.F("exec.417", match.Title, match.ProcessName);
    }

    private static int ClampScreenshotDimension(int? value, int maximum)
    {
        if (value is not int requested) return maximum;
        return Math.Clamp(requested, MinScreenshotDimension, maximum);
    }

    private AgentPreparedCall PrepareReadSkill(JsonElement args)
    {
        var id = GetRequiredString(args, "id").Trim();
        if (id.Length == 0)
            throw new AgentToolException(Loc.T("exec.62"));

        var enabledIds = SkillService.GetEffectiveSkillIds(_chat, _settings)
            .Where(enabled => !string.IsNullOrWhiteSpace(enabled))
            .Select(enabled => enabled.Trim())
            .ToList();

        var normalizedId = id.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? id[..^3] : id;
        if (!enabledIds.Contains(normalizedId, StringComparer.OrdinalIgnoreCase))
        {
            var available = enabledIds.Count == 0
                ? Loc.T("exec.63")
                : Loc.T("exec.64") + string.Join(", ", enabledIds);
            throw new AgentToolException(Loc.F("exec.65", id, available));
        }

        var skill = SkillService.FindSkill(normalizedId, _skillsDirectory)
                    ?? throw new AgentToolException(Loc.F("exec.66", normalizedId));

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.ReadSkill,
            TargetPath = skill.FilePath,
            ResolvedPath = skill.FilePath,
            SkillId = skill.Id,
            RunningText = Loc.F("exec.67", skill.Name),
            CompletedText = Loc.F("exec.68", skill.Name),
            PreviewText = Loc.F("exec.69", skill.Name, skill.Id, skill.FilePath)
        };
    }

    private AgentPreparedCall PrepareWriteFile(JsonElement args)
    {
        var rawPath = GetRequiredString(args, "path");
        var content = GetRequiredStringAllowEmpty(args, "content");
        var target = ResolvePath(rawPath);

        if (Directory.Exists(target))
            throw new AgentToolException(Loc.F("exec.70", target));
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
            Mutation = new FileMutation
            {
                ToolName = AgentToolNames.WriteFile,
                Kind = FileMutationKind.WriteFile,
                DestinationPath = target
            },
            RunningText = Loc.F("exec.71", fileName),
            CompletedText = Loc.F("exec.72", fileName),
            PreviewText = diff.DiffText.Length > 0
                ? diff.DiffText
                : existed
                    ? Loc.F("exec.73", target)
                    : Loc.F("exec.74", target)
        };
    }

    private AgentPreparedCall PrepareEditFile(JsonElement args)
    {
        var rawPath = GetRequiredString(args, "path");
        var oldText = GetRequiredString(args, "old_text", "oldText");
        var newText = GetRequiredStringAllowEmpty(args, "new_text", "newText");
        var replaceAll = GetOptionalBool(args, "replace_all", "replaceAll", false);

        if (oldText.Length == 0)
            throw new AgentToolException(Loc.T("exec.75"));

        var target = ResolvePath(rawPath);
        if (!File.Exists(target))
            throw new AgentToolException(Loc.F("exec.11", target));

        EnsureAllowed(target, isFile: true);
        EnsureTextFileAccessible(target);
        var oldContent = ReadAllText(target);

        var occurrences = CountOccurrences(oldContent, oldText);
        if (occurrences == 0)
            throw new AgentToolException(Loc.T("exec.76"));
        if (occurrences > 1 && !replaceAll)
        {
            throw new AgentToolException(
                Loc.F("exec.77", occurrences));
        }

        var newContent = replaceAll
            ? oldContent.Replace(oldText, newText, StringComparison.Ordinal)
            : ReplaceFirst(oldContent, oldText, newText);
        if (newContent == oldContent)
            throw new AgentToolException(Loc.T("exec.78"));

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
            Mutation = new FileMutation
            {
                ToolName = AgentToolNames.EditFile,
                Kind = FileMutationKind.EditFile,
                DestinationPath = target
            },
            RunningText = Loc.F("exec.79", fileName),
            CompletedText = Loc.F("exec.80", fileName),
            PreviewText = diff.DiffText
        };
    }

    private AgentPreparedCall PrepareDeleteFile(JsonElement args)
    {
        var rawPath = GetRequiredString(args, "path");
        var target = ResolvePath(rawPath);
        if (Directory.Exists(target))
            throw new AgentToolException(Loc.T("exec.81"));
        if (!File.Exists(target))
            throw new AgentToolException(Loc.F("exec.11", target));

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
            Mutation = new FileMutation
            {
                ToolName = AgentToolNames.DeleteFile,
                Kind = FileMutationKind.DeleteFile,
                SourcePath = target
            },
            RunningText = Loc.F("exec.82", fileName),
            CompletedText = Loc.F("exec.83", fileName),
            PreviewText = diff.DiffText.Length > 0
                ? diff.DiffText
                : Loc.F("exec.84", target)
        };
    }

    private AgentPreparedCall PrepareGetFileInfo(JsonElement args)
    {
        var target = ResolvePath(GetRequiredString(args, "path", "file"));
        EnsureAllowedLocation(target);
        var isFile = File.Exists(target);
        var isDirectory = Directory.Exists(target);
        if (!isFile && !isDirectory)
            throw new AgentToolException(Loc.F("exec.6", target));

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
            RunningText = Loc.F("exec.85", name),
            CompletedText = Loc.F("exec.86", name),
            PreviewText = Loc.F("exec.87", display, GetFileTypeLabel(target, isDirectory)) +
                          Loc.F("exec.88", sizeLabel, info.CreationTime) +
                          Loc.F("exec.89", info.LastWriteTime)
        };
    }

    private AgentPreparedCall PrepareCreateDirectory(JsonElement args)
    {
        var target = ResolvePath(GetRequiredString(args, "path"));
        EnsureAllowedLocation(target);
        if (File.Exists(target))
            throw new AgentToolException(Loc.F("exec.90", target));
        if (Directory.Exists(target))
            throw new AgentToolException(Loc.F("exec.91", target));

        EnsureAllowed(target, isFile: false);
        var display = GetDisplayPath(target);
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(target));
        if (string.IsNullOrEmpty(name)) name = display;

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.CreateDirectory,
            TargetPath = target,
            ResolvedPath = target,
            IsDirectoryOperation = true,
            Mutation = new FileMutation
            {
                ToolName = AgentToolNames.CreateDirectory,
                Kind = FileMutationKind.CreateDirectory,
                DestinationPath = target,
                IsDirectory = true
            },
            RunningText = Loc.F("exec.92", name),
            CompletedText = Loc.F("exec.93", name),
            PreviewText = Loc.F("exec.94", display)
        };
    }

    private AgentPreparedCall PrepareDeleteDirectory(JsonElement args)
    {
        var target = Path.TrimEndingDirectorySeparator(
            ResolvePath(GetRequiredString(args, "path", "directory", "folder")));
        EnsureAllowedLocation(target);
        if (File.Exists(target))
            throw new AgentToolException(Loc.F("dir.error.not_directory", target));
        if (!Directory.Exists(target))
            throw new AgentToolException(Loc.F("dir.delete.not_found", target));
        EnsureAllowed(target, isFile: false);
        if (IsAllowedRootDirectory(target))
            throw new AgentToolException(Loc.T("dir.delete.root_protected"));

        var recursive = GetOptionalBool(args, "recursive", false);
        if (!recursive && Directory.EnumerateFileSystemEntries(target).Any())
            throw new AgentToolException(Loc.T("dir.delete.not_empty"));

        var display = GetDisplayPath(target);
        var name = Path.GetFileName(target);
        if (string.IsNullOrEmpty(name)) name = display;
        var modeText = recursive ? Loc.T("dir.delete.recursive") : Loc.T("dir.delete.non_recursive");

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.DeleteDirectory,
            TargetPath = target,
            ResolvedPath = target,
            Recursive = recursive,
            IsDirectoryOperation = true,
            Mutation = new FileMutation
            {
                ToolName = AgentToolNames.DeleteDirectory,
                Kind = FileMutationKind.DeleteDirectory,
                SourcePath = target,
                IsDirectory = true,
                Recursive = recursive
            },
            RunningText = Loc.F("dir.delete.running", name),
            CompletedText = Loc.F("dir.delete.completed", name),
            PreviewText = Loc.F("dir.delete.preview", display, modeText)
        };
    }

    private AgentPreparedCall PrepareCopyDirectory(JsonElement args)
    {
        var source = Path.TrimEndingDirectorySeparator(
            ResolvePath(GetRequiredString(args, "source", "from", "source_path")));
        EnsureAllowedLocation(source);
        if (File.Exists(source))
            throw new AgentToolException(Loc.F("dir.error.not_directory", source));
        if (!Directory.Exists(source))
            throw new AgentToolException(Loc.F("dir.copy.not_found", source));
        EnsureAllowed(source, isFile: false);

        var rawDestination = GetRequiredString(args, "destination", "to", "destination_path", "target");
        var destination = ResolvePath(rawDestination);
        var destinationIsFolderHint = rawDestination.Trim().EndsWith('\\')
                                      || rawDestination.Trim().EndsWith('/');
        var sourceName = Path.GetFileName(source);
        if (string.IsNullOrEmpty(sourceName)) sourceName = GetDisplayPath(source);
        if (Directory.Exists(destination) || destinationIsFolderHint)
        {
            if (File.Exists(destination))
                throw new AgentToolException(Loc.F("dir.copy.dest_file", destination));
            destination = Path.Combine(destination, sourceName);
        }

        destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        EnsureAllowedLocation(destination);
        EnsureAllowed(destination, isFile: false);
        if (File.Exists(destination))
            throw new AgentToolException(Loc.F("dir.copy.dest_file", destination));
        if (source.Equals(destination, StringComparison.OrdinalIgnoreCase))
            throw new AgentToolException(Loc.T("exec.97"));
        if (IsUnderDirectory(destination, source))
            throw new AgentToolException(Loc.T("dir.copy.into_self"));
        if (IsUnderDirectory(source, destination))
            throw new AgentToolException(Loc.F("dir.copy.dest_parent", GetDisplayPath(destination)));

        var overwrite = GetOptionalBool(args, "overwrite", false);
        if (Directory.Exists(destination) && !overwrite)
            throw new AgentToolException(Loc.F("dir.copy.dest_exists", destination));

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.CopyDirectory,
            TargetPath = destination,
            ResolvedPath = source,
            SecondaryPath = destination,
            Overwrite = overwrite,
            IsDirectoryOperation = true,
            Recursive = true,
            Mutation = new FileMutation
            {
                ToolName = AgentToolNames.CopyDirectory,
                Kind = FileMutationKind.CopyDirectory,
                SourcePath = source,
                DestinationPath = destination,
                IsDirectory = true,
                Recursive = true,
                Overwrite = overwrite
            },
            RunningText = Loc.F("dir.copy.running", sourceName),
            CompletedText = Loc.F("dir.copy.completed", sourceName),
            PreviewText = Loc.F("dir.copy.preview", GetDisplayPath(source), GetDisplayPath(destination), (overwrite ? Loc.T("exec.391") : Loc.T("exec.392")))
        };
    }

    private AgentPreparedCall PrepareMoveDirectory(JsonElement args)
    {
        var source = Path.TrimEndingDirectorySeparator(
            ResolvePath(GetRequiredString(args, "source", "from", "source_path")));
        EnsureAllowedLocation(source);
        if (File.Exists(source))
            throw new AgentToolException(Loc.F("dir.error.not_directory", source));
        if (!Directory.Exists(source))
            throw new AgentToolException(Loc.F("dir.move.not_found", source));
        EnsureAllowed(source, isFile: false);
        if (IsAllowedRootDirectory(source))
            throw new AgentToolException(Loc.T("dir.move.root_protected"));

        var rawDestination = GetRequiredString(args, "destination", "to", "destination_path", "target");
        var destination = ResolvePath(rawDestination);
        var destinationIsFolderHint = rawDestination.Trim().EndsWith('\\')
                                      || rawDestination.Trim().EndsWith('/');
        var sourceName = Path.GetFileName(source);
        if (string.IsNullOrEmpty(sourceName)) sourceName = GetDisplayPath(source);
        if (Directory.Exists(destination) || destinationIsFolderHint)
        {
            if (File.Exists(destination))
                throw new AgentToolException(Loc.F("dir.move.dest_file", destination));
            destination = Path.Combine(destination, sourceName);
        }

        destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        EnsureAllowedLocation(destination);
        EnsureAllowed(destination, isFile: false);
        if (source.Equals(destination, StringComparison.OrdinalIgnoreCase))
            throw new AgentToolException(Loc.T("exec.97"));
        if (IsUnderDirectory(destination, source))
            throw new AgentToolException(Loc.T("dir.move.into_self"));
        if (File.Exists(destination))
            throw new AgentToolException(Loc.F("dir.move.dest_file", destination));

        var overwrite = GetOptionalBool(args, "overwrite", false);
        if (Directory.Exists(destination))
        {
            if (!overwrite)
                throw new AgentToolException(Loc.F("dir.move.dest_exists", destination));
            if (Directory.EnumerateFileSystemEntries(destination).Any())
                throw new AgentToolException(Loc.F("dir.move.dest_not_empty", destination));
        }

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.MoveDirectory,
            TargetPath = destination,
            ResolvedPath = source,
            SecondaryPath = destination,
            Overwrite = overwrite,
            IsDirectoryOperation = true,
            Mutation = new FileMutation
            {
                ToolName = AgentToolNames.MoveDirectory,
                Kind = FileMutationKind.MoveDirectory,
                SourcePath = source,
                DestinationPath = destination,
                IsDirectory = true,
                Overwrite = overwrite
            },
            RunningText = Loc.F("dir.move.running", sourceName),
            CompletedText = Loc.F("dir.move.completed", sourceName),
            PreviewText = Loc.F("dir.move.preview", GetDisplayPath(source), GetDisplayPath(destination))
        };
    }

    private AgentPreparedCall PrepareCopyFile(JsonElement args)
    {
        var source = ResolvePath(GetRequiredString(args, "source", "from", "source_path"));
        var destination = ResolvePath(GetRequiredString(args, "destination", "to", "destination_path", "target"));
        EnsureAllowedLocation(source);
        EnsureAllowedLocation(destination);
        if (!File.Exists(source))
            throw new AgentToolException(Loc.F("exec.95", source));
        EnsureAllowed(source, isFile: true);
        EnsureAllowed(destination, isFile: true);

        if (Directory.Exists(destination))
            throw new AgentToolException(Loc.F("exec.96", destination));
        if (source.Equals(destination, StringComparison.OrdinalIgnoreCase))
            throw new AgentToolException(Loc.T("exec.97"));

        var overwrite = GetOptionalBool(args, "overwrite", false);
        if (File.Exists(destination) && !overwrite)
        {
            throw new AgentToolException(
                Loc.F("exec.98", destination));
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
            Mutation = new FileMutation
            {
                ToolName = AgentToolNames.CopyFile,
                Kind = FileMutationKind.CopyFile,
                SourcePath = source,
                DestinationPath = destination,
                Overwrite = overwrite
            },
            RunningText = Loc.F("exec.99", sourceName),
            CompletedText = Loc.F("exec.100", sourceName),
            PreviewText = Loc.F("exec.101", GetDisplayPath(source), GetDisplayPath(destination)) +
                          Loc.F("exec.102", FormatByteSize(size), (overwrite ? Loc.T("exec.391") : Loc.T("exec.392")))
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
            throw new AgentToolException(Loc.F("exec.103", source));

        EnsureAllowed(source, isFile);
        if (isDirectory && IsAllowedRootDirectory(source))
            throw new AgentToolException(Loc.T("exec.104"));
        EnsureAllowedLocation(destination);
        EnsureAllowed(destination, isFile);
        if (source.Equals(destination, StringComparison.OrdinalIgnoreCase))
            throw new AgentToolException(Loc.T("exec.97"));

        if (isDirectory)
        {
            if (IsUnderDirectory(destination, source))
                throw new AgentToolException(Loc.T("exec.105"));
            if (File.Exists(destination) || Directory.Exists(destination))
                throw new AgentToolException(Loc.F("exec.106", destination));
        }
        else if (File.Exists(destination) && !GetOptionalBool(args, "overwrite", false))
        {
            throw new AgentToolException(
                Loc.F("exec.98", destination));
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
            Mutation = new FileMutation
            {
                ToolName = AgentToolNames.MoveFile,
                Kind = isDirectory ? FileMutationKind.MoveDirectory : FileMutationKind.MoveFile,
                SourcePath = source,
                DestinationPath = destination,
                IsDirectory = isDirectory,
                Overwrite = overwrite
            },
            RunningText = $"{(isDirectory ? "Перемещает папку" : "Перемещает файл")} {sourceName}...",
            CompletedText = $"{(isDirectory ? "Перемещена папка" : "Перемещён файл")} {sourceName}",
            PreviewText = Loc.F("exec.101", GetDisplayPath(source), GetDisplayPath(destination)) +
                          Loc.F("exec.107", (isDirectory ? Loc.T("exec.363") : Loc.T("exec.365")), (overwrite ? Loc.T("exec.391") : Loc.T("exec.392")))
        };
    }

    private AgentPreparedCall PrepareBatchFileOperations(JsonElement args, string toolName)
    {
        var elements = GetBatchOperationElements(args);
        if (elements.Count == 0)
            throw new AgentToolException(Loc.T("exec.108"));
        if (elements.Count > MaxBatchFileOperations)
        {
            throw new AgentToolException(
                Loc.F("exec.109", elements.Count, MaxBatchFileOperations) +
                Loc.T("exec.110"));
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
        preview.AppendLine(Loc.F("exec.111", plans.Count));
        preview.AppendLine($"dry_run: {(dryRun ? "да" : "нет")}");
        if (toolName == AgentToolNames.BatchDeleteFiles)
            preview.AppendLine($"skip_missing: {(skipMissing ? "да" : "нет")}");
        else
            preview.AppendLine($"conflict: {conflictMode}");
        if (invalidCount > 0)
            preview.AppendLine(Loc.F("exec.112", invalidCount));
        preview.AppendLine(Loc.T("exec.113"));
        foreach (var plan in plans.Take(20))
        {
            var line = $"{plan.Index}. {DescribeBatchFileOperation(plan, toolName)}";
            if (plan.Error is not null)
                line += Loc.F("exec.114", plan.Error);
            preview.AppendLine(line);
        }

        if (plans.Count > 20)
            preview.AppendLine(Loc.F("exec.115", plans.Count - 20));
        if (dryRun)
            preview.AppendLine(Loc.T("exec.116"));
        else
            preview.AppendLine(
                Loc.T("exec.117") +
                Loc.T("exec.118"));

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
            Mutation = BuildBatchMutation(toolName, plans, dryRun),
            RunningText = GetBatchFileRunningText(toolName, plans.Count, dryRun),
            CompletedText = GetBatchFileCompletedText(toolName, plans.Count, dryRun),
            PreviewText = preview.ToString().TrimEnd()
        };
    }

    private static FileMutation? BuildBatchMutation(
        string toolName,
        IReadOnlyList<BatchFileOperationPlan> plans,
        bool dryRun)
    {
        if (dryRun) return null;

        var affected = new List<string>();
        var directoryPaths = new List<string>();
        var operations = new List<FileSnapshotOperation>();
        var plannedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var simulatedDeleted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var plan in plans)
        {
            if (plan.Error is not null) continue;
            switch (toolName)
            {
                case AgentToolNames.BatchMoveFiles:
                case AgentToolNames.BatchCopyFiles:
                {
                    var source = plan.SourcePath;
                    var destination = plan.DestinationPath;
                    if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(destination)) break;

                    var isDirectory = plan.IsDirectory;
                    var sourceExists = isDirectory ? Directory.Exists(source) : File.Exists(source);
                    if (!sourceExists) break;
                    if (toolName == AgentToolNames.BatchCopyFiles && Directory.Exists(destination)) break;

                    var mode = plan.ConflictMode;
                    var destinationExists = File.Exists(destination)
                                            || Directory.Exists(destination)
                                            || plannedTargets.Contains(destination);
                    var effectiveDestination = destination;
                    if (destinationExists)
                    {
                        if (mode == "skip" || mode == "error") break;
                        if (mode == "overwrite")
                        {
                            if (toolName == AgentToolNames.BatchMoveFiles
                                && (isDirectory || Directory.Exists(destination)))
                            {
                                break;
                            }
                        }
                        else if (mode == "rename")
                        {
                            effectiveDestination = GetUniqueBatchFileTargetPath(
                                destination,
                                isDirectory,
                                plannedTargets);
                        }
                        else
                        {
                            break;
                        }
                    }

                    plannedTargets.Add(effectiveDestination);
                    if (toolName == AgentToolNames.BatchMoveFiles)
                    {
                        affected.Add(source);
                        affected.Add(effectiveDestination);
                        if (isDirectory)
                        {
                            directoryPaths.Add(source);
                            directoryPaths.Add(effectiveDestination);
                        }
                        operations.Add(new FileSnapshotOperation
                        {
                            SourcePath = source,
                            DestinationPath = effectiveDestination,
                            IsDirectory = isDirectory
                        });
                    }
                    else
                    {
                        affected.Add(effectiveDestination);
                        operations.Add(new FileSnapshotOperation
                        {
                            SourcePath = source,
                            DestinationPath = effectiveDestination,
                            IsDirectory = isDirectory
                        });
                    }
                    break;
                }
                case AgentToolNames.BatchDeleteFiles:
                {
                    var target = plan.SourcePath;
                    if (string.IsNullOrEmpty(target)) break;
                    if (Directory.Exists(target) || !File.Exists(target) || simulatedDeleted.Contains(target))
                        break;

                    simulatedDeleted.Add(target);
                    affected.Add(target);
                    operations.Add(new FileSnapshotOperation
                    {
                        SourcePath = target,
                        IsDirectory = false
                    });
                    break;
                }
                case AgentToolNames.BatchCreateDirectories:
                {
                    var target = plan.SourcePath;
                    if (string.IsNullOrEmpty(target)) break;

                    var mode = plan.ConflictMode;
                    var directoryExists = Directory.Exists(target) || plannedTargets.Contains(target);
                    var fileExists = File.Exists(target);
                    if (directoryExists || fileExists)
                    {
                        if (mode == "skip" || mode == "error") break;
                        if (mode == "overwrite")
                        {
                            if (!fileExists)
                                plannedTargets.Add(target);
                            break;
                        }
                        if (mode == "rename")
                        {
                            var unique = GetUniqueBatchFileTargetPath(target, isDirectory: true, plannedTargets);
                            plannedTargets.Add(unique);
                            affected.Add(unique);
                            directoryPaths.Add(unique);
                            operations.Add(new FileSnapshotOperation
                            {
                                SourcePath = unique,
                                IsDirectory = true
                            });
                        }
                        break;
                    }

                    plannedTargets.Add(target);
                    affected.Add(target);
                    directoryPaths.Add(target);
                    operations.Add(new FileSnapshotOperation
                    {
                        SourcePath = target,
                        IsDirectory = true
                    });
                    break;
                }
            }
        }

        if (affected.Count == 0) return null;

        var kind = toolName switch
        {
            AgentToolNames.BatchMoveFiles => FileMutationKind.BatchMoveFiles,
            AgentToolNames.BatchCopyFiles => FileMutationKind.BatchCopyFiles,
            AgentToolNames.BatchDeleteFiles => FileMutationKind.BatchDeleteFiles,
            AgentToolNames.BatchCreateDirectories => FileMutationKind.BatchCreateDirectories,
            _ => FileMutationKind.BatchDeleteFiles
        };

        return new FileMutation
        {
            ToolName = toolName,
            Kind = kind,
            AffectedPaths = affected,
            DirectoryPaths = directoryPaths,
            Operations = operations,
            IsDirectory = directoryPaths.Count > 0 || plans.Any(plan =>
                plan.IsDirectory || toolName == AgentToolNames.BatchCreateDirectories)
        };
    }

    private static string ParseBatchFileConflictMode(JsonElement args, string fallback)
    {
        var conflictMode = (GetOptionalString(args, "conflict") ?? fallback).Trim().ToLowerInvariant();
        if (conflictMode.Length == 0) conflictMode = fallback;
        if (conflictMode is not ("error" or "skip" or "overwrite" or "rename"))
        {
            throw new AgentToolException(
                Loc.T("exec.119"));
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
                throw new AgentToolException(Loc.F("exec.120", name));

            var list = new List<JsonElement>();
            foreach (var item in value.EnumerateArray())
                list.Add(item);
            return list;
        }

        throw new AgentToolException(Loc.T("exec.121"));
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
                        throw new AgentToolException(Loc.T("exec.122"));

                    plan.RawSource = (GetOptionalString(element, "source", "from", "source_path") ?? "").Trim();
                    plan.RawDestination = (GetOptionalString(element, "destination", "to", "destination_path", "target") ?? "").Trim();
                    plan.Overwrite = GetOptionalBool(element, "overwrite", false);
                    plan.ConflictMode = plan.Overwrite ? "overwrite" : defaultConflictMode;
                    if (plan.RawSource.Length == 0)
                        throw new AgentToolException(Loc.T("exec.123"));
                    if (plan.RawDestination.Length == 0)
                        throw new AgentToolException(Loc.T("exec.124"));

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
                                throw new AgentToolException(Loc.F("exec.125", destination));
                            if (string.IsNullOrEmpty(sourceFileName))
                                throw new AgentToolException(Loc.F("exec.126", source));
                            destination = Path.Combine(destination, sourceFileName);
                        }
                    }
                    else
                    {
                        var sourceIsFile = File.Exists(source);
                        if (sourceIsFile && (Directory.Exists(destination) || destinationIsFolderHint))
                        {
                            if (File.Exists(destination))
                                throw new AgentToolException(Loc.F("exec.125", destination));
                            if (string.IsNullOrEmpty(sourceFileName))
                                throw new AgentToolException(Loc.F("exec.126", source));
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
                            throw new AgentToolException(Loc.F("exec.95", source));
                        EnsureAllowed(source, isFile: true);
                        EnsureAllowed(destination, isFile: true);
                        if (Directory.Exists(destination))
                            throw new AgentToolException(Loc.F("exec.96", destination));
                        if (source.Equals(destination, StringComparison.OrdinalIgnoreCase))
                            throw new AgentToolException(Loc.T("exec.97"));
                        plan.IsDirectory = false;
                    }
                    else
                    {
                        EnsureAllowedLocation(source);
                        var isFile = File.Exists(source);
                        var isDirectory = Directory.Exists(source);
                        if (!isFile && !isDirectory)
                            throw new AgentToolException(Loc.F("exec.103", source));
                        EnsureAllowed(source, isFile);
                        if (isDirectory && IsAllowedRootDirectory(source))
                            throw new AgentToolException(Loc.T("exec.104"));
                        EnsureAllowedLocation(destination);
                        EnsureAllowed(destination, isFile);
                        if (source.Equals(destination, StringComparison.OrdinalIgnoreCase))
                            throw new AgentToolException(Loc.T("exec.97"));
                        if (isDirectory && IsUnderDirectory(destination, source))
                            throw new AgentToolException(Loc.T("exec.105"));
                        if (!isDirectory && Directory.Exists(destination))
                            throw new AgentToolException(Loc.F("exec.96", destination));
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
                        throw new AgentToolException(Loc.T("exec.127"));

                    plan.RawSource = rawPath;
                    if (rawPath.Length == 0)
                        throw new AgentToolException(Loc.T("exec.128"));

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
                            throw new AgentToolException(Loc.T("exec.81"));
                        EnsureAllowed(target, isFile: true);
                    }
                    break;
                }
                default:
                    throw new AgentToolException(Loc.F("exec.129", toolName));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            plan.Error = ex is AgentToolException ? ex.Message : Loc.F("exec.130", ex.Message);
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
        if (string.IsNullOrEmpty(source)) source = Loc.T("exec.131");
        if (toolName is AgentToolNames.BatchMoveFiles or AgentToolNames.BatchCopyFiles)
        {
            var destination = string.IsNullOrEmpty(plan.DestinationDisplay)
                ? plan.RawDestination
                : plan.DestinationDisplay;
            if (string.IsNullOrEmpty(destination)) destination = Loc.T("exec.131");
            var verb = toolName == AgentToolNames.BatchMoveFiles ? Loc.T("exec.132") : Loc.T("exec.133");
            var kind = plan.IsDirectory ? Loc.T("exec.134") : Loc.T("exec.135");
            return $"{verb} {kind}: {source} → {destination}";
        }

        return toolName switch
        {
            AgentToolNames.BatchDeleteFiles => Loc.F("exec.136", source),
            AgentToolNames.BatchCreateDirectories => Loc.F("exec.137", source),
            _ => source
        };
    }

    private static string GetBatchFileRunningText(string toolName, int count, bool dryRun)
    {
        if (dryRun) return Loc.F("exec.138", count);
        return toolName switch
        {
            AgentToolNames.BatchMoveFiles => Loc.F("exec.139", count),
            AgentToolNames.BatchCopyFiles => Loc.F("exec.140", count),
            AgentToolNames.BatchDeleteFiles => Loc.F("exec.141", count),
            AgentToolNames.BatchCreateDirectories => Loc.F("exec.142", count),
            _ => Loc.F("exec.143", count)
        };
    }

    private static string GetBatchFileCompletedText(string toolName, int count, bool dryRun)
    {
        if (dryRun) return Loc.F("exec.144", count);
        return toolName switch
        {
            AgentToolNames.BatchMoveFiles => Loc.F("exec.145", count),
            AgentToolNames.BatchCopyFiles => Loc.F("exec.146", count),
            AgentToolNames.BatchDeleteFiles => Loc.F("exec.147", count),
            AgentToolNames.BatchCreateDirectories => Loc.F("exec.148", count),
            _ => Loc.F("exec.149", count)
        };
    }

    private AgentPreparedCall PrepareListArchive(JsonElement args)
    {
        var target = ResolvePath(GetRequiredString(args, "path", "archive", "file"));
        EnsureAllowedLocation(target);
        if (!File.Exists(target))
            throw new AgentToolException(Loc.F("exec.150", target));
        EnsureAllowed(target, isFile: true);
        EnsureSupportedArchiveExtension(target);

        var name = Path.GetFileName(target);
        var size = new FileInfo(target).Length;
        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.ListArchive,
            TargetPath = target,
            ResolvedPath = target,
            RunningText = Loc.F("exec.151", name),
            CompletedText = Loc.F("exec.152", name),
            PreviewText = Loc.F("exec.153", GetDisplayPath(target), FormatByteSize(size)) +
                          Loc.T("exec.154")
        };
    }

    private AgentPreparedCall PrepareExtractArchive(JsonElement args)
    {
        var archivePath = ResolvePath(GetRequiredString(args, "path", "archive", "file"));
        EnsureAllowedLocation(archivePath);
        if (!File.Exists(archivePath))
            throw new AgentToolException(Loc.F("exec.150", archivePath));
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
            throw new AgentToolException(Loc.F("exec.155", destination));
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
                        Loc.T("exec.156"));
                }

                var isDirectory = entry.IsDirectory;
                if (!TryResolveArchiveEntryTarget(destinationRoot, entry.Name, out var fullPath))
                {
                    throw new AgentToolException(
                        Loc.F("exec.157", entry.Name));
                }

                if (fullPath.Equals(destinationRoot, StringComparison.OrdinalIgnoreCase))
                    continue;

                EnsureAllowed(fullPath, isFile: !isDirectory);
                var length = isDirectory ? 0 : entry.Length;
                if (entries.Count >= MaxArchiveEntries)
                {
                    throw new AgentToolException(
                        Loc.F("exec.158", MaxArchiveEntries));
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
                        Loc.F("exec.159", FormatByteSize(MaxArchiveTotalBytes)));
                }

                if (!overwrite)
                {
                    if (File.Exists(fullPath))
                        throw new AgentToolException(
                            Loc.F("exec.160", fullPath));
                    if (isDirectory && File.Exists(fullPath))
                        throw new AgentToolException(Loc.F("exec.161", fullPath));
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
            throw new AgentToolException(Loc.F("exec.162", ex.Message));
        }
        catch (EndOfStreamException ex)
        {
            throw new AgentToolException(Loc.F("exec.162", ex.Message));
        }
        catch (SharpCompressException ex)
        {
            throw new AgentToolException(Loc.F("exec.162", ex.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException(Loc.F("exec.163", ex.Message));
        }

        var archiveName = Path.GetFileName(archivePath);
        var preview = new StringBuilder();
        preview.AppendLine(Loc.F("exec.164", GetDisplayPath(archivePath)));
        preview.AppendLine(Loc.F("exec.165", GetDisplayPath(destinationRoot)));
        preview.AppendLine(Loc.F("exec.166", fileCount, directoryCount));
        preview.AppendLine(Loc.F("exec.167", FormatByteSize(totalBytes)));
        preview.AppendLine(Loc.F("exec.168", (overwrite ? Loc.T("exec.391") : Loc.T("exec.392"))));
        if (entries.Count > 0)
        {
            preview.AppendLine(Loc.T("exec.169"));
            foreach (var entry in entries.Take(20))
                preview.AppendLine($"  {entry.EntryName}");
            if (entries.Count > 20)
                preview.AppendLine(Loc.F("exec.170", entries.Count - 20));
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
            Mutation = new FileMutation
            {
                ToolName = AgentToolNames.ExtractArchive,
                Kind = FileMutationKind.ExtractArchive,
                DestinationPath = destinationRoot,
                IsDirectory = true,
                Recursive = true,
                Overwrite = overwrite,
                AffectedPaths = Directory.Exists(destinationRoot)
                    ? entries.Select(entry => entry.FullPath).ToList()
                    : new[] { destinationRoot },
                DirectoryPaths = new[] { destinationRoot }
                    .Concat(entries
                        .Where(entry => entry.IsDirectory)
                        .Select(entry => entry.FullPath))
                    .ToList()
            },
            RunningText = Loc.F("exec.171", archiveName),
            CompletedText = Loc.F("exec.172", archiveName),
            PreviewText = preview.ToString().TrimEnd()
        };
    }

    private AgentPreparedCall PrepareBatchExtractArchive(JsonElement args)
    {
        var rawDestination = GetRequiredString(args, "destination", "target", "to");
        var destination = ResolvePath(rawDestination);
        EnsureAllowedLocation(destination);
        if (File.Exists(destination))
            throw new AgentToolException(Loc.F("exec.155", destination));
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
                Loc.T("exec.173"));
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
            throw new AgentToolException(Loc.T("exec.174"));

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
                throw new AgentToolException(Loc.F("exec.175", sourceDir));
            if (!Directory.Exists(sourceDir))
                throw new AgentToolException(Loc.F("exec.176", sourceDir));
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
                ? Loc.F("exec.177", GetDisplayPath(sourceDir)) +
                  (hasCustomPattern ? Loc.F("exec.178", pattern) : ".")
                : Loc.T("exec.179"));
        }

        if (archives.Count > MaxBatchArchives)
        {
            throw new AgentToolException(
                Loc.F("exec.180", archives.Count, MaxBatchArchives) +
                Loc.T("exec.181"));
        }

        var preview = new StringBuilder();
        preview.AppendLine(Loc.F("exec.182", archives.Count));
        preview.AppendLine(Loc.F("exec.165", GetDisplayPath(destinationRoot)));
        preview.AppendLine($"flatten: {(flatten ? "да" : "нет")}");
        preview.AppendLine($"strip_single_root: {(stripSingleRoot ? "да" : "нет")}");
        preview.AppendLine($"conflict: {conflictMode}");
        preview.AppendLine($"dry_run: {(dryRun ? "да" : "нет")}");
        if (sourceDir is not null)
            preview.AppendLine(Loc.F("exec.183", GetDisplayPath(sourceDir), patternLabel));
        preview.AppendLine(Loc.T("exec.184"));
        foreach (var archive in archives.Take(20))
            preview.AppendLine($"  {GetDisplayPath(archive)}");
        if (archives.Count > 20)
            preview.AppendLine(Loc.F("exec.170", archives.Count - 20));
        if (dryRun)
        {
            preview.AppendLine(Loc.T("exec.185"));
        }
        else
        {
            preview.AppendLine(
                Loc.T("exec.186") +
                Loc.T("exec.118"));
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
            Mutation = dryRun
                ? null
                : new FileMutation
                {
                    ToolName = AgentToolNames.BatchExtractArchive,
                    Kind = FileMutationKind.BatchExtractArchive,
                    DestinationPath = destinationRoot,
                    IsDirectory = true,
                    Recursive = true
                },
            RunningText = dryRun
                ? Loc.F("exec.187", archives.Count)
                : Loc.F("exec.188", archives.Count),
            CompletedText = dryRun
                ? Loc.F("exec.189", archives.Count)
                : Loc.F("exec.190", archives.Count),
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
            throw new AgentToolException(Loc.F("exec.191", archivePath));

        var overwrite = GetOptionalBool(args, "overwrite", false);
        if (File.Exists(archivePath) && !overwrite)
        {
            throw new AgentToolException(
                Loc.F("exec.192", archivePath));
        }

        var sources = GetStringList(args, "sources", "source");
        if (sources.Count == 0)
            throw new AgentToolException(Loc.T("exec.193"));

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
                    throw new AgentToolException(Loc.T("exec.194"));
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
                    throw new AgentToolException(Loc.T("exec.195"));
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
                throw new AgentToolException(Loc.F("exec.103", source));
            }
        }

        var archiveName = Path.GetFileName(archivePath);
        var preview = new StringBuilder();
        preview.AppendLine(Loc.F("exec.164", GetDisplayPath(archivePath)));
        preview.AppendLine(Loc.F("exec.196", fileCount, directoryCount));
        preview.AppendLine(Loc.F("exec.167", FormatByteSize(totalBytes)));
        preview.AppendLine(Loc.F("exec.168", (overwrite ? Loc.T("exec.391") : Loc.T("exec.392"))));
        preview.AppendLine(Loc.T("exec.197"));
        foreach (var entry in entries.Take(20))
            preview.AppendLine($"  {entry.EntryName}");
        if (entries.Count > 20)
            preview.AppendLine(Loc.F("exec.170", entries.Count - 20));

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
            Mutation = new FileMutation
            {
                ToolName = AgentToolNames.CreateArchive,
                Kind = FileMutationKind.CreateArchive,
                DestinationPath = archivePath,
                Overwrite = overwrite
            },
            RunningText = Loc.F("exec.198", archiveName),
            CompletedText = Loc.F("exec.199", archiveName),
            PreviewText = preview.ToString().TrimEnd()
        };
    }

    private AgentPreparedCall PrepareReadImage(JsonElement args)
    {
        var target = ResolvePath(GetRequiredString(args, "path", "file", "image"));
        var isScreenshot = ScreenCaptureService.IsScreenshotPath(target);
        if (!isScreenshot)
            EnsureAllowedLocation(target);
        if (Directory.Exists(target))
            throw new AgentToolException(Loc.F("exec.70", target));
        if (!File.Exists(target))
            throw new AgentToolException(Loc.F("exec.11", target));
        if (!isScreenshot)
            EnsureAllowed(target, isFile: true);

        if (!AttachmentService.TryGetImageMimeType(target, out var mime))
        {
            throw new AgentToolException(
                Loc.T("exec.200"));
        }

        long length;
        try
        {
            length = new FileInfo(target).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException(Loc.F("exec.201", ex.Message));
        }

        if (length <= 0)
            throw new AgentToolException(Loc.T("exec.202"));
        if (length > AttachmentService.MaxImageBytes)
        {
            throw new AgentToolException(
                Loc.F("exec.203", FormatByteSize(length)) +
                $"{FormatByteSize(AttachmentService.MaxImageBytes)}.");
        }

        if (!LooksLikeImageFile(target))
            throw new AgentToolException(Loc.F("exec.204", target));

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
                RunningText = Loc.F("exec.205", name),
                CompletedText = Loc.F("exec.206", name),
                PreviewText = Loc.F("exec.207", display, mime, FormatByteSize(length)) +
                              Loc.T("exec.208")
            };
        }

        return new AgentPreparedCall
        {
            ToolName = AgentToolNames.ReadImage,
            TargetPath = target,
            ResolvedPath = target,
            ImagePath = target,
            RunningText = Loc.F("exec.205", name),
            CompletedText = Loc.F("exec.209", name),
            PreviewText = Loc.F("exec.207", display, mime, FormatByteSize(length)) +
                          Loc.T("exec.210")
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
                builder.AppendLine(Loc.T("exec.211"));
                break;
            }
        }

        if (count == 0)
            return Loc.F("exec.212", GetDisplayPath(target));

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
                throw new AgentToolException(Loc.F("exec.213", ex.Message));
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
            return Loc.F("exec.214", GetDisplayPath(target), lines.Length);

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
            builder.AppendLine(Loc.F("exec.215", start, maxEnd, lines.Length));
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
                        throw new AgentToolException(Loc.T("exec.216"));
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
                    builder.AppendLine(Loc.F("exec.217", maxResults));
                    return builder.ToString().TrimEnd();
                }
            }
        }

        if (matches == 0)
            return Loc.F("exec.218", query);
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
            throw new AgentToolException(Loc.F("exec.219", ex.Message));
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
                builder.AppendLine(Loc.F("exec.220", maxResults));
                break;
            }
        }

        if (count == 0)
            return Loc.F("exec.221", pattern, GetDisplayPath(target));
        return builder.ToString().TrimEnd();
    }

    private string ExecuteReadClipboard()
    {
        if (_clipboardReader is null)
            throw new AgentToolException(Loc.T("exec.222"));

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
            throw new AgentToolException(Loc.F("exec.223", ex.Message));
        }

        if (string.IsNullOrEmpty(text))
            return Loc.T("exec.224");

        const int maxChars = 20000;
        var content = text.Length > maxChars
            ? text[..maxChars] + Loc.T("exec.225")
            : text;
        return Loc.F("exec.226", text.Length, content);
    }

    private string ExecuteWriteClipboard(AgentPreparedCall prepared)
    {
        if (_clipboardWriter is null)
            throw new AgentToolException(Loc.T("exec.222"));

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
            throw new AgentToolException(Loc.F("exec.227", ex.Message));
        }

        return Loc.F("exec.228", text.Length);
    }

    private string ExecuteScreenshotWindow(AgentPreparedCall prepared)
    {
        if (!ScreenCaptureService.IsSupported)
            throw new AgentToolException(Loc.T("exec.393"));

        EnsureScreenshotLimit();

        var handle = prepared.WindowHandle;
        var title = prepared.WindowTitle ?? "";
        var processName = prepared.WindowProcessName ?? "";
        var processId = prepared.WindowProcessId;
        if (!ScreenCaptureService.IsWindowAlive(handle))
        {
            var match = ResolveWindow(prepared.WindowQuery ?? "", prepared.ProcessQuery ?? "");
            handle = match.Handle;
            title = match.Title;
            processName = match.ProcessName;
            processId = match.ProcessId;
        }

        if (ScreenCaptureService.IsWindowMinimized(handle))
            throw new AgentToolException(Loc.F("exec.397", Loc.F("exec.417", title, processName)));

        var capture = ScreenCaptureService.CaptureWindow(handle, prepared.MaxImageWidth, prepared.MaxImageHeight);
        if (!capture.Success)
            throw new AgentToolException(Loc.F("exec.413", capture.Error ?? ""));

        var path = SaveScreenshot(capture.PngData!, "screenshot-window");
        var builder = new StringBuilder();
        builder.AppendLine(Loc.F("exec.406", path));
        if (title.Length > 0)
            builder.AppendLine(Loc.F("exec.407", title));
        builder.AppendLine(Loc.F("exec.408", processName, processId));
        AppendScreenshotDetails(builder, capture, path);
        return builder.ToString().TrimEnd();
    }

    private string ExecuteScreenshotScreen(AgentPreparedCall prepared)
    {
        if (!ScreenCaptureService.IsSupported)
            throw new AgentToolException(Loc.T("exec.393"));

        EnsureScreenshotLimit();

        var capture = ScreenCaptureService.CaptureScreen(prepared.MaxImageWidth, prepared.MaxImageHeight);
        if (!capture.Success)
            throw new AgentToolException(Loc.F("exec.414", capture.Error ?? ""));

        var path = SaveScreenshot(capture.PngData!, "screenshot-screen");
        var builder = new StringBuilder();
        builder.AppendLine(Loc.F("exec.416", path));
        AppendScreenshotDetails(builder, capture, path);
        return builder.ToString().TrimEnd();
    }

    private void EnsureScreenshotLimit()
    {
        if (Interlocked.Increment(ref _screenshotCount) > MaxScreenshotsPerResponse)
            throw new AgentToolException(Loc.F("exec.405", MaxScreenshotsPerResponse));
    }

    private static string SaveScreenshot(byte[] pngData, string prefix)
    {
        try
        {
            return ScreenCaptureService.SaveScreenshot(pngData, prefix);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new AgentToolException(Loc.F("exec.415", ex.Message));
        }
    }

    private static void AppendScreenshotDetails(StringBuilder builder, ScreenCaptureResult capture, string path)
    {
        builder.AppendLine(Loc.F("exec.409", capture.Width, capture.Height));
        if (capture.OriginalWidth != capture.Width || capture.OriginalHeight != capture.Height)
            builder.AppendLine(Loc.F("exec.410", capture.OriginalWidth, capture.OriginalHeight));
        builder.AppendLine(Loc.F("exec.411", FormatByteSize(capture.PngData!.LongLength)));
        builder.AppendLine(Loc.F("exec.412", path));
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
                throw new AgentToolException(Loc.T("exec.229"));
        }
        catch (AgentToolException)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            throw new AgentToolException(Loc.F("exec.230", ex.Message));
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
        var stdoutTask = stdout.ReadAsync(process.StandardOutput.BaseStream);
        var stderrTask = stderr.ReadAsync(process.StandardError.BaseStream);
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
            builder.AppendLine(Loc.F("exec.231", CommandTimeoutSeconds));
        builder.AppendLine($"exit_code: {exitCode}");

        var stdoutText = stdout.GetText().TrimEnd('\r', '\n');
        builder.AppendLine("stdout:");
        if (stdoutText.Length > 0)
            builder.AppendLine(stdoutText);
        else
            builder.AppendLine(Loc.T("exec.232"));
        if (stdout.Truncated)
            builder.AppendLine(Loc.F("exec.233", MaxCommandOutputChars));

        var stderrText = stderr.GetText().TrimEnd('\r', '\n');
        builder.AppendLine("stderr:");
        if (stderrText.Length > 0)
            builder.AppendLine(stderrText);
        else
            builder.AppendLine(Loc.T("exec.232"));
        if (stderr.Truncated)
            builder.AppendLine(Loc.F("exec.234", MaxCommandOutputChars));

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
        private readonly MemoryStream _bytes = new();
        private readonly int _maxChars;
        private readonly int _maxBytes;

        public ProcessOutputCollector(int maxChars)
        {
            _maxChars = maxChars;
            _maxBytes = maxChars > (int.MaxValue - 16) / 4 ? int.MaxValue : maxChars * 4 + 16;
        }

        public bool Truncated { get; private set; }

        public async Task ReadAsync(Stream stream)
        {
            var buffer = new byte[4096];
            try
            {
                while (true)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false);
                    if (read <= 0) break;

                    lock (_sync)
                    {
                        var remaining = _maxBytes - (int)_bytes.Length;
                        if (remaining > 0)
                        {
                            var take = Math.Min(remaining, read);
                            _bytes.Write(buffer, 0, take);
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
            byte[] bytes;
            lock (_sync)
                bytes = _bytes.ToArray();

            var text = ProcessOutputDecoder.Decode(bytes);
            if (text.Length <= _maxChars)
                return text;

            var cut = _maxChars;
            if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
                cut--;
            Truncated = true;
            return text[..cut];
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
                throw new AgentToolException(Loc.T("exec.235"));
            }
        }
        else
        {
            text = body.Trim();
        }

        if (text.Length == 0)
            text = Loc.T("exec.236");
        if (text.Length > maxChars)
            text = text[..maxChars] + Loc.T("exec.225");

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
            throw new AgentToolException(Loc.T("exec.237"));
        }

        if (results.Count == 0)
            return Loc.F("exec.238", query);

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
                    Loc.F("exec.239", (int)response.StatusCode, response.ReasonPhrase));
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
            throw new AgentToolException(Loc.F("exec.240", url));
        }
        catch (HttpRequestException ex)
        {
            throw new AgentToolException(Loc.F("exec.241", url, ex.Message));
        }
        catch (IOException ex)
        {
            throw new AgentToolException(Loc.F("exec.242", url, ex.Message));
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
                    ?? throw new AgentToolException(Loc.T("exec.243"));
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
        return Loc.F("exec.244", GetDisplayPath(target), SplitLines(content).Length) +
               Loc.F("exec.245", prepared.AddedLines, prepared.RemovedLines);
    }

    private string ExecuteEditFile(AgentPreparedCall prepared)
    {
        var target = prepared.ResolvedPath!;
        AtomicFile.WriteAllText(target, prepared.NewContent ?? "");
        return Loc.F("exec.246", GetDisplayPath(target), prepared.AddedLines) +
               Loc.F("exec.247", prepared.RemovedLines);
    }

    private string ExecuteDeleteFile(AgentPreparedCall prepared)
    {
        var target = prepared.ResolvedPath!;
        File.Delete(target);
        return Loc.F("exec.248", GetDisplayPath(target));
    }

    private string ExecuteGetFileInfo(AgentPreparedCall prepared)
    {
        var target = prepared.ResolvedPath!;
        var isFile = File.Exists(target);
        var isDirectory = Directory.Exists(target);
        if (!isFile && !isDirectory)
            throw new AgentToolException(Loc.F("exec.249", target));

        EnsureAllowed(target, isFile);
        FileSystemInfo info = isFile ? new FileInfo(target) : new DirectoryInfo(target);
        var builder = new StringBuilder();
        builder.AppendLine(Loc.F("exec.250", GetDisplayPath(target)));
        builder.AppendLine(Loc.F("exec.251", GetFileTypeLabel(target, isDirectory)));
        if (isFile)
        {
            var length = ((FileInfo)info).Length;
            builder.AppendLine(Loc.F("exec.252", FormatByteSize(length), length));
        }
        else
        {
            builder.AppendLine(Loc.T("exec.253"));
            try
            {
                var count = Directory.EnumerateFileSystemEntries(target).Count();
                builder.AppendLine(Loc.F("exec.254", count));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Количество элементов недоступно — не критично.
            }
        }

        builder.AppendLine(Loc.F("exec.255", info.CreationTime));
        builder.AppendLine(Loc.F("exec.89", info.LastWriteTime));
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
            throw new AgentToolException(Loc.F("exec.256", ex.Message));
        }

        return Loc.F("exec.257", GetDisplayPath(target));
    }

    private string ExecuteDeleteDirectory(AgentPreparedCall prepared)
    {
        var target = prepared.ResolvedPath!;
        try
        {
            if (!Directory.Exists(target))
                throw new AgentToolException(Loc.F("dir.delete.not_found", target));
            if (IsAllowedRootDirectory(target))
                throw new AgentToolException(Loc.T("dir.delete.root_protected"));
            var recursive = prepared.Recursive;
            if (!recursive && Directory.EnumerateFileSystemEntries(target).Any())
                throw new AgentToolException(Loc.T("dir.delete.not_empty"));

            Directory.Delete(target, recursive);
            var modeText = recursive ? Loc.T("dir.delete.recursive") : Loc.T("dir.delete.non_recursive");
            return Loc.F("dir.delete.result", GetDisplayPath(target), modeText);
        }
        catch (AgentToolException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException(Loc.F("dir.delete.failed", ex.Message));
        }
    }

    private string ExecuteCopyDirectory(AgentPreparedCall prepared, CancellationToken ct)
    {
        var source = prepared.ResolvedPath!;
        var destination = prepared.SecondaryPath!;
        try
        {
            if (!Directory.Exists(source))
                throw new AgentToolException(Loc.F("dir.copy.not_found", source));
            if (source.Equals(destination, StringComparison.OrdinalIgnoreCase))
                throw new AgentToolException(Loc.T("exec.97"));
            if (IsUnderDirectory(destination, source))
                throw new AgentToolException(Loc.T("dir.copy.into_self"));
            if (IsUnderDirectory(source, destination))
                throw new AgentToolException(Loc.F("dir.copy.dest_parent", GetDisplayPath(destination)));
            if (File.Exists(destination))
                throw new AgentToolException(Loc.F("dir.copy.dest_file", destination));
            if (Directory.Exists(destination) && !prepared.Overwrite)
                throw new AgentToolException(Loc.F("dir.copy.dest_exists", destination));

            var exclusionRoot = FindContainingRoot(source) ?? source;
            var stats = new DirectoryCopyStats();
            CopyDirectoryRecursive(source, destination, prepared.Overwrite, exclusionRoot, stats, ct);
            return Loc.F("dir.copy.result", GetDisplayPath(source), GetDisplayPath(destination)) +
                   Loc.F("dir.copy.counts", stats.Files, stats.Directories);
        }
        catch (AgentToolException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException(Loc.F("dir.copy.failed", ex.Message));
        }
    }

    private string ExecuteMoveDirectory(AgentPreparedCall prepared)
    {
        var source = prepared.ResolvedPath!;
        var destination = prepared.SecondaryPath!;
        try
        {
            if (!Directory.Exists(source))
                throw new AgentToolException(Loc.F("dir.move.not_found", source));
            if (IsAllowedRootDirectory(source))
                throw new AgentToolException(Loc.T("dir.move.root_protected"));
            if (source.Equals(destination, StringComparison.OrdinalIgnoreCase))
                throw new AgentToolException(Loc.T("exec.97"));
            if (IsUnderDirectory(destination, source))
                throw new AgentToolException(Loc.T("dir.move.into_self"));
            if (File.Exists(destination))
                throw new AgentToolException(Loc.F("dir.move.dest_file", destination));
            if (Directory.Exists(destination))
            {
                if (!prepared.Overwrite)
                    throw new AgentToolException(Loc.F("dir.move.dest_exists", destination));
                if (Directory.EnumerateFileSystemEntries(destination).Any())
                    throw new AgentToolException(Loc.F("dir.move.dest_not_empty", destination));
                Directory.Delete(destination, recursive: false);
            }

            EnsureParentDirectory(destination);
            Directory.Move(source, destination);
            return Loc.F("dir.move.result", GetDisplayPath(source), GetDisplayPath(destination));
        }
        catch (AgentToolException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException(Loc.F("dir.move.failed", ex.Message));
        }
    }

    private sealed class DirectoryCopyStats
    {
        public int Files { get; set; }
        public int Directories { get; set; }
    }

    private void CopyDirectoryRecursive(
        string source,
        string destination,
        bool overwrite,
        string exclusionRoot,
        DirectoryCopyStats stats,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(destination);
        stats.Directories++;

        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            ct.ThrowIfCancellationRequested();
            if (IsExcluded(entry, exclusionRoot)) continue;

            var target = Path.Combine(destination, Path.GetFileName(entry));
            if (Directory.Exists(entry))
            {
                CopyDirectoryRecursive(entry, target, overwrite, exclusionRoot, stats, ct);
            }
            else if (File.Exists(entry))
            {
                if (File.Exists(target) && !overwrite)
                    throw new AgentToolException(Loc.F("exec.258", target));
                CopyFileWithCancellation(entry, target, overwrite, ct);
                stats.Files++;
            }
        }
    }

    private string ExecuteCopyFile(AgentPreparedCall prepared)
    {
        var source = prepared.ResolvedPath!;
        var destination = prepared.SecondaryPath!;
        try
        {
            if (File.Exists(destination) && !prepared.Overwrite)
                throw new AgentToolException(Loc.F("exec.258", destination));
            var directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.Copy(source, destination, prepared.Overwrite);
            var size = new FileInfo(destination).Length;
            return Loc.F("exec.259", GetDisplayPath(source), GetDisplayPath(destination)) +
                   Loc.F("exec.260", FormatByteSize(size));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException(Loc.F("exec.261", ex.Message));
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
                    throw new AgentToolException(Loc.F("exec.106", destination));
                Directory.Move(source, destination);
                return Loc.F("exec.262", GetDisplayPath(source), GetDisplayPath(destination));
            }

            if (File.Exists(destination) && !prepared.Overwrite)
                throw new AgentToolException(Loc.F("exec.258", destination));
            File.Move(source, destination, prepared.Overwrite);
            return Loc.F("exec.263", GetDisplayPath(source), GetDisplayPath(destination));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException(Loc.F("exec.264", ex.Message));
        }
    }

    private string ExecuteBatchFileOperations(AgentPreparedCall prepared, CancellationToken ct)
    {
        var plans = prepared.BatchFileOperations ?? new List<BatchFileOperationPlan>();
        if (plans.Count == 0)
            throw new AgentToolException(Loc.T("exec.108"));
        if (plans.Count > MaxBatchFileOperations)
        {
            throw new AgentToolException(
                Loc.F("exec.109", plans.Count, MaxBatchFileOperations) +
                Loc.T("exec.110"));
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
                        _ => throw new AgentToolException(Loc.F("exec.129", toolName))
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
            return BatchError(Loc.F("exec.265", desc, GetDisplayPath(source)));

        EnsureAllowedLocation(source);
        EnsureAllowed(source, isFile: !isDirectory);
        if (isDirectory && IsAllowedRootDirectory(source))
            return BatchError(Loc.F("exec.266", desc));
        EnsureAllowedLocation(destination);
        EnsureAllowed(destination, isFile: !isDirectory);
        if (source.Equals(destination, StringComparison.OrdinalIgnoreCase))
            return BatchError(Loc.F("exec.267", desc));
        if (isDirectory && IsUnderDirectory(destination, source))
            return BatchError(Loc.F("exec.268", desc));
        if (!isDirectory && Directory.Exists(destination))
            return BatchError(Loc.F("exec.269", desc, GetDisplayPath(destination)));

        var mode = plan.ConflictMode;
        var destinationExists = File.Exists(destination)
                                || Directory.Exists(destination)
                                || plannedTargets.Contains(destination);
        if (destinationExists)
        {
            if (mode == "skip")
            {
                return BatchSkipped(
                    Loc.F("exec.270", desc, GetDisplayPath(destination)),
                    conflict: true);
            }

            if (mode == "overwrite")
            {
                if (isDirectory || Directory.Exists(destination))
                {
                    return BatchError(
                        Loc.F("exec.271", desc));
                }

                if (dryRun)
                {
                    plannedTargets.Add(destination);
                    return BatchProcessed(
                        Loc.F("exec.272", desc),
                        conflict: true);
                }

                EnsureParentDirectory(destination);
                File.Move(source, destination, overwrite: true);
                plannedTargets.Add(destination);
                return BatchProcessed(
                    Loc.F("exec.273", desc),
                    conflict: true);
            }

            if (mode == "rename")
            {
                var unique = GetUniqueBatchFileTargetPath(destination, isDirectory, plannedTargets);
                if (dryRun)
                {
                    plannedTargets.Add(unique);
                    return BatchProcessed(
                        Loc.F("exec.274", desc, GetDisplayPath(unique)),
                        conflict: true);
                }

                EnsureParentDirectory(unique);
                if (isDirectory) Directory.Move(source, unique);
                else File.Move(source, unique, overwrite: false);
                plannedTargets.Add(unique);
                return BatchProcessed(
                    Loc.F("exec.275", desc, GetDisplayPath(unique)),
                    conflict: true);
            }

            return BatchError(
                Loc.F("exec.276", desc, GetDisplayPath(destination)));
        }

        if (dryRun)
        {
            plannedTargets.Add(destination);
            return BatchProcessed(Loc.F("exec.277", desc));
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
            return BatchError(Loc.F("exec.278", desc, GetDisplayPath(source)));

        EnsureAllowedLocation(source);
        EnsureAllowed(source, isFile: true);
        EnsureAllowedLocation(destination);
        EnsureAllowed(destination, isFile: true);
        if (Directory.Exists(destination))
            return BatchError(Loc.F("exec.269", desc, GetDisplayPath(destination)));
        if (source.Equals(destination, StringComparison.OrdinalIgnoreCase))
            return BatchError(Loc.F("exec.267", desc));

        var mode = plan.ConflictMode;
        var destinationExists = File.Exists(destination) || plannedTargets.Contains(destination);
        if (destinationExists)
        {
            if (mode == "skip")
            {
                return BatchSkipped(
                    Loc.F("exec.279", desc, GetDisplayPath(destination)),
                    conflict: true);
            }

            if (mode == "overwrite")
            {
                if (dryRun)
                {
                    plannedTargets.Add(destination);
                    return BatchProcessed(
                        Loc.F("exec.272", desc),
                        conflict: true);
                }

                EnsureParentDirectory(destination);
                CopyFileWithCancellation(source, destination, overwrite: true, ct);
                plannedTargets.Add(destination);
                return BatchProcessed(
                    Loc.F("exec.280", desc),
                    conflict: true);
            }

            if (mode == "rename")
            {
                var unique = GetUniqueBatchFileTargetPath(destination, isDirectory: false, plannedTargets);
                if (dryRun)
                {
                    plannedTargets.Add(unique);
                    return BatchProcessed(
                        Loc.F("exec.281", desc, GetDisplayPath(unique)),
                        conflict: true);
                }

                EnsureParentDirectory(unique);
                CopyFileWithCancellation(source, unique, overwrite: false, ct);
                plannedTargets.Add(unique);
                return BatchProcessed(
                    Loc.F("exec.282", desc, GetDisplayPath(unique)),
                    conflict: true);
            }

            return BatchError(
                Loc.F("exec.283", desc, GetDisplayPath(destination)));
        }

        if (dryRun)
        {
            plannedTargets.Add(destination);
            return BatchProcessed(Loc.F("exec.277", desc));
        }

        EnsureParentDirectory(destination);
        CopyFileWithCancellation(source, destination, overwrite: false, ct);
        plannedTargets.Add(destination);
        return BatchProcessed(Loc.F("exec.284", desc));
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
            return BatchError(Loc.F("exec.285", desc));
        EnsureAllowed(target, isFile: true);

        if (!File.Exists(target) || simulatedDeleted.Contains(target))
        {
            if (skipMissing)
            {
                return BatchSkipped(
                    Loc.F("exec.286", desc, GetDisplayPath(target)));
            }

            return BatchError(Loc.F("exec.287", desc, GetDisplayPath(target)));
        }

        if (dryRun)
        {
            simulatedDeleted.Add(target);
            return BatchProcessed(Loc.F("exec.288", desc));
        }

        File.Delete(target);
        simulatedDeleted.Add(target);
        return BatchProcessed(Loc.F("exec.289", desc));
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
                    Loc.F("exec.290", desc, GetDisplayPath(target)),
                    conflict: true);
            }

            if (mode == "rename")
            {
                var unique = GetUniqueBatchFileTargetPath(target, isDirectory: true, plannedTargets);
                if (dryRun)
                {
                    plannedTargets.Add(unique);
                    return BatchProcessed(
                        Loc.F("exec.291", desc, GetDisplayPath(unique)),
                        conflict: true);
                }

                Directory.CreateDirectory(unique);
                plannedTargets.Add(unique);
                return BatchProcessed(
                    Loc.F("exec.292", desc, GetDisplayPath(unique)),
                    conflict: true);
            }

            if (mode == "overwrite")
            {
                if (fileExists)
                {
                    return BatchError(
                        Loc.F("exec.293", desc) +
                        $"{GetDisplayPath(target)} (conflict=overwrite).");
                }

                plannedTargets.Add(target);
                if (dryRun)
                {
                    return BatchProcessed(
                        Loc.F("exec.294", desc),
                        conflict: true);
                }

                Directory.CreateDirectory(target);
                return BatchProcessed(
                    Loc.F("exec.295", desc),
                    conflict: true);
            }

            return BatchError(
                Loc.F("exec.296", desc, GetDisplayPath(target)));
        }

        if (dryRun)
        {
            plannedTargets.Add(target);
            return BatchProcessed(Loc.F("exec.297", desc));
        }

        try
        {
            Directory.CreateDirectory(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException(Loc.F("exec.256", ex.Message));
        }

        plannedTargets.Add(target);
        return BatchProcessed(Loc.F("exec.298", desc));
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
                throw new IOException(Loc.F("exec.258", destination));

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

        throw new AgentToolException(Loc.F("exec.299", fullPath));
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
            builder.AppendLine(Loc.T("exec.300"));
        builder.AppendLine(
            Loc.F("exec.301", outcomes.Count, processed, skipped) +
            Loc.F("exec.302", errors, conflicts));
        if (toolName == AgentToolNames.BatchDeleteFiles)
            builder.AppendLine($"skip_missing: {(skipMissing ? "да" : "нет")}");
        else
            builder.AppendLine(Loc.F("exec.303", conflictMode));
        builder.AppendLine();

        for (var i = 0; i < outcomes.Count; i++)
        {
            var outcome = outcomes[i];
            var label = outcome.Status switch
            {
                BatchFileOperationStatus.Processed => dryRun ? Loc.T("exec.304") : "OK",
                BatchFileOperationStatus.Skipped => Loc.T("exec.305"),
                _ => Loc.T("exec.306")
            };
            builder.AppendLine($"{i + 1}. {label}: {outcome.Message}");
        }

        return builder.ToString().TrimEnd();
    }

    private static string GetBatchFileOperationTitle(string toolName) => toolName switch
    {
        AgentToolNames.BatchMoveFiles => Loc.T("exec.307"),
        AgentToolNames.BatchCopyFiles => Loc.T("exec.308"),
        AgentToolNames.BatchDeleteFiles => Loc.T("exec.309"),
        AgentToolNames.BatchCreateDirectories => Loc.T("exec.310"),
        _ => Loc.T("exec.311")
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
                    lines.Add(Loc.F("exec.312", MaxArchiveListEntries));
                    break;
                }

                if (entry.IsDirectory)
                {
                    lines.Add(Loc.F("exec.313", entry.Name));
                }
                else
                {
                    totalBytes += entry.Length;
                    lines.Add(FormatEntry(entry.Name, entry.Length));
                }

                shown++;
            }

            if (lines.Count == 0)
                return Loc.F("exec.314", GetDisplayPath(target));

            var builder = new StringBuilder();
            builder.AppendLine(Loc.F("exec.164", GetDisplayPath(target)));
            builder.AppendLine(Loc.F("exec.315", entries.Count, FormatByteSize(totalBytes)));
            foreach (var line in lines)
                builder.AppendLine(line);
            return builder.ToString().TrimEnd();
        }
        catch (InvalidDataException ex)
        {
            throw new AgentToolException(Loc.F("exec.162", ex.Message));
        }
        catch (EndOfStreamException ex)
        {
            throw new AgentToolException(Loc.F("exec.162", ex.Message));
        }
        catch (SharpCompressException ex)
        {
            throw new AgentToolException(Loc.F("exec.162", ex.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException(Loc.F("exec.163", ex.Message));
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
                    throw new AgentToolException(Loc.F("exec.316", plan.FullPath));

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

            return Loc.F("exec.317", GetDisplayPath(archivePath), GetDisplayPath(destinationRoot)) +
                   Loc.F("exec.166", extractedFiles, extractedDirectories);
        }
        catch (InvalidDataException ex)
        {
            throw new AgentToolException(Loc.F("exec.318", ex.Message));
        }
        catch (EndOfStreamException ex)
        {
            throw new AgentToolException(Loc.F("exec.162", ex.Message));
        }
        catch (SharpCompressException ex)
        {
            throw new AgentToolException(Loc.F("exec.318", ex.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException(Loc.F("exec.318", ex.Message));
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
            throw new AgentToolException(Loc.T("exec.319"));
        if (archivePaths.Count > MaxBatchArchives)
        {
            throw new AgentToolException(
                Loc.F("exec.180", archivePaths.Count, MaxBatchArchives) +
                Loc.T("exec.181"));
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
                    Loc.F("exec.320", FormatByteSize(MaxBatchTotalBytes)) +
                    Loc.T("exec.321"));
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
                outcome.Error = ex is AgentToolException ? ex.Message : Loc.F("exec.130", ex.Message);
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
                result.Error = Loc.T("exec.322");
                return result;
            }

            if (!OpenedArchive.IsSupportedArchiveExtension(archivePath))
            {
                result.Error = Loc.T("exec.323");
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
                    result.Error = Loc.T("exec.324");
                    return result;
                }

                result.EntryCount++;
                if (result.EntryCount > MaxArchiveEntries)
                {
                    result.Error = Loc.F("exec.325", MaxArchiveEntries);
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
                            Loc.F("exec.326", FormatByteSize(MaxArchiveTotalBytes));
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
            result.Error = Loc.F("exec.327", ex.Message);
        }
        catch (EndOfStreamException ex)
        {
            result.Error = Loc.F("exec.327", ex.Message);
        }
        catch (SharpCompressException ex)
        {
            result.Error = Loc.F("exec.327", ex.Message);
        }
        catch (Exception ex)
        {
            result.Error = Loc.F("exec.328", ex.Message);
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
                    Loc.T("exec.156"));
            }

            if (!TryGetArchiveEntrySegments(entry.Name, out var segments))
            {
                throw new AgentToolException(
                    Loc.F("exec.157", entry.Name));
            }

            var isDirectory = entry.IsDirectory;
            if (tempEntries.Count >= MaxArchiveEntries)
            {
                throw new AgentToolException(
                    Loc.F("exec.158", MaxArchiveEntries));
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
                    Loc.F("exec.157", item.Name));
            }

            if (fullPath.Equals(destinationRoot, StringComparison.OrdinalIgnoreCase))
                continue;

            EnsureAllowed(fullPath, isFile: !item.IsDirectory);
            if (plan.Entries.Count >= MaxArchiveEntries)
            {
                throw new AgentToolException(
                    Loc.F("exec.158", MaxArchiveEntries));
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
                        Loc.F("exec.159", FormatByteSize(MaxArchiveTotalBytes)));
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
                            Loc.F("exec.161", GetDisplayPath(entry.FullPath)));
                    }

                    if (!localTargets.Add(entry.FullPath))
                    {
                        throw new AgentToolException(
                            Loc.F("exec.329", GetDisplayPath(entry.FullPath)));
                    }

                    continue;
                }

                if (File.Exists(entry.FullPath)
                    || Directory.Exists(entry.FullPath)
                    || plannedTargets.Contains(entry.FullPath)
                    || !localTargets.Add(entry.FullPath))
                {
                    throw new AgentToolException(
                        Loc.F("exec.329", GetDisplayPath(entry.FullPath)));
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
                            Loc.F("exec.161", GetDisplayPath(entryPlan.FullPath)));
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
                                Loc.F("exec.330", GetDisplayPath(target)));
                        }
                    }
                    else
                    {
                        throw new AgentToolException(
                            Loc.F("exec.329", GetDisplayPath(target)));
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

        throw new AgentToolException(Loc.F("exec.299", fullPath));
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
            builder.AppendLine(Loc.T("exec.300"));
        builder.AppendLine(Loc.F("exec.331", outcomes.Count, successCount, errorCount));
        builder.AppendLine(dryRun
            ? Loc.F("exec.332", processed, skipped, renamed, conflicts)
            : Loc.F("exec.333", processed, skipped, renamed, conflicts));
        builder.AppendLine(Loc.F("exec.165", GetDisplayPath(destinationRoot)));
        builder.AppendLine(
            Loc.F("exec.334", (flatten ? "true" : "false")) +
            $"strip_single_root={(stripSingleRoot ? "true" : "false")}, conflict={conflictMode}");
        builder.AppendLine(Loc.F("exec.335", FormatByteSize(totalBytes)));
        builder.AppendLine(Loc.T("exec.336"));

        foreach (var outcome in outcomes)
        {
            var name = GetDisplayPath(outcome.ArchivePath);
            if (outcome.Error is not null)
            {
                builder.AppendLine(Loc.F("exec.337", name, outcome.Error));
                continue;
            }

            var details = new StringBuilder();
            details.Append(dryRun ? Loc.T("exec.338") : Loc.T("exec.339")).Append(outcome.ProcessedFiles);
            if (outcome.SkippedFiles > 0)
                details.Append(Loc.T("exec.340")).Append(outcome.SkippedFiles);
            if (outcome.RenamedFiles > 0)
                details.Append(Loc.T("exec.341")).Append(outcome.RenamedFiles);
            if (outcome.ConflictCount > 0)
                details.Append(Loc.T("exec.342")).Append(outcome.ConflictCount);
            details.Append(Loc.T("exec.343")).Append(outcome.FileCount);
            if (outcome.StrippedRoot is not null)
            {
                details.Append(Loc.F("exec.344", outcome.StrippedRoot));
            }
            else
            {
                if (outcome.RootFolders.Count > 0)
                {
                    details.Append(Loc.T("exec.345"))
                        .Append(string.Join(", ", outcome.RootFolders.Take(5)));
                    if (outcome.RootFolders.Count > 5)
                        details.Append(Loc.F("exec.346", outcome.RootFolders.Count - 5));
                }
                if (outcome.RootFileCount > 0)
                    details.Append(Loc.T("exec.347")).Append(outcome.RootFileCount);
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
                    throw new AgentToolException(Loc.F("exec.11", plan.FullPath));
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
            return Loc.F("exec.348", GetDisplayPath(archivePath)) +
                   Loc.F("exec.349", count, FormatByteSize(size));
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

            throw new AgentToolException(Loc.F("exec.350", ex.Message));
        }
    }

    private string ExecuteReadImage(AgentPreparedCall prepared)
    {
        var target = prepared.ResolvedPath!;
        var display = GetDisplayPath(target);
        if (prepared.VisionUnsupported || !_supportsVision)
        {
            return Loc.T("exec.351") +
                   Loc.F("exec.352", display);
        }

        try
        {
            var info = new FileInfo(target);
            if (!info.Exists)
                throw new AgentToolException(Loc.F("exec.11", target));
            if (info.Length <= 0)
                throw new AgentToolException(Loc.T("exec.202"));
            if (info.Length > AttachmentService.MaxImageBytes)
                throw new AgentToolException(Loc.F("exec.353", FormatByteSize(info.Length)));
            if (!AttachmentService.TryGetImageMimeType(target, out var mime))
                throw new AgentToolException(Loc.T("exec.354"));

            var data = File.ReadAllBytes(target);
            if (!AttachmentService.LooksLikeImage(data, Path.GetExtension(target)))
                throw new AgentToolException(Loc.T("exec.355"));

            return Loc.F("exec.356", display, mime) +
                   Loc.F("exec.357", FormatByteSize(data.Length));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException(Loc.F("exec.358", ex.Message));
        }
    }

    private static string FormatByteSize(long size)
    {
        if (size < 1024) return Loc.F("exec.359", size);
        if (size < 1024L * 1024) return Loc.F("exec.360", size / 1024.0);
        if (size < 1024L * 1024 * 1024) return Loc.F("exec.361", size / (1024.0 * 1024));
        return Loc.F("exec.362", size / (1024.0 * 1024 * 1024));
    }

    private static string GetFileTypeLabel(string path, bool isDirectory)
    {
        if (isDirectory) return Loc.T("exec.363");
        if (AttachmentService.TryGetImageMimeType(path, out var mime))
            return Loc.F("exec.364", mime);
        var extension = Path.GetExtension(path);
        if (string.IsNullOrWhiteSpace(extension)) return Loc.T("exec.365");
        if (extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)) return Loc.T("exec.366");
        if (extension.Equals(".7z", StringComparison.OrdinalIgnoreCase)) return Loc.T("exec.367");
        return Loc.F("exec.368", extension.TrimStart('.').ToUpperInvariant());
    }

    private static void EnsureSupportedArchiveExtension(string path)
    {
        if (!OpenedArchive.IsSupportedArchiveExtension(path))
            throw new AgentToolException(Loc.T("exec.1"));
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
            throw new AgentToolException(Loc.F("exec.158", MaxArchiveEntries));

        var normalizedName = entryName.Replace('\\', '/');
        if (isDirectory && !normalizedName.EndsWith('/'))
            normalizedName += "/";
        if (!seenNames.Add(normalizedName))
            throw new AgentToolException(Loc.F("exec.369", normalizedName));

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
                    Loc.F("exec.370", FormatByteSize(MaxArchiveTotalBytes)));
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
            throw new AgentToolException(Loc.F("exec.371", GetDisplayPath(directory), ex.Message));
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
            Loc.T("exec.372") +
            Loc.T("exec.373"));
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
            throw new AgentToolException(Loc.T("exec.374"));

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
            throw new AgentToolException(Loc.F("exec.375", rawPath));
        }
    }

    private void EnsureAllowed(string fullPath, bool isFile)
    {
        var relativeRoot = EnsureAllowedLocation(fullPath);
        if (isFile && _includePatterns.Count > 0 && !IsIncluded(fullPath, relativeRoot))
        {
            throw new AgentToolException(
                Loc.F("exec.376", fullPath));
        }
    }

    private string EnsureAllowedLocation(string fullPath)
    {
        var root = FindContainingRoot(fullPath);
        var exactAllowedFile = _allowedFiles.Contains(fullPath, StringComparer.OrdinalIgnoreCase);
        if (root is null && !exactAllowedFile)
        {
            throw new AgentToolException(
                Loc.F("exec.377", fullPath));
        }

        var relativeRoot = root ?? Path.GetDirectoryName(fullPath) ?? fullPath;
        var relativePath = Path.GetRelativePath(relativeRoot, fullPath);
        foreach (var pattern in _excludePatterns)
        {
            if (MatchesPathPattern(fullPath, relativePath, pattern))
            {
                throw new AgentToolException(
                    Loc.F("exec.378", pattern, fullPath));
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
                throw new AgentToolException(Loc.T("exec.379"));

            return document.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new AgentToolException(Loc.F("exec.380", ex.Message));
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
            throw new AgentToolException(Loc.F("exec.381", names[0]));

        if (!allowEmpty && value.Length == 0)
            throw new AgentToolException(Loc.F("exec.382", names[0]));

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
                throw new AgentToolException(Loc.T("exec.383"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException(Loc.F("exec.384", ex.Message));
        }
    }

    private static string ReadAllText(string path)
    {
        try
        {
            var data = File.ReadAllBytes(path);
            var text = Attachment.DecodeText(data);
            if (text is null)
                throw new AgentToolException(Loc.T("exec.385"));
            return text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentToolException(Loc.F("exec.386", ex.Message));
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
        if (size < 1024) return Loc.F("exec.387", path, size);
        if (size < 1024 * 1024) return Loc.F("exec.388", path, size / 1024.0);
        return Loc.F("exec.389", path, size / (1024.0 * 1024.0));
    }

    private static string Truncate(string value, int maxChars)
    {
        if (value.Length <= maxChars) return value;
        var cut = Math.Max(0, maxChars - 40);
        return value[..cut] + Loc.T("exec.390");
    }
}
