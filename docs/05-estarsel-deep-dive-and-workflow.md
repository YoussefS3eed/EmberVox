# Estarsel Deep-Dive: Complete Product Workflow, Context-Aware Vocabulary & Exact Screen Audit

> **Sources Studied:** Public website (`https://estarsel.ai/`, `/llms.txt`, `/context-aware-vocabulary`, `/changelog`, `/arabic-english-dictation`, `/arabic-voice-coding`, `/use-cases`, `/support`, `/privacy`, `/pricing`) + 9 user-captured desktop screenshots saved in `references/ref-01-settings-top-bt.png` through `references/ref-09-history.png`.  
> **Clean-Room Rule:** This document records publicly documented product behavior and visible UX patterns only, and defines how our **original, clean-room** cross-platform app (`EmberVox`) implements full parity with pluggable local/cloud providers.

---

## 1. Core Product Identity & Value Proposition

**Estarsel (استرسل — "to speak freely, letting one thought lead to the next")** is not merely a raw speech-to-text transcriber—it is a **bilingual Arabic-first dictation & AI text-cleanup workflow** designed for people who **think and speak in natural Arabic dialects mixed with English technical terms** and **work in English or bilingual tools** (Slack, email, ChatGPT/Claude, Cursor, Claude Code, T3 Code, browsers).

### The Two-Stage Processing Pipeline
Unlike single-pass dictation tools, the workflow operates in **two distinct stages**:

```mermaid
flowchart LR
    Mic["1. Capture Audio<br/>(Hold shortcut or Double-tap<br/>hands-free up to 10 min)"] --> ASR["2. Stage 1: Speech Recognition<br/>(Arabic dialects + English code-switching)"]
    ASR --> Raw["Raw Transcript<br/>('what was heard')"]
    Raw --> LLM["3. Stage 2: LLM Rewrite & Context Engine<br/>• Write mode: English vs As spoken<br/>• Filler removal & self-correction<br/>• Context-Aware Vocabulary<br/>• App/URL tone hint (never reads screen text)"]
    LLM --> Paste["4. Cursor Insertion<br/>(Paste into active app, incl. password fields)"]
    Paste --> Local["5. Local Encrypted Store<br/>(Transcript + optional 30-day audio<br/>encrypted with OS Keychain / DPAPI)"]
```

### Key Behavioral Rules
1. **Two Output Modes (`Write it in`):**
   - **`English`:** Turns Arabic dialect speech (Egyptian first, plus Gulf, Levantine, Iraqi, Moroccan, Sudanese) mixed with English into clear, natural English at the cursor.
   - **`As spoken`:** Keeps each language in its **own native script** in the same sentence (`بعتّلك الـ link بتاع Figma على Slack` — never transliterates English into Arabic like `فيجما`/`سلاك`, and never writes Franco-Arabic like `3ayez`).
2. **Intelligent Cleanup (Not Raw Verbatim):**
   - Automatically strips filler words (`umm`, `اممم`, `يعني`) and tracks a live **`X fillers cleaned`** metric.
   - Resolves mid-sentence self-corrections so only the speaker's final decision appears.
   - Uses **only** the active app name (or browser site domain) to tune writing tone—**never reads screen text**.
3. **Dictation Controls & Limits:**
   - **Hold-to-talk:** Hold `Ctrl+Win` (Windows default) or `Right Option` (macOS default), speak, release to paste.
   - **Hands-free mode:** **Double-tap** the shortcut to lock recording on; press once more to send, or press `Esc` to discard. Auto-stops after **1 minute of silence** and caps at **10 minutes** max (showing a countdown during the final minute).
   - **Quick-switch shortcut:** Users can optionally bind a dedicated shortcut in `Settings → Dictation → Write it in → Add shortcut` to toggle between `English` and `As spoken` without opening the window.
   - **Universal pasting:** Pastes directly at the cursor across browsers, terminals, IDEs, and even password/secure fields (fixed in Windows `v0.1.6` / macOS `v0.9.12`).

---

## 2. Context-Aware Vocabulary (Deep-Dive from `/context-aware-vocabulary`)

Standard speech-to-text dictionaries either fail on homophones or perform blind find-and-replace that corrupts normal sentences. **Context-Aware Vocabulary** solves this with **per-mishearing context rules + semantic notes**.

### Data Model for Each Vocabulary Entry

