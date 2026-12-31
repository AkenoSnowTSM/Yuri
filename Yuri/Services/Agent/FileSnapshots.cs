using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Yuri.Localization;
using Yuri.Storage;

namespace Yuri.Services.Agent;

public enum FileMutationKind
{
    WriteFile,
    EditFile,
    DeleteFile,
    CreateDirectory,
    CopyFile,
    MoveFile,
    DeleteDirectory,
    CopyDirectory,
    MoveDirectory,
    ExtractArchive,
    BatchExtractArchive,
    CreateArchive,
    BatchCreateDirectories,
    BatchCopyFiles,
    BatchMoveFiles,
    BatchDeleteFiles
}

/// <summary>
/// Описание изменения файловой системы, по которому перед выполнением можно снять снимок.
/// </summary>
public sealed class FileMutation
{
    public string ToolName { get; init; } = "";
    public FileMutationKind Kind { get; init; }
    public string? SourcePath { get; init; }
    public string? DestinationPath { get; init; }
    public bool IsDirectory { get; init; }
    public bool Recursive { get; init; }
    public bool Overwrite { get; init; }
    public IReadOnlyList<string> AffectedPaths { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> DirectoryPaths { get; init; } = Array.Empty<string>();
    public IReadOnlyList<FileSnapshotOperation> Operations { get; init; } = Array.Empty<FileSnapshotOperation>();
}

public sealed class FileSnapshotOperation
{
    public string? SourcePath { get; set; }
    public string? DestinationPath { get; set; }
    public bool IsDirectory { get; set; }
}

public sealed class FileSnapshotEntry
{
    public string OriginalPath { get; set; } = "";
    public string? BackupRelativePath { get; set; }
    public bool Existed { get; set; }
    public bool IsDirectory { get; set; }
}

public sealed class FileSnapshot
{
    public string Id { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string ToolName { get; set; } = "";
    public FileMutationKind Kind { get; set; }
    public string? SourcePath { get; set; }
    public string? DestinationPath { get; set; }
    public bool IsDirectory { get; set; }
    public bool Recursive { get; set; }
    public bool Overwrite { get; set; }
    public List<FileSnapshotOperation> Operations { get; set; } = new();
    public List<FileSnapshotEntry> Entries { get; set; } = new();
}

public interface IFileSnapshotRecorder
{
    FileSnapshot Capture(FileMutation mutation);
}

/// <summary>
/// Хранит снимки файлов и папок перед изменяющими операциями агента,
/// чтобы изменение можно было откатить по идентификатору снимка.
/// </summary>
public sealed class FileSnapshotStore : IFileSnapshotRecorder
{
    public const long DefaultMaxSnapshotBytes = 512L * 1024 * 1024;
    private const string ManifestFileName = "manifest.json";
    private const string PayloadDirectoryName = "payload";

    public string RootDirectory { get; }
    public long MaxSnapshotBytes { get; set; } = DefaultMaxSnapshotBytes;

    public FileSnapshotStore(string? rootDirectory = null)
    {
        RootDirectory = string.IsNullOrWhiteSpace(rootDirectory)
            ? AppPaths.SnapshotsDirectory
            : rootDirectory!;
    }

