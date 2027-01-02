using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Yuri.Localization;
using Yuri.Models;
using Yuri.Models.Settings;
using Yuri.Services.Agent;

namespace Yuri.Controls;

internal static class ToolStepFormatting
{
    private const int MaxHeaderDescriptionLength = 120;
    private const int MaxHeaderArgumentLength = 100;

    private readonly record struct StepArgumentInfo(string? Description, string? MainArgument);

    public static string GetStepTitle(AgentToolStep step)
    {
        var info = ParseArguments(step.Name, step.Arguments);
        if (!string.IsNullOrWhiteSpace(info.Description))
        {
            return Loc.F(
                "tool.header.with_status",
                Loc.T(GetStatusKey(step.Status)),
                Truncate(info.Description, MaxHeaderDescriptionLength));
        }

        var label = GetToolLabel(step.Name);
        if (!string.IsNullOrWhiteSpace(info.MainArgument))
            return $"{label}: {Truncate(info.MainArgument, MaxHeaderArgumentLength)}";

        if (!string.IsNullOrWhiteSpace(label))
            return label;

        if (!string.IsNullOrWhiteSpace(step.Summary))
            return Truncate(step.Summary, MaxHeaderDescriptionLength);

        return step.Name;
    }

    public static string GetGroupTitle(string toolName, IReadOnlyList<AgentToolStep> steps)
    {
        var count = steps.Count;
        var status = GetGroupStatus(steps);
        var unitCategory = GetGroupUnitCategory(toolName);
        var completedVerbKey = GetCompletedVerbKey(toolName);

        if (unitCategory is not null)
        {
            var unit = GetPluralUnit(unitCategory, count);
            if (status == AgentToolStatus.Completed)
                return Loc.F("tool.group.title", Loc.T(completedVerbKey), count, unit);

            return Loc.F("tool.group.title_status", Loc.T(GetStatusKey(status)), count, unit);
        }

        var actionUnit = GetPluralUnit("action", count);
        var toolTitle = AgentPolicy.GetToolTitle(toolName);
        if (status == AgentToolStatus.Completed)
        {
            return Loc.F(
                "tool.group.title_generic",
                Loc.T("tool.header.status.completed"),
                count,
                actionUnit,
                toolTitle);
        }

        return Loc.F(
            "tool.group.title_generic_status",
            Loc.T(GetStatusKey(status)),
            count,
            actionUnit,
            toolTitle);
    }

    public static AgentToolStatus GetGroupStatus(IReadOnlyList<AgentToolStep> steps)
    {
        var hasRunning = false;
        var hasFailed = false;
        var hasRejected = false;
        var hasCancelled = false;

        foreach (var step in steps)
        {
            switch (step.Status)
            {
                case AgentToolStatus.Pending:
                case AgentToolStatus.Running:
                    hasRunning = true;
                    break;
                case AgentToolStatus.Failed:
                    hasFailed = true;
                    break;
                case AgentToolStatus.Rejected:
                    hasRejected = true;
                    break;
                case AgentToolStatus.Cancelled:
                    hasCancelled = true;
                    break;
            }
        }

        if (hasRunning) return AgentToolStatus.Running;
        if (hasFailed) return AgentToolStatus.Failed;
        if (hasRejected) return AgentToolStatus.Rejected;
        if (hasCancelled) return AgentToolStatus.Cancelled;
        return AgentToolStatus.Completed;
    }

    public static string GetStatusKey(AgentToolStatus status)
    {
        return status switch
        {
            AgentToolStatus.Pending or AgentToolStatus.Running => "tool.header.status.running",
            AgentToolStatus.Failed => "tool.header.status.failed",
            AgentToolStatus.Rejected => "tool.header.status.rejected",
            AgentToolStatus.Cancelled => "tool.header.status.cancelled",
            _ => "tool.header.status.completed"
        };
    }

    public static string Truncate(string? value, int maxLength)
    {
        var normalized = NormalizeSingleLine(value);
        if (normalized.Length <= maxLength) return normalized;
        if (maxLength <= 1) return normalized[..Math.Max(0, maxLength)];
        return normalized[..(maxLength - 1)].TrimEnd() + "…";
    }

