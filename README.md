# Yuri AI

**Yuri** is a local desktop AI assistant for Windows built with **.NET 10** and **Avalonia UI**. It works with **RouterAI** and any OpenAI-compatible API, offering a clean chat experience alongside a controlled agent mode that can read and edit files, handle archives, browse the web and run terminal commands — all under your permission.

## Contents

- [Features](#features)
- [Screenshots](#screenshots)
- [Requirements](#requirements)
- [Getting started](#getting-started)
- [First-time configuration](#first-time-configuration)
- [Agent mode and tools](#agent-mode-and-tools)
- [Skills](#skills)
- [Safety notes](#safety-notes)
- [Data storage](#data-storage)
- [Building from source](#building-from-source)
- [Project structure](#project-structure)
- [Documentation](#documentation)

## Features

### Chat

- Minimalist desktop interface with English and Russian localization.
- Streaming responses over OpenAI-compatible SSE (`/chat/completions`).
- Multiple model profiles with provider routing (`order`, `only`, `ignore`, fallback, country) and quick switching from the top bar.
- Reasoning display for providers that expose `reasoning_content`, `reasoning` or `reasoning_details`.
- Multimodal attachments: images (PNG, JPEG, WebP, GIF) and text/code files, via file picker, drag-and-drop or clipboard paste.
- Markdown rendering with code blocks (language labels and copy buttons), tables and clickable links.
- Chat history with pinning, date grouping, full-text search, branching, message editing and deletion.
- File and folder mentions through `@`, with automatic context injection for small text files.
- Context usage indicator with approximate token estimation.

### Agent mode

- **Chat / Agent** toggle per chat — tools and skills are only available in Agent mode.
- **31 built-in tools** for file operations, directories, archives, terminal, web access, clipboard and screenshots.
- **Batch operations** — up to 500 file/directory operations per call and batch archive extraction up to 200 archives.
- **Confirmation policies** — Manual (per-tool confirmation, safe reads allowed by default) and Autopilot (everything runs automatically except `run_command` by default).
- **File change tracking** — snapshots are taken before modifying operations; review the tree of pending changes in the right sidebar and accept or roll back individual files, folders or everything at once.
- **Per-chat context** — extra directories, files, exclusions, skills and a local tool subset per chat.
- **Skills** — Markdown instructions the model can load on demand.
- **Loop protection** — configurable tool-step limit (5–200, default 20) and automatic stop after 3 identical consecutive calls.
- **Visual verification** — `screenshot_window` and `screenshot_screen` save a PNG of a window or the primary screen to `%TEMP%\Yuri\YuriAI\screenshots` (downscaled to 1920×1080 max, last 20 files kept) and return the path plus metadata; the model then views the image with `read_image`.

## Screenshots

![Yuri screenshot 1](Yuri/readme/1.png)
![Yuri screenshot 2](Yuri/readme/2.png)
![Yuri screenshot 3](Yuri/readme/3.png)
![Yuri screenshot 4](Yuri/readme/4.png)
![Yuri screenshot 5](Yuri/readme/5.png)
![Yuri screenshot 6](Yuri/readme/6.png)
![Yuri screenshot 7](Yuri/readme/7.png)

## Requirements

| Component | Requirement |
|---|---|
| OS | Windows 10 / 11 |
| Runtime | [.NET SDK 10](https://dotnet.microsoft.com/download) to build from source (or use the standalone executable) |
| API | API key and model ID from RouterAI or any OpenAI-compatible provider |
| Network | Access to the chosen API endpoint; internet access for the agent's web tools |

## Getting started

### Run from source

```powershell
dotnet restore Yuri.slnx
dotnet run --project Yuri\Yuri.csproj
```

Or open `Yuri.slnx` in Visual Studio, set `Yuri` as the startup project and press **F5**.

### Standalone executable

The `SingleFile` publish profile builds a self-contained single `Yuri.exe` that needs no separate .NET installation:

```powershell
dotnet publish Yuri\Yuri.csproj -p:PublishProfile=SingleFile
```

Output: `Yuri/bin/Release/net10.0/publish/win-x86-singlefile/Yuri.exe` (~44 MB, runs on Windows x86/x64).

## First-time configuration

On first launch the app creates `%APPDATA%\Yuri\YuriAI` with default settings, a default chat and built-in skills.

1. Open **Settings** (⚙) → **API & models**.
2. Check the **Base URL** (default: `https://routerai.ru/api/v1`) and enter your **API Key**.
3. Optionally press **Check key** to verify it via `GET /models`.
4. Select or create a model profile and fill in the **Model ID** (for RouterAI: `author/model`).
5. Adjust context limit, temperature, vision support, system prompt and provider routing if needed.
6. Press **Save**.
7. For agent mode, open **Agent & skills**, add at least one allowed working directory and review the confirmation policy.

## Agent mode and tools

Tools are grouped by category and can be enabled globally (defaults for new chats) or per chat:

| Category | Tools |
|---|---|
| Reading & search | `list_files`, `read_file`, `search_text`, `find_files`, `get_file_info`, `read_image` |
| File operations | `write_file`, `edit_file`, `delete_file`, `copy_file`, `move_file`, `batch_copy_files`, `batch_move_files`, `batch_delete_files` |
| Directory operations | `create_directory`, `delete_directory`, `copy_directory`, `move_directory`, `batch_create_directories` |
| Archives | `list_archive`, `extract_archive`, `batch_extract_archive`, `create_archive` |
| Terminal | `run_command` |
| Web | `fetch_url`, `web_search` |
| Clipboard | `read_clipboard`, `write_clipboard` |
| Screenshots | `screenshot_window`, `screenshot_screen` |
| Skills | `read_skill` |

All file access is restricted to allowed working directories with include/exclude path filters. Archives are protected against Zip Slip, and modifying operations create rollback snapshots. Screenshot tools only write to `%TEMP%\Yuri\YuriAI\screenshots`, and `read_image` is additionally allowed to read PNG files from that folder.

## Skills

Skills are plain Markdown files stored in `%APPDATA%\Yuri\YuriAI\Skills\*.md`. The first heading becomes the skill name, and the first paragraph becomes its description. Two built-in skills are created on first run: `project-explorer` and `careful-code-edit`.

Skills are enabled globally in **Settings → Agent & skills** and per chat in **Chat context**. In Agent mode the model sees each skill's ID, name and description, and loads the full instructions with `read_skill` when needed.

```markdown
# Documentation review

Checks README and user documentation for outdated commands and broken links.

## Instructions

1. Read the document with `read_file`.
2. Find outdated commands and broken links.
3. Propose minimal edits and show the diff.
```

## Safety notes

Agent mode is **not a sandbox**. Tools operate on real files and processes:

- `run_command` runs with your user privileges and is only limited by its working directory, not isolated from the system.
- In Manual mode, read-only tools (including `read_clipboard`, `fetch_url` and `web_search`) run without confirmation by default.
- In Autopilot mode, file writes, edits, deletions, archives and clipboard writes run automatically by default; only `run_command` asks for confirmation.
- `fetch_url` can access local and private addresses; `web_search` sends queries to DuckDuckGo.
- `screenshot_window` and `screenshot_screen` capture real window or screen contents, which may include passwords, chats and other private data. Manual mode asks for confirmation by default; autopilot captures without confirmation but is limited to 10 screenshots per assistant response.
- The API key and chat history are stored unencrypted in `%APPDATA%\Yuri\YuriAI`.

For unfamiliar projects, keep Manual mode enabled, review diffs before confirming, and keep your project under version control.

## Data storage

Everything is stored locally under `%APPDATA%\Yuri\YuriAI`:

```text
YuriAI\
├─ Data\
│  ├─ settings.json          # settings, profiles, API key, agent policy
│  ├─ chats\<guid>\          # chat.json + attachments\
│  └─ snapshots\<id>\        # rollback snapshots of file changes
└─ Skills\                   # *.md skill files
```

Legacy data from `yuriai.db` and the old `settings.json` is migrated automatically on startup. To back up or reset, close the app and copy or remove the whole `YuriAI` folder.

## Building from source

```powershell
dotnet restore Yuri.slnx
dotnet build Yuri.slnx -c Release
dotnet publish Yuri\Yuri.csproj -c Release -r win-x64 --self-contained true
```

The application icon is generated automatically from `Yuri/Assets/icon.png` (replace it with a square image, e.g. 512×512, and rebuild to update the window, taskbar and `Yuri.exe` icons).

## Project structure

```text
Yuri\
├─ Program.cs, App.cs             # entry point, theme and migrations
├─ MainWindow*.cs                 # main window, chats, generation, agent loop
├─ Controls\                      # UI controls (chat, markdown, settings, tool steps)
├─ Models\                        # chats, messages, attachments, settings
├─ Services\                      # API transport, attachments, skills, context
│  └─ Agent\                      # tool catalog, executor, snapshots, change tracking
├─ Storage\                       # JSON storage, chat store, legacy migration
├─ Localization\                  # en.json / ru.json
└─ Styles\                        # theme and typography
```

## Documentation

Full user guide (Russian): [`Yuri/doc.md`](Yuri/doc.md)


