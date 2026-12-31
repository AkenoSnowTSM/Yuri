using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Yuri.Models;

namespace Yuri.Services.Agent;

public enum FileChangeStatus
{
    Created,
    Modified,
    Deleted,
    Moved
}

public sealed class FileChangeRecord
{
    public string SnapshotId { get; init; } = "";
    public long Order { get; init; }
    public DateTime CreatedAt { get; init; }
    public FileMutationKind Kind { get; init; }
    public string ToolName { get; init; } = "";
    public string Path { get; init; } = "";
    public string? SourcePath { get; init; }
    public string? DestinationPath { get; init; }
    public bool IsDirectory { get; init; }
    public bool IsNewDirectory { get; init; }
    public FileChangeStatus Status { get; init; }
    public IReadOnlyList<string> EntryPaths { get; init; } = Array.Empty<string>();
}

public sealed class FileChangeTreeNode
{
    public string Name { get; init; } = "";
    public string FullPath { get; init; } = "";
    public bool IsDirectory { get; set; }
    public bool IsRoot { get; init; }
    public FileChangeStatus? Status { get; set; }
    public List<FileChangeRecord> Records { get; } = new();
    public List<FileChangeTreeNode> Children { get; } = new();
    public bool HasPendingChanges => Records.Count > 0 || Children.Any(child => child.HasPendingChanges);
}

public static class FileChangeTreeBuilder
{
    public static IReadOnlyList<FileChangeTreeNode> Build(
        IReadOnlyList<FileChangeRecord> records,
        IEnumerable<string> allowedRoots)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(allowedRoots);

