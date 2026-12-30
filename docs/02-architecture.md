# Cross-Platform Solution Architecture

> **Stack:** C# / .NET 10 · Avalonia UI 11.x · SkiaSharp / HarfBuzzSharp · NativeAOT-First · Clean-Room Modular Architecture  
> **Targets:** Windows (`win-x64`, `win-arm64`), macOS (`osx-arm64`, `osx-x64`), Linux (`linux-x64`, `linux-arm64`)

---

## 1. High-Level Solution Topology

To guarantee crisp platform isolation, zero OS-specific leakage into business logic, and deterministic NativeAOT trimming, the solution is divided into focused assemblies with strict unidirectional dependencies.

```mermaid
graph TD
    Desktop["EmberVox.Desktop<br/>(Composition Root, DI, Startup, Velopack)"]
    UI["EmberVox.UI<br/>(Avalonia Views, ViewModels, Orange Theme, Skia Pill)"]
    Core["EmberVox.Core<br/>(Dictation Orchestrator, BT Warmup FSM, Metrics, Vocabulary)"]
    STT_Abs["EmberVox.STT.Abstractions<br/>(ISttProvider, AudioFrame, TranscriptEvent)"]
    STT_Impl["EmberVox.STT.Providers<br/>(Whisper.cpp, Deepgram WS, OpenAI, Groq, Custom WS)"]
    Storage["EmberVox.Storage<br/>(SQLite + AES-256-GCM Envelope Encryption)"]
    Plat_Abs["EmberVox.Platform.Abstractions<br/>(IAudioCapture, IGlobalHotkey, ITextInjector, ISecretStore)"]
    Plat_Win["EmberVox.Platform.Windows<br/>(WASAPI, WH_KEYBOARD_LL, SendInput, DPAPI)"]
    Plat_Mac["EmberVox.Platform.MacOS<br/>(AVAudioEngine, CGEventTap, NSPanel, Keychain)"]
    Plat_Lin["EmberVox.Platform.Linux<br/>(PipeWire/Pulse, X11/Wayland, libsecret)"]
    Tests["EmberVox.Tests<br/>(xUnit, Fake Platform & STT Harnesses)"]

    Desktop --> UI
    Desktop --> Core
    Desktop --> STT_Impl
    Desktop --> Storage
    Desktop --> Plat_Win
    Desktop --> Plat_Mac
    Desktop --> Plat_Lin

    UI --> Core
    UI --> Plat_Abs
    Core --> STT_Abs
    Core --> Plat_Abs
    Core --> Storage

    STT_Impl --> STT_Abs
    Storage --> Plat_Abs
    Plat_Win --> Plat_Abs
    Plat_Mac --> Plat_Abs
    Plat_Lin --> Plat_Abs
    Tests --> Core
    Tests --> Storage
    Tests --> STT_Impl
```

### Repository & Project Layout

```text
EmberVox/
├── docs/                                # Phase 1 specifications & architecture
├── design/                              # Visual prototypes (theme-preview.html)
├── src/
│   ├── EmberVox.Core/                   # Pure C# domain engine, FSMs, vocabulary, WPM analytics
│   ├── EmberVox.STT.Abstractions/       # Provider contracts, streaming events, capabilities
│   ├── EmberVox.STT.Providers/          # WhisperLocal, DeepgramWs, OpenAi, Groq, CustomWs
│   ├── EmberVox.Storage/                # Encrypted SQLite store, migrations, crash WAL
│   ├── EmberVox.Platform.Abstractions/  # OS service interfaces & capability flags
│   ├── EmberVox.Platform.Windows/       # Win32 / WASAPI / DPAPI / Bluetooth endpoint interop
│   ├── EmberVox.Platform.MacOS/         # CoreAudio / CoreGraphics / AppKit / Keychain interop
│   ├── EmberVox.Platform.Linux/         # PipeWire-Pulse / X11-Wayland / D-Bus Secret Service
│   ├── EmberVox.UI/                     # Avalonia AXAML, Orange Design System, ViewModels, Skia Pill
│   └── EmberVox.Desktop/                # Entry point, conditional OS project refs, Velopack bootstrap
└── tests/
    └── EmberVox.Tests/                  # Unit, state-machine, encryption, and pipeline integration tests
```

> **Conditional Compilation in `EmberVox.Desktop.csproj`:** Each target RID (`win-*`, `osx-*`, `linux-*`) references **only** its corresponding `EmberVox.Platform.*` project so no dead OS bindings or native libraries ship in other platforms' bundles.

---

## 2. .NET 10 + Avalonia + NativeAOT Feasibility Analysis

Estarsel 0.1.7 proved that **.NET 10 + Avalonia + NativeAOT** delivers an instant-boot, self-contained native binary without requiring a preinstalled .NET runtime. Below is our cross-platform AOT engineering assessment and risk-mitigation plan:

