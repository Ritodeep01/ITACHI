# Changelog

Versions follow [Semantic Versioning](https://semver.org).

## 0.15.5, December 2026

- **Two-tier approval policy (`Guardian.cs` / `Tools.cs`):**
  - **File operations require approval** (`confirm_file_operations = true` by default): `files.write` and `files.delete` (including `workspace_write`, `workspace_edit`, and `brain_write`) always show an Approve/Decline prompt displaying the **exact target file path and action type** (`Create file`, `Overwrite file`, `Edit file`, `Edit/append file`).
  - **All other direct user commands auto-approve silently** (`auto_approve_other_user_commands = true` by default): browser actions, URL navigation, scrolling, clicking, typing, clipboard shortcuts, app launching, window controls, media/Spotify, self-settings, and mode switching.
  - Untrusted external content (`Origin.External`, `run.Tainted`), `Confirm`, `OwnerOnly`, and irreversible actions remain strictly gated.
  - Zero edits to voice/TTS/wake-word/failover code (`v0.15.4` fully intact).

## 0.15.4, December 2026

- **Automatic zero-cost Gemini → Local TTS failover (`Conversation.cs`):**
  - Added smart error detection & cooldown (`60s` for RPM/HTTP 429, `1h` for daily/RPD quota, `30s` for transient errors) in `Say()` and `Live()`.
  - Automatically cuts any trailing Gemini audio (`_out.Cut()`) and routes speech seamlessly through the single-voice `_mouth`-locked local Kokoro → Windows OneCore `SpeechSynthesizer` fallback with zero dual-voice overlap.
  - Automatically recovers back to Gemini voice silently once cooldown expires.
  - Exposed hot-reloadable safe settings: **`tts_provider`** (`"auto"` | `"gemini"` | `"local"`) and **`auto_fallback_enabled`** (`"true"` | `"false"`).

## 0.15.3, December 2026

- **Fixed Sharingan exit & `"normal mode"` fast-path (`Sight.cs`):** Added `exit`/`leave`/`quit`/`relax` to `Sharingan.Off()` (fixing `"exit sharingan"` turning Sharingan ON), added direct `NormalOnly()` matching so `"normal mode"` and `"back to normal mode"` respond in `< 5 ms` instead of falling through to Gemini, and persisted `sharingan.active` in SQLite.
- **Fixed compound `"Open <app> and play/search <query>"` routing (`Assistant.cs`):** `DesktopDirect.TryRun` now runs before `Router.Several` so compound app-search/play requests execute closed-loop `SearchAndPlay` in one shot instead of splitting on `" and "`.

## 0.15.2, December 2026

- **Phase B & C — Explainer Polish & DB Hygiene:**
  - `case "explain"` now returns a crisp spoken/text summary with the guide title and tab names instead of blank `""`.
  - `case "panels"` now broadcasts `clear` for visual/explainer/guide/overlay/presentation closes and returns a clear confirmation (`"Closed the visual overlay."`).
  - `Guardian.Pending()` now automatically sweeps expired approval rows to `status='expired'` so `itachi.db` never accumulates stale pending rows.

## 0.15.1, December 2026

- **Phase A — Critical Fixes (AI Brain, Briefing, Overlay Close):**
  - Replaced dead `gemini-2.0-flash` fallback in `Cloud.cs` with a live multi-model chain (`gemini-2.5-flash-lite` → `gemini-3.1-flash-lite` → `gemini-3.5-flash-lite` → `gemini-3-flash-preview` → `gemini-flash-lite-latest` → `gemini-2.5-flash`) triggered on **both `404` and `5xx`**.
  - Added instant local `briefing` intent routing in `Intents.cs` / `Assistant.cs` (runs `Briefing.Build()` directly with zero cloud dependency).
  - Fixed `"close the visual window"` by adding `visual`, `explainer`, `guide`, `overlay`, and `presentation` to the `panels` close pattern.

## 0.15.0, December 2026

- **Rebuilt local desktop app control engine (`DesktopDirect.cs`):** Compound desktop & browser commands now execute **instantly and 100% locally** before calling any cloud LLM — zero waiting on Gemini outages or 503s:
  - `open <app> and type <text> [and press enter]`
  - `type <text> in <app> [and press enter]` / `type <text>`
  - `open <app> and play/search <query>` / `play/search <query> on/in <app>` (full closed-loop `SearchAndPlay` with GSMTC + WASAPI verification)
  - `press <shortcut/key> [in <app>]`
  - `click/tap <label> [in <app>]` (non-grave controls)
- **Switched default Gemini model** from stalled `gemini-flash-latest` alias to `gemini-2.5-flash`.

## 0.14.4, December 2026

- **Resilient CloudMind retries & fallback (`Cloud.cs`):** Lowered HTTP timeout from `120s` → `25s`, added one fast retry (`600 ms`) on transient `5xx` errors, added automatic Gemini model fallback (`gemini-2.5-flash` ↔ `gemini-2.0-flash`) when the primary model returns `503`, and shortened the `5xx` cooldown from `2 min` → `10s` (`429` rate limits keep `2 min`).

## 0.14.3, December 2026

- **Fixed Autonomous browser & desktop auto-approval:** In `Autonomous` mode, ordinary non-grave clicks and typing (`press`, `type_text`) now execute automatically without approval popups—even right after `screen_look`—across Brave, Chrome, Edge, Spotify, Antigravity, and all desktop apps. Hostile external content (`run.Foreign`), passwords, payments, deletions, sending, publishing, and installing remain strictly gated.
- **Fixed desktop app typing failures & Enter race condition:**
  - `HandsService.Type` now falls back cleanly to the currently focused editable field (or prompt input) when an app uses placeholder text that doesn't match the UIA `Name`.
  - Added `submit=true` on `type_text` so typing completes strictly before `Enter` is pressed (eliminating parallel `type_text` + `hotkey(enter)` races).

## 0.14.2, December 2026

- **Universal closed-loop action verification (`Verify.cs`):**
  - Added live GSMTC multi-session media state checking + WASAPI peak audio meter (`IAudioMeterInformation`) + query-to-title matching.
  - Upgraded `HandsService.SearchAndPlay` to complete the full chain (focus → clear → type → enter → wait → prefer explicit `Play` button → verify real playback → targeted retry **once** → honest failure reporting with `Ok = false` if playback still hasn't started).
  - Added clipboard-change verification for `ctrl+c` and `IsZoomed` verification for `window` `maximize`.
  - Updated `Persona()` so the model never claims a song is "playing" or a task is "done" unless verified.

## 0.14.1, December 2026

- **Fixed browser vs. desktop app confusion & random wrong-window clicks:**
  - `Where(e)` in `Tools.cs` now always prefers the live foreground window (`Desk.Working()`) instead of clinging to a stale 20-second `run.Window` cache after you switch apps.
  - `HandsService.Numbered(n, expectedWindow)` in `Sight.cs` verifies the element's window handle matches the current target window, and `app_open` clears cached `screen_look` numbers (`ClearSight()`), preventing clicks on stale buttons from a previous app.
  - `screen_look` now explicitly labels each window as **`[BROWSER]`** or **`[DESKTOP APP]`** with its exact app name and title so the model never mixes up browser vs. app controls.
  - `media` no longer silently hijacks a background browser when a desktop app (like Spotify) is active.

## 0.14.0, December 2026

- **Multi-Step Goal Mode (`GoalMode.cs`):** Added `goal_start`, `goal_step`, `goal_status`, and `goal_stop` tools with local `data\goal.json` persistence, auto-advancing step tracking, and live HUD progress cards.
- **Sandboxed Workspace Editing (`Workspace.cs`):** Added `workspace_list`, `workspace_read`, `workspace_write`, and `workspace_edit` tools strictly jailed inside one folder (`workspace.folder` or `Documents\ITACHI-Workspace\`). Blocks path traversal, tainted-turn edits, and secret patterns.

## 0.13.0, December 2026

- **Second Brain Markdown Folder (`SecondBrain.cs`):** Added an Obsidian-compatible local Second Brain (`AGENTS.md`, editable `_context\`, strictly read-only `_raw\`, and `_research\`) with path-jailed `brain_list`, `brain_read`, and `brain_write` tools. Tainted turns and secret patterns are blocked automatically.
- **Morning / Evening / Status Briefing (`Briefing.cs`):** Added the `briefing` tool combining weather (with a 5s timeout so slow networks never lag), open/late tasks, pending approvals, PC health (RAM, free disk, uptime, Core memory), and Second Brain stats.
- **Voiceprint Lock Foundation (`Voiceprint.cs`):** Added a local, zero-cost speaker verification module powered by the already-installed `sherpa-onnx` 2.0.4 `SpeakerEmbeddingExtractor` and cosine similarity, plus the `voiceprint_status` tool. Opt-in via `models\speaker\*.onnx` and `data\voiceprint.bin`. Zero audio/TTS/wake-word routing files changed.

## 0.12.1, December 2026

- **Fixed bringing background apps to the front (`Desk.Focus`):** Upgraded Win32 foreground activation in `Win.cs` with `AllowSetForegroundWindow`, dual-thread `AttachThreadInput`, guarded `Alt`-key foreground unlock fallback (when called from a voice/background thread), and a brief `HWND_TOPMOST` / `HWND_NOTOPMOST` + `BringWindowToTop` toggle so background/Electron apps like Spotify reliably come right to the front when opened.

## 0.12.0, December 2026

- **Natural humour & wit:** Updated `Persona()` in `Conversation.cs` so ITACHI uses dry, subtle, human-like wit when the mood is light (never forced during serious, urgent, or error moments). Zero voice/TTS/wake-word routing files changed.
- **Settings window self-control:** Allowed `HandsService.Guard` and `Tools.Where` to target `ITACHI settings` so ITACHI can tap tabs, toggles, and buttons inside its own settings window while keeping the overlay HUD protected and password/API-key fields strictly off-limits.
- **Live screenshot vision (`screen_inspect`):** Added on-demand window screenshot capture (`Ocr.CaptureWindowPng`) and `screen_inspect` tool using the owner's existing Gemini API key (free tier compatible, nothing saved to disk).

## 0.11.2, December 2026

- Advertised `app_search_play`, `window` (`fullscreen`/`maximize`), `hotkey`, and `drag` in Gemini Live `Persona()` so it never refuses in-app search.
- Generalized `SearchAndPlay` native shortcuts (`Ctrl+K` for Spotify/Discord/Slack/Notion/Teams, `Ctrl+E` for File Explorer, `Ctrl+F` for browsers).

## 0.11.1, December 2026

- Added `fullscreen` (`Arrange.Fullscreen`: `F11` with `SW_MAXIMIZE` fallback) to `window` alongside `maximize`.
- Added `app_search_play` to focus search, clear stale text (`Ctrl+A` → `Backspace`), type exact query, press `Enter`, wait for fresh results, and ignore recent history.
- Auto-approved safe clipboard, editing, and browser navigation shortcuts (`ctrl+c`, `ctrl+v`, `ctrl+x`, `ctrl+a`, `ctrl+z`, `ctrl+t`, `ctrl+w`, `ctrl+l`, `ctrl+tab`, `alt+left`/`right`, `f5`, `f11`, `esc`, `enter`, `backspace`, `space`). Zero voice/TTS/wake-word files changed.

## 0.11.0, December 2026

- Added `explain_custom` for AI-authored, multi-tab animated visual guides on any topic with optional background photo fetching and live pointer-guided spoken tours.

## 0.10.0, December 2026

- Added safe `hotkey` and `drag` desktop tools with screen-change verification.
- Added live **Readiness** checklist in **Settings → About**, `itachi-cli doctor` (`data\readiness.json`), and `itachi-cli replay`.
- Added automatic secret/token/card redaction (`Redact.cs`) before sending screen/web text to online models.

## 0.9.8, December 2026

- Replaced per-call `Answer()` with `AnswerBatch()` in `Live.cs` to eliminate repeated voice confirmations across multi-step actions.
- Added batched `seconds` (`forward`/`back`) and `steps` (`volume_up`/`volume_down`) parameters to `media`.

## 0.9.7, December 2026

- Fixed missing approval popup cards during Gemini Live voice requests (`k.Show(s)`).
- Added direct `Subscribe` matching when explicitly ordered by the owner.
- Updated `Hunt()` to scan the full visible screen first before scrolling (max 2 scrolls, scrolls back up if not found).

## 0.9.6, December 2026

- Eliminated dual-voice overlap with `_liveGate` (`SemaphoreSlim`), stale-session guards (`if (_live != l) return;`), and local TTS skip while Gemini Live is active.
- Updated `Persona()` and `press` for owner-named non-grave browser buttons (`Subscribe`, `Like`, `Join`).

## 0.9.5, December 2026

- Added `web_search` tool (`google`/`youtube`) and automatic browser fallback in `app_open` for missing desktop apps.
- Renamed `overlay_close` → `overlay_dismiss` and restored parameterless `Woke()` for full test compatibility (`222 / 222`).

## 0.9.4, December 2026

- Added `overlay_close` tool, refined `show` visual guidance, fast single-pass `Whisper.Wake()` on `Paused` (220 ms gap), and full transformation SFX wait (`6.7 s` Sharingan / `2.1 s` Normal) before voice feedback.

## 0.9.3, December 2026

- Added `sharingan`, `settings_get`, and `settings_set` tools (with credential/taint protection).
- Fixed dropped Whisper-confirmed wakes (`WokeCore(confirmed: true)`), added Whisper startup pre-warming, and tuned wake defaults (`Boost = 2.8`, `Sure = 0.07`).

## 0.9.2, December 2026

- Added full `media` and `browser` controls, `brightness`, **Preferred browser** and wake-tuning Settings UI, Gemini Live expired-handle recovery, and automated `.github/workflows/release.yml`.

## 0.9.1, December 2026

- Switched to `Itachi`-only hybrid wake word (`Jarvis` removed; 60 token-verified pronunciations + local Whisper fallback).
- Replaced `Ctrl+Alt+V` with standalone `Right Ctrl` talk hotkey.
- Added `SafeHome()` URL allowlist, per-turn taint reset (`Run.Turn()`), fallback browser launching, and `settings_open`.

## 0.9.0, December 2026

First public version.

- Talk or type in English, Hindi and Hinglish, with an optional wake word.
- Day planning, reminders, memory, research with sources, and visual explanations.
- Opens apps and files, controls media, and presses buttons in other windows, under a permission system with a full record and an emergency stop.
- Choice of AI: Gemini, OpenAI, Anthropic, OpenRouter, Groq, any OpenAI-format server, or an offline model.
- Offline voice, hearing and AI models, downloaded inside the app and checked before use.
- Installer for Windows 11 and Windows 10 (version 2004 or newer). Not yet tested on a real Windows 10 PC.
- An original eye design as an alternative to the default one.
