# System Design — Audio Pipeline, Bluetooth FSM, STT & Encrypted Storage

> **Scope:** Runtime engineering design for `EmberVox.Core`, `EmberVox.STT.*`, `EmberVox.Storage`, and release/update infrastructure.

---

## 1. End-to-End Audio-to-Text Sequence Flow

```mermaid
sequenceDiagram
    actor User
    participant Hotkey as IGlobalHotkeyService
    participant Orch as DictationOrchestrator
    participant BT as BluetoothWarmupFSM
    participant Audio as IAudioCaptureService<br/>(16kHz Mono F32)
    participant Pill as FloatingPill UI
    participant STT as SttPipeline<br/>(WS + HTTP Fallback)
    participant Post as Vocabulary & Mode<br/>Post-Processor
    participant Inject as ITextInjectionService
    participant Store as EncryptedStore<br/>(AES-256-GCM + SQLite)

    User->>Hotkey: Press & hold Ctrl+Win
    Hotkey->>Orch: HotkeyPressed(timestamp)
    Orch->>Inject: GetActiveApplicationContext()
    Orch->>BT: OnDictationRequested(activeDevice)

    alt Wired / USB Receiver OR Bluetooth Already Warm (<30s)
        BT-->>Orch: State = Speaking (0ms warmup)
        Orch->>Pill: Show(Speaking, waveform=live)
    else Cold Bluetooth HFP Headset
        BT-->>Orch: State = WarmingUp
        Orch->>Pill: Show(WarmingUp, "Warming up...")
        Orch->>Audio: StartCaptureAsync(deviceId)
        Audio-->>BT: First non-zero audio frames (~1.2–2.8s)
        BT-->>Orch: State = Speaking ("I can hear you now")
        Orch->>Pill: Transition(Speaking, toast="I can hear you now")
    end

    Orch->>STT: OpenSession(mode=English|AsSpoken, vocabHints)

    loop Every 20ms (320 Float32 samples) while held
        Audio->>Orch: AudioFrame(float[320])
        Orch->>Orch: Append to RollingPCMBuffer (for HTTP fallback)
        Orch->>Pill: PushRmsEnvelope(0..1, 60Hz throttled)
        Orch->>STT: SendFrameAsync(pcm16OrF32)
        opt Streaming Provider
            STT-->>Orch: PartialTranscriptEvent(text)
        end
    end

    User->>Hotkey: Release Ctrl+Win
    Hotkey->>Orch: HotkeyReleased(timestamp)
    Orch->>Pill: Transition(Finalizing)
    Orch->>STT: FinishStreamAsync()

    alt WebSocket Succeeded
        STT-->>Orch: FinalTranscript(rawText, lang, confidence)
    else WebSocket Disconnected / Timed Out
        STT->>STT: Automatic Fallback → Upload RollingPCMBuffer via HTTP Batch
        STT-->>Orch: FinalTranscript(rawText, lang, confidence)
    end

    Orch->>Post: Apply(rawText, writeMode, vocabulary, appContext)
    Post-->>Orch: CleanText
    Orch->>Inject: InjectTextAsync(CleanText)
    Inject-->>Orch: InjectionResult(Method, Success)
    Orch->>Pill: HideWithSubtleFade()

    par Async Persistence & Keep-Awake
        Orch->>Store: SaveEncryptedRecordAsync(CleanText, durationMs, wordCount, provider)
        Orch->>BT: EnterStayingReadyWindow(30s)
    end
```

---

## 2. Bluetooth HFP Warmup & 30-Second Keep-Awake State Machine

Bluetooth headsets operate over two mutually exclusive profiles: **A2DP** (high-fidelity stereo output, no mic) and **HFP/SCO** (bidirectional hands-free voice, lower output quality). Switching from A2DP to HFP takes **1.0–3.0 seconds** on Windows, macOS, and Linux, during which opening a microphone stream yields pure digital silence (`0.0f` samples) or muted frames.

### State Diagram

