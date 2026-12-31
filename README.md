# YuriAI

AI agent built with **.NET / Avalonia UI** for **RouterAI** and any OpenAI-compatible APIs.

## About

* Minimalist desktop interface.
* Chat mode with streaming, reasoning and multimodal attachments.
* Controlled agent mode with safety policies and confirmation prompts.

### Key features

* **API integration** — tailored for RouterAI provider routing, streaming responses, reasoning (`Reasoning`) and multimodal attachments (text and images).
* **Controlled agent mode** — file operations, archive handling, web access and terminal commands with pluggable **Skills**, configurable permissions and action confirmation.
* **Batch file operations** — move, copy, delete and create directories in batches (up to 500 operations per call), plus batch archive extraction with flatten/strip-root modes and conflict handling.
* **Safety controls** — allowed working directories, include/exclude path filters, per-tool confirmation policy (Manual / Autopilot), configurable tool-step limit and loop protection.
* **Localization** — English and Russian UI, switchable in settings.
* **Local storage** — all settings, chats and attachments are stored in `%APPDATA%\Yuri\YuriAI\`.

## Requirements

* Windows 10 / 11
* [.NET SDK](https://dotnet.microsoft.com/download) (10.0 or higher) — required to build from source

After launching, open **Settings**, set the API endpoint URL (default `https://routerai.ru/api/v1`) and your API key.

## Standalone executable

The `SingleFile` publish profile builds a single `Yuri.exe` (self-contained, no separate .NET installation required):

```powershell
dotnet publish Yuri/Yuri.csproj -p:PublishProfile=SingleFile
```

Output: `Yuri/bin/Release/net10.0/publish/win-x86-singlefile/Yuri.exe` (~44 MB, Windows x86/x64).

## Icon

Place a square image at `Yuri/Assets/icon.png` (e.g. 512×512) and rebuild — it becomes the window icon, taskbar icon and the `Yuri.exe` icon.

## Screenshots

![1](Yuri/readme/1.png)
![2](Yuri/readme/2.png)
![3](Yuri/readme/3.png)
![4](Yuri/readme/4.png)
![5](Yuri/readme/5.png)
![6](Yuri/readme/6.png)
![7](Yuri/readme/7.png)

## Documentation

Full user guide (Russian): [`Yuri/doc.md`](Yuri/doc.md)


