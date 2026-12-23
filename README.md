<div align="center">

# ZANGETSU

**A personal AI assistant for Windows that you talk to or type to**

[![Release](https://img.shields.io/github/v/release/techgptoffical/ZANGETSU)](https://github.com/techgptoffical/ITACHI/releases/latest)
[![Build](https://github.com/techgptoffical/ITACHI/actions/workflows/build.yml/badge.svg)](https://github.com/techgptoffical/ITACHI/actions/workflows/build.yml)
[![Licence: MIT](https://img.shields.io/badge/licence-MIT-blue)](LICENSE)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)

### [Download the installer](https://github.com/techgptoffical/ITACHI/releases/latest)

![The ZANGETSU cockpit, with demo data](docs/images/cockpit.jpg)

</div>

ZANGETSU plans your day, remembers what you tell it, explains things with pictures, finds and opens files and apps, can press buttons for you, and shows it all in a glass cockpit over your desktop.

**Contents:** [What it does](#what-it-does) · [Install](#install) · [Give it an AI](#give-it-an-ai) · [Use it](#use-it) · [Privacy](#privacy) · [Build it yourself](#build-it-yourself) · [Known limits](#known-limits) · [Contributing](#contributing) · [Licence](#licence)

It is free and open source. You bring your own AI: an online service with your own key, or a model that runs on your graphics card.

> This is an early version made by one person with the help of AI. Expect rough edges.

## What it does

- **Talk or type** in English, Hindi or Hinglish. It can answer to its name, or stay silent until you press a key.
- **Plans your day** around deadlines, and reminds you.
- **Researches and explains** with sources, pictures and a guided tour.
- **Works your PC**: opens apps and files, controls media, and presses buttons in other windows when you ask.
- **Asks first** before anything that can't be undone, keeps a record of every action, and has an emergency stop.
- **Your choice of AI**: Gemini, ChatGPT, Claude, OpenRouter, Groq, any server that speaks the OpenAI format, or a model on your own graphics card.

| Research with its sources | Deep focus, the original eye |
|---|---|
| ![Research window, with demo data](docs/images/research.jpg) | ![Deep focus in gold, with demo data](docs/images/deep-focus.jpg) |

## Install

1. Download `ZANGETSU-Setup-0.9.0.exe` from the [latest release](https://github.com/techgptoffical/ITACHI/releases/latest) and run it. It needs 64-bit Windows 11, or Windows 10 version 2004 or newer, about 300 MB, and no administrator rights.
2. Windows may say **"Windows protected your PC"**, because the installer isn't signed with a paid certificate. Compare the file's SHA-256 with the one in `SHA256.txt` on the same page, then choose *More info*, *Run anyway*. If they differ, don't run it.

   ```powershell
   Get-FileHash .\ZANGETSU-Setup-0.9.0.exe
   ```
3. ZANGETSU opens, and its first page asks for an AI key.

   ![The first page of the settings](docs/images/first-steps.jpg)

To remove it: Windows Settings, Apps, ZANGETSU. Your data is kept unless you tick the box.

## Give it an AI

You need one of these. All are set under **Settings, AI**; type `settings` to ZANGETSU to open it.

| Service | Where to get a key | Cost |
|---|---|---|
| Google Gemini | https://aistudio.google.com/apikey | has a free tier; also gives ZANGETSU its natural voice |
| OpenAI (ChatGPT) | https://platform.openai.com/api-keys | paid by use |
| Anthropic (Claude) | https://platform.claude.com/settings/keys | paid by use |
| OpenRouter | https://openrouter.ai/settings/keys | some models are free |
| Groq | https://console.groq.com/keys | has a free tier |
| Another address | anything that speaks the OpenAI format, such as Ollama or LM Studio | your own |

Paste the key and press Enter. ZANGETSU checks it, picks a model, and you can choose another one. Keys are encrypted for your Windows account and are sent only to the service they belong to. **Never show a key in a video or a screenshot, and never put one in the source code.**

Without the internet: **Settings, Offline** downloads a voice, speech recognition and an AI model. The last two need an NVIDIA card and the free [Microsoft Visual C++ runtime](https://aka.ms/vs/17/release/vc_redist.x64.exe); that page tells you if yours is missing.

## Use it

| Press | To |
|---|---|
| `Ctrl+Alt+V` | talk; press again to stop |
| `Ctrl+Alt+Space` | type (`Ctrl+Alt+I` if another program uses that) |
| `Ctrl+Alt+H` | open or close the cockpit |
| `Ctrl+Alt+X` | dismiss everything and stop speaking |
| `Ctrl+Alt+Y` / `N` | yes or no when it asks for permission |
| `Ctrl+Alt+End` | emergency stop, until you type `resume` |

Things to try: "what's my plan today", "add a task: edit the video by Friday", "explain black holes visually", "open Notepad", "find my invoice", "remember that I film on Sundays". English, Hindi and Hinglish work.

## Privacy

Your memory, tasks and keys stay on your PC, in `%LOCALAPPDATA%\Zangetsu`. What you ask goes to the AI service you chose. Mail, memory and earlier chats are kept from an online AI unless you allow it. There is no account and no tracking. The full list is in [docs/SECURITY.md](docs/SECURITY.md).

## Build it yourself

You need Windows 10 or 11, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and [Git for Windows](https://git-scm.com/download/win). In Git Bash:

```bash
git clone https://github.com/techgptoffical/ITACHI.git
cd ZANGETSU
bash scripts/get-models.sh small   # three small voice models, about 20 MB
./run.sh                           # builds and starts ZANGETSU
./test.sh                          # runs the tests
```

A copy built this way keeps its data in its own `data` folder. To make the installer, in PowerShell 7:

```powershell
./scripts/package.ps1
```

How it is put together: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md). Connecting Google, GitHub or a phone: [docs/INTEGRATIONS.md](docs/INTEGRATIONS.md).

## Known limits

- Developed and tested on one Windows 11 PC. Windows 10 is supported by the code but has not been tested on a real one yet; reports are welcome.
- The offline AI and hearing need an NVIDIA card. AMD and Intel cards aren't supported for those.
- The small and medium offline models are offered but have had no real testing; the large one has.
- Pressing buttons in other apps works best in ordinary Windows apps and sometimes misses.
- FFmpeg is needed for cutting silence and making subtitles, and isn't included.

## Contributing

Bug reports, ideas and pull requests are welcome. Start with [CONTRIBUTING.md](CONTRIBUTING.md). Report a security problem [privately](.github/SECURITY.md), not in an issue. Changes are listed in [CHANGELOG.md](CHANGELOG.md).

## Licence

The code is under the [MIT licence](LICENSE). Other people's work inside it is listed in [docs/THIRD_PARTY_LICENSES.md](docs/THIRD_PARTY_LICENSES.md). The name and the eye design refer to an existing character and are **not** covered by the MIT licence; read [NOTICE.md](NOTICE.md) before you reuse them. An original eye design, which the MIT licence does cover, can be chosen in Settings under Behaviour.