| Field | Purpose | Example (`BAUS`) | Example (`NoorPay`) | Example (`Shaimaa`) |
| :--- | :--- | :--- | :--- | :--- |
| **`Should be`** | Exact target spelling & casing | `BAUS` | `NoorPay` | `Shaimaa` |
| **`Heard as[]`** | One or more phonetic/STT mishearings (each on its own row) | `boss`, `paws`, `pause` | `نور باي` | `Shaima`, `Chaimaa` |
| **`Mode` (per `Heard as` row)** | Independent toggle per mishearing: **`When it fits`** vs **`Always`** | `boss` → `When it fits`<br/>`pause` → `When it fits`<br/>`paws` → `Always` | `نور باي` → `When it fits` | `Shaima` → `When it fits`<br/>`Chaimaa` → `Always` |
| **`Note` (optional)** | Short plain-language description of what the term is | `"Our repo, business-analytics-ui-service"` | `"Our payments client"` | `"Our designer, two a's at the end"` |

### How Disambiguation Works (`When it fits` vs `Always`)
- **`When it fits` (Recommended default):** The Stage 2 rewrite model evaluates **the spoken sentence + your Note** (never your screen text!):
  - Spoken: `خلينا نـ pause كل الشغل ده لحد ما ناخد approval على الـ PR بتاعة الـ pause الأول.`
  - Output: `Let's pause all this work until we get approval on the BAUS PR first.`
  - Why: *"Work can be paused"* → first `pause` stays `pause`; *"A PR belongs to a repo"* + Note `"Our repo"` → second `pause` becomes `BAUS`.
  - Meanwhile, `الـ boss عايز الـ report بكرة` → `The boss wants the report tomorrow.` (untouched!).
  - **Fail-safe rule:** When the model cannot tell from context, it keeps the original word it heard.
- **`Always`:** Unconditional replacement without context checking—recommended only for phonetic artifacts the user would never intentionally write (e.g., `paws` → `BAUS`).
- **Explicit User Control:** The system **never** silently auto-learns words on its own; every entry is explicitly added or edited by the user, and every edit/removal supports **Undo**.

### Two Entry Points (Both Open the Same Word Editor)
1. **Fix where it went wrong (`Fix a word` / `Fix a misheard word`):**
   - Available directly beside recent dictations on **Home** (`Fix a word` button) AND inside any opened dictation in **History** (`Fix a misheard word`).
   - Displays the dictation's sentence as **clickable word tokens** (`Click what was heard wrong, then type what you said`).
   - Clicking `boss` pre-fills `Heard as: boss` (`When it fits`), lets the user type `Should be: BAUS`, optionally click `+ Add another` for `paws` / `pause`, enter the `Note`, and click **`Add to vocabulary`**.
2. **Add proactively in `Vocabulary`:**
   - Type a word into the quick-add field and click `Add`, or click any existing word row to open the inline/modal word editor (`Should be`, per-line `Heard as` + `When it fits | Always`, `Note`, `Done`, `Remove`, `Undo`).
   - Includes a **`How it works`** interactive example walkthrough demonstrating `BAUS` vs `boss` / `pause` / `paws`.

---

## 3. Exact Screen-by-Screen UI Audit (from 9 Real Screenshots)

### 3.1 Persistent Left Floating Sidebar (`~260px`, `12px` gutter, `14px` radius)
- **Top:** Waveform logo + lowercase brand wordmark (`estarsel` → `embervox` in clean-room).
- **Primary Navigation (4 clean items, no badge clutter):** `Home`, `History`, `Vocabulary`, `Settings`. Active item uses soft horizontal gradient fill + right-aligned glowing accent dot.
- **Bottom Card 1 — `Write it in`:**
  - Segmented toggle: `English` | `As spoken`.
  - Status line: glowing dot + `Ready · hold` + right-aligned keycap `Ctrl+Win`.
- **Bottom Card 2 — Account / Usage:**
  - Circular initial avatar (`Y`) + `Welcome back,` / `Yousef`.
  - Slim horizontal usage bar + `About 1,700 words left` + `Trial ends in 7 days` (or clean-room Engine/Budget status; unlimited paid/local mode hides word countdown).
  - Full-width outline button (`Configure Engine ↗` / `Get Pro ↗`).
- **Footer:** Subtle version string (`0.1.7`).

