<p align="center">
  <img src="src/EmberVox.Desktop/Assets/embervox.png" alt="EmberVox Icon" width="88" height="88" />
</p>

<h1 align="center">EmberVox</h1>

<p align="center">
  Hybrid cloud + offline Windows desktop voice dictation built with <strong>.NET 10</strong> and <strong>Avalonia UI</strong>.<br/>
  Bilingual Arabic &amp; English · Context-Aware Vocabulary · Bluetooth HFP Warmup · AES-256-GCM Encrypted History
</p>

<p align="center">
  <a href="https://github.com/YoussefS3eed/EmberVox/releases/tag/v1.0.0"><img alt="Release v1.0.0" src="https://img.shields.io/badge/release-v1.0.0-5BD0D6?style=flat-square" /></a>
  <img alt="Platform Windows x64" src="https://img.shields.io/badge/platform-Windows%20x64-17212B?style=flat-square" />
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square" />
  <a href="LICENSE"><img alt="License MIT" src="https://img.shields.io/badge/license-MIT-4ADE80?style=flat-square" /></a>
</p>

> **Maintenance Status — Final As-Is Release (`v1.0.0`)**  
> **EmberVox v1.0.0 is a completed, as-is release.** Do not expect future updates, bug fixes, or new features. You are welcome to fork, modify, and build upon it under the [MIT License](LICENSE).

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
  - API keys and the database master key are stored separately via **Windows DPAPI** (`CurrentUser`) — never written to plaintext SQLite or logs.
  - Optional encrypted local WAV playback with configurable retention (`Off`, `7`, `30`, `90` days) and RAM-only search.

---

## Architecture

```text
EmberVox.sln
├── src/
│   ├── EmberVox.Platform.Abstractions/   # Audio, hotkey, text-injection, secret-store & overlay contracts
│   ├── EmberVox.STT.Abstractions/        # Provider, rewrite, vocabulary & model discovery contracts
│   ├── EmberVox.STT.Providers/           # Gemini, NVIDIA NIM, Groq, OpenAI, Deepgram, whisper.cpp & Hybrid Router
│   ├── EmberVox.Storage/                 # SQLite WAL + AES-256-GCM envelope encryption + retention sweeper
│   ├── EmberVox.Core/                    # DictationOrchestrator, BluetoothWarmupFSM, WavAudioCodec & vocab processor
│   ├── EmberVox.Platform.Windows/        # WASAPI capture/playback, WH_KEYBOARD_LL, clipboard paste & DPAPI vault
│   └── EmberVox.Desktop/                 # Avalonia 11.2.7 desktop UI, floating pill, system tray & app icon
└── tests/
    └── EmberVox.Tests/                   # xUnit unit tests (56 tests)
```

---

## Installation, Building &amp; Distribution

### 1. Windows (`win-x64` &amp; `win-arm64`) — Supported Out of the Box in `v1.0.0`

#### End-User Installation (Prebuilt Release)
1. Download **`EmberVox-v1.0.0-win-x64.zip`** from the [v1.0.0 Release page](https://github.com/YoussefS3eed/EmberVox/releases/tag/v1.0.0).
2. Install the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) if not already present (for framework-dependent builds).
3. Extract the zip to a folder of your choice (e.g., `%LOCALAPPDATA%\Programs\EmberVox`) and run **`EmberVox.Desktop.exe`**.

#### Building &amp; Running from Source
Requires Windows (`win-x64` or `win-arm64`) and the **.NET 10 SDK** (or newer).

```powershell
git clone https://github.com/YoussefS3eed/EmberVox.git
cd EmberVox

# Restore, build, and run all 56 unit tests
dotnet test EmberVox.sln -c Release

# Run the desktop application
dotnet run --project src/EmberVox.Desktop/EmberVox.Desktop.csproj -c Release
```

#### Packaging &amp; Distributing Portable / Self-Contained Builds

```powershell
# Framework-dependent compact build (~31 MB after stripping non-Windows runtimes)
dotnet publish src/EmberVox.Desktop/EmberVox.Desktop.csproj -c Release -r win-x64 --no-self-contained -o dist/EmberVox-win-x64

# Self-contained build (no .NET runtime required on target PC)
dotnet publish src/EmberVox.Desktop/EmberVox.Desktop.csproj -c Release -r win-x64 --self-contained true -o dist/EmberVox-win-x64-selfcontained

# Windows ARM64 build
dotnet publish src/EmberVox.Desktop/EmberVox.Desktop.csproj -c Release -r win-arm64 --self-contained true -o dist/EmberVox-win-arm64

# Strip non-target native runtime folders to shrink distribution size
Get-ChildItem dist/EmberVox-win-x64/runtimes -Directory | Where-Object { $_.Name -ne "win-x64" } | Remove-Item -Recurse -Force

# Zip for distribution
Compress-Archive -Path "dist/EmberVox-win-x64/*" -DestinationPath "dist/EmberVox-v1.0.0-win-x64.zip" -CompressionLevel Optimal
```