    public FileSnapshot Capture(FileMutation mutation)
    {
        ArgumentNullException.ThrowIfNull(mutation);

        var snapshotId = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
        var snapshotDirectory = Path.Combine(RootDirectory, snapshotId);
        var snapshot = new FileSnapshot
        {
            Id = snapshotId,
            CreatedAt = DateTime.UtcNow,
            ToolName = mutation.ToolName,
            Kind = mutation.Kind,
            SourcePath = NormalizePathOrNull(mutation.SourcePath),
            DestinationPath = NormalizePathOrNull(mutation.DestinationPath),
            IsDirectory = mutation.IsDirectory,
            Recursive = mutation.Recursive,
            Overwrite = mutation.Overwrite,
            Operations = BuildOperations(mutation)
        };

        try
        {
            Directory.CreateDirectory(snapshotDirectory);
            var paths = NormalizeAffectedPaths(mutation);
            var copiedBytes = 0L;

            for (var i = 0; i < paths.Count; i++)
            {
                var path = paths[i];
                var isDirectory = Directory.Exists(path);
                var isFile = File.Exists(path);

                if (!isDirectory && !isFile)
                {
                    snapshot.Entries.Add(new FileSnapshotEntry
                    {
                        OriginalPath = path,
                        Existed = false,
                        IsDirectory = InferMissingIsDirectory(path, paths, mutation)
                    });
                    continue;
                }

                var backupRelative = Path.Combine(PayloadDirectoryName, i.ToString("D4"));
                var backupFull = Path.Combine(snapshotDirectory, backupRelative);
                Directory.CreateDirectory(Path.GetDirectoryName(backupFull)!);

                if (isDirectory)
                {
                    CopyDirectoryWithBudget(path, backupFull, ref copiedBytes);
                }
                else
                {
                    copiedBytes += new FileInfo(path).Length;
                    EnsureWithinBudget(copiedBytes);
                    File.Copy(path, backupFull, overwrite: true);
                }

                snapshot.Entries.Add(new FileSnapshotEntry
                {
                    OriginalPath = path,
                    BackupRelativePath = backupRelative,
                    Existed = true,
                    IsDirectory = isDirectory
                });
            }

            AtomicFile.WriteAllText(
                Path.Combine(snapshotDirectory, ManifestFileName),
                JsonSerializer.Serialize(snapshot, JsonStorage.Options));
            return snapshot;
        }
        catch
        {
            TryDeleteDirectory(snapshotDirectory);
            throw;
        }
    }

    public FileSnapshot? Load(string snapshotId)
    {
        if (string.IsNullOrWhiteSpace(snapshotId)) return null;

        var manifestPath = Path.Combine(RootDirectory, snapshotId, ManifestFileName);
        if (!File.Exists(manifestPath)) return null;

        try
        {
            return JsonSerializer.Deserialize<FileSnapshot>(File.ReadAllText(manifestPath), JsonStorage.Options);
        }
        catch
        {
            return null;
        }
    }

    public void Rollback(string snapshotId)
    {
        var snapshot = Load(snapshotId)
            ?? throw new FileNotFoundException(Loc.F("snapshot.error.not_found", snapshotId));
        var snapshotDirectory = Path.Combine(RootDirectory, snapshotId);

        try
        {
            foreach (var entry in snapshot.Entries)
                DeletePath(entry.OriginalPath);

            foreach (var entry in snapshot.Entries)
                RestoreEntryBackup(snapshotDirectory, entry);
        }
        catch (Exception ex) when (ex is not FileNotFoundException)
        {
            throw new IOException(Loc.F("snapshot.error.rollback_failed", ex.Message), ex);
        }
    }

    /// <summary>
    /// Подтверждает изменения: убирает указанные записи снимка и удаляет их резервные копии.
    /// </summary>
    public void AcceptEntries(string snapshotId, IEnumerable<string> originalPaths)
    {
        ArgumentNullException.ThrowIfNull(originalPaths);
        RemoveEntries(snapshotId, originalPaths, deleteBackups: true);
    }

    /// <summary>
    /// Откатывает только указанные записи снимка, затем убирает их из манифеста и удаляет резервные копии.
    /// </summary>
    public void RollbackEntries(string snapshotId, IEnumerable<string> originalPaths)
    {
        ArgumentNullException.ThrowIfNull(originalPaths);
        var snapshot = Load(snapshotId)
            ?? throw new FileNotFoundException(Loc.F("snapshot.error.not_found", snapshotId));
        var snapshotDirectory = Path.Combine(RootDirectory, snapshotId);
        var pathSet = NormalizePathSet(originalPaths);
        var targets = snapshot.Entries
            .Where(entry => pathSet.Contains(NormalizePath(entry.OriginalPath)))
            .ToList();
        if (targets.Count == 0) return;

        try
        {
            foreach (var entry in targets)
                DeletePath(entry.OriginalPath);

            foreach (var entry in targets)
                RestoreEntryBackup(snapshotDirectory, entry);
        }
        catch (Exception ex) when (ex is not FileNotFoundException)
        {
            throw new IOException(Loc.F("snapshot.error.rollback_failed", ex.Message), ex);
        }

        RemoveEntries(snapshotId, pathSet, deleteBackups: true);
    }

