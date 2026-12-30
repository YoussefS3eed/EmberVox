<p align="center">
  <img src="src/EmberVox.Desktop/Assets/embervox.png" alt="EmberVox Icon" width="88" height="88" />
</p>

<h1 align="center">EmberVox</h1>

<p align="center">
  Hybrid cloud + offline cross-platform desktop voice dictation built with <strong>.NET 10</strong> and <strong>Avalonia UI</strong>.<br/>
  Bilingual Arabic &amp; English · Context-Aware Vocabulary · Bluetooth HFP Warmup · AES-256-GCM Encrypted History
</p>

<p align="center">
  <a href="https://github.com/YoussefS3eed/EmberVox/releases/tag/v1.0.0"><img alt="Release v1.0.0" src="https://img.shields.io/badge/release-v1.0.0-5BD0D6?style=flat-square" /></a>
  <img alt="Platforms Windows · macOS · Linux" src="https://img.shields.io/badge/platforms-Windows%20%7C%20macOS%20%7C%20Linux-17212B?style=flat-square" />
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square" />
  <a href="LICENSE"><img alt="License MIT" src="https://img.shields.io/badge/license-MIT-4ADE80?style=flat-square" /></a>
</p>

> **Maintenance Status — Final As-Is Release (`v1.0.0`)**  
> **EmberVox v1.0.0 is a completed, as-is release.** Do not expect future updates, bug fixes, or new features. You are welcome to fork, modify, and build upon it under the [MIT License](LICENSE).

---

## Download (`v1.0.0`)

