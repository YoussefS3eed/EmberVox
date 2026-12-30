# Product Plan — EmberVox (Working Codename)

> **Status:** Phase 1 — Planning & Specification  
> **Inspiration Baseline:** Estarsel `0.1.7` (observed UX & public desktop capabilities via [`references/estarsel-main-full.png`](../references/estarsel-main-full.png))  
> **Implementation Approach:** 100% Clean-Room, Cross-Platform (Windows, macOS, Linux), Open/Pluggable STT Backend, Custom Warm Ember-Orange Dark Theme

---

## 1. Product Vision & Clean-Room Principles

**EmberVox** *(working codename — final brand name pending user selection)* is a low-latency, privacy-first, cross-platform voice dictation desktop application. Pressing and holding a global hotkey anywhere on the OS summons a sleek floating dictation pill, streams or transcribes speech into clean, punctuated text, and injects it directly into the currently focused application—whether an IDE, terminal, browser, email client, or chat window.

### Clean-Room Guardrails
- **Zero reverse-engineering of proprietary binaries:** No decompilation, disassembly, or binary inspection of Estarsel executables or DLLs.
- **Zero decryption of proprietary user stores:** No reading or decrypting Estarsel `.rec` or `records.log` files.
- **Zero proprietary API coupling:** Never contact or emulate `api.estarsel.ai`. All transcription and translation goes through clean-room, user-configured STT providers (local `whisper.cpp` / ONNX, OpenAI Whisper/Realtime, Deepgram Nova, Groq Whisper, or a custom self-hosted WebSocket/HTTP endpoint).
- **Original visual identity:** Retains the clean spatial hierarchy, calmness, and luminance ratios observed in the reference UI while introducing a distinctive **Warm Dark Charcoal-Ember & Orange Gradient** design system.

---

## 2. Reference UX Audit (`estarsel-main-full.png`)

Inspecting the reference `1227×826` desktop window reveals a focused, distraction-free layout structured into two balanced zones:

1. **Floating Inset Sidebar (`~260px` wide):**
   - **Brand mark:** Minimal waveform glyph with an accented highlight bar + geometric lowercase wordmark.
   - **Primary Navigation (4 views):** `Home`, `History`, `Vocabulary`, `Settings`. The active tab uses a subtle horizontal gradient pill with a glowing right-aligned status dot.
   - **Dictation Mode Control Card (`Write it in`):** Two-option segmented switch (`English` | `As spoken`) plus live readiness indicator (`● Ready · hold`) paired with the active global hotkey cap (`Ctrl+Win`).
   - **Account / Usage Card:** Compact user/profile summary, horizontal quota/budget progress bar, remaining word/usage indicator, secondary status line, and an outbound action button (`Provider & Usage ↗` in our clean-room model).
   - **Version Footer:** Subtle semantic version label at the bottom-left edge.

2. **Main Content Canvas (Right Panel):**
   - **Custom Frameless Window Controls:** Minimal top-right minimize and close controls (native macOS traffic lights on macOS).
   - **Page Header + Time-Range Filter Tabs:** Page title (`Home`) aligned opposite inline filter tabs (`Today`, `7 days`, `30 days`, `All time`) with a glowing accent bottom rule under the active tab.
   - **Bluetooth Headset Warmup & Onboarding Card:** Dismissible (`Got it`) instructional card that sets clear user expectations for Bluetooth HFP/SCO wake-up latency using visual pill mockups (`Warming up...`, live `Speak` waveform, `Pause for a moment` dashed recovery line) plus `Staying ready` (30-second keep-awake) and `Music` (A2DP-to-HFP ducking) callouts.
   - **Time-Saved Hero Metric:** Oversized minimalist readout (`1 min` / `saved today, compared with typing at 40 WPM`) where `40 WPM` is clickable/editable so users can calibrate their personal typing speed.

---

## 3. Feature Parity Matrix

