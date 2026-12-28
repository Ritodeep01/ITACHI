<div align="center">

# ITACHI

**A personal AI assistant for Windows that you talk to or type to**

[![Release](https://img.shields.io/github/v/release/Ritodeep01/ITACHI)](https://github.com/Ritodeep01/ITACHI/releases/latest)
[![Build](https://github.com/Ritodeep01/ITACHI/actions/workflows/build.yml/badge.svg)](https://github.com/Ritodeep01/ITACHI/actions/workflows/build.yml)
[![Licence: MIT](https://img.shields.io/badge/licence-MIT-blue)](LICENSE)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)

### [Download the installer](https://github.com/Ritodeep01/ITACHI/releases/latest)

![The ITACHI cockpit, with demo data](docs/images/cockpit.jpg)

</div>

> **Custom fork (`v0.15.3`)** based on [techgptoffical/ITACHI](https://github.com/techgptoffical/ITACHI) (MIT licence — see [LICENSE](LICENSE) and [NOTICE.md](NOTICE.md)). Selected ideas adapted from [Anil-matcha/open-skydive](https://github.com/Anil-matcha/open-skydive) (MIT licence).
>
> **Enhancements in this build:**
> - **Itachi-only hybrid wake word:** `Jarvis` removed; 60 token-verified `Itachi` pronunciations (English, Japanese, Hindi/Bengali, split-word, and greeting prefixes) + fast single-pass local Whisper (`large-v3-turbo`) fallback triggered on short pauses with startup pre-warming. Boost (`2.8`), threshold (`0.07`), and Whisper warm timeout (`15 min`) are configurable in **Settings → Voice**.
> - **Standalone `Right Ctrl` talk hotkey:** Replaces `Ctrl+Alt+V` using a low-level keyboard hook that preserves `Right Ctrl+<key>` chords.
> - **Single-voice audio & seamless Gemini Live recovery:** `_liveGate` + stale-session guards + local TTS skip eliminate voice overlap; `AnswerBatch()` stops repeated tool confirmations; stale session handles auto-clear on expiry.
> - **Custom animated visual explanations (`explain_custom`):** Multi-tab visual guides on any topic with structured cards, optional background Wikimedia/Openverse photos, live pointer-guided spoken tour, and `overlay_dismiss` to close them by voice.
> - **Full desktop, browser & media control:**
>   - `app_search_play`: searches & plays fresh items inside Spotify, Discord, Slack, Notion, Teams, File Explorer, browsers, and desktop apps (clears stale text, waits for fresh results, ignores recent history).
>   - `window`: `minimize`, `maximize`, `fullscreen` (`F11` + `SW_MAXIMIZE` fallback), `restore`, `left`, `right`, `front`, `close`, `close_tab`.
>   - `media`: `play`/`pause`/`next`/`previous`/`fullscreen`/`exit_fullscreen`/`mute`/`volume_up`/`volume_down`/`forward`/`back`/`speed_up`/`speed_down`/`captions`/`theater`/`miniplayer` with batched `seconds` & `steps`.
>   - `browser`: `new_tab`, `next_tab`, `prev_tab`, `reopen_tab`, `reload`, `back`, `forward`, `address_bar`, `find`, `zoom_in`, `zoom_out`, `zoom_reset`, plus **Preferred browser** setting (`Brave`/`Chrome`/`Edge`/`Firefox`).
>   - `hotkey` (auto-approves safe clipboard/editing/navigation shortcuts like `Ctrl+C`/`V`/`X`/`A`/`Z`/`T`/`W`/`L`/`F5`/`F11`), `drag`, `brightness` (0–100% WMI), `web_search`, `app_open` browser fallback, `settings_open`/`get`/`set`, and `sharingan` (waits full `6.7s` / `2.1s` SFX before speaking).
> - **Readiness, Replay & Redaction:** Live **Readiness** checklist in **Settings → About**, `itachi-cli doctor` (`data\readiness.json`), `itachi-cli replay`, and automatic secret/token/card redaction (`Redact.cs`) before cloud calls.
> - **Automated GitHub Releases:** Tagging `v*` triggers `.github/workflows/release.yml` to test, package `ITACHI-Setup-<version>.exe` + source zip + `SHA256.txt`, and publish automatically.

ITACHI plans your day, remembers what you tell it, explains things with pictures, finds and opens files and apps, can press buttons for you, and shows it all in a glass cockpit over your desktop.

**Contents:** [What it does](#what-it-does) · [Full task table](#full-capabilities--tasks-v0153) · [Install](#install) · [Give it an AI](#give-it-an-ai) · [Use it](#use-it) · [Privacy](#privacy) · [Build it yourself](#build-it-yourself) · [Known limits](#known-limits) · [Contributing](#contributing) · [Licence](#licence)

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

## Full Capabilities & Tasks (`v0.15.3`)

Every on-device task currently supported in this build:

| Category | Tasks / Capabilities | Key Tools / Shortcuts |
|---|---|---|
| **Voice & Wake Word** | Hybrid **Itachi-only** wake word (60 token-verified variants + Whisper `large-v3-turbo` fallback); standalone push-to-talk; emergency stop; single-voice audio output (zero overlap/echo); English, Hindi, Hinglish & Bengali-English; natural dry wit/humour | `Right Ctrl` · `Ctrl+Alt+End` · Whisper / Kokoro offline |
| **Voiceprint Lock** | Local, zero-cost speaker embedding verification (opt-in once `.onnx` speaker model is placed in `models\speaker\` and enrolled) | `voiceprint_status` · `sherpa-onnx` 2.0.4 |
| **Modes** | Instant local `Normal ↔ Sharingan` switching (`< 500 ms`, persists `sharingan.active`); waits full transformation SFX (`6.7s` / `2.1s`) before speaking | `sharingan` · `"sharingan mode"` / `"normal mode"` / `"exit sharingan"` |
| **Desktop & Window Control** | Open/focus any installed app (even background/Electron apps via upgraded Win32 `Desk.Focus`); missing-app browser fallback; minimize, maximize (`IsZoomed` verified), fullscreen (`F11` + `SW_MAXIMIZE`), restore, left/right snap, front, close, close tab | `app_open` · `window` · `Arrange.Half` / `Maximize` / `Fullscreen` |
| **Instant Local Commands** | Works **offline** without waiting on cloud AI: open+type+Enter, type in app, open+play/search, press key/shortcut, click non-grave button | `DesktopDirect.cs` |
| **Live GUI Automation** | Window-locked `screen_look` (explicitly labels **`[BROWSER]`** vs **`[DESKTOP APP]`**), click by name/number (stale numbers cleared on app switch), scan-first scroll, placeholder-safe `type_text` with atomic `submit=true`, smooth 8-step `drag` | `screen_look` · `press` · `type_text` · `scroll` · `hotkey` · `drag` |
| **Live Screenshot Vision** | On-demand resized window PNG capture analyzed visually with Gemini Vision (charts, code, errors, UI layouts); nothing saved to disk | `screen_inspect` · `Ocr.CaptureWindowPng` |
| **Self-Settings Control** | Read/write safe non-secret settings with live hot-reload; tap/toggle controls inside **`ITACHI settings`** (password & API-key fields strictly blocked) | `settings_open` · `settings_get` · `settings_set` |
| **Media & Playback** | System & browser controls: play, pause, next, previous, fullscreen, exit fullscreen, mute, volume up/down (batched `steps`), seek forward/back (batched `seconds`), speed up/down, captions, theater, miniplayer; master PC volume with undo; screen brightness (`0–100%` WMI) | `media` · `volume` · `brightness` |
| **Closed-Loop Search & Play** | Searches fresh inside Spotify, Discord, Slack, Notion, Teams, File Explorer, Brave/Chrome/Edge (clears stale text, ignores recent history); **verifies real playback** via GSMTC + WASAPI peak audio meter (`IAudioMeterInformation`), retries once, never fakes success | `app_search_play` · `Verify.cs` |
| **Browser & Web** | Tab/navigation/zoom controls (`new_tab`, `next_tab`, `prev_tab`, `reopen_tab`, `reload`, `back`, `forward`, `address_bar`, `find`, `zoom_in/out/reset`); preferred browser (`Brave`/`Chrome`/`Edge`/`Firefox`); Google & YouTube search; page reading (redacted); news & GitHub search; YouTube latest uploads | `browser` · `web_search` · `page_open` · `web_read` · `news_search` · `github_search` · `videos_latest` |
| **Auto-Approved Shortcuts** | Silently executes 24 safe shortcuts in `Autonomous` mode: `Ctrl+C/V/X/A/Z/Y/S/F/T/W/L/R/Tab/Shift+Tab/Shift+T`, `Alt+Left/Right/Tab`, `F5`, `F11`, `Esc`, `Enter`, `Backspace`, `Space`, arrows, `Home`, `End`, `PageUp/Down` (blocks `Ctrl+Alt` & `Win`) | `hotkey` · `AutoSafe` |
| **Visual Guides & Overlays** | Wikipedia multi-tab visual explainers with summary reply; AI-authored animated multi-tab guides on any topic with live pointer-guided tour; data tables & fact cards; voice-dismissible overlays | `explain` · `explain_custom` · `guide` · `show` · `overlay_dismiss` |
| **Files & Sandboxed Workspace** | Fuzzy local file search (reads first page of PDFs via OCR); safe non-executable file open; create, read, overwrite & exact-edit files strictly inside one folder (`Documents\ITACHI-Workspace\`); full Unicode (Bengali, Devanagari, Emoji, RTL) | `file_find` · `file_open` · `workspace_list` · `workspace_read` · `workspace_write` · `workspace_edit` |
| **Second Brain Vault** | Obsidian-compatible local Markdown folder (`data\brain\`): `AGENTS.md`, editable `_context\`, **strictly read-only `_raw\`**, and `_research\` | `brain_list` · `brain_read` · `brain_write` |
| **Briefing, Tasks & Goals** | Instant local morning/evening/status briefing (time, weather, plan, approvals, PC health, Second Brain); weather forecast; tasks, deadlines, video pipelines & reminders; multi-step Goal Mode checklist with HUD progress (`data\goal.json`); quiet/focus/break modes | `briefing` · `weather` · `plan_read` · `task_add` · `task_set` · `video_plan` · `remind` · `goal_start/step/status/stop` |
| **Memory & Workflows** | Persistent stated-fact memory with contradiction checks (rejects secrets); undo last reversible action; custom multi-step macros; silence removal & Whisper subtitles (requires FFmpeg) | `memory_search` · `memory_save` · `undo` · `silence` · `subtitles` |
| **Diagnostics & MCP** | Live readiness checklist in **Settings → About**, CLI doctor (`data\readiness.json`), action ledger replay, local MCP server for Claude Desktop / other assistants | `itachi-cli doctor` · `itachi-cli replay` · `itachi-cli mcp` |
| **Security & Resilience** | Hash-chained ledger; auto-expiring approvals; automatic API-key/token/Luhn-card redaction; prompt-injection isolation (`run.Foreign`, `MayVisit`); always-gated payments/logins/passwords/OTPs/deletions/installs/commands; protected-app & UIPI blocks; Job Object orphan cleanup; `25s` timeout + `404`/`5xx` Gemini model fallback chain | `Guardian.cs` · `Redact.cs` · `Cloud.cs` · `Leash` |
| **Optional Integrations** | Connect anytime in **Settings → Connections** (read/draft only for mail — never sends): Gmail, Google Calendar, Google Drive, Google Sheets, YouTube, GitHub | OAuth / Read-only token |

## Install

1. Download `ITACHI-Setup-0.15.3.exe` from the [latest release](https://github.com/Ritodeep01/ITACHI/releases/latest) and run it. It needs 64-bit Windows 11, or Windows 10 version 2004 or newer, about 300 MB, and no administrator rights.
2. Windows may say **"Windows protected your PC"**, because the installer isn't signed with a paid certificate. Compare the file's SHA-256 with the one in `SHA256.txt` on the same page, then choose *More info*, *Run anyway*. If they differ, don't run it.

   ```powershell
   Get-FileHash .\ITACHI-Setup-0.15.3.exe
   ```
3. ITACHI opens, and its first page asks for an AI key.

   ![The first page of the settings](docs/images/first-steps.jpg)

To remove it: Windows Settings, Apps, ITACHI. Your data is kept unless you tick the box.

## Give it an AI

You need one of these. All are set under **Settings, AI**; type `settings` to ITACHI to open it.

| Service | Where to get a key | Cost |
|---|---|---|
| Google Gemini | https://aistudio.google.com/apikey | has a free tier; also gives ITACHI its natural voice |
| OpenAI (ChatGPT) | https://platform.openai.com/api-keys | paid by use |
| Anthropic (Claude) | https://platform.claude.com/settings/keys | paid by use |
| OpenRouter | https://openrouter.ai/settings/keys | some models are free |
| Groq | https://console.groq.com/keys | has a free tier |
| Another address | anything that speaks the OpenAI format, such as Ollama or LM Studio | your own |

Paste the key and press Enter. ITACHI checks it, picks a model, and you can choose another one. Keys are encrypted for your Windows account and are sent only to the service they belong to. **Never show a key in a video or a screenshot, and never put one in the source code.**

Without the internet: **Settings, Offline** downloads a voice, speech recognition and an AI model. The last two need an NVIDIA card and the free [Microsoft Visual C++ runtime](https://aka.ms/vs/17/release/vc_redist.x64.exe); that page tells you if yours is missing.

## Use it

| Press | To |
|---|---|
| `Right Ctrl` | talk; press again to stop (chords like `Right Ctrl+C` still work normally) |
| `Ctrl+Alt+Space` | type (`Ctrl+Alt+I` if another program uses that) |
| `Ctrl+Alt+H` | open or close the cockpit |
| `Ctrl+Alt+X` | dismiss everything and stop speaking |
| `Ctrl+Alt+Y` / `N` | yes or no when it asks for permission |
| `Ctrl+Alt+End` | emergency stop, until you type `resume` |

Things to try: "what's my plan today", "add a task: edit the video by Friday", "explain black holes visually", "open Notepad", "find my invoice", "remember that I film on Sundays". English, Hindi and Hinglish work.

## Privacy

Your memory, tasks and keys stay on your PC, in `%LOCALAPPDATA%\Itachi`. What you ask goes to the AI service you chose. Mail, memory and earlier chats are kept from an online AI unless you allow it. There is no account and no tracking. The full list is in [docs/SECURITY.md](docs/SECURITY.md).

## Build it yourself

You need Windows 10 or 11, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and [Git for Windows](https://git-scm.com/download/win). In Git Bash:

```bash
git clone https://github.com/Ritodeep01/ITACHI.git
cd ITACHI
bash scripts/get-models.sh small   # three small voice models, about 20 MB
./run.sh                           # builds and starts ITACHI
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
