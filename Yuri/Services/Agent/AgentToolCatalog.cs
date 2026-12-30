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
            "Ищет подстроку или регулярное выражение в текстовых файлах разрешённой директории и показывает номер строки с контекстом.",
            """
            {
              "type": "object",
              "properties": {
                "query": { "type": "string", "description": "Искомая строка или регулярное выражение." },
                "path": { "type": "string", "description": "Директория или файл для поиска." },
                "glob": { "type": "string", "description": "Маска файлов, например *.cs." },
                "use_regex": { "type": "boolean", "description": "Использовать регулярное выражение." },
                "case_sensitive": { "type": "boolean", "description": "Учитывать регистр." },
                "context": { "type": "integer", "description": "Количество строк контекста вокруг совпадения (0–5, по умолчанию 1)." },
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
            """),
        new(
            AgentToolNames.GetFileInfo,
            "Возвращает метаданные файла или папки: тип, размер, даты создания и изменения.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Путь к файлу или папке." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.CreateDirectory,
            "Создаёт новую папку в разрешённой директории (включая недостающие родительские папки).",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Путь к создаваемой папке." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.CopyFile,
            "Копирует файл в разрешённую директорию.",
            """
            {
              "type": "object",
              "properties": {
                "source": { "type": "string", "description": "Путь к исходному файлу." },
                "destination": { "type": "string", "description": "Путь к новому файлу." },
                "overwrite": { "type": "boolean", "description": "Перезаписать файл назначения, если он существует." }
              },
              "required": ["source", "destination"]
            }
            """),
        new(
            AgentToolNames.MoveFile,
            "Перемещает или переименовывает файл либо папку в разрешённой директории.",
            """
            {
              "type": "object",
              "properties": {
                "source": { "type": "string", "description": "Путь к исходному файлу или папке." },
                "destination": { "type": "string", "description": "Новый путь файла или папки." },
                "overwrite": { "type": "boolean", "description": "Перезаписать существующий файл назначения." }
              },
              "required": ["source", "destination"]
            }
            """),
        new(
            AgentToolNames.ListArchive,
            "Показывает список файлов и их размеры внутри .zip архива без распаковки.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Путь к .zip архиву." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.ExtractArchive,
            "Распаковывает .zip архив в целевую папку с защитой от выхода за её пределы.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Путь к .zip архиву." },
                "destination": { "type": "string", "description": "Папка для распаковки. Если не указана — папка рядом с архивом." },
                "overwrite": { "type": "boolean", "description": "Перезаписывать существующие файлы." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.CreateArchive,
            "Упаковывает указанные файлы или папки в .zip архив.",
            """
            {
              "type": "object",
              "properties": {
                "archive": { "type": "string", "description": "Путь к создаваемому .zip архиву." },
                "sources": {
                  "type": "array",
                  "items": { "type": "string" },
                  "description": "Файлы или папки для упаковки."
                },
                "overwrite": { "type": "boolean", "description": "Перезаписать существующий архив." }
              },
              "required": ["archive", "sources"]
            }
            """),
        new(
            AgentToolNames.ReadImage,
            "Читает локальное изображение (PNG, JPEG, WebP, GIF) из разрешённой директории и передаёт его модели для анализа.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Путь к файлу изображения." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.FindFiles,
            "Рекурсивно ищет файлы и папки в разрешённой директории по имени или glob-маске с учётом исключений.",
            """
            {
              "type": "object",
              "properties": {
                "pattern": { "type": "string", "description": "Имя, подстрока или glob-маска, например *.cs, **/*Settings*, *.json." },
                "path": { "type": "string", "description": "Директория для поиска. Если не указана — первая разрешённая директория." },
                "kind": { "type": "string", "enum": ["all", "files", "directories"], "description": "Что искать: all, files или directories." },
                "max_results": { "type": "integer", "description": "Максимум результатов (по умолчанию 100, до 500)." }
              },
              "required": ["pattern"]
            }
            """),
        new(
            AgentToolNames.RunCommand,
            "Выполняет консольную команду в разрешённой рабочей директории и возвращает exit_code, stdout и stderr.",
            """
            {
              "type": "object",
              "properties": {
                "command": { "type": "string", "description": "Команда для выполнения в cmd.exe /c." },
                "working_directory": { "type": "string", "description": "Рабочая директория из списка разрешённых папок. Если не указана — первая разрешённая директория." }
              },
              "required": ["command"]
            }
            """),
        new(
            AgentToolNames.FetchUrl,
            "Загружает веб-страницу по HTTP GET и возвращает читаемый текст (HTML очищается от скриптов, стилей и тегов).",
            """
            {
              "type": "object",
              "properties": {
                "url": { "type": "string", "description": "Абсолютный http:// или https:// URL." },
                "max_chars": { "type": "integer", "description": "Максимальная длина текста (по умолчанию 12000)." }
              },
              "required": ["url"]
            }
            """),
        new(
            AgentToolNames.WebSearch,
            "Ищет информацию в интернете через публичный HTML-интерфейс DuckDuckGo и возвращает заголовки, URL и сниппеты.",
            """
            {
              "type": "object",
              "properties": {
                "query": { "type": "string", "description": "Поисковый запрос." },
                "max_results": { "type": "integer", "description": "Количество результатов (1–8, по умолчанию 6)." }
              },
              "required": ["query"]
            }
            """),
        new(
            AgentToolNames.ReadClipboard,
            "Читает текст из системного буфера обмена.",
            """
            {
              "type": "object",
              "properties": {}
            }
            """),
        new(
            AgentToolNames.WriteClipboard,
            "Записывает текст в системный буфер обмена.",
            """
            {
              "type": "object",
              "properties": {
                "text": { "type": "string", "description": "Текст для записи в буфер обмена." }
              },
              "required": ["text"]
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
        builder.AppendLine("- Для изображений используй read_image, для архивов — list_archive, extract_archive и create_archive.");
        builder.AppendLine("- Для поиска файлов используй find_files, для точного поиска по коду — search_text (с use_regex при необходимости).");
        builder.AppendLine("- Для документации используй web_search и fetch_url, для команд — run_command, для обмена текстом — read_clipboard и write_clipboard.");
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
            AgentToolNames.GetFileInfo => "Сведения о файле",
            AgentToolNames.CreateDirectory => "Создание папки",
            AgentToolNames.CopyFile => "Копирование файла",
            AgentToolNames.MoveFile => "Перемещение/переименование",
            AgentToolNames.ListArchive => "Просмотр архива",
            AgentToolNames.ExtractArchive => "Распаковка архива",
            AgentToolNames.CreateArchive => "Создание архива",
            AgentToolNames.ReadImage => "Просмотр изображения",
            AgentToolNames.FindFiles => "Поиск файлов",
            AgentToolNames.RunCommand => "Выполнение команды",
            AgentToolNames.FetchUrl => "Загрузка веб-страницы",
            AgentToolNames.WebSearch => "Поиск в интернете",
            AgentToolNames.ReadClipboard => "Чтение буфера обмена",
            AgentToolNames.WriteClipboard => "Запись в буфер обмена",
            _ => toolName
        };
    }
}
