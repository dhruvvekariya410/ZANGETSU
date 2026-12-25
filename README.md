<div align="center">

# ZANGETSU

**An autonomous personal AI assistant with real-time voice, live screen vision, 3D sword cockpit, and desktop control**

[![Licence: MIT](https://img.shields.io/badge/licence-MIT-blue)](LICENSE)
![Linux X11 (Zorin OS)](https://img.shields.io/badge/Linux-Zorin%20OS%20(X11)-15A6F0)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)

![ZANGETSU — BANKAI (Tensa Zangetsu) Active Cockpit](docs/images/zangetsu-bankai.png)

</div>

**ZANGETSU** is a lightweight desktop AI assistant built with **.NET 10** and **Python GTK3/WebKit2GTK** (Linux X11 / Zorin OS) with Windows support. It combines real-time native-audio voice (Gemini Live), screen understanding (fast JPEG Vision + AT-SPI accessibility), multi-step desktop control, persistent memory, creator planning, and a fluid Material-3 dark cockpit featuring interactive 3D `.glb` swords.

## Cockpit Modes

| Sealed · Ep. 1 | SHIKAI · Zangetsu (Standby) | BANKAI · Tensa Zangetsu (Active) |
|---|---|---|
| ![ZANGETSU Sealed Mode](docs/images/zangetsu-sealed.png) | ![ZANGETSU SHIKAI Mode](docs/images/zangetsu-shikai.png) | ![ZANGETSU BANKAI Mode](docs/images/zangetsu-bankai.png) |

- **SHIKAI (Standby — Safe Start):** Chat, real-time voice, screen viewing, memory, tasks, and reminders stay active while clicks, typing, hotkeys, and window actions remain paused.
- **BANKAI (Active):** Full Observe → Plan → Act → Verify loop (up to 8 chained steps) with AT-SPI control lookup, normalized `[y, x]` vision clicking, shortcut-first desktop control, and safety guards (password managers/fields, own-window exclusion, `ctrl+alt` / ZANGETSU hotkey block, approval on terminal/chat/mail Enter, and double-`Esc` kill switch).
- **One-way Voice Activation:** You can say *"Unleash Bankai"* (or *"Go Bankai"*) to activate `BANKAI` directly, while ZANGETSU can never return to `SHIKAI` on its own.

## What's New on `zorin-fix`

- **Fluid Material-3 2-Column Cockpit:** 1:1 square 3D sword showcase on the left (`Sealed | Shikai | Bankai`), full-height chat & live voice stream on the right, and a slide-over **Tools** drawer for tasks, memory, AI keys, action ledger, and desktop settings.
- **3D `.glb` Swords + Retreat Sword (`Ctrl+B`):** Animated existing cloth/chain shaders with zero duplicate meshes, plus 1-click **Retreat Sword** to collapse the sword panel to `0px` and pause WebGL rendering (~0% idle GPU).
- **Smart Voice & Audio Pipeline:**
  - Gemini Live native-audio with ordered send queue (`Channel<JsonNode>`), 1.4 s pre-roll buffer, 18 s follow-up window, and 10 s turn-stall watchdog with telemetry in `/tmp/zangetsu-perf.log`.
  - 1-click **Earphones / Speaker** toggle: full-duplex hot mic in Earphones mode, strict half-duplex gate with 280 ms acoustic tail in Speaker mode, and automatic cleanup of stale `module-echo-cancel` virtual mics.
- **Fast Real Screen Vision + AT-SPI:** Persistent warm Python vision helper (`scripts/zangetsu-vision.py`) delivering JPEG captures in ~60 ms, normalized AT-SPI app matching (Chrome, Brave, VS Code, Terminal, Files), Gemini `thought_signature` preservation for multi-step tool calls, and `realtimeInput.video` streaming.
- **Minimized-Window Awareness & Clean Shutdown:** Minimized ZANGETSU windows never block clicks on apps behind them (like Spotify or Chrome), and closing the window stops `ZangetsuCore` and helpers cleanly while minimizing keeps voice alive.
- **Autonomous (Pre-Authorized) Mode:** Routine screen clicks, typing, shortcuts, and tab/window actions execute smoothly in `BANKAI` while preserving critical safety walls.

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