Download the native installer for your operating system directly — no need to clone or build from source.  
View the full release page: **[EmberVox v1.0.0 Release](https://github.com/YoussefS3eed/EmberVox/releases/tag/v1.0.0)**

| Operating System | Architecture / Format | Direct Download | Size |
| :--- | :--- | :--- | :---: |
| **Windows** | `x64` (`.msi`) | [EmberVox-1.0.0-win-x64.msi](https://github.com/YoussefS3eed/EmberVox/releases/download/v1.0.0/EmberVox-1.0.0-win-x64.msi) | `39.66 MB` |
| **macOS** | Apple Silicon `arm64` (`.dmg`) | [EmberVox-1.0.0-macos-arm64.dmg](https://github.com/YoussefS3eed/EmberVox/releases/download/v1.0.0/EmberVox-1.0.0-macos-arm64.dmg) | `51.05 MB` |
| **macOS** | Intel `x64` (`.dmg`) | [EmberVox-1.0.0-macos-x64.dmg](https://github.com/YoussefS3eed/EmberVox/releases/download/v1.0.0/EmberVox-1.0.0-macos-x64.dmg) | `52.93 MB` |
| **Linux** | Debian / Ubuntu `amd64` (`.deb`) | [EmberVox-1.0.0-linux-amd64.deb](https://github.com/YoussefS3eed/EmberVox/releases/download/v1.0.0/EmberVox-1.0.0-linux-amd64.deb) | `35.41 MB` |
| **Linux** | Debian / Ubuntu `arm64` (`.deb`) | [EmberVox-1.0.0-linux-arm64.deb](https://github.com/YoussefS3eed/EmberVox/releases/download/v1.0.0/EmberVox-1.0.0-linux-arm64.deb) | `32.73 MB` |
| **Linux** | Fedora / RHEL / openSUSE `x86_64` (`.rpm`) | [EmberVox-1.0.0-linux-x86_64.rpm](https://github.com/YoussefS3eed/EmberVox/releases/download/v1.0.0/EmberVox-1.0.0-linux-x86_64.rpm) | `44.39 MB` |
| **Linux** | Universal `x86_64` (`.AppImage`) | [EmberVox-1.0.0-linux-x86_64.AppImage](https://github.com/YoussefS3eed/EmberVox/releases/download/v1.0.0/EmberVox-1.0.0-linux-x86_64.AppImage) | `41.60 MB` |

### Quick Install

- **Windows (`.msi`):** Double-click **`EmberVox-1.0.0-win-x64.msi`**. Self-contained (no separate `.NET` runtime required). Installs per-user to `%LOCALAPPDATA%\Programs\EmberVox` with Start Menu and Desktop shortcuts and clean uninstall.
- **macOS (`.dmg`):** Open the `.dmg` and drag **EmberVox** into **`Applications`**. Because the build is ad-hoc signed, if Gatekeeper warns run:
  ```bash
  xattr -cr /Applications/EmberVox.app
  ```
  Grant **Microphone** permission (and **Accessibility** for auto-paste). For audio capture, install `ffmpeg` (`brew install ffmpeg`) or `sox` (`brew install sox`).
- **Linux (`.deb` / `.rpm` / `.AppImage`):**
  ```bash
  # Debian / Ubuntu
  sudo dpkg -i EmberVox-1.0.0-linux-amd64.deb       # or arm64

  # Fedora / RHEL / openSUSE
  sudo rpm -i EmberVox-1.0.0-linux-x86_64.rpm

  # Universal AppImage
  chmod +x EmberVox-1.0.0-linux-x86_64.AppImage
  ./EmberVox-1.0.0-linux-x86_64.AppImage
  ```
  *Optional runtime tools for clipboard paste &amp; audio capture:*
  - **X11:** `sudo apt install xclip xdotool pulseaudio-utils`
  - **Wayland:** `sudo apt install wl-clipboard wtype pipewire`

---

## Key Features

- **Hybrid Cloud + Offline Engine**
  - **Hybrid Auto (default):** Transcribes fast in the cloud and automatically falls back to a preloaded local `whisper.cpp` model if offline, timed out, or unconfigured.
  - **Cloud Only:** Use your own API key with no local fallback.
  - **Offline Only:** 100% private local transcription using `Whisper.net` + GGML models downloaded inside Settings.
- **Supported Providers**
  - **Stage 1 (Speech-to-Text):** Google Gemini (`gemini-3.1-flash-lite` single-pass default), NVIDIA NIM (Whisper / Parakeet / Canary), Groq Whisper (`whisper-large-v3-turbo`), OpenAI (`whisper-1`), Deepgram (`nova-3`), Custom OpenAI-Compatible endpoint, and Local `whisper.cpp`.
  - **Stage 2 (Context-Aware Rewrite):** Single-Pass (skip Stage 2 when using Gemini), Google Gemini, NVIDIA NIM (`<think>` tag stripping included), Groq Llama, OpenAI, Local Ollama (`http://localhost:11434/v1`), or Off.
- **Bilingual Arabic &amp; English Output**
  - **`English` mode:** Clean, natural English translation with strict anti-transliteration prompts.
  - **`As spoken` mode:** Dual-script preservation (Arabic in Arabic script, English words/names in Latin script) with automatic filler cleanup.
- **Context-Aware Vocabulary**
  - Define `Should be`, multiple `Heard as` entries with independent **`When it fits`** vs **`Always`** rules, and an optional semantic `Note` so homophones are resolved from sentence meaning (never reading your screen).
  - Click-to-fix directly from **Home** or **History**.
- **Bluetooth HFP Warmup FSM &amp; Multipoint Priority**
  - Handles cold Bluetooth headset wake-up, 640 ms dropout recovery, 30-second keep-awake window, and silent Hands-Free AG render keep-alive so multipoint headsets can claim microphone priority cleanly.
- **Non-Activating Floating Dictation Pill**
  - Compact floating capsule with `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST` so it never steals focus from browser inputs, terminals, or editors.
  - Live voice-reactive waveform, `Hold` to talk, `Double-tap` hands-free mode, and `Esc` to discard.
- **Interactive Shortcut Recorder**
  - Customize your global dictation chord with side-specific modifiers, conflict checks, and live `Hold` / `Double-tap` verification.
- **4 Built-In Live Themes**
  - Ocean Dark (default), Ocean Light, Ember Orange, and Deep Teal.
- **Privacy &amp; Local Encryption**
  - Every transcript, raw transcript, recording, and vocabulary entry is encrypted per row with **AES-256-GCM** (table/row-bound AAD) inside local **SQLite (WAL mode)**.
  - API keys and the database master key are stored separately via the OS secret vault (**Windows DPAPI** / **macOS Keychain** / **Linux Secret Service**) — never written to plaintext SQLite or logs.
  - Optional encrypted local WAV playback with configurable retention (`Off`, `7`, `30`, `90` days) and RAM-only search.

---

## Configuration

EmberVox uses **bring-your-own-keys** (or runs 100% offline):
1. Open **Settings → Engine &amp; Hybrid Cloud / Offline → API Key Vault**.
2. Paste and **Save** keys for any provider you use (each key is stored independently in your OS secret vault).
3. Use **Fetch Live Models** and **Test Model** to verify connectivity for Stage 1 and Stage 2.
4. For offline dictation or automatic fallback, download `ggml-base.bin`, `ggml-small.bin`, or `ggml-large-v3-turbo-q5_0.bin` under **Offline whisper.cpp Models**.

Default Windows shortcut: hold **`Ctrl+Win`** to talk and release to paste; double-tap for hands-free mode; press **`Esc`** to cancel.

---

## Architecture

```text
EmberVox.sln
├── src/
│   ├── EmberVox.Platform.Abstractions/   # Audio, hotkey, text-injection, secret-store & overlay contracts
│   ├── EmberVox.Platform.Windows/        # WASAPI capture/playback, WH_KEYBOARD_LL, clipboard paste & DPAPI vault
│   ├── EmberVox.Platform.MacOS/          # CoreAudio/ffmpeg, Keychain, pbcopy/osascript & LaunchAgent support
│   ├── EmberVox.Platform.Linux/          # PipeWire/PulseAudio, secret-tool, wl-copy/xclip & XDG autostart
│   ├── EmberVox.STT.Abstractions/        # Provider, rewrite, vocabulary & model discovery contracts
│   ├── EmberVox.STT.Providers/           # Gemini, NVIDIA NIM, Groq, OpenAI, Deepgram, whisper.cpp & Hybrid Router
│   ├── EmberVox.Storage/                 # SQLite WAL + AES-256-GCM envelope encryption + retention sweeper
│   ├── EmberVox.Core/                    # DictationOrchestrator, BluetoothWarmupFSM, WavAudioCodec & vocab processor
│   └── EmberVox.Desktop/                 # Avalonia 11.2.7 desktop UI, floating pill, system tray & app icon
├── installer/
│   ├── windows/                          # WiX v5 MSI project & build script
│   ├── macos/                            # .app bundle + .icns + .dmg builder
│   └── linux/                            # .deb, .rpm & .AppImage builder
└── tests/
    └── EmberVox.Tests/                   # xUnit unit tests (56 tests)
```

---

## Building from Source (Developers)

Requires the **.NET 10 SDK** (or newer).

```bash
git clone https://github.com/YoussefS3eed/EmberVox.git
cd EmberVox

# Run all 56 unit tests
dotnet test EmberVox.sln -c Release

# Run the desktop app directly
dotnet run --project src/EmberVox.Desktop/EmberVox.Desktop.csproj -c Release
```

### Build Native Installers Locally

```powershell
# Windows (.msi via WiX Toolset v5)
./installer/windows/build-msi.ps1 -Version 1.0.0
# Output: dist/installers/EmberVox-1.0.0-win-x64.msi
```

```bash
# macOS (.dmg — run on macOS)
chmod +x installer/macos/build-dmg.sh
./installer/macos/build-dmg.sh 1.0.0 arm64   # or x64
# Output: dist/installers/EmberVox-1.0.0-macos-arm64.dmg

# Linux (.deb, .rpm, .AppImage — run on Linux)
chmod +x installer/linux/build-linux-installers.sh
./installer/linux/build-linux-installers.sh 1.0.0
# Outputs in dist/installers/
```

---

## License

Released under the [MIT License](LICENSE) © 2026 Yousef Saeed.