    private void RemoveEntries(string snapshotId, IEnumerable<string> originalPaths, bool deleteBackups)
    {
        var snapshot = Load(snapshotId)
            ?? throw new FileNotFoundException(Loc.F("snapshot.error.not_found", snapshotId));
        var snapshotDirectory = Path.Combine(RootDirectory, snapshotId);
        var pathSet = NormalizePathSet(originalPaths);
        var removed = snapshot.Entries
            .Where(entry => pathSet.Contains(NormalizePath(entry.OriginalPath)))
            .ToList();
        if (removed.Count == 0) return;

        if (deleteBackups)
        {
            foreach (var entry in removed)
                DeleteEntryBackup(snapshotDirectory, entry);
        }

        snapshot.Entries.RemoveAll(entry => pathSet.Contains(NormalizePath(entry.OriginalPath)));
        if (snapshot.Entries.Count == 0)
        {
            TryDeleteDirectory(snapshotDirectory);
            return;
        }

        AtomicFile.WriteAllText(
            Path.Combine(snapshotDirectory, ManifestFileName),
            JsonSerializer.Serialize(snapshot, JsonStorage.Options));
    }

    private static void RestoreEntryBackup(string snapshotDirectory, FileSnapshotEntry entry)
    {
        if (!entry.Existed) return;

        var backupFull = ResolveBackupPath(snapshotDirectory, entry.BackupRelativePath);
        if (backupFull is null) return;

        if (entry.IsDirectory)
        {
            if (Directory.Exists(backupFull))
                CopyDirectoryRecursive(backupFull, entry.OriginalPath);
        }
        else if (File.Exists(backupFull))
        {
            var parent = Path.GetDirectoryName(entry.OriginalPath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);
            File.Copy(backupFull, entry.OriginalPath, overwrite: true);
        }
    }

    private static void DeleteEntryBackup(string snapshotDirectory, FileSnapshotEntry entry)
    {
        var backupFull = ResolveBackupPath(snapshotDirectory, entry.BackupRelativePath);
        if (backupFull is null) return;

        if (Directory.Exists(backupFull))
            Directory.Delete(backupFull, recursive: true);
        else if (File.Exists(backupFull))
            File.Delete(backupFull);
    }

    private static string? ResolveBackupPath(string snapshotDirectory, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return null;

        try
        {
            var root = Path.GetFullPath(snapshotDirectory);
            var fullPath = Path.GetFullPath(Path.Combine(root, relativePath!));
            return IsSameOrUnder(fullPath, root) ? fullPath : null;
        }
        catch
        {
            return null;
        }
    }

    private static List<FileSnapshotOperation> BuildOperations(FileMutation mutation)
    {
        if (mutation.Operations is { Count: > 0 })
        {
            return mutation.Operations
                .Select(operation => new FileSnapshotOperation
                {
                    SourcePath = NormalizePathOrNull(operation.SourcePath),
                    DestinationPath = NormalizePathOrNull(operation.DestinationPath),
                    IsDirectory = operation.IsDirectory
                })
                .ToList();
        }

        var source = NormalizePathOrNull(mutation.SourcePath);
        var destination = NormalizePathOrNull(mutation.DestinationPath);
        var isDirectory = mutation.IsDirectory;
        var operationList = new List<FileSnapshotOperation>();
        switch (mutation.Kind)
        {
            case FileMutationKind.MoveFile:
            case FileMutationKind.MoveDirectory:
                if (source is not null || destination is not null)
                {
                    operationList.Add(new FileSnapshotOperation
                    {
                        SourcePath = source,
                        DestinationPath = destination,
                        IsDirectory = isDirectory || mutation.Kind == FileMutationKind.MoveDirectory
                    });
                }
                break;
            case FileMutationKind.CopyFile:
            case FileMutationKind.CopyDirectory:
                operationList.Add(new FileSnapshotOperation
                {
                    SourcePath = source,
                    DestinationPath = destination,
                    IsDirectory = isDirectory || mutation.Kind == FileMutationKind.CopyDirectory
                });
                break;
            case FileMutationKind.DeleteFile:
            case FileMutationKind.DeleteDirectory:
                if (source is not null)
                {
                    operationList.Add(new FileSnapshotOperation
                    {
                        SourcePath = source,
                        IsDirectory = isDirectory || mutation.Kind == FileMutationKind.DeleteDirectory
                    });
                }
                break;
            default:
                if (destination is not null || source is not null)
                {
                    operationList.Add(new FileSnapshotOperation
                    {
                        SourcePath = destination is null ? source : null,
                        DestinationPath = destination ?? source,
                        IsDirectory = isDirectory
                    });
                }
                break;
        }

        return operationList;
    }