| Dimension | Windows (`win-x64` / `arm64`) | macOS (`osx-arm64` / `x64`) | Linux (`linux-x64` / `arm64`) | Engineering Constraint & Mitigation |
| :--- | :---: | :---: | :---: | :--- |
| **NativeAOT Compilation** | **Full Support** | **Full Support** | **Full Support** | Enforce `<PublishAot>true</PublishAot>`, `<TrimMode>full</TrimMode>`, and zero reflection warnings in CI from Phase 2. |
| **Avalonia UI 11.2+ AOT** | **Verified** | **Verified** | **Verified** | Use compiled bindings (`x:CompileBindings="True"`), avoid runtime reflection converters, and register Avalonia `Skia` + `HarfBuzz` native runtimes cleanly. |
| **JSON Serialization** | **AOT-Safe** | **AOT-Safe** | **AOT-Safe** | Use `System.Text.Json` `[JsonSerializable]` source generators exclusively for settings, provider payloads, and WebSocket envelopes. |
| **DI & MVVM** | **AOT-Safe** | **AOT-Safe** | **AOT-Safe** | Use `CommunityToolkit.Mvvm` (source-generated `[ObservableProperty]` / `[RelayCommand]`) and manual/source-generated DI (e.g., `Jab` or explicit factory wiring—zero reflection scanning). |
| **Native P/Invoke Interop** | **AOT-Safe** | **AOT-Safe** | **AOT-Safe** | Use .NET `[LibraryImport]` source-generated marshalling (`AllowUnsafeBlocks`) instead of legacy `[DllImport]` runtime stub generation. |
| **SQLite + Encryption** | **AOT-Safe** | **AOT-Safe** | **AOT-Safe** | Use `Microsoft.Data.Sqlite` + `SQLitePCLRaw.bundle_e_sqlite3` (explicit `Batteries_V2.Init()`) with **application-level AES-256-GCM** envelope encryption via `System.Security.Cryptography.AesGcm` (OS-native CNG/Security.framework/OpenSSL). Avoids native SQLCipher compilation headaches across 6 RIDs. |
| **Local Whisper Inference** | **Native C API** | **Native Metal C API** | **Native Vulkan/CPU C API** | Load `libwhisper` dynamically (`NativeLibrary.TryLoad`) as an optional on-demand runtime pack so the core installer stays slim (`~25–35 MB`) and AOT-clean. |

### Contingency Fallback Policy
If any specific RID encounters a third-party NativeAOT regression during beta testing, the build system supports toggling `<PublishAot>false</PublishAot>` + `<PublishSingleFile>true</PublishSingleFile>` + `<PublishReadyToRun>true</PublishReadyToRun>` per-RID without changing a single line of application code.

---

## 3. Core Platform Abstraction Contracts (`EmberVox.Platform.Abstractions`)

All OS differences sit behind five narrow, strongly-typed interfaces:

```csharp
public interface IAudioCaptureService : IAsyncDisposable
{
    event EventHandler<AudioFrameEventArgs>? FrameCaptured;
    event EventHandler<AudioDeviceStateChangedEventArgs>? DeviceStateChanged;

    IReadOnlyList<AudioInputDevice> EnumerateDevices();
    AudioInputDevice? GetDefaultDevice();
    Task StartCaptureAsync(string? deviceId, AudioCaptureOptions options, CancellationToken ct);
    Task StopCaptureAsync(CancellationToken ct);
    Task WarmupBluetoothKeepAwakeAsync(string deviceId, TimeSpan holdDuration, CancellationToken ct);
}

public interface IGlobalHotkeyService : IDisposable
{
    event EventHandler<HotkeyEventArgs>? HotkeyPressed;
    event EventHandler<HotkeyEventArgs>? HotkeyReleased;

    HotkeyRegistrationResult Register(HotkeyGesture gesture, HotkeyTriggerMode mode);
    void UnregisterAll();
    bool RequiresUserPermissionPrompt { get; }
    HotkeyBackendCapability Capabilities { get; }
}

public interface ITextInjectionService
{
    Task<TextInjectionResult> InjectTextAsync(string text, TextInjectionOptions options, CancellationToken ct);
    ActiveAppContext? GetActiveApplicationContext();
}

public interface ISecretStore
{
    Task SetSecretAsync(string key, ReadOnlyMemory<byte> plaintext, CancellationToken ct = default);
    Task<byte[]?> GetSecretAsync(string key, CancellationToken ct = default);
    Task DeleteSecretAsync(string key, CancellationToken ct = default);
}

public interface IOverlayWindowAdapter
{
    void ConfigureAsNonActivatingFloatingPill(nint nativeWindowHandle);
    void PositionNearCursorOrBottomCenter(nint nativeWindowHandle, PillPositionPreference pref);
}
```

---