---

### 2. macOS (`osx-arm64` Apple Silicon &amp; `osx-x64` Intel) — Porting, Building &amp; Distribution Guide

> **Platform Status:** `v1.0.0` ships with **`EmberVox.Platform.Windows` (`net10.0-windows`) only**. The Avalonia UI, Core orchestrator, Hybrid STT providers, and AES-256-GCM SQLite storage are already cross-platform behind `EmberVox.Platform.Abstractions`. Because `v1.0.0` is a final as-is release with no planned updates, macOS support requires a **community fork**.

#### Step 1 — Implement `EmberVox.Platform.MacOS`
Create `src/EmberVox.Platform.MacOS/EmberVox.Platform.MacOS.csproj` (`net10.0`) referencing `EmberVox.Platform.Abstractions`, and implement these contracts:
- **`IAudioCaptureService` / `IAudioPlaybackService`:** CoreAudio / `AVAudioEngine` (`AVAudioInputNode` resampled to 16 kHz mono Float32, Bluetooth transport detection via `kAudioDevicePropertyTransportType`, 30s discard-only keep-awake).
- **`IGlobalHotkeyService`:** `CGEventTapCreate` (`kCGSessionEventTap`) for hold-to-talk, double-tap hands-free, and `Esc` cancel *(requires macOS **Accessibility** and **Input Monitoring** permissions)*.
- **`ITextInjectionService`:** `NSPasteboard` atomic save → write → synthetic `Cmd+V` (`CGEvent`) → restore, plus `NSWorkspace.FrontmostApplication` for active app context.
- **`ISecretStore`:** macOS **Keychain Services** (`SecItemAdd` / `SecItemCopyMatching` / `SecItemDelete`).
- **`IOverlayWindowAdapter`:** Non-activating floating `NSPanel` (`NSWindowStyleMaskNonactivatingPanel`, `NSFloatingWindowLevel`, `CanJoinAllSpaces | FullScreenAuxiliary`).
- **Launch at login:** `SMAppService` or user LaunchAgent plist under `~/Library/LaunchAgents/`.

#### Step 2 — Switch `EmberVox.Desktop.csproj` to Conditional TFM
Use `<TargetFramework>net10.0</TargetFramework>` when building on macOS, conditionally reference `EmberVox.Platform.MacOS`, and wire it into `App.axaml.cs`.

#### Step 3 — Publish &amp; Package as `.app` / `.dmg`

```bash
# Publish for Apple Silicon (use -r osx-x64 for Intel Macs)
dotnet publish src/EmberVox.Desktop/EmberVox.Desktop.csproj -c Release -r osx-arm64 --self-contained true -o dist/osx-arm64

# Wrap inside an EmberVox.app bundle structure
mkdir -p "dist/EmberVox.app/Contents/MacOS" "dist/EmberVox.app/Contents/Resources"
cp -R dist/osx-arm64/* "dist/EmberVox.app/Contents/MacOS/"
cp src/EmberVox.Desktop/Assets/embervox.png "dist/EmberVox.app/Contents/Resources/"
# Add Contents/Info.plist (CFBundleExecutable=EmberVox.Desktop, NSMicrophoneUsageDescription, LSUIElement=true)

# Ad-hoc sign for local testing (or replace '-' with your Developer ID Application certificate)
codesign --force --deep --sign - "dist/EmberVox.app"

# Package for distribution (.zip or .dmg)
ditto -c -k --keepParent "dist/EmberVox.app" "dist/EmberVox-osx-arm64.zip"
# Optional DMG:
hdiutil create -volname "EmberVox" -srcfolder "dist/EmberVox.app" -ov -format UDZO "dist/EmberVox-osx-arm64.dmg"
```

---

### 3. Linux (`linux-x64` &amp; `linux-arm64`, X11 / Wayland) — Porting, Building &amp; Distribution Guide