```mermaid
stateDiagram-v2
    [*] --> Idle

    Idle --> WarmingUp : HotkeyPressed [Bluetooth & Cold]
    Idle --> Speaking : HotkeyPressed [Wired / USB Dongle]

    WarmingUp --> Speaking : ValidAudioDetected<br/>(RMS > floor OR non-zero PCM for 80ms)
    WarmingUp --> WarmupTimeout : Elapsed > 4.5s (no audio)
    WarmingUp --> Idle : HotkeyReleased [Cancelled before ready]

    WarmupTimeout --> Idle : Show hint ("Check headset mic")

    Speaking --> PausedDropout : HeadsetCutout<br/>(DeviceInvalidated OR 650ms exact zero-flatline on BT)
    Speaking --> Finalizing : HotkeyReleased

    PausedDropout --> Speaking : StreamRecovered<br/>(Show "Say again from: ...last 3 words...")
    PausedDropout --> Finalizing : HotkeyReleased [Flush buffered audio before dropout]

    Finalizing --> StayingReady : BluetoothDevice [Start 30s Keep-Awake timer]
    Finalizing --> Idle : WiredOrUsbDevice [Release mic immediately]

    StayingReady --> Speaking : HotkeyPressed [Instant! 0ms warmup]
    StayingReady --> Idle : 30s Timer Expired<br/>(Release mic -> A2DP music quality restored)
    StayingReady --> Idle : DeviceDisconnected
```

### State Details & Pill UI Feedback

| State | Pill Visual | Audio Stream Action | User Copy / Micro-Feedback |
| :--- | :--- | :--- | :--- |
| **`Idle`** | Hidden | Closed (A2DP music at full quality) | Sidebar shows `● Ready · hold Ctrl+Win`. |
| **`WarmingUp`** | Hollow ring `○` + `Warming up...` | Open capture stream; discard zero-filled SCO negotiation buffers; keep 200ms pre-roll once signal arrives. | Subtle amber breathing ring. Do not transcribe silence packets. |
| **`Speaking`** | Solid glowing orange dot `●` + live 60fps waveform | Stream 20ms frames to STT + append to local rolling RAM buffer. | On transition from `WarmingUp → Speaking`, display brief inline whisper cue `"I can hear you now"` (1.4s fade) + optional soft 12ms audio chime. |
| **`PausedDropout`** | Hollow ring `○` + animated dashed line `- - - - - -` | Attempt silent WASAPI/CoreAudio/PipeWire stream reopen every 250ms (up to 8s). Preserve pre-dropout transcript segment. | Pill subtitle shows `"Pause for a moment"`; once stream resumes, shows last 3–4 confirmed words (`"Continue from: '...in the budget'"`) so the user knows where to resume. |
| **`Finalizing`** | Subtle pulsing orange bar | Stop recording new frames; flush trailing 180ms tail buffer to STT so final syllables aren't clipped. | Transitions to hidden once text is injected (typically `<350ms`). |
| **`StayingReady`** | Hidden (optional subtle tray icon badge) | Keep capture handle open in **discard-only** mode for `30s` (configurable `0–60s` in Settings). Zero audio is stored or sent to STT during this window. | If user presses hotkey within 30s, transitions instantaneously to `Speaking` with zero Bluetooth delay. At `t=30s`, closes mic handle so music returns to stereo A2DP. |

