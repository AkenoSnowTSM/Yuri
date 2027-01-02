using System.Collections.Generic;

namespace Yuri.Models;

public enum AgentMode
{
    Chat,
    Agent
}

public enum AgentConfirmationMode
{
    Manual,
    Autopilot
}

public enum AgentToolStatus
{
    Pending,
    Running,
    Completed,
    Rejected,
    Failed,
    Cancelled
}

public static class AgentToolNames
{
    public const string ListFiles = "list_files";
    public const string ReadFile = "read_file";
    public const string SearchText = "search_text";
    public const string ReadSkill = "read_skill";
    public const string WriteFile = "write_file";
    public const string EditFile = "edit_file";
    public const string DeleteFile = "delete_file";
    public const string GetFileInfo = "get_file_info";
    public const string CreateDirectory = "create_directory";
    public const string DeleteDirectory = "delete_directory";
    public const string CopyDirectory = "copy_directory";
    public const string MoveDirectory = "move_directory";
    public const string CopyFile = "copy_file";
    public const string MoveFile = "move_file";
    public const string BatchCreateDirectories = "batch_create_directories";
    public const string BatchCopyFiles = "batch_copy_files";
    public const string BatchMoveFiles = "batch_move_files";
    public const string BatchDeleteFiles = "batch_delete_files";
    public const string ListArchive = "list_archive";
    public const string ExtractArchive = "extract_archive";
    public const string BatchExtractArchive = "batch_extract_archive";
    public const string CreateArchive = "create_archive";
    public const string ReadImage = "read_image";
    public const string FindFiles = "find_files";
    public const string RunCommand = "run_command";
    public const string FetchUrl = "fetch_url";
    public const string WebSearch = "web_search";
    public const string ReadClipboard = "read_clipboard";
    public const string WriteClipboard = "write_clipboard";
    public const string ScreenshotWindow = "screenshot_window";
    public const string ScreenshotScreen = "screenshot_screen";

    public static readonly string[] All =
    {
        ListFiles,
        ReadFile,
        SearchText,
        ReadSkill,
        WriteFile,
        EditFile,
        DeleteFile,
        GetFileInfo,
        CreateDirectory,
        DeleteDirectory,
        CopyDirectory,
        MoveDirectory,
        CopyFile,
        MoveFile,
        BatchCreateDirectories,
        BatchCopyFiles,
        BatchMoveFiles,
        BatchDeleteFiles,
        ListArchive,
        ExtractArchive,
        BatchExtractArchive,
        CreateArchive,
        ReadImage,
        FindFiles,
        RunCommand,
        FetchUrl,
        WebSearch,
        ReadClipboard,
        WriteClipboard,
        ScreenshotWindow,
        ScreenshotScreen
    };

    public static readonly string[] SafeDefault =
    {
        ListFiles,
        ReadFile,
        SearchText,
        ReadSkill,
        GetFileInfo,
        ListArchive,
        ReadImage,
        FindFiles,
        FetchUrl,
        WebSearch,
        ReadClipboard
    };
}

public class AgentToolStep
{
    public string Id { get; set; } = "";
    public int Round { get; set; }
    public string? ContentBefore { get; set; }
    public string Name { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string Result { get; set; } = "";
    public AgentToolStatus Status { get; set; } = AgentToolStatus.Pending;
    public string Summary { get; set; } = "";
    public string? TargetPath { get; set; }
    public string? ImagePath { get; set; }
    public string? Diff { get; set; }
    public int AddedLines { get; set; }
    public int RemovedLines { get; set; }
    public long DurationMs { get; set; }
    public string? SnapshotId { get; set; }

    public AgentToolStep Clone()
    {
        return new AgentToolStep
        {
            Id = Id,
            Round = Round,
            ContentBefore = ContentBefore,
            Name = Name,
            Arguments = Arguments,
            Result = Result,
            Status = Status,
            Summary = Summary,
            TargetPath = TargetPath,
            ImagePath = ImagePath,
            Diff = Diff,
            AddedLines = AddedLines,
            RemovedLines = RemovedLines,
            DurationMs = DurationMs,
            SnapshotId = SnapshotId
        };
    }
}