### 3.2 `Home` View (`ref-04` through `ref-08`)
When the onboarding Bluetooth card is dismissed (`Got it`), `Home` displays a remarkably clean, high-signal analytics dashboard:
1. **Header:** `Home` title (left) + time-range tabs `Today | 7 days | 30 days | All time` (right, `2px` accent bottom bar on active tab).
2. **Hero Time-Saved Metric:**
   - Giant light numeral (`5`) + muted unit (`min`)
   - Dynamic caption matching selected tab:
     - `Today` → `saved today, compared with typing at 40 WPM`
     - `7 days` → `saved in the last 7 days, compared with typing at 40 WPM`
     - `30 days` → `saved in the last 30 days, compared with typing at 40 WPM`
     - `All time` → `saved since you started, compared with typing at 40 WPM`
   - `40 WPM` is underlined and clickable to edit baseline typing speed.
3. **4-Column Bordered Hairline KPI Strip** (`border-top`, `border-bottom`, vertical dividers between 4 equal columns):
   - **Words** — e.g. `306` (`today` / `in the last 7 days` / `in the last 30 days` / `all time`)
   - **Dictations** — e.g. `12` (`today` / ...)
   - **Speaking speed** — e.g. `165 WPM` (`all time`)
   - **Streak** — e.g. `1 day` (`all time · best 1`)
4. **2-Column Analytics Card Row:**
   - **Left Card — Activity Bar Chart** (label & x-axis adapt to active time range!):
     - `Today`: **`Words per hour`** (`12 AM`, `3 AM`, `6 AM`, `9 AM`, `12 PM`, `3 PM`, `Now` — muted fill for earlier hours, bright primary accent for current/peak bar).
     - `7 days`: **`Words per day`** (`Wed`, `Thu`, `Fri`, `Sat`, `Sun`, `Mon`, `Today`).
     - `30 days`: **`Words per day`** (`Nov 30`, `Dec 5`, `Dec 10`, `Dec 15`, `Dec 20`, `Today`).
     - `All time`: **`Words per week`** (`Dec 28`, wide bar).
   - **Right Card — `How you spoke`:**
     - Stacked rounded horizontal language breakdown bar (`عربي 84%` in primary muted fill | `English 16%` in darker track fill).
     - Summary footnote below: `8 fillers cleaned · most used in T3 Code (Beta), Estarsel, Brave Browser`.
5. **`Recent` Section:**
   - Header row: `Recent` (left) + `All history →` link (right, navigates to `History`).
   - Dismissible tip banner with small accent pill dash: `A word came out wrong? Click Fix a word on that dictation and EmberVox learns it.` + `×` dismiss button.
   - Clean horizontal dictation rows: `[Time: 7:39 PM]` | `[Target App: T3 Code (Beta)]` | `[Truncated transcript...]` | `[Fix a word]` outline pill button + `[Copy]` icon. Hovering a row reveals a floating **`Open in History`** pill tooltip (`ref-08`).

### 3.3 `History` View (`ref-09`)
- **Top Bar:** `History` title (left); Right controls: rounded pill search input (`🔍 Search what you said`), `Reported` filter toggle pill, and `↻` refresh button.
- **Chronological Groups:** Date headings (`Today`, `Yesterday`, etc.) above clean hairline-separated rows:
  - Column 1: Timestamp (`7:45 PM`, muted)
  - Column 2: Target application (`Brave Browser`, `T3 Code (Beta)`, `Estarsel`, muted)
  - Column 3: Transcript text (`I searched on Facebook.`) or muted italic **`Nothing heard`** for empty/silent captures
  - Column 4: Right-aligned compact rounded pill badge (`EN` for English output, `AR` / `MIX` for As spoken)
- **Expanded / Detail Row Interaction:** Clicking a row reveals full transcript, **local audio recording playback bar** (recordings kept for 30 days by default), **`Fix a misheard word`** interactive clickable-word editor, Copy, `Report a problem`, and Delete.

### 3.4 `Settings` View (`ref-01`, `ref-02`, `ref-03`)
Structured into an optional top **Bluetooth Warmup Guide Card** (opened on demand via `What to expect with Bluetooth`) followed by **4 clean stacked cards**:
1. **`Dictation` Card:**
   - **Shortcut:** `Hold to talk, let go to paste. Double-tap to keep listening; press once more to send.` | Right: split keycaps `[Ctrl]` `[Win]` (interactive recorder).
   - **Write it in:** `English, or exactly as spoken. The shortcut switches between them.` | Right: `[Add shortcut]` button + `[English | As spoken]` segmented control.
   - **Microphone:** `Follows your PC: Headset (WH-CH720N)` + bold underlined link **`What to expect with Bluetooth`** (toggles the Bluetooth Warmup card at the top of Settings!) | Right: `[System default ↕]` dropdown.