        var roots = allowedRoots
            .Select(NormalizePathOrNull)
            .Where(path => path is not null)
            .Select(path => path!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(path => path.Length)
            .ToList();
        var rootNodes = new Dictionary<string, FileChangeTreeNode>(StringComparer.OrdinalIgnoreCase);
        var nodeByPath = new Dictionary<string, FileChangeTreeNode>(StringComparer.OrdinalIgnoreCase);

        foreach (var record in records.OrderBy(item => item.Order))
        {
            if (string.IsNullOrWhiteSpace(record.Path)) continue;
            var path = NormalizePathOrNull(record.Path);
            if (path is null) continue;

            var root = roots.FirstOrDefault(candidate => IsSameOrUnder(path, candidate));
            if (root is null)
            {
                var parent = Path.GetDirectoryName(path);
                root = NormalizePathOrNull(parent)
                       ?? NormalizePathOrNull(Path.GetPathRoot(path))
                       ?? path;
            }

            if (!rootNodes.TryGetValue(root, out var rootNode))
            {
                rootNode = new FileChangeTreeNode
                {
                    Name = GetRootDisplayName(root, roots),
                    FullPath = root,
                    IsDirectory = true,
                    IsRoot = true
                };
                rootNodes[root] = rootNode;
                nodeByPath[root] = rootNode;
            }

            var relative = GetRelativePath(path, root);
            var segments = relative.Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
            {
                rootNode.Records.Add(record);
                continue;
            }

            var current = rootNode;
            for (var i = 0; i < segments.Length; i++)
            {
                var isLast = i == segments.Length - 1;
                var combined = Path.Combine(current.FullPath, segments[i]);
                var fullPath = NormalizePathOrNull(combined) ?? combined;
                if (!nodeByPath.TryGetValue(fullPath, out var node))
                {
                    node = new FileChangeTreeNode
                    {
                        Name = segments[i],
                        FullPath = fullPath,
                        IsDirectory = !isLast || record.IsDirectory,
                        IsRoot = false
                    };
                    nodeByPath[fullPath] = node;
                    current.Children.Add(node);
                }
                else if (!isLast)
                {
                    node.IsDirectory = true;
                }

                if (isLast)
                    node.Records.Add(record);

                current = node;
            }
        }

        foreach (var node in rootNodes.Values)
            FinalizeNode(node);

        return rootNodes.Values
            .OrderBy(node => node.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(node => node.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void FinalizeNode(FileChangeTreeNode node)
    {
        foreach (var child in node.Children)
            FinalizeNode(child);

        node.Children.Sort((left, right) =>
        {
            if (left.IsDirectory != right.IsDirectory)
                return left.IsDirectory ? -1 : 1;
            var byName = StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name);
            return byName != 0 ? byName : StringComparer.OrdinalIgnoreCase.Compare(left.FullPath, right.FullPath);
        });

        // Статус отражает только собственные изменения узла: синтетические папки-контейнеры
        // (включая корневую разрешённую директорию) не должны выглядеть созданными или изменёнными.
        if (node.Records.Count > 0)
            node.Status = ComputeRecordStatus(node.Records);
    }

    private static FileChangeStatus ComputeRecordStatus(IReadOnlyList<FileChangeRecord> records)
    {
        var ordered = records.OrderBy(record => record.Order).ToList();
        var first = ordered[0];
        var last = ordered[^1];

        if (last.Status == FileChangeStatus.Deleted)
            return FileChangeStatus.Deleted;
        if (first.Status == FileChangeStatus.Created)
            return FileChangeStatus.Created;
        if (ordered.Any(record => record.Status == FileChangeStatus.Moved))
            return FileChangeStatus.Moved;
        if (last.Status == FileChangeStatus.Created)
            return FileChangeStatus.Created;
        return FileChangeStatus.Modified;
    }

    private static string GetRootDisplayName(string root, IReadOnlyList<string> allRoots)
    {
        var leaf = Path.GetFileName(root);
        if (string.IsNullOrWhiteSpace(leaf))
            return root;

        var sameLeafCount = allRoots.Count(candidate =>
            string.Equals(Path.GetFileName(candidate), leaf, StringComparison.OrdinalIgnoreCase));
        return sameLeafCount > 1 ? root : leaf;
    }

    private static string GetRelativePath(string path, string root)
    {
        if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
            return "";
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            return Path.GetFileName(path);
        return path[root.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    internal static string? NormalizePathOrNull(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path!));
        }
        catch
        {
            return null;
        }
    }

    internal static bool IsSameOrUnder(string path, string directory)
    {
        if (string.Equals(path, directory, StringComparison.OrdinalIgnoreCase))
            return true;

        var prefix = Path.EndsInDirectorySeparator(directory)
            ? directory
            : directory + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsStrictlyUnder(string path, string directory)
    {
        return !string.Equals(path, directory, StringComparison.OrdinalIgnoreCase)
               && IsSameOrUnder(path, directory);
    }
}

public sealed class FileChangeTracker
{
    private readonly FileSnapshotStore _store;

    public FileChangeTracker(FileSnapshotStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public IReadOnlyList<FileChangeRecord> GetPendingChanges(ChatSession chat)
    {
        ArgumentNullException.ThrowIfNull(chat);

        var records = new List<FileChangeRecord>();
        var snapshots = LoadSnapshots(chat);
        long recordOrder = 0;
        foreach (var item in snapshots)
        {
            foreach (var record in BuildRecords(item.Step, item.Snapshot, item.Order * 100000L, ref recordOrder))
                records.Add(record);
        }

        return records.OrderBy(record => record.Order).ToList();
    }

    public bool AcceptPath(ChatSession chat, string path, bool includeDescendants)
    {
        var normalized = FileChangeTreeBuilder.NormalizePathOrNull(path);
        if (normalized is null) return false;

        var records = GetPendingChanges(chat);
        var selected = SelectRecords(records, normalized, includeDescendants).ToList();
        if (selected.Count == 0) return false;

        var selectedKeys = new HashSet<string>(selected.Select(GetRecordKey), StringComparer.Ordinal);
        bool added;
        do
        {
            added = false;
            foreach (var candidate in records)
            {
                if (!candidate.IsDirectory || !candidate.IsNewDirectory) continue;
                var key = GetRecordKey(candidate);
                if (selectedKeys.Contains(key)) continue;

                if (selected.Any(record =>
                        FileChangeTreeBuilder.IsStrictlyUnder(record.Path, candidate.Path)))
                {
                    selectedKeys.Add(key);
                    selected.Add(candidate);
                    added = true;
                }
            }
        } while (added);

        ApplyAccept(selected);
        return true;
    }

    public bool CancelPath(ChatSession chat, string path, bool includeDescendants)
    {
        var normalized = FileChangeTreeBuilder.NormalizePathOrNull(path);
        if (normalized is null) return false;

        var records = GetPendingChanges(chat);
        var selected = SelectRecords(records, normalized, includeDescendants).ToList();
        if (selected.Count == 0) return false;

        ApplyRollback(selected);
        return true;
    }

    public bool AcceptAll(ChatSession chat)
    {
        var snapshots = LoadSnapshots(chat);
        var accepted = false;
        foreach (var item in snapshots)
        {
            var entries = item.Snapshot.Entries
                .Select(entry => entry.OriginalPath)
                .Where(entryPath => !string.IsNullOrWhiteSpace(entryPath))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (entries.Count == 0) continue;

            _store.AcceptEntries(item.Snapshot.Id, entries);
            accepted = true;
        }

        return accepted;
    }

    public bool CancelAll(ChatSession chat)
    {
        var snapshots = LoadSnapshots(chat)
            .OrderByDescending(item => item.Snapshot.CreatedAt)
            .ThenByDescending(item => item.Order)
            .ToList();
        var rolledBack = false;
        foreach (var item in snapshots)
        {
            var entries = item.Snapshot.Entries
                .Select(entry => entry.OriginalPath)
                .Where(entryPath => !string.IsNullOrWhiteSpace(entryPath))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (entries.Count == 0) continue;

            _store.RollbackEntries(item.Snapshot.Id, entries);
            rolledBack = true;
        }

        return rolledBack;
    }

    private void ApplyAccept(IReadOnlyList<FileChangeRecord> records)
    {
        foreach (var group in records.GroupBy(record => record.SnapshotId, StringComparer.OrdinalIgnoreCase))
        {
            var entryPaths = group
                .SelectMany(record => record.EntryPaths)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (entryPaths.Count == 0) continue;
            _store.AcceptEntries(group.Key, entryPaths);
        }
    }

    private void ApplyRollback(IReadOnlyList<FileChangeRecord> records)
    {
        var groups = records
            .GroupBy(record => record.SnapshotId, StringComparer.OrdinalIgnoreCase)
            .Select(group => new
            {
                SnapshotId = group.Key,
                Order = group.Max(record => record.Order),
                EntryPaths = group
                    .SelectMany(record => record.EntryPaths)
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList()
            })
            .OrderByDescending(group => group.Order)
            .ToList();

        foreach (var group in groups)
        {
            if (group.EntryPaths.Count == 0) continue;
            _store.RollbackEntries(group.SnapshotId, group.EntryPaths);
        }
    }

    private static IEnumerable<FileChangeRecord> SelectRecords(
        IReadOnlyList<FileChangeRecord> records,
        string normalizedPath,
        bool includeDescendants)
    {
        foreach (var record in records)
        {
            if (string.IsNullOrWhiteSpace(record.Path)) continue;
            var matches = includeDescendants
                ? FileChangeTreeBuilder.IsSameOrUnder(record.Path, normalizedPath)
                : string.Equals(record.Path, normalizedPath, StringComparison.OrdinalIgnoreCase);
            if (matches)
                yield return record;
        }
    }

    private static string GetRecordKey(FileChangeRecord record)
    {
        return record.SnapshotId + "\n" + record.Order.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private List<SnapshotWithStep> LoadSnapshots(ChatSession chat)
    {
        var result = new List<SnapshotWithStep>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var order = 0;
        foreach (var message in chat.Messages)
        {
            foreach (var step in message.ToolSteps)
            {
                if (step.Status != AgentToolStatus.Completed) continue;
                var snapshotId = step.SnapshotId;
                if (string.IsNullOrWhiteSpace(snapshotId)) continue;
                if (!seenIds.Add(snapshotId!)) continue;

                var snapshot = _store.Load(snapshotId!);
                if (snapshot is null || snapshot.Entries.Count == 0) continue;
                result.Add(new SnapshotWithStep(step, snapshot, order++));
            }
        }

        return result
            .OrderBy(item => item.Snapshot.CreatedAt)
            .ThenBy(item => item.Order)
            .ToList();
    }

    private static List<FileChangeRecord> BuildRecords(
        AgentToolStep step,
        FileSnapshot snapshot,
        long baseOrder,
        ref long recordOrder)
    {
        var entries = new List<NormalizedEntry>();
        foreach (var entry in snapshot.Entries)
        {
            var normalized = FileChangeTreeBuilder.NormalizePathOrNull(entry.OriginalPath);
            if (normalized is null) continue;
            entries.Add(new NormalizedEntry(entry, normalized));
        }

        var records = new List<FileChangeRecord>();
        var consumed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (snapshot.Kind is FileMutationKind.MoveFile
            or FileMutationKind.MoveDirectory
            or FileMutationKind.BatchMoveFiles)
        {
            var operations = GetMoveOperations(snapshot, step, entries);
            foreach (var operation in operations)
            {
                var source = operation.SourcePath;
                var destination = operation.DestinationPath;
                var sourceEntry = source is null ? null : FindEntry(entries, source);
                var destinationEntry = destination is null ? null : FindEntry(entries, destination);

                var entryPaths = new List<string>();
                if (sourceEntry is not null) entryPaths.Add(sourceEntry.NormalizedPath);
                if (destinationEntry is not null) entryPaths.Add(destinationEntry.NormalizedPath);
                if (entryPaths.Count == 0) continue;

                if (sourceEntry is not null) consumed.Add(sourceEntry.NormalizedPath);
                if (destinationEntry is not null) consumed.Add(destinationEntry.NormalizedPath);

                var path = destinationEntry?.NormalizedPath ?? destination ?? sourceEntry!.NormalizedPath;
                var isDirectory = operation.IsDirectory
                                  || sourceEntry?.Entry.IsDirectory == true
                                  || destinationEntry?.Entry.IsDirectory == true
                                  || (snapshot.Kind == FileMutationKind.MoveDirectory && snapshot.IsDirectory);
                records.Add(new FileChangeRecord
                {
                    SnapshotId = snapshot.Id,
                    Order = baseOrder + recordOrder++,
                    CreatedAt = snapshot.CreatedAt,
                    Kind = snapshot.Kind,
                    ToolName = string.IsNullOrWhiteSpace(snapshot.ToolName) ? step.Name : snapshot.ToolName,
                    Path = path,
                    SourcePath = sourceEntry?.NormalizedPath ?? source,
                    DestinationPath = destinationEntry?.NormalizedPath ?? destination,
                    IsDirectory = isDirectory,
                    IsNewDirectory = isDirectory && (destinationEntry is null || !destinationEntry.Entry.Existed),
                    Status = FileChangeStatus.Moved,
                    EntryPaths = entryPaths
                });
            }
        }

        foreach (var item in entries)
        {
            if (consumed.Contains(item.NormalizedPath)) continue;

            var isDirectory = item.Entry.IsDirectory
                              || (entries.Count == 1 && IsDirectoryMutation(snapshot.Kind));
            var status = DetermineStatus(snapshot.Kind, item.Entry);
            records.Add(new FileChangeRecord
            {
                SnapshotId = snapshot.Id,
                Order = baseOrder + recordOrder++,
                CreatedAt = snapshot.CreatedAt,
                Kind = snapshot.Kind,
                ToolName = string.IsNullOrWhiteSpace(snapshot.ToolName) ? step.Name : snapshot.ToolName,
                Path = item.NormalizedPath,
                SourcePath = IsDeleteMutation(snapshot.Kind) ? item.NormalizedPath : null,
                DestinationPath = IsDeleteMutation(snapshot.Kind) ? null : item.NormalizedPath,
                IsDirectory = isDirectory,
                IsNewDirectory = isDirectory && !item.Entry.Existed && !IsDeleteMutation(snapshot.Kind),
                Status = status,
                EntryPaths = new[] { item.NormalizedPath }
            });
        }

        return records;
    }

    private static List<FileSnapshotOperation> GetMoveOperations(
        FileSnapshot snapshot,
        AgentToolStep step,
        IReadOnlyList<NormalizedEntry> entries)
    {
        var operations = new List<FileSnapshotOperation>();
        foreach (var operation in snapshot.Operations)
        {
            var source = FileChangeTreeBuilder.NormalizePathOrNull(operation.SourcePath);
            var destination = FileChangeTreeBuilder.NormalizePathOrNull(operation.DestinationPath);
            if (source is null && destination is null) continue;
            operations.Add(new FileSnapshotOperation
            {
                SourcePath = source,
                DestinationPath = destination,
                IsDirectory = operation.IsDirectory
            });
        }

        if (operations.Count > 0) return operations;
        if (snapshot.Kind is not (FileMutationKind.MoveFile or FileMutationKind.MoveDirectory))
            return operations;

        var legacySource = FileChangeTreeBuilder.NormalizePathOrNull(snapshot.SourcePath);
        var legacyDestination = FileChangeTreeBuilder.NormalizePathOrNull(snapshot.DestinationPath);
        if (legacySource is null && legacyDestination is null)
        {
            var target = FileChangeTreeBuilder.NormalizePathOrNull(step.TargetPath);
            var targetEntry = target is null ? null : FindEntry(entries, target);
            legacyDestination = targetEntry?.NormalizedPath ?? target;
            var sourceEntry = entries.FirstOrDefault(entry =>
                !string.Equals(entry.NormalizedPath, legacyDestination, StringComparison.OrdinalIgnoreCase));
            legacySource = sourceEntry?.NormalizedPath;
            if (legacySource is null && entries.Count >= 2)
            {
                legacySource = entries[0].NormalizedPath;
                legacyDestination ??= entries[^1].NormalizedPath;
            }
        }

        if (legacySource is null && legacyDestination is null) return operations;
        operations.Add(new FileSnapshotOperation
        {
            SourcePath = legacySource,
            DestinationPath = legacyDestination,
            IsDirectory = snapshot.IsDirectory || snapshot.Kind == FileMutationKind.MoveDirectory
        });
        return operations;
    }

    private static NormalizedEntry? FindEntry(IReadOnlyList<NormalizedEntry> entries, string path)
    {
        return entries.FirstOrDefault(entry =>
            string.Equals(entry.NormalizedPath, path, StringComparison.OrdinalIgnoreCase));
    }

    private static FileChangeStatus DetermineStatus(FileMutationKind kind, FileSnapshotEntry entry)
    {
        switch (kind)
        {
            case FileMutationKind.DeleteFile:
            case FileMutationKind.DeleteDirectory:
            case FileMutationKind.BatchDeleteFiles:
                return FileChangeStatus.Deleted;
            case FileMutationKind.CreateDirectory:
            case FileMutationKind.BatchCreateDirectories:
                return FileChangeStatus.Created;
            case FileMutationKind.MoveFile:
            case FileMutationKind.MoveDirectory:
            case FileMutationKind.BatchMoveFiles:
                return FileChangeStatus.Moved;
            default:
                return entry.Existed ? FileChangeStatus.Modified : FileChangeStatus.Created;
        }
    }

    private static bool IsDeleteMutation(FileMutationKind kind)
    {
        return kind is FileMutationKind.DeleteFile
            or FileMutationKind.DeleteDirectory
            or FileMutationKind.BatchDeleteFiles;
    }

    private static bool IsDirectoryMutation(FileMutationKind kind)
    {
        return kind is FileMutationKind.CreateDirectory
            or FileMutationKind.DeleteDirectory
            or FileMutationKind.CopyDirectory
            or FileMutationKind.MoveDirectory
            or FileMutationKind.BatchCreateDirectories
            or FileMutationKind.ExtractArchive
            or FileMutationKind.BatchExtractArchive;
    }

    private sealed record NormalizedEntry(FileSnapshotEntry Entry, string NormalizedPath);

    private sealed record SnapshotWithStep(AgentToolStep Step, FileSnapshot Snapshot, int Order);
}