> **Platform Status:** `v1.0.0` ships with **`EmberVox.Platform.Windows` (`net10.0-windows`) only**. Running on Linux requires implementing **`EmberVox.Platform.Linux`** in a community fork.

#### Step 1 — Implement `EmberVox.Platform.Linux`
Create `src/EmberVox.Platform.Linux/EmberVox.Platform.Linux.csproj` (`net10.0`) referencing `EmberVox.Platform.Abstractions`, and implement these contracts:
- **`IAudioCaptureService` / `IAudioPlaybackService`:** PipeWire / PulseAudio (`libpulse-simple` / `pw-pulse` compatibility layer) or ALSA capture at 16 kHz mono Float32, detecting BlueZ HFP sources (`device.api == "bluez5"`).
- **`IGlobalHotkeyService`:**
  - **X11:** Passive `XRecord` or `XGrabKey` listener.
  - **Wayland:** `org.freedesktop.portal.GlobalShortcuts` via D-Bus (e.g., `Tmds.DBus.Protocol`), recommending tap-to-toggle if a compositor lacks key-release events.
- **`ITextInjectionService`:** Atomic clipboard save → write → paste → restore using **`xclip` + `xdotool`** (X11) or **`wl-copy` + `wtype` / `ydotool`** (Wayland), using `Ctrl+Shift+V` for detected terminals.
- **`ISecretStore`:** Freedesktop Secret Service (`org.freedesktop.secrets` / `libsecret` / GNOME Keyring / KWallet).
- **`IOverlayWindowAdapter`:** `_NET_WM_WINDOW_TYPE_DOCK` + `WM_HINTS.input = False` on X11, or `wlr-layer-shell` / borderless utility window on Wayland.
- **Launch at login:** Write an XDG desktop entry to `~/.config/autostart/embervox.desktop`.

#### Step 2 — Switch `EmberVox.Desktop.csproj` to Conditional TFM
Use `<TargetFramework>net10.0</TargetFramework>` when building on Linux, conditionally reference `EmberVox.Platform.Linux`, and wire it into `App.axaml.cs`.

#### Step 3 — Publish &amp; Package (`.tar.gz`, `.AppImage`, or `.deb`)

```bash
# Publish for Linux x64 (use -r linux-arm64 for ARM64)
dotnet publish src/EmberVox.Desktop/EmberVox.Desktop.csproj -c Release -r linux-x64 --self-contained true -o dist/EmberVox-linux-x64

# Strip non-linux-x64 native runtimes if present
find dist/EmberVox-linux-x64/runtimes -mindepth 1 -maxdepth 1 -type d ! -name "linux-x64" -exec rm -rf {} +

# Option A: Portable tarball
tar -czf dist/EmberVox-linux-x64.tar.gz -C dist EmberVox-linux-x64

# Option B: AppImage (using appimagetool + AppDir containing embervox.desktop & embervox.png)
mkdir -p dist/EmberVox.AppDir/usr/bin dist/EmberVox.AppDir/usr/share/icons/hicolor/256x256/apps
cp -R dist/EmberVox-linux-x64/* dist/EmberVox.AppDir/usr/bin/
cp src/EmberVox.Desktop/Assets/embervox.png dist/EmberVox.AppDir/usr/share/icons/hicolor/256x256/apps/embervox.png
# Add AppRun + embervox.desktop, then:
appimagetool dist/EmberVox.AppDir dist/EmberVox-x86_64.AppImage

# Option C: Debian / Ubuntu .deb package (dpkg-deb --build)
# Place binaries in /opt/embervox/, symlink /usr/local/bin/embervox,
# add /usr/share/applications/embervox.desktop + icon, and create DEBIAN/control.
```

---

## Configuration

EmberVox uses **bring-your-own-keys** (or runs 100% offline):
1. Open **Settings → Engine & Hybrid Cloud / Offline → API Key Vault (Windows DPAPI)**.
2. Paste and **Save** keys for any provider you use (each key is stored independently in Windows DPAPI).
3. Use **Fetch Live Models** and **Test Model** to verify connectivity for Stage 1 and Stage 2.
4. For offline dictation or automatic fallback, download `ggml-base.bin`, `ggml-small.bin`, or `ggml-large-v3-turbo-q5_0.bin` under **Offline whisper.cpp Models**.

Default shortcut: hold **`Ctrl+Win`** to talk and release to paste; double-tap for hands-free mode; press **`Esc`** to cancel.

---

## License

Released under the [MIT License](LICENSE) © 2026 Yousef Saeed.