### Detecting Real Signal vs. Bluetooth HFP Mute
When a Bluetooth mic is warming up, the OS returns frames of identical `0.0f` values (exact digital zero) rather than normal microphone thermal noise (`RMS ≈ 1e-5` to `1e-3`).
- **Warmup completion trigger:** 4 consecutive 20ms frames (`80ms`) containing at least one sample with `|sample| > 1e-6f` (non-zero ADC noise floor proves the SCO radio link is live, even if the user hasn't spoken yet!).
- **Dropout trigger:** `DeviceInvalidated` OS callback **OR** `32` consecutive 20ms frames (`640ms`) of exact `0.0f` bit-zero values while `IsBluetooth == true`.

---

## 3. WebSocket Streaming + HTTP Fallback Pipeline

To deliver sub-400ms perceived latency without sacrificing reliability on flaky Wi-Fi or corporate proxies, `SttPipeline` implements a **dual-path resilient transport**:

1. **Rolling In-Memory Audio Buffer (Safety Net):**
   - Every dictation session writes its raw 16 kHz mono PCM16 frames to an in-memory `RecyclableMemoryStream` (capped at 10 minutes / ~19 MB per single utterance, zero disk writes).
   - If the active WebSocket disconnects, stalls (`>3s` ack timeout), or returns a `5xx` error mid-dictation, **zero words are lost**: the pipeline transparently converts the rolling buffer to WAV/FLAC/OGG-Opus in memory and posts it to the provider's HTTP transcription endpoint (or falls back to the configured secondary provider, e.g., Local Whisper).
2. **Audio Wire Format Normalization:**
   - Capture format is always `16 kHz, 1ch, Float32` internally (for clean DSP, VAD, and RMS envelope math).
   - `AudioFrameEncoder` converts on the fly per provider preference:
     - **PCM16 LE (`linear16`)** for Deepgram WS / OpenAI Realtime / Custom WS (`32 KB/s`).
     - **Float32 PCM** directly into memory for local `whisper.cpp` (zero conversion overhead).
     - **16 kHz WAV / Opus** for HTTP batch endpoints (Groq, OpenAI `/v1/audio/transcriptions`), cutting upload payload by ~70% when Opus is supported.
3. **`Write it in` Mode Handling (`English` vs `As spoken`):**
   - **`As spoken`:** Calls transcription endpoint/mode with `language=auto` (or user-preferred languages), preserving original script (Arabic, Spanish, French, English, mixed technical terms).
   - **`English`:**
     - On providers supporting native audio-to-English translation (`whisper.cpp --translate`, OpenAI `/v1/audio/translations`, Groq `/audio/translations`), invokes direct translation in a single pass.
     - On streaming providers without native translation (e.g., Deepgram), streams transcription live and optionally passes non-English final segments through a lightweight configurable translation step (or flags clearly in UI when English-translation requires a Whisper-compatible provider).

---

## 4. Pluggable STT Provider Abstraction (`EmberVox.STT.Abstractions`)

```csharp
public enum WriteLanguageMode
{
    English,
    AsSpoken
}

[Flags]
public enum SttProviderCapabilities
{
    None                 = 0,
    LiveWebSocketStream  = 1 << 0,
    HttpBatch            = 1 << 1,
    OfflineLocal         = 1 << 2,
    NativeTranslateToEn  = 1 << 3,
    VocabularyPrompting  = 1 << 4,
    KeytermBoosting      = 1 << 5
}

public sealed record SttSessionRequest(
    WriteLanguageMode WriteMode,
    IReadOnlyList<string> VocabularyTerms,
    string? PreferredLanguageCode,
    string? ActiveAppName,
    CancellationToken CancellationToken);

public sealed record SttTranscriptResult(
    string Text,
    string? DetectedLanguage,
    double? Confidence,
    TimeSpan ProviderLatency,
    string ProviderId,
    bool UsedFallbackTransport);

public interface ISttProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    SttProviderCapabilities Capabilities { get; }

    Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct);

    /// <summary>Opens a live streaming session when LiveWebSocketStream is supported.</summary>
    Task<IStreamingSttSession> StartStreamingAsync(SttSessionRequest request);

    /// <summary>Batch transcription fallback (or primary path for HTTP/local providers).</summary>
    Task<SttTranscriptResult> TranscribeBatchAsync(
        ReadOnlyMemory<float> mono16kSamples,
        SttSessionRequest request);
}

public interface IStreamingSttSession : IAsyncDisposable
{
    event EventHandler<string>? PartialTranscriptReceived;
    ValueTask PushAudioAsync(ReadOnlyMemory<float> mono16kFrame, CancellationToken ct);
    Task<SttTranscriptResult> CompleteAsync(CancellationToken ct);
}
```

### Planned First-Party Providers

| Provider | Transport | Offline? | `English` Translation | Vocabulary Biasing | Typical Latency |
| :--- | :--- | :---: | :---: | :---: | :---: |
| **Local `whisper.cpp`** (`ggml-base` / `small` / `large-v3-turbo`) | In-process native C library (Metal / Vulkan / CUDA / AVX2) | **Yes** | Native `--translate` | `initial_prompt` token injection | `200–900 ms` (hardware-dependent) |
| **Deepgram Nova-2 / Nova-3** | Live WebSocket + HTTP fallback | No | Optional LLM/post-step | `keyterm` / `keywords` query boost | `150–300 ms` |
| **OpenAI Realtime / Whisper** | Live WebSocket (Realtime) + HTTP `/audio/transcriptions` & `/translations` | No | Native `/translations` | `prompt` parameter | `250–600 ms` |
| **Groq Whisper Large-v3-Turbo** | Ultra-fast HTTP Batch | No | Native `/translations` | `prompt` parameter | `180–450 ms` |
| **Custom Endpoint (Self-Hosted)** | OpenAI-compatible HTTP or documented EmberVox JSON+PCM WebSocket protocol | Self-hosted | Configurable | Prompt/headers | User-dependent |

### Vocabulary & Post-Processing Pipeline (`EmberVox.Core`)
1. **Pre-Transcription Biasing:** Top 50 active vocabulary terms (global + terms tagged for the active foreground app, e.g., `Code.exe` / `Terminal`) are formatted into provider hints (`initial_prompt` or `keyterm`).
2. **Post-Transcription Deterministic Rewrite:**
   - Exact/phonetic alias replacements (`spoken_phrase` → `written_form`, case-insensitive word-boundary matching).
   - Casing normalization for locked technical nouns (`avalonia` → `Avalonia`, `nativeaot` → `NativeAOT`).
   - Whitespace & leading/trailing punctuation hygiene before injection (smart space insertion if cursor sits right after an alphanumeric character when supported).

---

## 5. Local AES-256-GCM Encrypted Storage & SQLite Schema

All user dictation history and custom vocabulary live strictly on the local machine in an SQLite database (`embervox.db`) using **application-level AES-256-GCM envelope encryption** so plaintext transcripts are **never** written to disk—even in SQLite WAL or temporary journal files.

### Cryptographic Design
- **Master Encryption Key (MEK):** 256-bit cryptographically random key (`RandomNumberGenerator.GetBytes(32)`) generated on first launch and stored exclusively in `ISecretStore` (Windows DPAPI / macOS Keychain / Linux Secret Service).
- **Per-Row Authenticated Encryption:** Every encrypted column payload uses:
  - Algorithm: `AES-256-GCM` (`System.Security.Cryptography.AesGcm`)
  - Nonce: Fresh random `12-byte` (`96-bit`) nonce per write
  - Auth Tag: `16-byte` (`128-bit`) integrity tag
  - Associated Data (AAD): `UTF8("embervox:v1:" + table_name + ":" + row_id)` — prevents ciphertext swapping between rows or tables.
  - Binary Blob Layout: `[1B version=0x01][12B nonce][16B tag][NB ciphertext]`

### SQLite Schema (`PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON;`)

```sql
-- Encrypted dictation history
CREATE TABLE dictation_records (
    id                  TEXT PRIMARY KEY,          -- UUIDv7 (time-ordered)
    created_utc_ms      INTEGER NOT NULL,          -- Unix epoch ms (indexed for Today/7d/30d/All)
    duration_ms         INTEGER NOT NULL,          -- Spoken audio duration
    word_count          INTEGER NOT NULL,          -- Plain integer for fast Home WPM analytics
    write_mode          TEXT NOT NULL,             -- 'english' | 'as_spoken'
    detected_language   TEXT NULL,                 -- ISO 639-1 (e.g., 'en', 'ar')
    provider_id         TEXT NOT NULL,             -- e.g., 'whisper-local', 'groq', 'deepgram'
    target_app_name     TEXT NULL,                 -- e.g., 'VS Code' (optional, privacy-toggleable)
    transcript_enc      BLOB NOT NULL,             -- AES-256-GCM encrypted UTF-8 final text
    raw_transcript_enc  BLOB NULL,                 -- AES-256-GCM encrypted pre-vocabulary text
    is_deleted          INTEGER NOT NULL DEFAULT 0 -- Soft-delete tombstone for undo
);

CREATE INDEX idx_dictation_created ON dictation_records(created_utc_ms DESC) WHERE is_deleted = 0;

-- Pre-aggregated daily rollups for instant Home dashboard rendering (<2ms)
CREATE TABLE daily_metrics (
    day_local           TEXT PRIMARY KEY,          -- 'YYYY-MM-DD' in user local time
    total_words         INTEGER NOT NULL DEFAULT 0,
    total_duration_ms   INTEGER NOT NULL DEFAULT 0,
    session_count       INTEGER NOT NULL DEFAULT 0
);

-- Context-aware custom vocabulary (encrypted at rest)
CREATE TABLE vocabulary_entries (
    id                  TEXT PRIMARY KEY,
    updated_utc_ms      INTEGER NOT NULL,
    scope_app           TEXT NULL,                 -- NULL = Global, or app identifier
    is_enabled          INTEGER NOT NULL DEFAULT 1,
    payload_enc         BLOB NOT NULL              -- AES-256-GCM JSON: { term, spokenAliases[], caseSensitive, boostWeight }
);

-- Non-sensitive application settings (API keys NEVER stored here)
CREATE TABLE app_settings (
    key                 TEXT PRIMARY KEY,
    value_json          TEXT NOT NULL,
    updated_utc_ms      INTEGER NOT NULL
);

-- Crash recovery journal for interrupted long utterances
CREATE TABLE crash_recovery_journal (
    session_id          TEXT PRIMARY KEY,
    started_utc_ms      INTEGER NOT NULL,
    status              TEXT NOT NULL,             -- 'in_flight' | 'recovered'
    partial_text_enc    BLOB NULL
);
```

### Safe Encrypted Search
Because `transcript_enc` is encrypted on disk, SQLite `FTS5` would leak plaintext into disk pages. Instead:
- On app startup (or when opening the `History` view), decrypt the most recent `N` records (e.g., last 2,000 entries, ~1.5 MB RAM, `<25 ms` with hardware AES-NI/ARMv8 Crypto) into a lightweight **RAM-only** search index.
- On app exit or lock, zero out sensitive buffers (`CryptographicOperations.ZeroMemory`).

### Home Time-Saved Calculation
For any selected filter (`Today`, `7 days`, `30 days`, `All time`):
$$\text{MinutesSaved} = \max\left(0,\; \frac{\text{TotalWords}}{\text{UserWpm}} - \frac{\text{TotalDurationMs}}{60{,}000}\right)$$
Default `UserWpm = 40` (matching reference UI), displayed rounded cleanly (`< 1 min` → `<1 min` or `0 min`, `>= 1 min` → integer/decimal `1 min`, `14 min`, `2.4 hr`).

---

## 6. Crash Safety & Resilience Engineering

- **Atomic Clipboard Recovery:** Before clipboard-paste injection overwrites the user's clipboard, the previous text is held with a 300ms restore timer wrapped in `try/finally` so a failure during synthetic `Ctrl+V` never leaves the clipboard corrupted.
- **Global Hook Watchdog (Windows):** Windows silently removes a `WH_KEYBOARD_LL` hook if its callback takes `> LowLevelHooksTimeout` (~300ms). Our hook callback **only** enqueues a 16-byte struct onto a lock-free channel and returns in `< 10 µs`, guaranteeing it is never evicted by the OS.
- **Unhook & Mic Release on Shutdown:** Register `AppDomain.UnhandledException`, `PosixSignalRegistration` (`SIGTERM`/`SIGINT`), and Avalonia `ShutdownRequested` handlers to deterministically unhook keyboard listeners and close WASAPI/CoreAudio/PipeWire handles (preventing a Bluetooth headset from staying stuck in HFP mode after a crash).
- **SQLite Integrity:** `WAL` mode + `busy_timeout = 3000` + `PRAGMA synchronous = NORMAL` + versioned forward-only schema migrations wrapped in transactions.

---

## 7. Packaging, Signing & Auto-Update Strategy

| Platform | Packaging Tooling | Auto-Update Mechanism | Code Signing & Trust |
| :--- | :--- | :--- | :--- |
| **Windows** | **Velopack (`vpk pack`)** producing `EmberVox-win-x64-Setup.exe`, `RELEASES`, and binary `.nupkg` delta patches. | `Velopack.UpdateManager` checks GitHub Releases / custom HTTPS feed silently at startup + every 6h; downloads delta in background; applies cleanly on restart or via `Settings → Updates`. | Authenticode EV / Azure Trusted Signing (`signtool`) for SmartScreen trust. |
| **macOS** | Signed `.app` bundle + **Velopack** (`EmberVox-osx-arm64.dmg` / `osx-x64.dmg` + `.zip` update payloads). | `Velopack.UpdateManager` replaces `.app` bundle atomically and relaunches cleanly while preserving macOS Accessibility TCC identity (consistent Bundle ID + Developer ID cert). | Apple Developer ID Application cert + `notarytool` notarization + stapling. |
| **Linux** | **AppImage** (universal portable), **`.deb`** (Debian/Ubuntu), **`.rpm`** (Fedora/RHEL), and **Flatpak** *(Phase 5)*. | For AppImage: Velopack Linux / AppImageUpdate zsync deltas. For `.deb`/`.rpm`/Flatpak: silent GitHub Releases version check with non-intrusive badge pointing to native package manager update (`apt`/`dnf`/`flatpak`). | GPG-signed package metadata & SHA-256 checksums published in release manifest. |