    private static bool InferMissingIsDirectory(string path, IReadOnlyList<string> allPaths, FileMutation mutation)
    {
        foreach (var directoryPath in mutation.DirectoryPaths)
        {
            var normalized = NormalizePathOrNull(directoryPath);
            if (normalized is not null && string.Equals(path, normalized, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (allPaths.Any(other =>
                !string.Equals(other, path, StringComparison.OrdinalIgnoreCase)
                && IsSameOrUnder(other, path)))
        {
            return true;
        }

        if (allPaths.Count > 1)
            return false;

        var isDirectoryKind = mutation.IsDirectory
                              || mutation.Kind is FileMutationKind.CreateDirectory
                                  or FileMutationKind.DeleteDirectory
                                  or FileMutationKind.CopyDirectory
                                  or FileMutationKind.MoveDirectory
                                  or FileMutationKind.ExtractArchive
                                  or FileMutationKind.BatchExtractArchive;
        if (!isDirectoryKind)
            return false;

        var source = NormalizePathOrNull(mutation.SourcePath);
        var destination = NormalizePathOrNull(mutation.DestinationPath);
        return string.Equals(path, source, StringComparison.OrdinalIgnoreCase)
               || string.Equals(path, destination, StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizePathOrNull(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            return NormalizePath(path!);
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizePath(string path)
    {
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static HashSet<string> NormalizePathSet(IEnumerable<string> paths)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            try
            {
                result.Add(NormalizePath(path));
            }
            catch
            {
                // Некорректный путь не может совпасть с записью снимка.
            }
        }
        return result;
    }

    private static List<string> NormalizeAffectedPaths(FileMutation mutation)
    {
        var raw = new List<string>();
        if (mutation.AffectedPaths is { Count: > 0 })
        {
            raw.AddRange(mutation.AffectedPaths);
        }
        else if (mutation.Kind is FileMutationKind.CopyFile or FileMutationKind.CopyDirectory)
        {
            if (!string.IsNullOrWhiteSpace(mutation.DestinationPath))
                raw.Add(mutation.DestinationPath!);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(mutation.SourcePath))
                raw.Add(mutation.SourcePath!);
            if (!string.IsNullOrWhiteSpace(mutation.DestinationPath))
                raw.Add(mutation.DestinationPath!);
        }

        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in raw)
        {
            if (string.IsNullOrWhiteSpace(item)) continue;

            string fullPath;
            try
            {
                fullPath = NormalizePath(item);
            }
            catch
            {
                continue;
            }

            if (seen.Add(fullPath))
                normalized.Add(fullPath);
        }

        normalized.Sort((left, right) => left.Length.CompareTo(right.Length));
        var result = new List<string>();
        foreach (var path in normalized)
        {
            var covered = result.Any(parent =>
                Directory.Exists(parent) && IsSameOrUnder(path, parent));
            if (!covered)
                result.Add(path);
        }

        return result;
    }

    private static bool IsSameOrUnder(string path, string directory)
    {
        if (string.Equals(path, directory, StringComparison.OrdinalIgnoreCase))
            return true;

        var prefix = Path.EndsInDirectorySeparator(directory)
            ? directory
            : directory + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private void CopyDirectoryWithBudget(string source, string destination, ref long copiedBytes)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if (Directory.Exists(entry))
            {
                CopyDirectoryWithBudget(entry, target, ref copiedBytes);
            }
            else if (File.Exists(entry))
            {
                copiedBytes += new FileInfo(entry).Length;
                EnsureWithinBudget(copiedBytes);
                File.Copy(entry, target, overwrite: true);
            }
        }
    }

    private void EnsureWithinBudget(long copiedBytes)
    {
        if (copiedBytes > MaxSnapshotBytes)
        {
            var megabytes = Math.Max(1, MaxSnapshotBytes / (1024 * 1024));
            throw new IOException(Loc.F("snapshot.error.too_large", $"{megabytes} MB"));
        }
    }

    private static void CopyDirectoryRecursive(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if (Directory.Exists(entry))
                CopyDirectoryRecursive(entry, target);
            else if (File.Exists(entry))
                File.Copy(entry, target, overwrite: true);
        }
    }

    private static void DeletePath(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
        else if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Не перекрываем исходную ошибку создания снимка.
        }
    }
}