| Feature Area | Reference Capability | Clean-Room EmberVox Specification | Priority |
| :--- | :--- | :--- | :---: |
| **Home Dashboard** | Time range tabs (`Today`, `7 days`, `30 days`, `All time`); `X min saved` vs editable `WPM` baseline (`40 WPM` default). | Full parity: computes `minutesSaved = max(0, (totalWords / userWpm) - totalSpeakingMinutes)`. Clicking `40 WPM` opens an inline numeric popover (`15–160 WPM`). Displays total words, sessions, and average latency on hover/expand. | **P0** |
| **Bluetooth Warmup Card** | Dismissible guide explaining `Warming up...`, `Speak` (`"I can hear you now"`), `Pause for a moment`, `Staying ready` (30s keep-awake), and `Music` quality drop. | Full parity: automatically surfaces when a Bluetooth HFP/SCO headset is selected as the active input device; dismissed state persisted per device class; can be reopened anytime from Settings → Audio Help. | **P0** |
| **Floating Dictation Pill** | Always-on-top, non-focus-stealing compact overlay with live voice waveform and Bluetooth state transitions. | Full parity across 5 states: `Warming up...` (hollow ring + subtle pulse), `Speak` (glowing orange dot + real-time 60fps RMS/FFT waveform + optional `"I can hear you now"` toast), `Pause for a moment` (hollow ring + dashed line during SCO dropout/reconnect), `Transcribing...` (shimmer progress), and `Error/Retry` (compact amber/red cue). | **P0** |
| **Global Push-to-Talk Hotkey** | Hold `Ctrl+Win` (Windows default) to dictate; release to finalize and inject text. | Full parity + configurable mode: Hold-to-Talk (default), Tap-to-Toggle, or Double-Tap Lock. OS-ergonomic defaults: `Ctrl+Win` (Windows, with Start Menu suppression), `Fn` or `Option+Space` (macOS), `Super+Alt` or `Ctrl+Super` (Linux). | **P0** |
| **Direct Text Injection** | Injects transcribed text cleanly into whichever app/text field currently holds OS focus. | Full parity: Unicode keystroke injection (`SendInput` / `CGEvent` / `uinput`/`XTest`) with automatic clipboard-safe burst fallback (`Ctrl/Cmd+V` with original clipboard save & restore) for long utterances, emojis, CJK, or incompatible apps. | **P0** |
| **`Write it in` Mode** | Sidebar segmented toggle: `English` vs `As spoken`. | Full parity: `English` translates/normalizes any spoken language into clean English text; `As spoken` preserves the speaker's original language(s) including mixed-language code-switching (e.g., Arabic + English technical terms). | **P0** |
| **History View** | Persistent list of past dictations, encrypted at rest. | Full parity: Chronological grouped list (`Today`, `Yesterday`, `Earlier`), instant full-text search, one-click Copy, Re-inject into last app, Audio duration & word count badges, Delete single / Clear range, and optional JSON/Markdown export. Encrypted locally with AES-256-GCM. | **P0** |
| **Vocabulary / Dictionary** | Context-aware custom dictionary for proper nouns, acronyms, and technical jargon. | Full parity: Manage custom terms, spoken-to-written replacements (e.g., `"cube control"` → `"kubectl"`), casing locks (`Avalonia`, `NativeAOT`, `FastAPI`), and provider prompt/biasing injection (`initial_prompt` / Deepgram `keyterm` / post-processing rules). | **P1** |
| **Settings View** | App configuration for audio, hotkeys, language, privacy, and updates. | Tabbed/sectioned Settings: **General** (launch at login, minimize to tray, pill position, WPM baseline), **Audio** (mic selector, Bluetooth keep-awake timeout `0–60s`, noise gate / VAD threshold, mic test meter), **Hotkeys** (recorder + mode), **STT Provider** (local Whisper model manager + cloud API keys + custom WS/HTTP endpoint + latency test), **Privacy & Storage** (retention policy, auto-purge, encryption status, wipe data), **Updates**. | **P0** |
| **Usage / Provider Card** | Sidebar widget showing user greeting, quota bar, words remaining, and upgrade CTA. | Clean-room adaptation with visual parity: displays active STT profile (e.g., `Local · Whisper Large-v3-Turbo` or `Deepgram Nova-3`), monthly budget/quota bar (optional user-set cap for cloud APIs, or `Unlimited · Offline` fill for local models), words dictated this cycle, and `Configure Provider ↗` CTA. | **P1** |
| **System Tray & Background Mode** | Runs unobtrusively in tray; main window closes to tray without killing dictation. | Native tray icon (Windows Notification Area, macOS Menu Bar, Linux AppIndicator/StatusNotifier) showing Ready / Recording / Warming / Offline status, quick `Write it in` switch, Pause Hotkey, Open Dashboard, and Quit. | **P0** |
| **Pluggable STT Backends** | Reference uses a single cloud WebSocket service. | Clean-room multi-provider engine: **(1) Local Offline** (`whisper.cpp` with CPU/Vulkan/Metal/CUDA), **(2) Cloud Streaming WebSocket** (Deepgram Nova-2/3, OpenAI Realtime, AssemblyAI), **(3) Cloud HTTP Fast-Batch** (Groq Whisper, OpenAI Whisper), **(4) Self-Hosted Custom WS/HTTP** endpoint. Automatic failover from WebSocket to HTTP if network drops. | **P0** |
| **Auto-Updates** | Automatic background updates via Velopack. | Velopack delta updates for Windows & macOS; AppImage update info / native package repos (`.deb`, `.rpm`, Flatpak) + in-app release check notification for Linux. | **P2** |

---

## 4. Cross-Platform Distribution Goals