## 4. OS-Specific Platform Adapter Design

### 4.1 Audio Capture (`16 kHz · 1 Channel Mono · Float32 PCM`)

| Concern | Windows (`Platform.Windows`) | macOS (`Platform.MacOS`) | Linux (`Platform.Linux`) |
| :--- | :--- | :--- | :--- |
| **Native API** | **WASAPI** (`IMMDeviceEnumerator`, `IAudioClient3` / `IAudioClient`, `IAudioCaptureClient`) in Shared Event-Driven Mode. | **CoreAudio / `AVAudioEngine`** (`AudioUnit` / `AVAudioInputNode` with `AVAudioConverter` to 16 kHz Mono Float32). | **PipeWire / PulseAudio** via thin `libpulse-simple` / `miniaudio` C shim (`pw-pulse` compatibility layer works natively on modern PipeWire distros). |
| **Resampling** | Built-in `AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM \| SRC_DEFAULT_QUALITY` or high-quality linear/SpeexDSP resampler in `Core`. | `AVAudioConverter` hardware-accelerated sample rate & channel conversion. | PipeWire/PulseAudio native stream format negotiation (`PA_SAMPLE_FLOAT32LE`, 16 kHz, 1 ch) + fallback resampler in `Core`. |
| **Bluetooth HFP Detection** | Inspect `PKEY_Device_EnumeratorName` (`BTHENUM` / `BTHHFENUM`) + `DEVPROPKEY` transport type to flag Bluetooth HFP endpoints automatically. | Query CoreAudio `kAudioDevicePropertyTransportType == kAudioDeviceTransportTypeBluetooth` / `BluetoothLE`. | Query PulseAudio/PipeWire source properties (`device.api == "bluez5"` or `bluetooth.protocol == "headset_head_unit"`). |
| **30s Keep-Awake Strategy** | Keep a silent/parked `IAudioCaptureClient` stream open for 30s post-utterance, discarding incoming frames while `IsDictating == false`, then cleanly releasing `IAudioClient` so A2DP high-quality music resumes. | Maintain the `AVAudioInputNode` tap active (discarding buffers) for 30s after release, then call `engine.Stop()` to release Bluetooth HFP SCO link. | Hold the PulseAudio/PipeWire capture handle open for 30s in idle-drain mode, then close the stream so WirePlumber switches the headset back to `a2dp-sink`. |
| **Hot-Plug & Dropout Recovery** | `IMMNotificationClient` + `AUDCLNT_E_DEVICE_INVALIDATED` + zero-RMS silence watchdog (`>650ms` flatline on BT triggers `Pause for a moment`). | `kAudioHardwarePropertyDefaultInputDevice` listener + `AVAudioEngineConfigurationChange` notification + flatline watchdog. | PulseAudio subscription callback (`PA_SUBSCRIPTION_MASK_SOURCE`) + stream read timeout / flatline watchdog. |

### 4.2 Global Keyboard Hooks & Hotkeys

| Concern | Windows | macOS | Linux (X11 & Wayland) |
| :--- | :--- | :--- | :--- |
| **Default Hotkey** | `Ctrl + Win` (hold-to-talk) | `Option + Space` or `Right Option` / `Fn` | `Ctrl + Super` (X11) / Portal-bound shortcut (Wayland) |
| **Mechanism** | Low-level hook `SetWindowsHookEx(WH_KEYBOARD_LL)` on a dedicated high-priority message pump thread. | `CGEventTapCreate(kCGSessionEventTap, kCGHeadInsertEventTap, ...)` for `KeyDown`, `KeyUp`, `FlagsChanged`. | **X11:** `XRecord` extension (passive non-grabbing key down/up monitoring) or `XGrabKey`.<br>**Wayland:** `org.freedesktop.portal.GlobalShortcuts` via D-Bus (`Tmds.DBus.Protocol`, AOT-safe). Optional privileged `/dev/input` (`evdev`) companion helper for compositors lacking portal hold-release events. |
| **OS Side-Effect Suppression** | **Critical for `Ctrl+Win`:** On Windows, releasing `Win` normally opens the Start Menu. When `Ctrl+Win` is detected as a dictation chord, inject a harmless masked sentinel key (`VK_NONAME` / `0xFF`) before `LWin` up so Windows suppresses Start Menu activation without breaking normal `Win` shortcuts! | Consume only the exact chord when active; avoid swallowing lone modifier taps. | On Wayland where GlobalShortcuts portals may only emit `Activated` (press) without `Deactivated` (release) on older portals, automatically recommend **Tap-to-Toggle** mode in Settings with a clear badge. |
| **Permissions UX** | No admin rights required for normal apps. (Elevated target windows require UIAccess manifest or clipboard fallback.) | Requires **Accessibility** & **Input Monitoring** permissions. Dedicated onboarding modal with deep links (`x-apple.systempreferences:com.apple.preference.security?Privacy_ListenEvent`). | X11: none. Wayland: portal dialog granted by user desktop environment (GNOME/KDE/Hyprland). |

