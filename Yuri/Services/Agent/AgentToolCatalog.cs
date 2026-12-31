using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yuri.Localization;
using Yuri.Models;
using Yuri.Models.Settings;

namespace Yuri.Services.Agent;

public static class AgentToolCatalog
{
    private static readonly IReadOnlyList<ChatToolDefinition> BaseDefinitions = new List<ChatToolDefinition>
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
            "Удаляет файл в разрешённой директории. Для серии однотипных удалений используй batch_delete_files.",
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
            "Создаёт новую папку в разрешённой директории (включая недостающие родительские папки). Для серии папок используй batch_create_directories.",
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
            AgentToolNames.DeleteDirectory,
            "Удаляет папку в разрешённой директории. Для непустой папки требуется recursive=true. Корневую разрешённую папку удалить нельзя.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Путь к удаляемой папке." },
                "recursive": { "type": "boolean", "description": "Удалить папку вместе со всем содержимым (по умолчанию false)." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.CopyDirectory,
            "Рекурсивно копирует папку в разрешённую директорию. Если папка назначения существует, требуется overwrite=true для объединения содержимого. Копирование папки внутрь самой себя запрещено.",
            """
            {
              "type": "object",
              "properties": {
                "source": { "type": "string", "description": "Путь к исходной папке." },
                "destination": { "type": "string", "description": "Путь к новой папке. Если указана существующая папка или путь оканчивается на /, исходная папка копируется внутрь неё с исходным именем." },
                "overwrite": { "type": "boolean", "description": "Объединить с существующей папкой назначения и перезаписать совпадающие файлы." }
              },
              "required": ["source", "destination"]
            }
            """),
        new(
            AgentToolNames.MoveDirectory,
            "Перемещает или переименовывает папку в разрешённой директории. Корневую разрешённую папку переместить нельзя, перемещение папки внутрь самой себя запрещено.",
            """
            {
              "type": "object",
              "properties": {
                "source": { "type": "string", "description": "Путь к исходной папке." },
                "destination": { "type": "string", "description": "Новый путь папки. Если указана существующая папка или путь оканчивается на /, папка перемещается внутрь неё с исходным именем." },
                "overwrite": { "type": "boolean", "description": "Перезаписать существующую пустую папку назначения (необязательно)." }
              },
              "required": ["source", "destination"]
            }
            """),
        new(
            AgentToolNames.CopyFile,
            "Копирует файл в разрешённую директорию. Для серии копирований используй batch_copy_files.",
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
            "Перемещает или переименовывает файл либо папку в разрешённой директории. Для серии перемещений используй batch_move_files.",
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
            AgentToolNames.BatchCreateDirectories,
            "Пакетно создаёт несколько папок одним вызовом (один шаг и одна карточка подтверждения). Для серии однотипных операций используй этот инструмент вместо многократных вызовов create_directory. Максимум 500 операций. Поддерживает conflict (error/skip/overwrite/rename) и dry_run.",
            """
            {
              "type": "object",
              "properties": {
                "operations": {
                  "type": "array",
                  "description": "Список создаваемых папок.",
                  "items": {
                    "type": "object",
                    "properties": {
                      "path": { "type": "string", "description": "Путь к создаваемой папке (включая недостающие родительские)." }
                    },
                    "required": ["path"]
                  }
                },
                "conflict": { "type": "string", "enum": ["error", "skip", "overwrite", "rename"], "description": "Поведение, если папка уже существует: error (по умолчанию), skip, overwrite (оставить существующую) или rename (создать с уникальным именем). Если путь занят файлом, создание всё равно ошибка, кроме rename." },
                "dry_run": { "type": "boolean", "description": "Только проверить пути и показать план с конфликтами, ничего не создавая (по умолчанию false)." }
              },
              "required": ["operations"]
            }
            """),
        new(
            AgentToolNames.BatchCopyFiles,
            "Пакетно копирует несколько файлов одним вызовом (один шаг и одна карточка подтверждения). Для серии однотипных копирований используй этот инструмент вместо многократных вызовов copy_file. Максимум 500 операций. Поддерживает conflict (error/skip/overwrite/rename) и dry_run.",
            """
            {
              "type": "object",
              "properties": {
                "operations": {
                  "type": "array",
                  "description": "Список операций копирования.",
                  "items": {
                    "type": "object",
                    "properties": {
                      "source": { "type": "string", "description": "Путь к исходному файлу." },
                      "destination": { "type": "string", "description": "Путь к новому файлу. Если указана существующая папка или путь оканчивается на /, файл помещается внутрь неё с исходным именем." },
                      "overwrite": { "type": "boolean", "description": "Перезаписать существующий файл назначения (эквивалентно conflict=overwrite для этой операции)." }
                    },
                    "required": ["source", "destination"]
                  }
                },
                "conflict": { "type": "string", "enum": ["error", "skip", "overwrite", "rename"], "description": "Поведение при существующем файле назначения: error (по умолчанию), skip, overwrite или rename." },
                "dry_run": { "type": "boolean", "description": "Только проверить пути и показать план с конфликтами, ничего не копируя (по умолчанию false)." }
              },
              "required": ["operations"]
            }
            """),
        new(
            AgentToolNames.BatchMoveFiles,
            "Пакетно перемещает или переименовывает несколько файлов и папок одним вызовом (один шаг и одна карточка подтверждения). Для серии однотипных перемещений используй этот инструмент вместо многократных вызовов move_file. Максимум 500 операций. Поддерживает conflict (error/skip/overwrite/rename) и dry_run.",
            """
            {
              "type": "object",
              "properties": {
                "operations": {
                  "type": "array",
                  "description": "Список операций перемещения/переименования.",
                  "items": {
                    "type": "object",
                    "properties": {
                      "source": { "type": "string", "description": "Исходный путь файла или папки." },
                      "destination": { "type": "string", "description": "Новый путь файла или папки. Для файла можно указать существующую папку или путь с / на конце — файл будет помещён внутрь неё с исходным именем." },
                      "overwrite": { "type": "boolean", "description": "Перезаписать существующий файл назначения (эквивалентно conflict=overwrite для этой операции)." }
                    },
                    "required": ["source", "destination"]
                  }
                },
                "conflict": { "type": "string", "enum": ["error", "skip", "overwrite", "rename"], "description": "Поведение при существующем пути назначения: error (по умолчанию), skip, overwrite (только для файлов) или rename." },
                "dry_run": { "type": "boolean", "description": "Только проверить пути и показать план с конфликтами, ничего не перемещая (по умолчанию false)." }
              },
              "required": ["operations"]
            }
            """),
        new(
            AgentToolNames.BatchDeleteFiles,
            "Пакетно удаляет несколько файлов одним вызовом (один шаг и одна карточка подтверждения). Для серии однотипных удалений используй этот инструмент вместо многократных вызовов delete_file. Максимум 500 операций. Поддерживает skip_missing и dry_run.",
            """
            {
              "type": "object",
              "properties": {
                "operations": {
                  "type": "array",
                  "description": "Список файлов для удаления.",
                  "items": {
                    "type": "object",
                    "properties": {
                      "path": { "type": "string", "description": "Путь к удаляемому файлу." }
                    },
                    "required": ["path"]
                  }
                },
                "skip_missing": { "type": "boolean", "description": "Пропускать отсутствующие файлы вместо ошибки (по умолчанию false)." },
                "dry_run": { "type": "boolean", "description": "Только проверить пути и показать план, ничего не удаляя (по умолчанию false)." }
              },
              "required": ["operations"]
            }
            """),
        new(
            AgentToolNames.ListArchive,
            "Показывает список файлов и их размеры внутри .zip или .7z архива без распаковки.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Путь к .zip или .7z архиву." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.ExtractArchive,
            "Распаковывает .zip или .7z архив в целевую папку с защитой от выхода за её пределы.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Путь к .zip или .7z архиву." },
                "destination": { "type": "string", "description": "Папка для распаковки. Если не указана — папка рядом с архивом." },
                "overwrite": { "type": "boolean", "description": "Перезаписывать существующие файлы." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.BatchExtractArchive,
            "Пакетно распаковывает серию .zip и .7z архивов одним вызовом в целевую папку с защитой от Zip Slip. Поддерживает source_dir и/или явный список archives, flatten, strip_single_root, conflict (skip/overwrite/rename/error) и dry_run. Максимум 200 архивов и 2 ГБ суммарно.",
            """
            {
              "type": "object",
              "properties": {
                "source_dir": { "type": "string", "description": "Папка с .zip и .7z архивами. Если указана вместе с archives — списки объединяются." },
                "archives": {
                  "type": "array",
                  "items": { "type": "string" },
                  "description": "Явный список путей к .zip и .7z архивам."
                },
                "pattern": { "type": "string", "description": "Маска отбора файлов в source_dir; по умолчанию выбираются все .zip и .7z." },
                "destination": { "type": "string", "description": "Целевая папка назначения. Создаётся при необходимости только внутри разрешённых директорий." },
                "flatten": { "type": "boolean", "description": "Извлекать все файлы плоско в destination без сохранения внутренней структуры (по умолчанию false)." },
                "strip_single_root": { "type": "boolean", "description": "Если архив содержит одну корневую папку и flatten=false, срезать её (по умолчанию true). Если корневых папок несколько или файлы лежат в корне — не срезать." },
                "conflict": { "type": "string", "enum": ["skip", "overwrite", "rename", "error"], "description": "Поведение при совпадении имён в destination: skip (по умолчанию), overwrite, rename или error." },
                "dry_run": { "type": "boolean", "description": "Только проанализировать архивы и показать план с конфликтами, ничего не записывая (по умолчанию false)." }
              },
              "required": ["destination"]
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

    public static IReadOnlyList<ChatToolDefinition> Definitions { get; } = BuildDefinitions();

    public sealed record AgentToolCategory(string Id, string TitleKey, IReadOnlyList<string> ToolIds);

    public static IReadOnlyList<AgentToolCategory> Categories { get; } = new List<AgentToolCategory>
    {
        new("read", "tool.category.read", new[]
        {
            AgentToolNames.ListFiles,
            AgentToolNames.ReadFile,
            AgentToolNames.SearchText,
            AgentToolNames.FindFiles,
            AgentToolNames.GetFileInfo,
            AgentToolNames.ReadImage
        }),
        new("write", "tool.category.write", new[]
        {
            AgentToolNames.WriteFile,
            AgentToolNames.EditFile,
            AgentToolNames.DeleteFile,
            AgentToolNames.CopyFile,
            AgentToolNames.MoveFile,
            AgentToolNames.BatchCopyFiles,
            AgentToolNames.BatchMoveFiles,
            AgentToolNames.BatchDeleteFiles
        }),
        new("directories", "tool.category.directories", new[]
        {
            AgentToolNames.CreateDirectory,
            AgentToolNames.DeleteDirectory,
            AgentToolNames.CopyDirectory,
            AgentToolNames.MoveDirectory,
            AgentToolNames.BatchCreateDirectories
        }),
        new("archives", "tool.category.archives", new[]
        {
            AgentToolNames.ListArchive,
            AgentToolNames.ExtractArchive,
            AgentToolNames.BatchExtractArchive,
            AgentToolNames.CreateArchive
        }),
        new("terminal", "tool.category.terminal", new[] { AgentToolNames.RunCommand }),
        new("web", "tool.category.web", new[] { AgentToolNames.FetchUrl, AgentToolNames.WebSearch }),
        new("clipboard", "tool.category.clipboard", new[] { AgentToolNames.ReadClipboard, AgentToolNames.WriteClipboard }),
        new("skills", "tool.category.skills", new[] { AgentToolNames.ReadSkill })
    };

    public static IReadOnlyList<string> GetFileOnlyToolIds()
    {
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            AgentToolNames.RunCommand,
            AgentToolNames.FetchUrl,
            AgentToolNames.WebSearch,
            AgentToolNames.ReadClipboard,
            AgentToolNames.WriteClipboard
        };
        return AgentToolNames.All.Where(id => !excluded.Contains(id)).ToList();
    }

    private static IReadOnlyList<ChatToolDefinition> BuildDefinitions()
    {
        var result = new List<ChatToolDefinition>(BaseDefinitions.Count);
        foreach (var definition in BaseDefinitions)
        {
            result.Add(definition with { ParametersSchema = AddDescriptionField(definition.ParametersSchema) });
        }

        return result;
    }

    private static string AddDescriptionField(string schema)
    {
        try
        {
            if (JsonNode.Parse(schema) is not JsonObject node) return schema;
            if (node["properties"] is not JsonObject properties)
            {
                properties = new JsonObject();
                node["properties"] = properties;
            }

            if (!properties.ContainsKey("description"))
            {
                properties["description"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = "Необязательное краткое описание действия (2–5 слов) на языке пользователя для заголовка карточки инструмента, например «Проверка сетевых интерфейсов»."
                };
            }

            return node.ToJsonString(new JsonSerializerOptions
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
        }
        catch (JsonException)
        {
            return schema;
        }
    }

    public static IReadOnlyList<ChatToolDefinition> GetDefinitionsForAgent(IEnumerable<string>? enabledToolIds = null)
    {
        if (enabledToolIds is null) return Definitions;

        var enabled = new HashSet<string>(enabledToolIds, StringComparer.OrdinalIgnoreCase);
        return Definitions.Where(definition => enabled.Contains(definition.Name)).ToList();
    }

    public static string BuildSystemPromptSuffix(IReadOnlyList<SkillInfo> skills, IEnumerable<string>? enabledToolIds = null)
    {
        var enabled = enabledToolIds is null
            ? null
            : new HashSet<string>(enabledToolIds, StringComparer.OrdinalIgnoreCase);
        bool Has(params string[] names) => enabled is null || names.Any(enabled.Contains);

        var builder = new StringBuilder();
        builder.AppendLine("## Режим агента");
        builder.AppendLine("Ты работаешь в агентском режиме и можешь использовать инструменты для работы с файлами.");
        builder.AppendLine("- Используй инструменты только в пределах разрешённых директорий.");
        builder.AppendLine("- Перед изменением файла прочитай его и вноси минимальные точные правки.");
        builder.AppendLine("- Если инструмент вернул ошибку или пользователь отклонил действие, учти это и продолжи решение.");
        builder.AppendLine("- Не выдумывай содержимое файлов: проверяй его через read_file и search_text.");
        builder.AppendLine("- В каждый вызов инструмента добавляй необязательное строковое поле description — краткое описание действия в 2–5 словах на языке пользователя (например, «Проверка сетевых интерфейсов»); оно показывается в заголовке карточки шага.");
        if (Has(AgentToolNames.ReadImage, AgentToolNames.ListArchive, AgentToolNames.ExtractArchive, AgentToolNames.CreateArchive))
            builder.AppendLine("- Для изображений используй read_image, для архивов — list_archive, extract_archive и create_archive (.zip и .7z поддерживаются для чтения и распаковки; create_archive создаёт .zip).");
        if (Has(AgentToolNames.BatchExtractArchive))
        {
            builder.AppendLine("- Для серии архивов (.zip и .7z) используй batch_extract_archive (один вызов на много архивов), а не вызывай extract_archive по одному.");
            builder.AppendLine("  В batch_extract_archive: flatten=true извлекает файлы плоско в destination; strip_single_root=true (по умолчанию при flatten=false) срезает единственную корневую папку архива; conflict задаёт поведение при совпадении имён (skip/overwrite/rename/error); dry_run=true только анализирует и показывает план.");
        }
        if (Has(AgentToolNames.BatchMoveFiles, AgentToolNames.BatchCopyFiles, AgentToolNames.BatchDeleteFiles, AgentToolNames.BatchCreateDirectories))
        {
            builder.AppendLine("- Для серии однотипных файловых операций используй batch_move_files, batch_copy_files, batch_delete_files и batch_create_directories (один вызов на много операций), а не вызывай move_file/copy_file/delete_file/create_directory по одному.");
            builder.AppendLine("  В них operations — массив операций; conflict задаёт поведение при совпадении имён (error/skip/overwrite/rename, по умолчанию error); dry_run=true только проверяет и показывает план; в batch_delete_files skip_missing=true пропускает отсутствующие файлы. Для move/copy в destination можно указать существующую папку или путь с / на конце — файл будет помещён внутрь неё с исходным именем. Максимум 500 операций за вызов.");
        }
        if (Has(AgentToolNames.DeleteDirectory, AgentToolNames.CopyDirectory, AgentToolNames.MoveDirectory))
        {
            builder.AppendLine("- Для папок используй delete_directory (recursive=true для непустой папки; корневую разрешённую папку удалить нельзя), copy_directory и move_directory. Корневую разрешённую папку нельзя удалить или переместить.");
        }
        if (Has(AgentToolNames.FindFiles, AgentToolNames.SearchText))
            builder.AppendLine("- Для поиска файлов используй find_files, для точного поиска по коду — search_text (с use_regex при необходимости).");
        if (Has(AgentToolNames.WebSearch, AgentToolNames.FetchUrl, AgentToolNames.RunCommand, AgentToolNames.ReadClipboard, AgentToolNames.WriteClipboard))
            builder.AppendLine("- Для документации используй web_search и fetch_url, для команд — run_command, для обмена текстом — read_clipboard и write_clipboard.");
        if (enabled is not null)
            builder.AppendLine("- В этом чате доступны только инструменты из переданного списка; не вызывай отключённые инструменты.");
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
            AgentToolNames.ListFiles => Loc.T("tool.title.list_files"),
            AgentToolNames.ReadFile => Loc.T("tool.title.read_file"),
            AgentToolNames.SearchText => Loc.T("tool.title.search_text"),
            AgentToolNames.ReadSkill => Loc.T("tool.title.read_skill"),
            AgentToolNames.WriteFile => Loc.T("tool.title.write_file"),
            AgentToolNames.EditFile => Loc.T("tool.title.edit_file"),
            AgentToolNames.DeleteFile => Loc.T("tool.title.delete_file"),
            AgentToolNames.GetFileInfo => Loc.T("tool.title.get_file_info"),
            AgentToolNames.CreateDirectory => Loc.T("tool.title.create_directory"),
            AgentToolNames.DeleteDirectory => Loc.T("tool.title.delete_directory"),
            AgentToolNames.CopyDirectory => Loc.T("tool.title.copy_directory"),
            AgentToolNames.MoveDirectory => Loc.T("tool.title.move_directory"),
            AgentToolNames.CopyFile => Loc.T("tool.title.copy_file"),
            AgentToolNames.MoveFile => Loc.T("tool.title.move_file"),
            AgentToolNames.BatchCreateDirectories => Loc.T("tool.title.batch_create_directories"),
            AgentToolNames.BatchCopyFiles => Loc.T("tool.title.batch_copy_files"),
            AgentToolNames.BatchMoveFiles => Loc.T("tool.title.batch_move_files"),
            AgentToolNames.BatchDeleteFiles => Loc.T("tool.title.batch_delete_files"),
            AgentToolNames.ListArchive => Loc.T("tool.title.list_archive"),
            AgentToolNames.ExtractArchive => Loc.T("tool.title.extract_archive"),
            AgentToolNames.BatchExtractArchive => Loc.T("tool.title.batch_extract_archive"),
            AgentToolNames.CreateArchive => Loc.T("tool.title.create_archive"),
            AgentToolNames.ReadImage => Loc.T("tool.title.read_image"),
            AgentToolNames.FindFiles => Loc.T("tool.title.find_files"),
            AgentToolNames.RunCommand => Loc.T("tool.title.run_command"),
            AgentToolNames.FetchUrl => Loc.T("tool.title.fetch_url"),
            AgentToolNames.WebSearch => Loc.T("tool.title.web_search"),
            AgentToolNames.ReadClipboard => Loc.T("tool.title.read_clipboard"),
            AgentToolNames.WriteClipboard => Loc.T("tool.title.write_clipboard"),
            _ => toolName
        };
    }
}
