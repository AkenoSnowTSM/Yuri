using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Yuri.Models;

namespace Yuri;

public partial class MainWindow
{
    private List<MessageReference> CollectMessageReferences(string text)
    {
        var result = new List<MessageReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddReference(string path, bool isDirectory, string mention)
        {
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return;
            }

            if (isDirectory)
                fullPath = Path.TrimEndingDirectorySeparator(fullPath);
            if (!seen.Add(fullPath)) return;

            result.Add(new MessageReference
            {
                Path = fullPath,
                IsDirectory = isDirectory,
                Mention = mention
            });
        }

        foreach (var pending in _pendingReferences)
        {
            if (string.IsNullOrWhiteSpace(pending.Path)) continue;
            if (!string.IsNullOrWhiteSpace(pending.Mention)
                && !text.Contains(pending.Mention, StringComparison.OrdinalIgnoreCase))
                continue;
            AddReference(pending.Path, pending.IsDirectory, pending.Mention);
        }

        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '@') continue;
            if (i > 0 && !IsMentionBoundary(text[i - 1])) continue;
            if (i + 1 >= text.Length) continue;

            string token;
            string mention;
            if (text[i + 1] == '"')
            {
                var close = text.IndexOf('"', i + 2);
                if (close < 0) continue;
                token = text[(i + 2)..close];
                mention = text[i..(close + 1)];
                i = close;
            }
            else
            {
                var j = i + 1;
                while (j < text.Length
                       && !char.IsWhiteSpace(text[j])
                       && !IsMentionTerminator(text[j]))
                {
                    j++;
                }

                if (j == i + 1) continue;
                token = text[(i + 1)..j];
                mention = text[i..j];
                i = j - 1;
            }

            if (string.IsNullOrWhiteSpace(token)) continue;
            if (!TryResolveMentionPath(token, out var fullPath, out var isDirectory)) continue;
            AddReference(fullPath, isDirectory, mention);
        }

        return result;
    }

    private bool TryResolveMentionPath(string token, out string fullPath, out bool isDirectory)
    {
        fullPath = "";
        isDirectory = false;
        var cleaned = token.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(cleaned)) return false;

        try
        {
            if (Path.IsPathRooted(cleaned))
                return TryResolveFullPath(Path.GetFullPath(cleaned), out fullPath, out isDirectory);

            foreach (var root in GetMentionRoots())
            {
                var candidate = Path.GetFullPath(Path.Combine(root, cleaned.Replace('/', Path.DirectorySeparatorChar)));
                if (TryResolveFullPath(candidate, out fullPath, out isDirectory))
                    return true;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        return false;
    }

    private static bool TryResolveFullPath(string path, out string fullPath, out bool isDirectory)
    {
        fullPath = "";
        isDirectory = false;
        if (Directory.Exists(path))
        {
            fullPath = Path.TrimEndingDirectorySeparator(path);
            isDirectory = true;
            return true;
        }

        if (File.Exists(path))
        {
            fullPath = path;
            isDirectory = false;
            return true;
        }

        return false;
    }
}
