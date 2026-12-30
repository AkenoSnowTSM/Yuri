using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Yuri.Models;
using Yuri.Models.Settings;

namespace Yuri.Services.Agent;

public static class AgentToolCatalog
{
    public static IReadOnlyList<ChatToolDefinition> Definitions { get; } = new List<ChatToolDefinition>
    {
        new(
            AgentToolNames.ListFiles,
            "Показывает файлы и папки в разрешённой директории. Путь может быть абсолютным или относительным к разрешённой рабочей директории.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Директория для просмотра. Если не указана — первая разрешённая директория." },
                "recursive": { "type": "boolean", "description": "Показывать вложенные файлы рекурсивно." }
              }
            }
            """),
        new(
            AgentToolNames.ReadFile,
            "Читает текстовый файл с необязательным диапазоном строк (нумерация с 1).",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Путь к файлу." },
                "start_line": { "type": "integer", "description": "Первая строка (с 1)." },
                "end_line": { "type": "integer", "description": "Последняя строка включительно." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.SearchText,
            "Ищет подстроку в текстовых файлах разрешённой директории.",
            """
            {
              "type": "object",
              "properties": {
                "query": { "type": "string", "description": "Искомая строка." },
                "path": { "type": "string", "description": "Директория или файл для поиска." },
                "glob": { "type": "string", "description": "Маска файлов, например *.cs." },
                "case_sensitive": { "type": "boolean", "description": "Учитывать регистр." },
                "max_results": { "type": "integer", "description": "Максимум совпадений (по умолчанию 100)." }
              },
              "required": ["query"]
            }
            """),
        new(
            AgentToolNames.ReadSkill,
            "Загружает полную инструкцию подключённого навыка по его id.",
            """
            {
              "type": "object",
              "properties": {
                "id": { "type": "string", "description": "Идентификатор навыка из списка доступных навыков." }
              },
              "required": ["id"]
            }
            """),
        new(
            AgentToolNames.WriteFile,
            "Создаёт новый или полностью перезаписывает существующий текстовый файл в разрешённой директории.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Путь к файлу." },
                "content": { "type": "string", "description": "Полное новое содержимое файла." }
              },
              "required": ["path", "content"]
            }
            """),
        new(
            AgentToolNames.EditFile,
            "Точечно изменяет текстовый файл: заменяет old_text на new_text.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Путь к файлу." },
                "old_text": { "type": "string", "description": "Точный текст, который нужно заменить." },
                "new_text": { "type": "string", "description": "Текст замены." },
                "replace_all": { "type": "boolean", "description": "Заменить все вхождения, а не только единственное." }
              },
              "required": ["path", "old_text", "new_text"]
            }
            """),
        new(
            AgentToolNames.DeleteFile,
            "Удаляет файл в разрешённой директории.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Путь к удаляемому файлу." }
              },
              "required": ["path"]
            }
            """)
    };

    public static IReadOnlyList<ChatToolDefinition> GetDefinitionsForAgent()
    {
        return Definitions;
    }

    public static string BuildSystemPromptSuffix(IReadOnlyList<SkillInfo> skills)
    {
        var builder = new StringBuilder();
        builder.AppendLine("## Режим агента");
        builder.AppendLine("Ты работаешь в агентском режиме и можешь использовать инструменты для работы с файлами.");
        builder.AppendLine("- Используй инструменты только в пределах разрешённых директорий.");
        builder.AppendLine("- Перед изменением файла прочитай его и вноси минимальные точные правки.");
        builder.AppendLine("- Если инструмент вернул ошибку или пользователь отклонил действие, учти это и продолжи решение.");
        builder.AppendLine("- Не выдумывай содержимое файлов: проверяй его через read_file и search_text.");
        builder.AppendLine();
        builder.AppendLine("## Доступные навыки");
        builder.AppendLine("Полную инструкцию навыка можно загрузить инструментом read_skill по его id.");

        if (skills.Count == 0)
        {
            builder.AppendLine("- Навыки в этом чате не подключены.");
        }
        else
        {
            foreach (var skill in skills)
            {
                var name = string.IsNullOrWhiteSpace(skill.Name) ? skill.Id : skill.Name.Trim();
                builder.Append("- `").Append(skill.Id).Append("` — ").Append(name);
                if (!string.IsNullOrWhiteSpace(skill.Description))
                    builder.Append(": ").Append(skill.Description.Trim());
                builder.AppendLine();
            }
        }

        return builder.ToString().TrimEnd();
    }
}

public static class AgentPolicy
{
    public static bool RequiresConfirmation(AgentSettings settings, ChatSession chat, string toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return true;

        if (!AgentToolNames.All.Contains(toolName, StringComparer.OrdinalIgnoreCase))
            return true;

        if (chat.ConfirmationMode == AgentConfirmationMode.Autopilot)
        {
            return settings.AutopilotConfirmTools.Contains(toolName, StringComparer.OrdinalIgnoreCase);
        }

        return !settings.ManualAutoApproveTools.Contains(toolName, StringComparer.OrdinalIgnoreCase);
    }

    public static string GetToolTitle(string toolName)
    {
        return toolName switch
        {
            AgentToolNames.ListFiles => "Просмотр файлов",
            AgentToolNames.ReadFile => "Чтение файла",
            AgentToolNames.SearchText => "Поиск по тексту",
            AgentToolNames.ReadSkill => "Загрузка навыка",
            AgentToolNames.WriteFile => "Создание/перезапись файла",
            AgentToolNames.EditFile => "Редактирование файла",
            AgentToolNames.DeleteFile => "Удаление файла",
            _ => toolName
        };
    }
}
