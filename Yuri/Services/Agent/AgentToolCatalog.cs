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
    private const string RussianDescriptionHint = "Необязательное краткое описание действия (2–5 слов) на языке пользователя для заголовка карточки инструмента, например «Проверка сетевых интерфейсов».";
    private const string EnglishDescriptionHint = "Optional short action description (2–5 words) in English for the tool card header, for example \"Check network interfaces\".";

    private static readonly IReadOnlyList<ChatToolDefinition> RussianBaseDefinitions = new List<ChatToolDefinition>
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
            """),
        new(
            AgentToolNames.ScreenshotWindow,
            "Снимает указанное окно в PNG и сохраняет файл во временную папку приложения. Возвращает путь к файлу и метаданные (размер изображения, заголовок окна, процесс). Изображение не передаётся модели автоматически — чтобы его увидеть, вызови read_image с полученным путём.",
            """
            {
              "type": "object",
              "properties": {
                "window": { "type": "string", "description": "Заголовок окна или имя процесса (можно часть, без учёта регистра), например index.html, Notepad или chrome." },
                "process": { "type": "string", "description": "Дополнительный фильтр по точному имени процесса, например chrome или msedge.exe." },
                "max_width": { "type": "integer", "description": "Максимальная ширина изображения (64–1920, по умолчанию 1920)." },
                "max_height": { "type": "integer", "description": "Максимальная высота изображения (64–1080, по умолчанию 1080)." }
              },
              "required": ["window"]
            }
            """),
        new(
            AgentToolNames.ScreenshotScreen,
            "Снимает весь основной экран в PNG и сохраняет файл во временную папку приложения. Возвращает путь к файлу и метаданные (размер изображения). Изображение не передаётся модели автоматически — чтобы его увидеть, вызови read_image с полученным путём.",
            """
            {
              "type": "object",
              "properties": {
                "max_width": { "type": "integer", "description": "Максимальная ширина изображения (64–1920, по умолчанию 1920)." },
                "max_height": { "type": "integer", "description": "Максимальная высота изображения (64–1080, по умолчанию 1080)." }
              }
            }
            """)
    };

    private static readonly IReadOnlyList<ChatToolDefinition> EnglishBaseDefinitions = new List<ChatToolDefinition>
    {
        new(
            AgentToolNames.ListFiles,
            "Lists files and folders in an allowed directory. The path can be absolute or relative to the allowed working directory.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Directory to list. If omitted, the first allowed directory is used." },
                "recursive": { "type": "boolean", "description": "List nested files recursively." }
              }
            }
            """),
        new(
            AgentToolNames.ReadFile,
            "Reads a text file with an optional line range (1-based).",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Path to the file." },
                "start_line": { "type": "integer", "description": "First line (1-based)." },
                "end_line": { "type": "integer", "description": "Last line (inclusive)." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.SearchText,
            "Searches for a substring or regular expression in text files of an allowed directory and shows line numbers with context.",
            """
            {
              "type": "object",
              "properties": {
                "query": { "type": "string", "description": "String or regular expression to search for." },
                "path": { "type": "string", "description": "Directory or file to search." },
                "glob": { "type": "string", "description": "File mask, e.g. *.cs." },
                "use_regex": { "type": "boolean", "description": "Use a regular expression." },
                "case_sensitive": { "type": "boolean", "description": "Match case." },
                "context": { "type": "integer", "description": "Number of context lines around a match (0–5, default 1)." },
                "max_results": { "type": "integer", "description": "Maximum matches (default 100)." }
              },
              "required": ["query"]
            }
            """),
        new(
            AgentToolNames.ReadSkill,
            "Loads the full instructions of an enabled skill by its id.",
            """
            {
              "type": "object",
              "properties": {
                "id": { "type": "string", "description": "Skill identifier from the list of available skills." }
              },
              "required": ["id"]
            }
            """),
        new(
            AgentToolNames.WriteFile,
            "Creates a new text file or fully overwrites an existing one in an allowed directory.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Path to the file." },
                "content": { "type": "string", "description": "Full new file content." }
              },
              "required": ["path", "content"]
            }
            """),
        new(
            AgentToolNames.EditFile,
            "Edits a text file in place: replaces old_text with new_text.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Path to the file." },
                "old_text": { "type": "string", "description": "Exact text to replace." },
                "new_text": { "type": "string", "description": "Replacement text." },
                "replace_all": { "type": "boolean", "description": "Replace all occurrences instead of only a single one." }
              },
              "required": ["path", "old_text", "new_text"]
            }
            """),
        new(
            AgentToolNames.DeleteFile,
            "Deletes a file in an allowed directory. For a series of similar deletions use batch_delete_files.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Path to the file to delete." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.GetFileInfo,
            "Returns file or folder metadata: type, size, creation and modification dates.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Path to the file or folder." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.CreateDirectory,
            "Creates a new folder in an allowed directory (including missing parent folders). For a series of folders use batch_create_directories.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Path to the folder to create." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.DeleteDirectory,
            "Deletes a folder in an allowed directory. A non-empty folder requires recursive=true. The root allowed folder cannot be deleted.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Path to the folder to delete." },
                "recursive": { "type": "boolean", "description": "Delete the folder with all its contents (default false)." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.CopyDirectory,
            "Recursively copies a folder into an allowed directory. If the destination folder exists, overwrite=true is required to merge contents. Copying a folder into itself is forbidden.",
            """
            {
              "type": "object",
              "properties": {
                "source": { "type": "string", "description": "Path to the source folder." },
                "destination": { "type": "string", "description": "Path to the new folder. If an existing folder is specified or the path ends with /, the source folder is copied inside it with its original name." },
                "overwrite": { "type": "boolean", "description": "Merge with the existing destination folder and overwrite matching files." }
              },
              "required": ["source", "destination"]
            }
            """),
        new(
            AgentToolNames.MoveDirectory,
            "Moves or renames a folder in an allowed directory. The root allowed folder cannot be moved, and moving a folder into itself is forbidden.",
            """
            {
              "type": "object",
              "properties": {
                "source": { "type": "string", "description": "Path to the source folder." },
                "destination": { "type": "string", "description": "New folder path. If an existing folder is specified or the path ends with /, the folder is moved inside it with its original name." },
                "overwrite": { "type": "boolean", "description": "Overwrite an existing empty destination folder (optional)." }
              },
              "required": ["source", "destination"]
            }
            """),
        new(
            AgentToolNames.CopyFile,
            "Copies a file into an allowed directory. For a series of copies use batch_copy_files.",
            """
            {
              "type": "object",
              "properties": {
                "source": { "type": "string", "description": "Path to the source file." },
                "destination": { "type": "string", "description": "Path to the new file." },
                "overwrite": { "type": "boolean", "description": "Overwrite the destination file if it exists." }
              },
              "required": ["source", "destination"]
            }
            """),
        new(
            AgentToolNames.MoveFile,
            "Moves or renames a file or folder in an allowed directory. For a series of moves use batch_move_files.",
            """
            {
              "type": "object",
              "properties": {
                "source": { "type": "string", "description": "Path to the source file or folder." },
                "destination": { "type": "string", "description": "New file or folder path." },
                "overwrite": { "type": "boolean", "description": "Overwrite an existing destination file." }
              },
              "required": ["source", "destination"]
            }
            """),
        new(
            AgentToolNames.BatchCreateDirectories,
            "Creates several folders in one call (one step and one confirmation card). For a series of similar operations use this tool instead of repeated create_directory calls. Maximum 500 operations. Supports conflict (error/skip/overwrite/rename) and dry_run.",
            """
            {
              "type": "object",
              "properties": {
                "operations": {
                  "type": "array",
                  "description": "List of folders to create.",
                  "items": {
                    "type": "object",
                    "properties": {
                      "path": { "type": "string", "description": "Path to the folder to create (including missing parents)." }
                    },
                    "required": ["path"]
                  }
                },
                "conflict": { "type": "string", "enum": ["error", "skip", "overwrite", "rename"], "description": "Behavior when the folder already exists: error (default), skip, overwrite (keep existing) or rename (create with a unique name). If the path is occupied by a file, creation still fails except with rename." },
                "dry_run": { "type": "boolean", "description": "Only validate paths and show a plan with conflicts without creating anything (default false)." }
              },
              "required": ["operations"]
            }
            """),
        new(
            AgentToolNames.BatchCopyFiles,
            "Copies several files in one call (one step and one confirmation card). For a series of similar copies use this tool instead of repeated copy_file calls. Maximum 500 operations. Supports conflict (error/skip/overwrite/rename) and dry_run.",
            """
            {
              "type": "object",
              "properties": {
                "operations": {
                  "type": "array",
                  "description": "List of copy operations.",
                  "items": {
                    "type": "object",
                    "properties": {
                      "source": { "type": "string", "description": "Path to the source file." },
                      "destination": { "type": "string", "description": "Path to the new file. If an existing folder is specified or the path ends with /, the file is placed inside it with its original name." },
                      "overwrite": { "type": "boolean", "description": "Overwrite an existing destination file (equivalent to conflict=overwrite for this operation)." }
                    },
                    "required": ["source", "destination"]
                  }
                },
                "conflict": { "type": "string", "enum": ["error", "skip", "overwrite", "rename"], "description": "Behavior when the destination file exists: error (default), skip, overwrite or rename." },
                "dry_run": { "type": "boolean", "description": "Only validate paths and show a plan with conflicts without copying anything (default false)." }
              },
              "required": ["operations"]
            }
            """),
        new(
            AgentToolNames.BatchMoveFiles,
            "Moves or renames several files and folders in one call (one step and one confirmation card). For a series of similar moves use this tool instead of repeated move_file calls. Maximum 500 operations. Supports conflict (error/skip/overwrite/rename) and dry_run.",
            """
            {
              "type": "object",
              "properties": {
                "operations": {
                  "type": "array",
                  "description": "List of move/rename operations.",
                  "items": {
                    "type": "object",
                    "properties": {
                      "source": { "type": "string", "description": "Source file or folder path." },
                      "destination": { "type": "string", "description": "New file or folder path. For a file, an existing folder or a path ending with / can be specified — the file is placed inside it with its original name." },
                      "overwrite": { "type": "boolean", "description": "Overwrite an existing destination file (equivalent to conflict=overwrite for this operation)." }
                    },
                    "required": ["source", "destination"]
                  }
                },
                "conflict": { "type": "string", "enum": ["error", "skip", "overwrite", "rename"], "description": "Behavior when the destination path exists: error (default), skip, overwrite (files only) or rename." },
                "dry_run": { "type": "boolean", "description": "Only validate paths and show a plan with conflicts without moving anything (default false)." }
              },
              "required": ["operations"]
            }
            """),
        new(
            AgentToolNames.BatchDeleteFiles,
            "Deletes several files in one call (one step and one confirmation card). For a series of similar deletions use this tool instead of repeated delete_file calls. Maximum 500 operations. Supports skip_missing and dry_run.",
            """
            {
              "type": "object",
              "properties": {
                "operations": {
                  "type": "array",
                  "description": "List of files to delete.",
                  "items": {
                    "type": "object",
                    "properties": {
                      "path": { "type": "string", "description": "Path to the file to delete." }
                    },
                    "required": ["path"]
                  }
                },
                "skip_missing": { "type": "boolean", "description": "Skip missing files instead of failing (default false)." },
                "dry_run": { "type": "boolean", "description": "Only validate paths and show a plan without deleting anything (default false)." }
              },
              "required": ["operations"]
            }
            """),
        new(
            AgentToolNames.ListArchive,
            "Lists files and their sizes inside a .zip or .7z archive without extracting it.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Path to the .zip or .7z archive." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.ExtractArchive,
            "Extracts a .zip or .7z archive into a target folder with protection against escaping it.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Path to the .zip or .7z archive." },
                "destination": { "type": "string", "description": "Folder to extract into. If omitted, the folder next to the archive." },
                "overwrite": { "type": "boolean", "description": "Overwrite existing files." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.BatchExtractArchive,
            "Extracts a series of .zip and .7z archives in one call into a target folder with Zip Slip protection. Supports source_dir and/or an explicit archives list, flatten, strip_single_root, conflict (skip/overwrite/rename/error) and dry_run. Maximum 200 archives and 2 GB total.",
            """
            {
              "type": "object",
              "properties": {
                "source_dir": { "type": "string", "description": "Folder with .zip and .7z archives. If specified together with archives, the lists are combined." },
                "archives": {
                  "type": "array",
                  "items": { "type": "string" },
                  "description": "Explicit list of .zip and .7z archive paths."
                },
                "pattern": { "type": "string", "description": "File mask for selecting files in source_dir; by default all .zip and .7z files are selected." },
                "destination": { "type": "string", "description": "Target destination folder. Created if needed only inside allowed directories." },
                "flatten": { "type": "boolean", "description": "Extract all files flat into destination without preserving the internal structure (default false)." },
                "strip_single_root": { "type": "boolean", "description": "If the archive contains a single root folder and flatten=false, strip it (default true). If there are several root folders or files in the root, do not strip." },
                "conflict": { "type": "string", "enum": ["skip", "overwrite", "rename", "error"], "description": "Behavior when names collide in destination: skip (default), overwrite, rename or error." },
                "dry_run": { "type": "boolean", "description": "Only analyze archives and show a plan with conflicts without writing anything (default false)." }
              },
              "required": ["destination"]
            }
            """),
        new(
            AgentToolNames.CreateArchive,
            "Packs the specified files or folders into a .zip archive.",
            """
            {
              "type": "object",
              "properties": {
                "archive": { "type": "string", "description": "Path to the .zip archive to create." },
                "sources": {
                  "type": "array",
                  "items": { "type": "string" },
                  "description": "Files or folders to pack."
                },
                "overwrite": { "type": "boolean", "description": "Overwrite an existing archive." }
              },
              "required": ["archive", "sources"]
            }
            """),
        new(
            AgentToolNames.ReadImage,
            "Reads a local image (PNG, JPEG, WebP, GIF) from an allowed directory and passes it to the model for analysis.",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Path to the image file." }
              },
              "required": ["path"]
            }
            """),
        new(
            AgentToolNames.FindFiles,
            "Recursively searches for files and folders in an allowed directory by name or glob mask, respecting exclusions.",
            """
            {
              "type": "object",
              "properties": {
                "pattern": { "type": "string", "description": "Name, substring or glob mask, e.g. *.cs, **/*Settings*, *.json." },
                "path": { "type": "string", "description": "Directory to search. If omitted, the first allowed directory." },
                "kind": { "type": "string", "enum": ["all", "files", "directories"], "description": "What to search for: all, files or directories." },
                "max_results": { "type": "integer", "description": "Maximum results (default 100, up to 500)." }
              },
              "required": ["pattern"]
            }
            """),
        new(
            AgentToolNames.RunCommand,
            "Runs a console command in an allowed working directory and returns exit_code, stdout and stderr.",
            """
            {
              "type": "object",
              "properties": {
                "command": { "type": "string", "description": "Command to run in cmd.exe /c." },
                "working_directory": { "type": "string", "description": "Working directory from the list of allowed folders. If omitted, the first allowed directory." }
              },
              "required": ["command"]
            }
            """),
        new(
            AgentToolNames.FetchUrl,
            "Fetches a web page via HTTP GET and returns readable text (HTML is stripped of scripts, styles and tags).",
            """
            {
              "type": "object",
              "properties": {
                "url": { "type": "string", "description": "Absolute http:// or https:// URL." },
                "max_chars": { "type": "integer", "description": "Maximum text length (default 12000)." }
              },
              "required": ["url"]
            }
            """),
        new(
            AgentToolNames.WebSearch,
            "Searches the internet via the public DuckDuckGo HTML interface and returns titles, URLs and snippets.",
            """
            {
              "type": "object",
              "properties": {
                "query": { "type": "string", "description": "Search query." },
                "max_results": { "type": "integer", "description": "Number of results (1–8, default 6)." }
              },
              "required": ["query"]
            }
            """),
        new(
            AgentToolNames.ReadClipboard,
            "Reads text from the system clipboard.",
            """
            {
              "type": "object",
              "properties": {}
            }
            """),
        new(
            AgentToolNames.WriteClipboard,
            "Writes text to the system clipboard.",
            """
            {
              "type": "object",
              "properties": {
                "text": { "type": "string", "description": "Text to write to the clipboard." }
              },
              "required": ["text"]
            }
            """),
        new(
            AgentToolNames.ScreenshotWindow,
            "Captures the specified window as PNG and saves the file to the application temp folder. Returns the file path and metadata (image size, window title, process). The image is not attached to the model automatically — call read_image with the returned path to view it.",
            """
            {
              "type": "object",
              "properties": {
                "window": { "type": "string", "description": "Window title or process name (a part is enough, case-insensitive), e.g. index.html, Notepad or chrome." },
                "process": { "type": "string", "description": "Optional exact process name filter, e.g. chrome or msedge.exe." },
                "max_width": { "type": "integer", "description": "Maximum image width (64–1920, default 1920)." },
                "max_height": { "type": "integer", "description": "Maximum image height (64–1080, default 1080)." }
              },
              "required": ["window"]
            }
            """),
        new(
            AgentToolNames.ScreenshotScreen,
            "Captures the whole primary screen as PNG and saves the file to the application temp folder. Returns the file path and metadata (image size). The image is not attached to the model automatically — call read_image with the returned path to view it.",
            """
            {
              "type": "object",
              "properties": {
                "max_width": { "type": "integer", "description": "Maximum image width (64–1920, default 1920)." },
                "max_height": { "type": "integer", "description": "Maximum image height (64–1080, default 1080)." }
              }
            }
            """)
    };

    private static readonly IReadOnlyList<ChatToolDefinition> RussianDefinitions =
        BuildDefinitions(RussianBaseDefinitions, RussianDescriptionHint);

    private static readonly IReadOnlyList<ChatToolDefinition> EnglishDefinitions =
        BuildDefinitions(EnglishBaseDefinitions, EnglishDescriptionHint);

    public static IReadOnlyList<ChatToolDefinition> Definitions =>
        Loc.CurrentCode == Loc.RussianCode ? RussianDefinitions : EnglishDefinitions;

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
        new("screen", "tool.category.screen", new[] { AgentToolNames.ScreenshotWindow, AgentToolNames.ScreenshotScreen }),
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
            AgentToolNames.WriteClipboard,
            AgentToolNames.ScreenshotWindow,
            AgentToolNames.ScreenshotScreen
        };
        return AgentToolNames.All.Where(id => !excluded.Contains(id)).ToList();
    }

    private static IReadOnlyList<ChatToolDefinition> BuildDefinitions(
        IReadOnlyList<ChatToolDefinition> baseDefinitions,
        string descriptionHint)
    {
        var result = new List<ChatToolDefinition>(baseDefinitions.Count);
        foreach (var definition in baseDefinitions)
        {
            result.Add(definition with { ParametersSchema = AddDescriptionField(definition.ParametersSchema, descriptionHint) });
        }

        return result;
    }

    private static string AddDescriptionField(string schema, string descriptionHint)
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
                    ["description"] = descriptionHint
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

        var isEnglish = Loc.CurrentCode != Loc.RussianCode;
        var builder = new StringBuilder();
        void Add(string russian, string english) => builder.AppendLine(isEnglish ? english : russian);

        Add("## Режим агента", "## Agent mode");
        Add("Ты работаешь в агентском режиме и можешь использовать инструменты для работы с файлами.",
            "You are running in agent mode and can use tools to work with files.");
        Add("- Используй инструменты только в пределах разрешённых директорий.",
            "- Use tools only within allowed directories.");
        Add("- Перед изменением файла прочитай его и вноси минимальные точные правки.",
            "- Before modifying a file, read it and make minimal, precise edits.");
        Add("- Если инструмент вернул ошибку или пользователь отклонил действие, учти это и продолжи решение.",
            "- If a tool returns an error or the user rejects an action, take it into account and continue solving the task.");
        Add("- Не выдумывай содержимое файлов: проверяй его через read_file и search_text.",
            "- Do not invent file contents: verify them with read_file and search_text.");
        Add("- В каждый вызов инструмента добавляй необязательное строковое поле description — краткое описание действия в 2–5 словах на языке пользователя (например, «Проверка сетевых интерфейсов»); оно показывается в заголовке карточки шага.",
            "- Add the optional string field description to every tool call — a short 2–5 word description of the action in English, matching the app interface language (for example, \"Check network interfaces\"); it is shown in the step card header. Always write this description in English.");
        if (Has(AgentToolNames.ReadImage, AgentToolNames.ListArchive, AgentToolNames.ExtractArchive, AgentToolNames.CreateArchive))
            Add("- Для изображений используй read_image, для архивов — list_archive, extract_archive и create_archive (.zip и .7z поддерживаются для чтения и распаковки; create_archive создаёт .zip).",
                "- For images use read_image; for archives use list_archive, extract_archive and create_archive (.zip and .7z are supported for reading and extraction; create_archive creates .zip).");
        if (Has(AgentToolNames.BatchExtractArchive))
        {
            Add("- Для серии архивов (.zip и .7z) используй batch_extract_archive (один вызов на много архивов), а не вызывай extract_archive по одному.",
                "- For a series of archives (.zip and .7z) use batch_extract_archive (one call for many archives) instead of calling extract_archive one by one.");
            Add("  В batch_extract_archive: flatten=true извлекает файлы плоско в destination; strip_single_root=true (по умолчанию при flatten=false) срезает единственную корневую папку архива; conflict задаёт поведение при совпадении имён (skip/overwrite/rename/error); dry_run=true только анализирует и показывает план.",
                "  In batch_extract_archive: flatten=true extracts files flat into destination; strip_single_root=true (default when flatten=false) strips a single root folder of the archive; conflict sets the behavior on name collisions (skip/overwrite/rename/error); dry_run=true only analyzes and shows the plan.");
        }
        if (Has(AgentToolNames.BatchMoveFiles, AgentToolNames.BatchCopyFiles, AgentToolNames.BatchDeleteFiles, AgentToolNames.BatchCreateDirectories))
        {
            Add("- Для серии однотипных файловых операций используй batch_move_files, batch_copy_files, batch_delete_files и batch_create_directories (один вызов на много операций), а не вызывай move_file/copy_file/delete_file/create_directory по одному.",
                "- For a series of similar file operations use batch_move_files, batch_copy_files, batch_delete_files and batch_create_directories (one call for many operations) instead of calling move_file/copy_file/delete_file/create_directory one by one.");
            Add("  В них operations — массив операций; conflict задаёт поведение при совпадении имён (error/skip/overwrite/rename, по умолчанию error); dry_run=true только проверяет и показывает план; в batch_delete_files skip_missing=true пропускает отсутствующие файлы. Для move/copy в destination можно указать существующую папку или путь с / на конце — файл будет помещён внутрь неё с исходным именем. Максимум 500 операций за вызов.",
                "  In them operations is an array of operations; conflict sets the behavior on name collisions (error/skip/overwrite/rename, default error); dry_run=true only validates and shows the plan; in batch_delete_files skip_missing=true skips missing files. For move/copy, destination can be an existing folder or a path ending with / — the file is placed inside it with its original name. Maximum 500 operations per call.");
        }
        if (Has(AgentToolNames.DeleteDirectory, AgentToolNames.CopyDirectory, AgentToolNames.MoveDirectory))
        {
            Add("- Для папок используй delete_directory (recursive=true для непустой папки; корневую разрешённую папку удалить нельзя), copy_directory и move_directory. Корневую разрешённую папку нельзя удалить или переместить.",
                "- For folders use delete_directory (recursive=true for a non-empty folder; the root allowed folder cannot be deleted), copy_directory and move_directory. The root allowed folder cannot be deleted or moved.");
        }
        if (Has(AgentToolNames.FindFiles, AgentToolNames.SearchText))
            Add("- Для поиска файлов используй find_files, для точного поиска по коду — search_text (с use_regex при необходимости).",
                "- Use find_files to search for files and search_text for exact code search (with use_regex when needed).");
        if (Has(AgentToolNames.WebSearch, AgentToolNames.FetchUrl, AgentToolNames.RunCommand, AgentToolNames.ReadClipboard, AgentToolNames.WriteClipboard))
            Add("- Для документации используй web_search и fetch_url, для команд — run_command, для обмена текстом — read_clipboard и write_clipboard.",
                "- Use web_search and fetch_url for documentation, run_command for commands, and read_clipboard and write_clipboard for text exchange.");
        if (Has(AgentToolNames.ScreenshotWindow, AgentToolNames.ScreenshotScreen))
        {
            Add($"- Чтобы визуально проверить результат работы (например, как выглядит созданная HTML-страница или GUI-программа), снимай окно через screenshot_window (по части заголовка или имени процесса) или весь экран через screenshot_screen. Инструмент сохраняет PNG во временную папку и возвращает путь и метаданные; изображение не прикладывается автоматически — чтобы его увидеть, вызови read_image с этим путём. За один ответ можно сделать не более {AgentToolExecutor.MaxScreenshotsPerResponse} снимков.",
                $"- To visually verify the result of your work (for example, how a generated HTML page or GUI app looks), capture a window with screenshot_window (by part of the title or process name) or the whole screen with screenshot_screen. The tool saves a PNG to the temp folder and returns the path and metadata; the image is not attached automatically — call read_image with that path to view it. No more than {AgentToolExecutor.MaxScreenshotsPerResponse} screenshots can be taken per response.");
        }
        if (enabled is not null)
            Add("- В этом чате доступны только инструменты из переданного списка; не вызывай отключённые инструменты.",
                "- Only the tools from the provided list are available in this chat; do not call disabled tools.");
        builder.AppendLine();
        Add("## Доступные навыки", "## Available skills");
        Add("Полную инструкцию навыка можно загрузить инструментом read_skill по его id.",
            "The full instructions of a skill can be loaded with the read_skill tool by its id.");

        if (skills.Count == 0)
        {
            Add("- Навыки в этом чате не подключены.", "- No skills are enabled in this chat.");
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
            AgentToolNames.ScreenshotWindow => Loc.T("tool.title.screenshot_window"),
            AgentToolNames.ScreenshotScreen => Loc.T("tool.title.screenshot_screen"),
            _ => toolName
        };
    }
}