### 4.3 Text Injection into Active Focused App

Reliability across browsers, Electron apps (VS Code, Slack, Discord), native terminals, and legacy apps requires a **dual-strategy injector** with per-app heuristics:

1. **Primary Strategy — Direct Unicode Keystroke Injection (short bursts `< 80 chars` where supported):**
   - **Windows:** `SendInput` with `INPUT_KEYBOARD` + `KEYEVENTF_UNICODE` (properly splitting UTF-16 surrogate pairs for emojis).
   - **macOS:** `CGEventCreateKeyboardEvent` + `CGEventKeyboardSetUnicodeString` posted to `kCGHIDEventTap`.
   - **Linux X11:** `XTestFakeKeyEvent` / transient keysym mapping.
2. **Primary for Long Utterances & Fallback — Atomic Clipboard Save → Paste → Restore:**
   - Snapshot current clipboard formats (text + optional metadata).
   - Write UTF-8 dictated text to OS clipboard.
   - Emit synthetic paste chord: `Ctrl+V` (Windows/Linux GUI), `Ctrl+Shift+V` (detected Linux terminals like Kitty/Alacritty/GNOME Terminal), `Cmd+V` (macOS).
   - Wait `120–180 ms` (configurable) for the target app to consume the paste event, then restore the user's previous clipboard contents.
   - **Wayland Specifics:** Use `wtype` (if compositor supports `virtual-keyboard-unstable-v1`), `ydotool` (if `ydotoold` daemon is available), or **Safe Clipboard Copy + Toast** (`"Copied — press Ctrl+V"`) when running in locked-down Wayland sandboxes (e.g., GNOME without `ydotool`).

### 4.4 Non-Activating Floating Dictation Pill (`IOverlayWindowAdapter`)

The floating pill must appear above every window (including fullscreen apps) while **never** stealing keyboard focus:
- **Windows:** Win32 extended styles `WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TOOLWINDOW` + `SW_SHOWNOACTIVATE` + optional `WS_EX_TRANSPARENT` hit-test toggle when non-interactive.
- **macOS:** Configure Avalonia's backing `NSWindow` / `NSPanel` with `NSWindowStyleMaskNonactivatingPanel`, `NSFloatingWindowLevel` (or `kCGStatusWindowLevel`), and `NSWindowCollectionBehaviorCanJoinAllSpaces | NSWindowCollectionBehaviorFullScreenAuxiliary`.
- **Linux:** On X11, set `_NET_WM_WINDOW_TYPE_DOCK` / `_NET_WM_STATE_ABOVE` + `WM_HINTS.input = False`. On Wayland, use `wlr-layer-shell` where supported (KDE/Hyprland/Sway) or borderless topmost utility window with `Focusable = false` on GNOME.

### 4.5 OS Secure Credential & Master Key Storage (`ISecretStore`)

All STT API keys and the local **256-bit Master Encryption Key (MEK)** for history storage are protected by native OS vaults:
- **Windows:** **DPAPI** (`CryptProtectData` with `CRYPTPROTECT_UI_FORBIDDEN`, user-scoped) storing wrapped blobs in `%LOCALAPPDATA%\EmberVox\vault\`.
- **macOS:** **Keychain Services** (`SecItemAdd` / `SecItemCopyMatching` under service `com.embervox.desktop`).
- **Linux:** **Freedesktop Secret Service** (`org.freedesktop.secrets` via `Tmds.DBus.Protocol` / `libsecret`). If no keyring daemon is running (minimal window managers), prompt user once to enable a passphrase-derived key (`Argon2id`) or store a `0600`-permissioned local keyfile with an explicit security indicator in Settings.

---

## 5. Cross-Cutting Architectural Rules

- **Single-Instance Guard:** Named OS mutex / Unix domain socket ensures launching a second instance focuses the existing window instead of colliding on global hotkeys or audio handles.
- **Zero-Allocation Audio Hot Path:** Audio capture callback pushes 20 ms Float32 slices into a bounded lock-free ring buffer (`System.Threading.Channels` with `ArrayPool<float>.Shared`) so GC pauses never cause audio glitches or dropped words.
- **UI Thread Isolation:** All audio DSP, RMS waveform envelopes, WebSocket I/O, and SQLite encryption run on background threads; the Avalonia UI thread receives throttled 60 Hz immutable snapshots for smooth waveform rendering.
- **Structured Local Logging:** Rolling local diagnostic logs (`%LOCALAPPDATA%\EmberVox\logs\`, `~/Library/Logs/EmberVox/`, `~/.local/state/embervox/logs/`) with strict redaction: **transcripts, audio samples, and API keys are never written to plain-text logs.**