    public static string NormalizeSingleLine(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var builder = new StringBuilder(value.Length);
        var previousSpace = false;

        foreach (var ch in value.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!previousSpace)
                {
                    builder.Append(' ');
                    previousSpace = true;
                }
            }
            else
            {
                builder.Append(ch);
                previousSpace = false;
            }
        }

        return builder.ToString();
    }

    private static StepArgumentInfo ParseArguments(string toolName, string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments)) return default;

        try
        {
            using var document = JsonDocument.Parse(arguments);
            var root = document.RootElement;

            if (root.ValueKind == JsonValueKind.String)
            {
                var inner = root.GetString();
                if (string.IsNullOrWhiteSpace(inner)) return default;
                var trimmed = inner.TrimStart();
                if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '[')) return default;

                using var nested = JsonDocument.Parse(inner);
                return ReadArgumentInfo(toolName, nested.RootElement);
            }

            return ReadArgumentInfo(toolName, root);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static StepArgumentInfo ReadArgumentInfo(string toolName, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return default;

        string? description = null;
        if (root.TryGetProperty("description", out var descriptionElement))
        {
            description = descriptionElement.ValueKind switch
            {
                JsonValueKind.String => NormalizeSingleLine(descriptionElement.GetString()),
                JsonValueKind.Null => null,
                _ => NormalizeSingleLine(descriptionElement.ToString())
            };
        }

        return new StepArgumentInfo(description, GetMainArgument(toolName, root));
    }

    private static string? GetMainArgument(string toolName, JsonElement args)
    {
        string[] names = toolName switch
        {
            AgentToolNames.RunCommand => new[] { "command" },
            AgentToolNames.ReadSkill => new[] { "id" },
            AgentToolNames.SearchText => new[] { "query" },
            AgentToolNames.FindFiles => new[] { "pattern", "query" },
            AgentToolNames.FetchUrl => new[] { "url" },
            AgentToolNames.WebSearch => new[] { "query" },
            AgentToolNames.CopyFile or AgentToolNames.MoveFile => new[] { "source", "from", "source_path" },
            AgentToolNames.CreateArchive => new[] { "archive" },
            AgentToolNames.BatchExtractArchive => new[] { "source_dir", "destination" },
            AgentToolNames.ReadClipboard => Array.Empty<string>(),
            AgentToolNames.WriteClipboard => new[] { "text" },
            AgentToolNames.ScreenshotWindow => new[] { "window", "process" },
            AgentToolNames.ScreenshotScreen => Array.Empty<string>(),
            _ => new[] { "path", "file", "archive", "image", "destination", "source" }
        };

        foreach (var name in names)
        {
            if (!args.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.String)
            {
                var text = NormalizeSingleLine(value.GetString());
                if (text.Length > 0) return text;
            }
        }

        return null;
    }

    private static string GetToolLabel(string toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return "";
        var key = $"tool.title.{toolName}";
        var localized = Loc.T(key);
        return string.Equals(localized, key, StringComparison.Ordinal) ? toolName : localized;
    }

    private static string? GetGroupUnitCategory(string toolName)
    {
        return toolName switch
        {
            AgentToolNames.RunCommand => "command",
            AgentToolNames.ReadFile or AgentToolNames.WriteFile or AgentToolNames.EditFile
                or AgentToolNames.DeleteFile or AgentToolNames.CopyFile or AgentToolNames.MoveFile
                or AgentToolNames.GetFileInfo or AgentToolNames.BatchCopyFiles
                or AgentToolNames.BatchMoveFiles or AgentToolNames.BatchDeleteFiles => "file",
            AgentToolNames.ListFiles => "listing",
            AgentToolNames.SearchText or AgentToolNames.FindFiles or AgentToolNames.WebSearch => "search",
            AgentToolNames.FetchUrl => "page",
            AgentToolNames.ReadImage => "image",
            AgentToolNames.ScreenshotWindow or AgentToolNames.ScreenshotScreen => "screenshot",
            AgentToolNames.CreateDirectory or AgentToolNames.BatchCreateDirectories => "folder",
            AgentToolNames.ReadSkill => "skill",
            AgentToolNames.ListArchive or AgentToolNames.ExtractArchive
                or AgentToolNames.BatchExtractArchive or AgentToolNames.CreateArchive => "archive",
            _ => null
        };
    }

    private static string GetCompletedVerbKey(string toolName)
    {
        return toolName switch
        {
            AgentToolNames.RunCommand => "tool.group.verb.executed",
            AgentToolNames.ReadFile or AgentToolNames.ReadImage => "tool.group.verb.read",
            AgentToolNames.ScreenshotWindow or AgentToolNames.ScreenshotScreen => "tool.group.verb.captured",
            AgentToolNames.ListFiles => "tool.group.verb.viewed",
            AgentToolNames.FetchUrl => "tool.group.verb.fetched",
            AgentToolNames.CreateDirectory or AgentToolNames.BatchCreateDirectories => "tool.group.verb.created",
            AgentToolNames.ReadSkill => "tool.group.verb.loaded",
            AgentToolNames.WriteFile or AgentToolNames.EditFile or AgentToolNames.DeleteFile
                or AgentToolNames.GetFileInfo or AgentToolNames.CopyFile or AgentToolNames.MoveFile
                or AgentToolNames.BatchCopyFiles or AgentToolNames.BatchMoveFiles
                or AgentToolNames.BatchDeleteFiles or AgentToolNames.ListArchive
                or AgentToolNames.ExtractArchive or AgentToolNames.BatchExtractArchive
                or AgentToolNames.CreateArchive => "tool.group.verb.processed",
            _ => "tool.header.status.completed"
        };
    }

    private static string GetPluralUnit(string category, int count)
    {
        var form = Loc.CurrentCode == Loc.RussianCode
            ? GetRussianPluralForm(count)
            : (count == 1 ? "one" : "few");
        return Loc.T($"tool.group.unit.{category}.{form}");
    }

    private static string GetRussianPluralForm(int count)
    {
        var mod100 = count % 100;
        if (mod100 is >= 11 and <= 14) return "many";

        return (count % 10) switch
        {
            1 => "one",
            2 or 3 or 4 => "few",
            _ => "many"
        };
    }
}
