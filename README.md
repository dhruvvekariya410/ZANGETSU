<div align="center">

# ZANGETSU

**An autonomous personal AI assistant with real-time voice, live screen vision, 3D sword cockpit, and desktop control**

[![Licence: MIT](https://img.shields.io/badge/licence-MIT-blue)](LICENSE)
![Linux X11 (Zorin OS)](https://img.shields.io/badge/Linux-Zorin%20OS%20(X11)-15A6F0)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)

![ZANGETSU — BANKAI (Tensa Zangetsu) Active Cockpit](docs/images/zangetsu-bankai.png)

</div>

**ZANGETSU** is a lightweight desktop AI assistant built with **.NET 10** and **Python GTK3/WebKit2GTK** on Linux (Zorin OS / X11) plus a native **WinForms + WebView2** desktop app on Windows 10/11 — sharing the exact same cockpit UI. It combines real-time native-audio voice (Gemini Live), screen understanding (fast JPEG Vision + AT-SPI / UI Automation accessibility with `[y, x]` coordinates), multi-step desktop control, persistent memory, creator planning, and a fluid Material-3 dark cockpit featuring interactive 3D `.glb` swords.

## Cockpit Modes

| Sealed · Ep. 1 | SHIKAI · Zangetsu (Standby) | BANKAI · Tensa Zangetsu (Active) |
|---|---|---|
| ![ZANGETSU Sealed Mode](docs/images/zangetsu-sealed.png) | ![ZANGETSU SHIKAI Mode](docs/images/zangetsu-shikai.png) | ![ZANGETSU BANKAI Mode](docs/images/zangetsu-bankai.png) |

- **SHIKAI (Standby — Safe Start):** Chat, real-time voice, screen viewing, memory, tasks, and reminders stay active while clicks, typing, hotkeys, and window actions remain paused.
- **BANKAI (Active):** Full Observe → Plan → Act → Verify loop (up to 8 chained steps) with parallel JPEG + AT-SPI / UIA control lookup (`@ [y, x]` normalized coordinates and non-password field values), left/double/right clicking, shortcut-first desktop control, and safety guards (password managers/fields, own-window exclusion, `ctrl+alt` / ZANGETSU hotkey block, approval on terminal/chat/mail Enter, and double-`Esc` kill switch).
- **One-way Voice Activation:** You can say *"Unleash Bankai"* (or *"Go Bankai"*) to activate `BANKAI` directly, while ZANGETSU can never return to `SHIKAI` on its own.

## What's New on `zorin-fix`

- **Fluid Material-3 2-Column Cockpit:** 1:1 square 3D sword showcase on the left (`Sealed | Shikai | Bankai`), full-height chat & live voice stream on the right, and a slide-over **Tools** drawer for tasks, memory, AI keys, action ledger, and desktop settings.
- **Native Windows Desktop App (`ZangetsuApp.exe`):** WinForms + WebView2 host rendering the exact same UI, microphone loopback permission, single-instance focus, clean shutdown on close, and automatic Edge/Chrome `--app` fallback.
- **Bulletproof Shutdown on Window Close:** Closing the window immediately terminates voice/mic/speaker playback, WebKit/WebView2 audio, `ZangetsuCore`, bridge, and helper processes (even for reopened windows or browser `--app` fallback), while minimizing keeps voice active.
- **Faster Parallel Vision & Smarter Tapping:** Runs screen JPEG capture and AT-SPI/UIA tree walks concurrently, prunes invisible branches while digging deeper into Chromium/Electron/Spotify trees, attaches normalized `[y, x]` coordinates and non-password input values, adds Windows real JPEG vision + `AutoVerify` + `ClickAt` parity, and supports left/double/right clicking.
- **3D `.glb` Swords + Retreat Sword (`Ctrl+B`):** Animated existing cloth/chain shaders with zero duplicate meshes, plus 1-click **Retreat Sword** to collapse the sword panel to `0px` and pause WebGL rendering (~0% idle GPU).
- **Smart Voice & Audio Pipeline:** Gemini Live native-audio with ordered send queue (`Channel<JsonNode>`), 1.4 s pre-roll buffer, 18 s follow-up window, 10 s turn-stall watchdog, **Earphones / Speaker** toggle, and automatic cleanup of stale `module-echo-cancel` virtual mics.

## Quick Install & Update (Zorin OS / Ubuntu X11)

```bash
git clone -b zorin-fix https://github.com/dhruvvekariya410/ZANGETSU.git ~/ZANGETSU
cd ~/ZANGETSU && ./scripts/update-and-verify.sh && zangetsu
```

To update an existing installation:

```bash
pkill -f "[Z]angetsuCore" || true
pkill -f "[z]angetsu-cli ui" || true
pkill -f "[z]angetsu-app.py" || true
pkill -f "[z]angetsu-killswitch.py" || true
cd ~/ZANGETSU && ./scripts/update-and-verify.sh && zangetsu
```

## Windows Installation

Everything installs directly from **PowerShell** — no manual browser downloads needed.

### One-Command Terminal Install (Windows 10 / 11)

Open **PowerShell** and paste this:

```powershell
# Downloads and runs scripts/install-windows.ps1 — installs every component listed below, builds ZangetsuApp.exe, creates shortcuts, and launches ZANGETSU.
$ErrorActionPreference = "Stop"
# Prerequisites installed automatically if missing:
#   Git                   -> https://git-scm.com/download/win (winget: Git.Git)
#   .NET 10 SDK           -> https://dotnet.microsoft.com/en-us/download/dotnet/10.0 (winget: Microsoft.DotNet.SDK.10 / https://dot.net/v1/dotnet-install.ps1)
#   Edge WebView2 Runtime -> https://go.microsoft.com/fwlink/p/?LinkId=2124703 (winget: Microsoft.EdgeWebView2Runtime)
#   FFmpeg (optional)     -> https://www.gyan.dev/ffmpeg/builds/ (winget: Gyan.FFmpeg.Essentials)
#   ZANGETSU Repo         -> https://github.com/dhruvvekariya410/ZANGETSU.git (branch: zorin-fix)
#   Silero VAD Model      -> https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx
#   GTCRN Denoiser Model  -> https://github.com/k2-fsa/sherpa-onnx/releases/download/speech-enhancement-models/gtcrn_simple.onnx
#   Sherpa-ONNX Wake Word -> https://github.com/k2-fsa/sherpa-onnx/releases/download/kws-models/sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01.tar.bz2
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { winget install --id Git.Git -e --accept-package-agreements --accept-source-agreements }
$env:Path = [Environment]::GetEnvironmentVariable("Path","Machine") + ";" + [Environment]::GetEnvironmentVariable("Path","User")
if (Test-Path "$HOME\ZANGETSU\.git") { git -C "$HOME\ZANGETSU" pull --ff-only origin zorin-fix } else { git clone -b zorin-fix https://github.com/dhruvvekariya410/ZANGETSU.git "$HOME\ZANGETSU" }
powershell -NoProfile -ExecutionPolicy Bypass -File "$HOME\ZANGETSU\scripts\install-windows.ps1"
```

### Component Links (Installed Automatically)

| Component | Winget ID | Official Link |
|---|---|---|
| Git for Windows | `Git.Git` | https://git-scm.com/download/win |
| .NET 10 SDK | `Microsoft.DotNet.SDK.10` | https://dotnet.microsoft.com/en-us/download/dotnet/10.0 |
| Microsoft Edge WebView2 Runtime | `Microsoft.EdgeWebView2Runtime` | https://go.microsoft.com/fwlink/p/?LinkId=2124703 |
| FFmpeg Essentials *(optional, media tools)* | `Gyan.FFmpeg.Essentials` | https://www.gyan.dev/ffmpeg/builds/ |
| ZANGETSU Repository (`zorin-fix`) | — | https://github.com/dhruvvekariya410/ZANGETSU.git |
| Silero VAD ONNX | — | https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx |
| GTCRN Denoiser ONNX | — | https://github.com/k2-fsa/sherpa-onnx/releases/download/speech-enhancement-models/gtcrn_simple.onnx |
| Sherpa-ONNX Wake-Word (`"Zangetsu"`) | — | https://github.com/k2-fsa/sherpa-onnx/releases/download/kws-models/sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01.tar.bz2 |

To update or relaunch later on Windows:
- Double-click the **ZANGETSU** Desktop / Start Menu shortcut, or run `zangetsu` in PowerShell/CMD.
- To update, re-run the same one-command block above (your `data/` folder is preserved).

## Global Hotkeys (Linux X11)

| Shortcut | Action |
|---|---|
| `Super+Alt+O` | Open / focus ZANGETSU (preserves current mode) |
| `Super+Alt+Z` | Start listening |
| `Super+Alt+C` | Toggle `SHIKAI` ↔ `BANKAI` |
| `Super+Alt+X` | Look at screen |
| `Ctrl+B` (in-app) | Retreat / Summon 3D sword |
| Double-tap `Esc` | Emergency stop (returns to `SHIKAI`) |

## Supported AI Providers

Configure in **Tools → AI & Keys** (keys stay encrypted locally):
- **Google Gemini** (chat, vision, and Gemini Live real-time voice — free tier available)
- **OpenAI**, **Anthropic (Claude)**, **OpenRouter**, **Groq**, or any OpenAI-compatible local/custom endpoint

## Privacy & Safety

Your memory, tasks, ledger, and keys stay on your machine. Every action passes through `Guardian` and is recorded in a hash-chained action ledger. Password managers, password fields, `ctrl+alt` system combinations, and ZANGETSU's own visible window are always protected.

## Build & Test

```bash
./run.sh --build-only
dotnet test tests/Zangetsu.Tests/Zangetsu.Tests.csproj
```

More docs: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) · [docs/SECURITY.md](docs/SECURITY.md) · [docs/INTEGRATIONS.md](docs/INTEGRATIONS.md)

## Licence

MIT — see [LICENSE](LICENSE) and [docs/THIRD_PARTY_LICENSES.md](docs/THIRD_PARTY_LICENSES.md).