| Platform | Target Architectures | Packaging Formats | Native Integration Highlights |
| :--- | :--- | :--- | :--- |
| **Windows 10 / 11** | `win-x64`, `win-arm64` | Velopack Installer (`.exe` / `.nupkg`), Portable `.zip` | WASAPI low-latency capture, Bluetooth HFP endpoint detection, `WH_KEYBOARD_LL` with Win-key Start Menu suppression, `SendInput` Unicode + clipboard fallback, DPAPI key protection, Authenticode signing ready. |
| **macOS 13+ (Ventura–Sequoia)** | `osx-arm64` (Apple Silicon), `osx-x64` (Intel) | Signed `.dmg` / `.app` bundle + Velopack update feed | `AVAudioEngine` / CoreAudio, `CGEventTap` global hotkey, `NSPanel` floating non-activating pill (visible over fullscreen Spaces), macOS Keychain, guided Accessibility & Microphone permission onboarding. |
| **Linux (Desktop)** | `linux-x64`, `linux-arm64` | `.AppImage`, `.deb`, `.rpm`, Flatpak *(Phase 5)* | PipeWire / PulseAudio capture, X11 (`XRecord` + `XTest`) full support, Wayland (`xdg-desktop-portal` GlobalShortcuts + `wtype`/`ydotool`/clipboard fallback), Freedesktop Secret Service (`libsecret`), StatusNotifier tray. |

---

## 5. Phased Implementation Roadmap

### Phase 1 — Planning, Architecture, System Design & Design System *(Current Phase)*
- [x] Inspect reference UI layout, geometry, states, and luminance ratios.
- [x] Define product plan & clean-room feature parity matrix (`docs/01-product-plan.md`).
- [x] Define cross-platform .NET 10 + Avalonia solution architecture (`docs/02-architecture.md`).
- [x] Specify audio pipeline, Bluetooth HFP state machine, STT abstraction, AES-GCM schema, and packaging (`docs/03-system-design.md`).
- [x] Build complete Warm Ember-Orange Design System & WCAG-verified token mapping (`docs/04-design-system.md`).
- [x] Deliver interactive visual HTML/CSS prototype (`design/theme-preview.html`) for user approval.

### Phase 2 — Solution Scaffolding, Core Engine & Platform Adapters (Weeks 1–2)
- Scaffold `.NET 10` multi-project solution (`Core`, `STT.Abstractions`, `Platform.*`, `UI`, `Tests`) with NativeAOT validation CI from Day 1.
- Implement Windows WASAPI 16 kHz Float32 capture, `WH_KEYBOARD_LL` (`Ctrl+Win` with Start suppression), `SendInput` Unicode injection, and DPAPI key store.
- Implement Bluetooth HFP warmup & 30-second keep-awake state machine with unit & simulated hardware dropout tests.

### Phase 3 — Pluggable STT Providers & Encrypted Storage (Weeks 3–4)
- Implement `ISttProvider` streaming (WebSocket) and batch (HTTP) pipelines with automatic HTTP fallback.
- Ship first-party adapters: Local `whisper.cpp` (offline default option), Groq Whisper (ultra-fast HTTP), Deepgram (live WS streaming), OpenAI Whisper/Realtime, and Custom WS/HTTP.
- Build AES-256-GCM encrypted history repository (SQLite + envelope encryption) and Vocabulary post-processing / prompt-biasing engine.

### Phase 4 — Avalonia UI, Orange Design System & Floating Pill (Weeks 5–6)
- Implement Avalonia `ResourceDictionary` tokens and custom styles matching `docs/04-design-system.md` & `design/theme-preview.html`.
- Build all 4 views (`Home`, `History`, `Vocabulary`, `Settings`), sidebar controls (`Write it in`, hotkey status, provider usage card), Bluetooth warmup card, and system tray.
- Build borderless, non-activating Floating Dictation Pill with 60fps SkiaSharp orange waveform animation and all Bluetooth/recording states.

### Phase 5 — macOS & Linux Parity, Packaging, Auto-Update & Release QA (Weeks 7–8)
- Complete `Platform.MacOS` (`AVAudioEngine`, `CGEventTap`, `NSPanel`, Keychain) and `Platform.Linux` (PipeWire/PulseAudio, X11 + Wayland portals, `libsecret`).
- Configure Velopack release pipelines (Windows/macOS) and Linux AppImage/`.deb`/`.rpm` packaging via GitHub Actions.
- End-to-end latency profiling (`<350ms` perceived end-of-speech to text insertion on fast cloud/local GPU), crash-recovery soak testing, and accessibility audit.

---

## 6. Key Non-Functional Targets

- **Cold Start to Tray Ready:** `< 600 ms` (enabled by NativeAOT / trimmed .NET 10).
- **Idle Memory Footprint:** `< 65 MB` RSS (window minimized to tray, no local LLM loaded).
- **Audio Capture Latency:** `< 20 ms` ring-buffer frame cadence (16 kHz, mono, Float32, 20 ms / 320-sample frames).
- **End-of-Speech to Text Insertion:** `< 400 ms` (streaming WS / Groq / local Whisper Turbo on GPU).
- **Zero Focus Theft:** Summoning or dismissing the floating pill must never steal OS keyboard focus from the target application.
- **Privacy Guarantee:** Zero telemetry by default; encrypted local history; user API keys stored exclusively in OS secure credential vaults.
