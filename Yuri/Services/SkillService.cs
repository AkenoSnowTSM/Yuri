using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Yuri.Models;
using Yuri.Models.Settings;
using Yuri.Storage;

namespace Yuri.Services;

public sealed record SkillInfo(string Id, string Name, string Description, string FilePath, string Content);

public static class SkillService
{
    private static readonly (string Id, string Content)[] BuiltInSkills =
    {
        (
            "project-explorer",
            """
            # Исследование проекта

            Помогает аккуратно изучить структуру проекта перед изменениями.

            ## Когда использовать
            Используй этот навык, когда нужно разобраться в незнакомом проекте, найти нужный файл или понять, как связаны компоненты.

            ## Инструкции
            1. Начни с `list_files`, чтобы увидеть структуру разрешённых директорий.
            2. Используй `search_text`, чтобы быстро находить определения, классы и упоминания.
            3. Читай только нужные диапазоны строк через `read_file`.
            4. Перед выводами проверяй факты по файлам, а не догадкам.
            """
        ),
        (
            "careful-code-edit",
            """
            # Аккуратное редактирование

            Задаёт безопасный порядок изменения файлов и проверки результата.

            ## Когда использовать
            Используй этот навык перед `write_file`, `edit_file` и `delete_file`.

            ## Инструкции
            1. Сначала прочитай файл целиком или нужный фрагмент через `read_file`.
            2. Вноси минимальные изменения, сохраняя стиль и форматирование проекта.
            3. Для точечных правок предпочитай `edit_file` с уникальным `old_text`.
            4. После изменения кратко опиши, что изменено и зачем.
            5. Не удаляй файлы без явной необходимости.
            """
        )
    };

    public static string SkillsDirectory => AppPaths.SkillsDirectory;

    public static bool EnsureDefaultSkills(AgentSettings settings, string? directory = null)
    {
        var changed = false;
        var skillsDirectory = directory ?? SkillsDirectory;

        try
        {
            Directory.CreateDirectory(skillsDirectory);
            var existing = Directory.EnumerateFiles(skillsDirectory, "*.md", SearchOption.TopDirectoryOnly).ToList();
            if (existing.Count == 0)
            {
                foreach (var (id, content) in BuiltInSkills)
                {
                    var path = Path.Combine(skillsDirectory, $"{id}.md");
                    AtomicFile.WriteAllText(path, content);
                    existing.Add(path);
                }

                changed = true;
            }

            if (!settings.DefaultSkillsInitialized)
            {
                if (settings.DefaultSkillIds.Count == 0)
                {
                    settings.DefaultSkillIds = existing
                        .Select(GetSkillId)
                        .Where(id => !string.IsNullOrWhiteSpace(id))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }

                settings.DefaultSkillsInitialized = true;
                changed = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Папка навыков недоступна — приложение продолжит работу без них.
        }

        return changed;
    }

    public static List<SkillInfo> LoadSkills(string? directory = null)
    {
        var skillsDirectory = directory ?? SkillsDirectory;
        var result = new List<SkillInfo>();

        try
        {
            if (!Directory.Exists(skillsDirectory))
                return result;

            foreach (var path in Directory.EnumerateFiles(skillsDirectory, "*.md", SearchOption.TopDirectoryOnly))
            {
                var skill = TryLoadSkill(path);
                if (skill is not null)
                    result.Add(skill);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return result;
        }

        return result
            .OrderBy(skill => skill.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(skill => skill.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static SkillInfo? FindSkill(string id, string? directory = null)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;

        var normalized = id.Trim();
        if (normalized.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[..^3];

        if (normalized.IndexOfAny(new[] { '/', '\\' }) >= 0
            || normalized.Contains("..", StringComparison.Ordinal))
            return null;

        var skillsDirectory = directory ?? SkillsDirectory;
        if (!Directory.Exists(skillsDirectory)) return null;

        try
        {
            var exact = Path.Combine(skillsDirectory, normalized + ".md");
            if (File.Exists(exact))
                return TryLoadSkill(exact);

            var match = Directory
                .EnumerateFiles(skillsDirectory, "*.md", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(path => string.Equals(GetSkillId(path), normalized, StringComparison.OrdinalIgnoreCase));
            return match is null ? null : TryLoadSkill(match);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static IReadOnlyList<string> GetEffectiveSkillIds(ChatSession chat, AgentSettings settings)
    {
        return chat.EnabledSkillIds is not null
            ? chat.EnabledSkillIds
            : settings.DefaultSkillIds;
    }

    public static List<SkillInfo> GetEnabledSkills(
        ChatSession chat,
        AgentSettings settings,
        string? directory = null)
    {
        var ids = new HashSet<string>(
            GetEffectiveSkillIds(chat, settings)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim()),
            StringComparer.OrdinalIgnoreCase);

        return LoadSkills(directory)
            .Where(skill => ids.Contains(skill.Id))
            .ToList();
    }

    public static string GetSkillId(string filePath)
    {
        return Path.GetFileNameWithoutExtension(filePath);
    }

    private static SkillInfo? TryLoadSkill(string path)
    {
        try
        {
            var content = File.ReadAllText(path);
            var id = GetSkillId(path);
            var (name, description) = ParseTitleAndDescription(content, id);
            return new SkillInfo(id, name, description, path, content);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static (string Name, string Description) ParseTitleAndDescription(string content, string fallbackId)
    {
        var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var name = fallbackId;
        var description = "";
        var titleIndex = -1;

        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.StartsWith("# ", StringComparison.Ordinal))
            {
                name = trimmed[2..].Trim();
                titleIndex = i;
                break;
            }
        }

        for (var i = titleIndex + 1; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith("```"))
                continue;

            description = StripMarkdown(trimmed);
            if (description.Length > 140)
                description = description[..139].TrimEnd() + "…";
            break;
        }

        return (string.IsNullOrWhiteSpace(name) ? fallbackId : name, description);
    }

    private static string StripMarkdown(string line)
    {
        var builder = new StringBuilder(line.Length);
        foreach (var ch in line)
        {
            if (ch is '*' or '_' or '`')
                continue;
            builder.Append(ch);
        }

        return builder.ToString().Trim();
    }
}
