using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Yuri.Localization;
using Yuri.Models;
using Yuri.Styles;

namespace Yuri;

public partial class MainWindow
{
    private sealed class MentionSuggestion
    {
        public string? Path { get; init; }
        public bool IsDirectory { get; init; }
        public string Relative { get; init; } = "";
        public string Display { get; init; } = "";
        public string? BrowseKind { get; init; }
    }

    private void OnInputTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_mentionSuppressRefresh) return;
        _mentionDismissed = false;
        RefreshMentionPopupFromCaret();
        Dispatcher.UIThread.Post(() =>
        {
            if (!_mentionSuppressRefresh && !_mentionDismissed)
                RefreshMentionPopupFromCaret();
        }, DispatcherPriority.Input);
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (_mentionPopup is null || !_mentionPopup.IsOpen) return;

        switch (e.Key)
        {
            case Key.Down:
                MoveMentionSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                MoveMentionSelection(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                if (_mentionSelectedIndex >= 0)
                {
                    e.Handled = true;
                    _ = ActivateMentionSuggestionAsync(_mentionSelectedIndex);
                }
                break;
            case Key.Tab:
                if (_mentionSelectedIndex >= 0)
                {
                    e.Handled = true;
                    _ = ActivateMentionSuggestionAsync(_mentionSelectedIndex);
                }
                break;
            case Key.Escape:
                e.Handled = true;
                _mentionDismissed = true;
                CloseMentionPopup();
                break;
        }
    }

    private void OnInputKeyUp(object? sender, KeyEventArgs e)
    {
        if (_mentionPopup is null || !_mentionPopup.IsOpen) return;
        if (e.Key is Key.Left or Key.Right or Key.Home or Key.End)
            RefreshMentionPopupFromCaret();
    }

    private void OnInputPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_mentionPopup is null || !_mentionPopup.IsOpen) return;
        RefreshMentionPopupFromCaret();
    }

    private void RefreshMentionPopupFromCaret()
    {
        if (_mentionPopup is null || _input is null || _mentionSuppressRefresh || _mentionDismissed) return;

        var text = _input.Text ?? "";
        var caret = Math.Clamp(_input.CaretIndex, 0, text.Length);
        if (!TryFindActiveMention(text, caret, out var start, out var query))
        {
            CloseMentionPopup();
            return;
        }

        _mentionStart = start;
        _mentionEnd = caret;
        _mentionQuery = query;
        if (!_mentionPopup.IsOpen)
        {
            _mentionAllEntries = null;
            _mentionCacheKey = null;
        }

        _mentionPopup.IsOpen = true;
        BuildMentionSuggestions(query);
    }

    private static bool TryFindActiveMention(string text, int caret, out int start, out string query)
    {
        start = -1;
        query = "";
        if (caret <= 0) return false;

        var at = -1;
        for (var i = caret - 1; i >= 0; i--)
        {
            var ch = text[i];
            if (ch == '@')
            {
                if (i == 0 || IsMentionBoundary(text[i - 1]))
                {
                    at = i;
                    break;
                }

                return false;
            }

            if (char.IsWhiteSpace(ch)) return false;
        }

        if (at < 0) return false;
        var token = text[(at + 1)..caret];
        if (token.Length > 0 && (token[0] == '"' || token[0] == '\'')) return false;

        start = at;
        query = token;
        return true;
    }

    private static bool IsMentionBoundary(char ch)
    {
        return char.IsWhiteSpace(ch) || "([{\"'`".IndexOf(ch) >= 0;
    }

    private static bool IsMentionTerminator(char ch)
    {
        return ",;!?)]}".IndexOf(ch) >= 0;
    }

    private void CloseMentionPopup()
    {
        if (_mentionPopup is not null && _mentionPopup.IsOpen)
            _mentionPopup.IsOpen = false;

        _mentionStart = -1;
        _mentionEnd = -1;
        _mentionQuery = "";
        _mentionSelectedIndex = -1;
        _mentionSuggestions.Clear();
        _mentionSuggestionButtons.Clear();
        _mentionList?.Children.Clear();
    }

    private void BuildMentionSuggestions(string query)
    {
        var entries = FilterMentionEntries(query);
        _mentionList.Children.Clear();
        _mentionSuggestions.Clear();
        _mentionSuggestionButtons.Clear();

        if (entries.Count == 0)
        {
            _mentionList.Children.Add(new TextBlock
            {
                Text = Loc.T("mention.menu.empty"),
                Foreground = AppTheme.SecondaryForeground,
                FontSize = AppTheme.FontSizeBody,
                Margin = new Thickness(8, 5),
                TextWrapping = TextWrapping.Wrap
            });
        }

        foreach (var entry in entries)
            AddMentionSuggestion(entry);

        AddMentionSuggestion(new MentionSuggestion
        {
            BrowseKind = "file",
            Display = "📂 " + Loc.T("mention.menu.browse_file")
        });
        AddMentionSuggestion(new MentionSuggestion
        {
            BrowseKind = "folder",
            Display = "📂 " + Loc.T("mention.menu.browse_folder")
        });

        _mentionSelectedIndex = _mentionSuggestions.Count > 0 ? 0 : -1;
        UpdateMentionSelectionVisuals();
    }

    private void AddMentionSuggestion(MentionSuggestion suggestion)
    {
        var index = _mentionSuggestions.Count;
        _mentionSuggestions.Add(suggestion);

        var label = new TextBlock
        {
            Text = suggestion.Display,
            Foreground = AppTheme.Foreground,
            FontSize = AppTheme.FontSizeBody,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        var button = new Button
        {
            Content = label,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 5),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        button.Resources["ButtonBackground"] = Brushes.Transparent;
        button.Resources["ButtonBackgroundPointerOver"] = AppTheme.AccentHoverBrush;
        button.Resources["ButtonBackgroundPressed"] = AppTheme.AccentBrush;
        button.Resources["ButtonForeground"] = AppTheme.Foreground;
        button.Resources["ButtonForegroundPointerOver"] = AppTheme.AccentForeground;
        button.Resources["ButtonForegroundPressed"] = AppTheme.AccentForeground;
        button.Resources["ButtonBorderBrush"] = Brushes.Transparent;
        button.Resources["ButtonBorderBrushPointerOver"] = Brushes.Transparent;
        button.Resources["ButtonBorderBrushPressed"] = Brushes.Transparent;
        Avalonia.Automation.AutomationProperties.SetAutomationId(button, $"Mention.Suggestion.{index}");
        ToolTip.SetTip(button, suggestion.Path ?? suggestion.Display);
        button.PointerEntered += (_, _) =>
        {
            _mentionSelectedIndex = index;
            UpdateMentionSelectionVisuals();
        };
        button.Click += async (_, _) => await ActivateMentionSuggestionAsync(index);

        _mentionList.Children.Add(button);
        _mentionSuggestionButtons.Add(button);
    }

    private void UpdateMentionSelectionVisuals()
    {
        for (var i = 0; i < _mentionSuggestionButtons.Count; i++)
        {
            var selected = i == _mentionSelectedIndex;
            var button = _mentionSuggestionButtons[i];
            var foreground = selected ? AppTheme.AccentForeground : AppTheme.Foreground;
            button.Background = selected ? AppTheme.AccentHoverBrush : Brushes.Transparent;
            button.Resources["ButtonBackground"] = selected ? AppTheme.AccentHoverBrush : Brushes.Transparent;
            button.Resources["ButtonBackgroundPointerOver"] = AppTheme.AccentHoverBrush;
            button.Resources["ButtonForeground"] = foreground;
            button.Resources["ButtonForegroundPointerOver"] = AppTheme.AccentForeground;
            if (button.Content is TextBlock text)
                text.Foreground = foreground;
        }
    }

    private void MoveMentionSelection(int delta)
    {
        if (_mentionSuggestions.Count == 0) return;

        if (_mentionSelectedIndex < 0)
            _mentionSelectedIndex = delta > 0 ? 0 : _mentionSuggestions.Count - 1;
        else
            _mentionSelectedIndex = (_mentionSelectedIndex + delta + _mentionSuggestions.Count) % _mentionSuggestions.Count;

        UpdateMentionSelectionVisuals();
        if (_mentionSelectedIndex >= 0 && _mentionSelectedIndex < _mentionSuggestionButtons.Count)
            _mentionSuggestionButtons[_mentionSelectedIndex].BringIntoView();
    }

    private async Task ActivateMentionSuggestionAsync(int index)
    {
        if (index < 0 || index >= _mentionSuggestions.Count) return;

        var suggestion = _mentionSuggestions[index];
        if (!string.IsNullOrEmpty(suggestion.BrowseKind))
        {
            await BrowseMentionAsync(suggestion.BrowseKind);
            return;
        }

        if (string.IsNullOrWhiteSpace(suggestion.Path)) return;

        var token = GetMentionToken(suggestion);
        InsertMentionAtRange(_mentionStart, _mentionEnd, token);
        AddPendingReference(suggestion.Path, suggestion.IsDirectory, token);
        CloseMentionPopup();
        _input.Focus();
    }

    private async Task BrowseMentionAsync(string kind)
    {
        var start = _mentionStart;
        var end = _mentionEnd;
        CloseMentionPopup();

        var selected = kind == "folder"
            ? await PickMentionFolderPathAsync()
            : await PickMentionFilePathAsync();
        if (string.IsNullOrWhiteSpace(selected))
        {
            _input.Focus();
            return;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(selected);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            _input.Focus();
            return;
        }

        var isDirectory = Directory.Exists(fullPath);
        if (isDirectory)
            fullPath = Path.TrimEndingDirectorySeparator(fullPath);

        var suggestion = new MentionSuggestion
        {
            Path = fullPath,
            IsDirectory = isDirectory,
            Relative = GetRelativeMentionPath(fullPath)
        };
        var token = GetMentionToken(suggestion);
        InsertMentionAtRange(start, end, token);
        AddPendingReference(fullPath, isDirectory, token);
        _input.Focus();
    }

    private void InsertMentionAtRange(int start, int end, string token)
    {
        var text = _input.Text ?? "";
        var caret = Math.Clamp(_input.CaretIndex, 0, text.Length);
        if (start < 0 || start > text.Length || (start < text.Length && text[start] != '@'))
        {
            start = caret;
            end = caret;
        }

        start = Math.Clamp(start, 0, text.Length);
        end = Math.Clamp(end, start, text.Length);
        var before = text[..start];
        var after = text[end..];
        var needsSpace = after.Length == 0 || !char.IsWhiteSpace(after[0]);
        var replacement = token + (needsSpace ? " " : "");

        _mentionSuppressRefresh = true;
        try
        {
            _input.Text = before + replacement + after;
            _input.CaretIndex = before.Length + replacement.Length;
        }
        finally
        {
            _mentionSuppressRefresh = false;
        }
    }

    private static string GetMentionToken(MentionSuggestion suggestion)
    {
        var relative = suggestion.Relative;
        if (string.IsNullOrWhiteSpace(relative) && !string.IsNullOrWhiteSpace(suggestion.Path))
            relative = suggestion.Path;
        relative = relative.Replace('\\', '/');
        if (suggestion.IsDirectory && !relative.EndsWith('/')) relative += "/";

        if (relative.Any(char.IsWhiteSpace) || relative.Contains('"'))
            return "@\"" + relative.Replace("\"", "") + "\"";

        return "@" + relative;
    }

    private void AddPendingReference(string path, bool isDirectory, string mention)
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

        var existing = _pendingReferences.FirstOrDefault(reference =>
            string.Equals(reference.Path, fullPath, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.IsDirectory = isDirectory;
            existing.Mention = mention;
            return;
        }

        _pendingReferences.Add(new MessageReference
        {
            Path = fullPath,
            IsDirectory = isDirectory,
            Mention = mention
        });
    }

    private void ClearPendingReferences()
    {
        _pendingReferences.Clear();
    }

    private List<string> GetMentionRoots()
    {
        var roots = new List<string>();
        void Add(string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return;
            try
            {
                var fullPath = Path.GetFullPath(directory.Trim());
                if (Directory.Exists(fullPath)
                    && !roots.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
                    roots.Add(fullPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Ignore invalid paths in settings.
            }
        }

        foreach (var directory in _settings.Agent.AllowedDirectories)
            Add(directory);

        if (_activeChat is not null)
        {
            foreach (var directory in _activeChat.ExtraDirectories)
                Add(directory);
            foreach (var file in _activeChat.ExtraFiles)
                Add(Path.GetDirectoryName(file));
        }

        if (roots.Count == 0)
            Add(Environment.CurrentDirectory);
        if (roots.Count == 0)
            Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

        return roots;
    }

    private List<string> GetMentionExcludePatterns()
    {
        var patterns = new List<string>();
        patterns.AddRange(_settings.Agent.ExcludePatterns.Where(pattern => !string.IsNullOrWhiteSpace(pattern)));
        if (_activeChat is not null)
            patterns.AddRange(_activeChat.ExtraExcludePatterns.Where(pattern => !string.IsNullOrWhiteSpace(pattern)));
        return patterns;
    }

    private void EnsureMentionEntries()
    {
        var roots = GetMentionRoots();
        var patterns = GetMentionExcludePatterns();
        var key = string.Join("|", roots) + "\n" + string.Join("|", patterns);
        if (_mentionAllEntries is not null && string.Equals(_mentionCacheKey, key, StringComparison.Ordinal))
            return;

        _mentionCacheKey = key;
        _mentionAllEntries = BuildMentionEntries(roots, patterns);
    }

    private static List<MentionSuggestion> BuildMentionEntries(
        IReadOnlyList<string> roots,
        IReadOnlyList<string> excludePatterns)
    {
        var result = new List<MentionSuggestion>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(string Directory, string Prefix, int Depth)>();
        foreach (var root in roots)
            queue.Enqueue((root, "", 0));

        var scanned = 0;
        while (queue.Count > 0 && result.Count < 300 && scanned < 2500)
        {
            var (directory, prefix, depth) = queue.Dequeue();
            List<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(directory)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                scanned++;
                if (scanned > 2500 || result.Count >= 300) break;

                var name = Path.GetFileName(entry);
                if (string.IsNullOrEmpty(name)) continue;

                var isDirectory = Directory.Exists(entry);
                if (isDirectory && IsSkippedMentionDirectory(name)) continue;
                if (MatchesMentionPattern(name, excludePatterns)) continue;

                var relative = string.IsNullOrEmpty(prefix) ? name : prefix + "/" + name;
                if (!seen.Add(entry)) continue;

                result.Add(new MentionSuggestion
                {
                    Path = entry,
                    IsDirectory = isDirectory,
                    Relative = relative,
                    Display = (isDirectory ? "📁 " : "📄 ") + relative
                });

                if (isDirectory && depth < 4)
                    queue.Enqueue((entry, relative, depth + 1));
            }
        }

        return result;
    }

    private static bool IsSkippedMentionDirectory(string name)
    {
        return name.Equals(".git", StringComparison.OrdinalIgnoreCase)
               || name.Equals(".vs", StringComparison.OrdinalIgnoreCase)
               || name.Equals(".idea", StringComparison.OrdinalIgnoreCase)
               || name.Equals("bin", StringComparison.OrdinalIgnoreCase)
               || name.Equals("obj", StringComparison.OrdinalIgnoreCase)
               || name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)
               || name.Equals("packages", StringComparison.OrdinalIgnoreCase)
               || name.Equals(".venv", StringComparison.OrdinalIgnoreCase)
               || name.Equals("venv", StringComparison.OrdinalIgnoreCase)
               || name.Equals("__pycache__", StringComparison.OrdinalIgnoreCase)
               || name.Equals("dist", StringComparison.OrdinalIgnoreCase)
               || name.Equals("build", StringComparison.OrdinalIgnoreCase)
               || name.Equals("target", StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesMentionPattern(string name, IReadOnlyList<string> patterns)
    {
        foreach (var rawPattern in patterns)
        {
            var pattern = rawPattern.Trim();
            if (pattern.Length > 0 && SimpleWildcardMatch(name, pattern))
                return true;
        }

        return false;
    }

    private static bool SimpleWildcardMatch(string text, string pattern)
    {
        var textIndex = 0;
        var patternIndex = 0;
        var starIndex = -1;
        var matchIndex = 0;

        while (textIndex < text.Length)
        {
            if (patternIndex < pattern.Length
                && (pattern[patternIndex] == '?'
                    || char.ToUpperInvariant(pattern[patternIndex]) == char.ToUpperInvariant(text[textIndex])))
            {
                textIndex++;
                patternIndex++;
            }
            else if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            {
                starIndex = patternIndex++;
                matchIndex = textIndex;
            }
            else if (starIndex >= 0)
            {
                patternIndex = starIndex + 1;
                textIndex = ++matchIndex;
            }
            else
            {
                return false;
            }
        }

        while (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            patternIndex++;

        return patternIndex == pattern.Length;
    }

    private List<MentionSuggestion> FilterMentionEntries(string query)
    {
        EnsureMentionEntries();
        var all = _mentionAllEntries ?? new List<MentionSuggestion>();
        var normalized = query.Trim().Replace('\\', '/');
        if (normalized.Length == 0)
            return all.Take(60).ToList();

        var scored = new List<(MentionSuggestion Entry, int Score)>();
        foreach (var entry in all)
        {
            var relative = entry.Relative;
            var fileName = Path.GetFileName(relative);
            var score = -1;
            if (fileName.StartsWith(normalized, StringComparison.OrdinalIgnoreCase)) score = 0;
            else if (relative.StartsWith(normalized, StringComparison.OrdinalIgnoreCase)) score = 1;
            else if (fileName.Contains(normalized, StringComparison.OrdinalIgnoreCase)) score = 2;
            else if (relative.Contains(normalized, StringComparison.OrdinalIgnoreCase)) score = 3;

            if (score >= 0)
                scored.Add((entry, score));
        }

        return scored
            .OrderBy(item => item.Score)
            .ThenBy(item => item.Entry.Relative.Length)
            .ThenBy(item => item.Entry.Relative, StringComparer.OrdinalIgnoreCase)
            .Take(60)
            .Select(item => item.Entry)
            .ToList();
    }

    private string GetRelativeMentionPath(string fullPath)
    {
        foreach (var root in GetMentionRoots())
        {
            try
            {
                var relative = Path.GetRelativePath(root, fullPath);
                if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                    continue;
                if (relative == ".")
                    relative = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
                return relative.Replace('\\', '/');
            }
            catch (ArgumentException)
            {
                // Try the next root.
            }
        }

        return fullPath.Replace('\\', '/');
    }

    private async Task<string?> PickMentionFolderPathAsync()
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Loc.T("mention.picker.folder_title"),
                AllowMultiple = false
            });
            return folders.FirstOrDefault()?.TryGetLocalPath();
        }
        catch (Exception ex)
        {
            ShowNotice(Loc.F("mention.picker.folder_failed", ex.Message));
            return null;
        }
    }

    private async Task<string?> PickMentionFilePathAsync()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.T("mention.picker.file_title"),
                AllowMultiple = false,
                FileTypeFilter = new List<FilePickerFileType> { FilePickerFileTypes.All }
            });
            return files.FirstOrDefault()?.TryGetLocalPath();
        }
        catch (Exception ex)
        {
            ShowNotice(Loc.F("mention.picker.file_failed", ex.Message));
            return null;
        }
    }
}
