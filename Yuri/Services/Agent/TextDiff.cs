using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Yuri.Localization;

namespace Yuri.Services.Agent;

public readonly record struct TextDiffResult(string DiffText, int AddedLines, int RemovedLines);

public static class TextDiff
{
    private const int MaxLcsCells = 1_000_000;
    private const int MaxPreviewLines = 240;
    private const int ContextLines = 3;

    private enum LineKind
    {
        Same,
        Added,
        Removed
    }

    private readonly record struct DiffLine(LineKind Kind, string Text);

    public static TextDiffResult Compute(string? oldText, string? newText)
    {
        var oldLines = SplitLines(oldText);
        var newLines = SplitLines(newText);

        var diff = BuildDiff(oldLines, newLines);
        var added = diff.Count(line => line.Kind == LineKind.Added);
        var removed = diff.Count(line => line.Kind == LineKind.Removed);
        if (added == 0 && removed == 0)
            return new TextDiffResult("", 0, 0);

        var preview = BuildPreview(diff);
        return new TextDiffResult(preview, added, removed);
    }

    private static string[] SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<string>();

        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (normalized.EndsWith('\n'))
            normalized = normalized[..^1];
        return normalized.Length == 0 ? Array.Empty<string>() : normalized.Split('\n');
    }

    private static List<DiffLine> BuildDiff(string[] oldLines, string[] newLines)
    {
        var n = oldLines.Length;
        var m = newLines.Length;

        if ((long)n * m <= MaxLcsCells)
            return BuildLcsDiff(oldLines, newLines);

        var prefix = 0;
        while (prefix < n && prefix < m && oldLines[prefix] == newLines[prefix])
            prefix++;

        var suffix = 0;
        while (suffix < n - prefix && suffix < m - prefix
               && oldLines[n - 1 - suffix] == newLines[m - 1 - suffix])
            suffix++;

        var result = new List<DiffLine>(n + m);
        for (var i = 0; i < prefix; i++)
            result.Add(new DiffLine(LineKind.Same, oldLines[i]));

        for (var i = prefix; i < n - suffix; i++)
            result.Add(new DiffLine(LineKind.Removed, oldLines[i]));

        for (var i = prefix; i < m - suffix; i++)
            result.Add(new DiffLine(LineKind.Added, newLines[i]));

        for (var i = n - suffix; i < n; i++)
            result.Add(new DiffLine(LineKind.Same, oldLines[i]));

        return result;
    }

    private static List<DiffLine> BuildLcsDiff(string[] oldLines, string[] newLines)
    {
        var n = oldLines.Length;
        var m = newLines.Length;
        var lcs = new int[n + 1, m + 1];

        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
            {
                lcs[i, j] = oldLines[i] == newLines[j]
                    ? lcs[i + 1, j + 1] + 1
                    : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }

        var result = new List<DiffLine>(n + m);
        var x = 0;
        var y = 0;
        while (x < n && y < m)
        {
            if (oldLines[x] == newLines[y])
            {
                result.Add(new DiffLine(LineKind.Same, oldLines[x]));
                x++;
                y++;
            }
            else if (lcs[x + 1, y] >= lcs[x, y + 1])
            {
                result.Add(new DiffLine(LineKind.Removed, oldLines[x]));
                x++;
            }
            else
            {
                result.Add(new DiffLine(LineKind.Added, newLines[y]));
                y++;
            }
        }

        while (x < n)
        {
            result.Add(new DiffLine(LineKind.Removed, oldLines[x]));
            x++;
        }

        while (y < m)
        {
            result.Add(new DiffLine(LineKind.Added, newLines[y]));
            y++;
        }

        return result;
    }

    private static string BuildPreview(List<DiffLine> diff)
    {
        var include = new bool[diff.Count];
        for (var i = 0; i < diff.Count; i++)
        {
            if (diff[i].Kind == LineKind.Same) continue;

            var from = Math.Max(0, i - ContextLines);
            var to = Math.Min(diff.Count - 1, i + ContextLines);
            for (var j = from; j <= to; j++)
                include[j] = true;
        }

        var builder = new StringBuilder();
        var lastIncluded = -1;
        var emitted = 0;

        for (var i = 0; i < diff.Count; i++)
        {
            if (!include[i]) continue;

            if (emitted >= MaxPreviewLines)
            {
                builder.AppendLine(Loc.T("diff.preview_truncated"));
                break;
            }

            if (lastIncluded >= 0 && i > lastIncluded + 1)
                builder.AppendLine("…");

            var line = diff[i];
            var prefix = line.Kind switch
            {
                LineKind.Added => "+",
                LineKind.Removed => "-",
                _ => " "
            };
            builder.Append(prefix).Append(line.Text).AppendLine();
            lastIncluded = i;
            emitted++;
        }

        return builder.ToString().TrimEnd();
    }
}