2. **`Account` Card (Clean-room Profile & Engine):**
   - User identity row (`Y` · `Example User` · `user@example.com` | `[Manage account ↗]`).
   - Plan / STT Engine row (`Free trial · About 1,700 words left` or clean-room active provider/budget selector | `[Configure Engine ↗]`).
   - Devices row (`This PC · 1 of 2` · `yousef. Your vocabulary works on 2 computers.` | `[Sign out]`).
3. **`History on this PC` Card:**
   - **Recordings kept:** `For playback in History and for reports. Then deleted; the text stays.` | Right: dropdown `[30 days ↕]` (`Off`, `7 days`, `30 days`, `90 days`).
   - **Delete history:** `15 dictations and 15 recordings (3.7 MB), encrypted. We don't keep your dictations in the cloud.` | Right: `[Delete history...]` button.
   - **Reports you sent:** `None. A report sends one dictation to us, when you choose to.` | Right: `[Delete all reports...]` button (disabled when zero).
4. **`App` Card:**
   - **Launch at login:** `Starts in the system tray` | Right: toggle switch.
   - **Always run as administrator:** `Lets you dictate into apps that run as administrator. Windows asks for permission every time it starts, at login too.` | Right: toggle switch.
   - **Version (`0.1.7`):** `Up to date · checked 6:40 PM` | Right: underlined `Release notes ↗` + `[Check for Updates]` button.
   - **Help:** `Questions, or something not working? Opens an email with your app and PC details filled in.` | Right: `[Contact Support...]` button.

---

## 4. Privacy, Audio Retention & Clean-Room Architecture Updates

Comparing the site's Privacy Policy & Changelog against our `docs/03-system-design.md` reveals **4 high-value additions** to adopt in our clean-room architecture (Phase 2+):

1. **Two-Stage Provider Split (`ISttProvider` + `ITextRewriteProvider`):**
   - Stage 1 handles audio-to-raw-transcript (`whisper.cpp`, Deepgram, Groq Whisper, OpenAI Whisper).
   - Stage 2 handles optional LLM cleanup, filler removal (`fillers_cleaned_count`), Arabic-to-English translation / `As spoken` dual-script preservation, and **Context-Aware Vocabulary** (`When it fits` semantic evaluation using the user's `Note` + sentence). Users can run Stage 2 via local Ollama/llama.cpp, Groq Llama/Qwen, OpenAI, Gemini, or disable Stage 2 for ultra-low-latency direct STT.
2. **Local Encrypted Audio Recording Retention (`Recordings kept: 30 days`):**
   - Encrypt each dictation's compressed Opus audio blob (`recording_enc` on disk, encrypted with the same OS-vault AES-256-GCM key) so users can **play back past dictations in History** and verify what they said when using `Fix a word`. A background retention sweeper automatically deletes audio blobs older than `RecordingsKeptDays` (`Off / 7 / 30 / 90`) while keeping the encrypted transcript text!
3. **Hands-Free Double-Tap Mode & Silence Auto-Stop:**
   - Double-tap `Ctrl+Win` locks dictation on (`max 10 minutes`, `1-minute silence auto-stop`, countdown in final minute, `Esc` to discard).
4. **Windows Elevated-App Dictation Support (`Always run as administrator`):**
   - Documented OS reality: `WH_KEYBOARD_LL` + `SendInput` cannot inject text into elevated (`Administrator`) apps unless the dictation app also runs elevated (or uses a signed UIAccess manifest). Exposing the explicit `Always run as administrator` toggle (with clear UAC prompt explanation) matches Windows security expectations cleanly.
5. **macOS vs Windows Bluetooth Keep-Awake Defaults:**
   - Windows HFP keep-awake default: **`30 seconds`** (balances instant follow-up with restoring A2DP music).
   - macOS Bluetooth keep-awake default: configurable up to **`10 minutes`** (matching CoreAudio Bluetooth behavior observed in macOS `v0.9.11`).
