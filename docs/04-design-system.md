# Design System — Warm Dark Ember & Orange Gradient Theme

> **Design Objective:** Preserve the exact calm spatial hierarchy, depth layering, luminance ratios, and crisp readability of Estarsel `0.1.7` (`references/estarsel-main-full.png`), while rotating the entire chromatic identity from **cool deep teal + lime green (`~188° / 86°`)** to **warm obsidian charcoal-ember + vibrant molten amber-orange (`~22° / 29°–35°`)**.

---

## 1. Chromatic Direction & Luminance Calibration

Rather than slapping bright orange onto flat black (which feels harsh and fatiguing), our palette mirrors Estarsel's exact **tinted-dark architecture**:
- Every neutral surface carries a restrained **warm espresso-charcoal hue (`21°–24°`, saturation `26–31%`)**, matching Estarsel's dark teal surfaces (`188°–190°`, saturation `31–35%`).
- Interactive elevations (`Active Nav Pill`, `Active Segmented Control`, `Borders`) warm slightly in saturation as they lift closer to the user.
- Primary accents sit in **glowing amber-orange (`#FF9F43` → `#FFB347`)** with a deeper molten ember accent (`#FF7A21`) for gradient tails and waveform cores—delivering high WCAG contrast (`8.0:1–10.1:1`) on dark ember surfaces without neon eye strain.
- Muted telemetry bars (quota/usage fill) use **warm burnished copper (`#B88463`)**, paralleling Estarsel's muted sage-teal (`#6F9C97`).

---

## 2. Complete Color Token Mapping Table

All contrast ratios below are mathematically verified against WCAG 2.1 relative luminance formulas.

| Semantic Token | Estarsel Baseline (Teal/Lime) | EmberVox Token (Ember/Orange) | Rel. Luminance | Verified Contrast | Surface / Role |
| :--- | :---: | :---: | :---: | :---: | :--- |
| `bg.canvas` | `#0F1B1D` | **`#1A130F`** | `0.0072` | — | Main window backdrop behind sidebar & right content pane |
| `bg.sidebar` | `#16272A` | **`#251B15`** | `0.0123` | — | Floating left navigation panel surface |
| `bg.card` | `#172A2D` | **`#291E17`** | `0.0146` | — | Primary content cards (Bluetooth warmup guide, History cards, Settings sections) |
| `bg.card.top` | `#192E32` | **`#2D2119`** | `0.0172` | — | Top stop of subtle vertical card surface gradient |
| `bg.card.bottom` | `#152629` | **`#231913`** | `0.0110` | — | Bottom stop of subtle vertical card surface gradient |
| `bg.inset` | `#112023` | **`#1D1510`** | `0.0083` | — | Recessed sidebar sub-cards (`Write it in`, Provider/Usage card), icon badges |
| `bg.trough` | `#0E1A1C` | **`#16100C`** | `0.0057` | — | Segmented control track (`English \| As spoken`) |
| `bg.segment.active` | `#1E3438` | **`#38271D`** | `0.0238` | — | Active segment button inside `Write it in` toggle |
| `bg.nav.active.start` | `#24484C` | **`#563119`** | `0.0425` | — | Left stop of active sidebar nav pill gradient |
| `bg.nav.active.end` | `#1D393D` | **`#392216`** | `0.0207` | — | Right stop of active sidebar nav pill gradient |
| `bg.pill.surface` | `#112023` | **`#1E1510`** | `0.0085` | — | Floating dictation pill body & inline guide pill previews |
| `bg.keycap` | `#1A2E31` | **`#2F221A`** | `0.0182` | — | Keyboard shortcut badge (`Ctrl+Win`) |
| `border.subtle` | `#243C40` | **`#3D2B20`** | `0.0282` | — | 1px card, sidebar, divider, and inset card hairlines |
| `border.strong` | `#2D484D` | **`#523829`** | `0.0478` | — | Hover borders, outline buttons, keycap edge, active segment rim |
| `border.pill` | `#2C474B` | **`#543828`** | `0.0487` | — | Floating dictation pill outer stroke |
| `accent.primary` | `#B9F36D` | **`#FF9F43`** | `0.4646` | **`9.00:1` (AAA)** on canvas<br/>**`7.96:1` (AAA)** on card | Active tab underline (`Today`), active nav dot, Ready dot, active pill dot |
| `accent.glow` | `#CCF88E` | **`#FFB347`** | `0.5396` | **`10.08:1` (AAA)** on pill | Waveform highlight peak, dot core glow, hover focus ring |
| `accent.ember` | `#84C93B` | **`#FF7A21`** | `0.3529` | **`6.19:1` (AA)** on card | Gradient tail for logo pulse bar, active pill glow halo, progress accent |
| `accent.muted.bar` | `#6F9C97` | **`#B88463`** | `0.2759` | **`5.59:1` (AA)** on inset | Quota / monthly usage progress bar fill |
| `accent.bar.track` | `#21363A` | **`#36261D`** | `0.0226` | — | Quota / usage progress bar unfilled track |
| `text.primary` | `#F1F6F6` | **`#FAF3EE`** | `0.9060` | **`16.71:1` (AAA)** on canvas<br/>**`14.79:1` (AAA)** on card | Headings, active nav labels, primary values, pill labels |
| `text.secondary` | `#98AFB2` | **`#BCA394`** | `0.3902` | **`6.81:1` (AA)** on card<br/>**`7.06:1` (AAA)** on sidebar | Body copy, card descriptions, inactive nav items, filter tabs |
| `text.muted` | `#667E82` | **`#9F8677`** | `0.2512` | **`4.64:1` (AA)** on card<br/>**`4.81:1` (AA)** on sidebar | Footnotes, version footer, `min` unit caption, secondary timestamps |
| `cta.light.bg` | `#F4F7F7` | **`#FFF5EC`** | `0.9262` | — | High-contrast primary confirmation button (`Got it`) |
| `cta.light.text` | `#0F1B1D` | **`#1A130F`** | `0.0072` | **`17.07:1` (AAA)** on `cta.light.bg` | Text inside `Got it` button |
| `state.warning` | `#F5B74F` | **`#F59E0B`** | `0.4389` | **`7.57:1` (AAA)** on card | Warmup timeout / non-fatal notices |
| `state.danger` | `#F06A6A` | **`#EF5350`** | `0.2512` | **`4.64:1` (AA)** on card | Mic permission denied / provider auth error |
| `state.success` | `#74E38E` | **`#4ADE80`** | `0.5526` | **`9.32:1` (AAA)** on card | Provider connection test passed / update verified |

---

## 3. Gradient & Elevation Tokens

All gradients are subtle and directional so the interface feels atmospheric and crafted—never glossy or noisy.

| Gradient Token | CSS / Avalonia Definition | Usage |
| :--- | :--- | :--- |
| `grad.canvas` | `radial-gradient(ellipse at 18% 0%, #241811 0%, #1A130F 55%, #150F0C 100%)` | Subtle warm top-left ambient lift on main window canvas |
| `grad.sidebar` | `linear-gradient(180deg, #281D17 0%, #231914 60%, #1F1611 100%)` | Left floating sidebar surface |
| `grad.card` | `linear-gradient(180deg, #2D2119 0%, #261C15 100%)` | Main dashboard & onboarding guide card surface |
| `grad.nav.active` | `linear-gradient(90deg, #563119 0%, #442716 58%, #362014 100%)` | Active sidebar navigation pill (matches Estarsel's soft left-to-right fade) |
| `grad.accent.bar` | `linear-gradient(90deg, #FF7A21 0%, #FF9F43 55%, #FFB347 100%)` | Brand waveform highlight bar, active tab underline, waveform peak stroke |
| `grad.quota.bar` | `linear-gradient(90deg, #9C6949 0%, #C68E68 100%)` | Soft burnished copper usage bar (calm, non-distracting) |
| `grad.pill.speaking` | `linear-gradient(180deg, #261A13 0%, #1B130E 100%)` + subtle inner rim `rgba(255, 159, 67, 0.28)` | Active floating dictation pill surface |
| `glow.accent.dot` | `0 0 0 3px rgba(255, 159, 67, 0.22), 0 0 10px rgba(255, 140, 50, 0.65)` | Status indicator dot on `Ready`, Active Nav, and `Speak` pill |

---

## 4. Typography Scale & Font Stack

### Font Families
- **UI Primary (`font.sans`):** `'Inter'`, `'Segoe UI Variable Text'`, `'-apple-system'`, `'SF Pro Text'`, `'Noto Sans'`, `sans-serif`
- **Brand Wordmark (`font.display`):** `'Plus Jakarta Sans'`, `'Inter'`, `'Segoe UI Variable Display'`, `sans-serif` (bold, `-0.03em` tracking)
- **Keycaps & Numeric Telemetry (`font.mono`):** `'JetBrains Mono'`, `'Cascadia Mono'`, `'SF Mono'`, `monospace` (for hotkey badges and diagnostics)
- **Numeric Feature Setting:** Always enable `font-variant-numeric: tabular-nums` on time-saved numbers, WPM counters, word counts, and durations so live updates never jitter horizontally.

### Type Scale

| Role | Size | Weight | Line Height | Tracking | Color Token | Example |
| :--- | :---: | :---: | :---: | :---: | :---: | :--- |
| **Hero Metric Numeral** | `58px` | `300` (Light) | `1.0` | `-0.03em` | `text.primary` | `1` |
| **Hero Metric Unit** | `26px` | `400` (Regular) | `1.1` | `-0.01em` | `text.muted` | `min` |
| **Page Title** | `24px` | `600` (SemiBold) | `1.25` | `-0.02em` | `text.primary` | `Home` |
| **Card Title** | `16px` | `600` (SemiBold) | `1.35` | `-0.01em` | `text.primary` | `Wait for the pill before you speak` |
| **Row Heading / Nav Item** | `14px` | `600` / `500` | `1.4` | `0` | `text.primary` / `text.secondary` | `Don't speak yet`, `History` |
| **Body / Description** | `13.5px` | `400` (Regular) | `1.5` | `0` | `text.secondary` | `After a break it needs a second or two...` |
| **Sidebar Control / Button** | `13px` | `500` / `600` | `1.3` | `0` | `text.primary` | `English`, `Got it`, `Configure Engine ↗` |
| **Caption / Keycap** | `12px` | `500` / `600` | `1.3` | `0.01em` | `text.muted` / `text.primary` | `Write it in`, `Ctrl+Win`, `Welcome back,` |
| **Version Footer** | `11.5px` | `400` | `1.2` | `0.01em` | `text.muted` | `EmberVox 0.1.0` |

---

## 5. Spacing, Layout Geometry & Radius Tokens

Derived directly from the reference `1227×826` desktop frame:

- **Default Window Size:** `1220 × 820` (`MinWidth: 940`, `MinHeight: 680`)
- **Outer Window Gutter (around sidebar):** `12px` top, left, bottom
- **Sidebar Width:** `260px` fixed (`padding: 20px 14px 16px 14px`)
- **Main Content Padding:** `44px 40px 36px 40px`
- **Spacing Scale (`4px` base grid):** `4`, `8`, `12`, `16`, `20`, `24`, `28`, `32`, `40`
- **Border Radius Tokens:**
  - `radius.sidebar`: `14px`
  - `radius.card`: `14px`
  - `radius.inset`: `12px`
  - `radius.nav`: `10px`
  - `radius.iconBadge`: `10px`
  - `radius.button`: `8px`
  - `radius.segment`: `7px`
  - `radius.keycap`: `6px`
  - `radius.pill`: `999px` (full capsule)

---

## 6. Component State Specifications

### 6.1 Sidebar Navigation Pill
- **Dimensions:** Full sidebar inner width, `height: 40px`, `padding: 0 14px`, `gap: 12px`, `border-radius: 10px`.
- **Default:** Transparent background, `text.secondary` (`#BCA394`) icon + label.
- **Hover:** `rgba(255, 159, 67, 0.07)` background, `text.primary` (`#FAF3EE`) text, `120ms ease-out`.
- **Active:** `grad.nav.active` (`#563119 → #362014`), subtle top/left hairline `rgba(255, 159, 67, 0.18)`, `text.primary` (`#FAF3EE`) SemiBold label, and right-aligned `7px` glowing `accent.primary` (`#FF9F43`) indicator dot.

### 6.2 `Write it in` Segmented Control & Hotkey Bar
- **Container:** `bg.inset` (`#1D1510`), `1px solid border.subtle` (`#3D2B20`), `border-radius: 12px`, `padding: 14px`.
- **Toggle Track:** `bg.trough` (`#16100C`), `padding: 3px`, `border-radius: 9px`, 2 equal columns (`English` | `As spoken`).
- **Active Segment:** `bg.segment.active` (`#38271D`), `1px solid border.strong` (`#523829`), subtle inset highlight `rgba(255, 180, 110, 0.08)`, `text.primary`.
- **Status Row (`margin-top: 12px`):**
  - Left: `8px` glowing dot (`#FF9F43` + `glow.accent.dot`) + `Ready · hold` in `text.secondary`.
  - Right: Keycap `Ctrl+Win` (`bg.keycap`, `1px solid border.strong`, `border-radius: 6px`, `padding: 3px 8px`, `font-size: 12px`, `font-weight: 600`).

### 6.3 Time-Range Filter Tabs (`Today` | `7 days` | `30 days` | `All time`)
- Horizontal inline list (`gap: 20px`) aligned right of the `Home` heading.
- **Inactive:** `text.secondary` (`#BCA394`), hover brightens to `text.primary`.
- **Active:** `text.primary` (`#FAF3EE`), `font-weight: 600`, with a `2px` high bottom bar (`grad.accent.bar`, `border-radius: 2px`, subtle `0 0 8px rgba(255,159,67,0.45)` glow) positioned `6px` below the baseline.

### 6.4 Floating Dictation Pill (All Runtime States)

Base geometry: `height: 44px`, `min-width: 168px`, `padding: 0 18px`, `border-radius: 999px`, `bg.pill.surface` (`#1E1510`), `1px solid border.pill` (`#543828`), soft elevation shadow `0 12px 32px rgba(0, 0, 0, 0.55)`.

| Pill State | Left Indicator | Center Visual | Border & Glow | Motion |
| :--- | :--- | :--- | :--- | :--- |
| **1. `Warming up...`** | `9px` hollow ring (`1.5px solid #8E7466`) | Bold `13.5px` text `Warming up...` (`#FAF3EE`) | `1px solid #543828` | Gentle `1.6s` ring opacity pulse (`0.45 ↔ 1.0`). |
| **2. `Speak` (Active)** | `9px` solid `#FF9F43` dot with warm glow halo | Smooth real-time **orange-to-warm-white** cubic Bézier voice waveform (`#FFB347 → #FFF3E6`) driven by 60fps RMS amplitude; expands briefly to show `"I can hear you now"` toast on BT wakeup. | `1px solid rgba(255, 159, 67, 0.45)` + outer shadow tint `0 0 22px rgba(255, 130, 38, 0.18)` | 60fps SkiaSharp damped sine/harmonics spline reacting instantaneously to voice loudness. |
| **3. `Pause for a moment`** | `9px` hollow ring (`1.5px solid #8E7466`) | Horizontal dashed bar (`- - - - - - - -`, `#8A7163`, `stroke-dasharray: 6 5`) | `1px solid #4A3326` | Subtle horizontal dash shimmer (`2.2s linear`) indicating active reconnect. |
| **4. `Transcribing...`** | `9px` pulsing amber dot (`#FFB347`) | Compact 3-bar or linear orange shimmer (`Finishing...`) | `1px solid rgba(255, 159, 67, 0.30)` | Smooth `1.0s` left-to-right gradient sweep. |
| **5. `Error / Mic Blocked`** | `9px` solid `#EF5350` dot | Compact label (e.g., `Mic unavailable`) | `1px solid rgba(239, 83, 80, 0.45)` | Auto-dismisses after `3.0s` or on click. |

### 6.5 High-Contrast Confirmation Button (`Got it`)
- Matches the reference's distinctive crisp light button on a dark card for clear visual hierarchy:
- Background: `cta.light.bg` (`#FFF5EC` warm ivory), Text: `cta.light.text` (`#1A130F`), `font-weight: 600`, `border-radius: 8px`, `padding: 9px 18px`.
- Hover: `#FFE6D1` with subtle warm lift; Active: `#FFD6B5`.

### 6.6 Editable Baseline Metric (`40 WPM`)
- Hero metric bottom-left: `1` (`58px Light`) + `min` (`26px Regular`, `text.muted`) on shared baseline (`gap: 6px`).
- Caption below: `saved today, compared with typing at ` + interactive button `40 WPM` styled with `text.primary` and a `1px solid #7A6254` underline (hover transitions underline to `#FF9F43`).

---

## 7. Avalonia `ResourceDictionary` Blueprint (`EmberOrangeTheme.axaml`)

```xml
<ResourceDictionary xmlns="https://github.com/avaloniaui"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <!-- Core Surfaces -->
  <Color x:Key="BgCanvasColor">#1A130F</Color>
  <Color x:Key="BgSidebarColor">#251B15</Color>
  <Color x:Key="BgCardColor">#291E17</Color>
  <Color x:Key="BgInsetColor">#1D1510</Color>
  <Color x:Key="BgTroughColor">#16100C</Color>
  <Color x:Key="BgSegmentActiveColor">#38271D</Color>
  <Color x:Key="BgPillSurfaceColor">#1E1510</Color>
  <Color x:Key="BgKeycapColor">#2F221A</Color>

  <!-- Borders -->
  <Color x:Key="BorderSubtleColor">#3D2B20</Color>
  <Color x:Key="BorderStrongColor">#523829</Color>
  <Color x:Key="BorderPillColor">#543828</Color>

  <!-- Warm Orange Accents -->
  <Color x:Key="AccentPrimaryColor">#FF9F43</Color>
  <Color x:Key="AccentGlowColor">#FFB347</Color>
  <Color x:Key="AccentEmberColor">#FF7A21</Color>
  <Color x:Key="AccentMutedBarColor">#B88463</Color>
  <Color x:Key="AccentBarTrackColor">#36261D</Color>

  <!-- Typography -->
  <Color x:Key="TextPrimaryColor">#FAF3EE</Color>
  <Color x:Key="TextSecondaryColor">#BCA394</Color>
  <Color x:Key="TextMutedColor">#9F8677</Color>

  <!-- Brushes & Gradients -->
  <SolidColorBrush x:Key="BgCanvasBrush" Color="{StaticResource BgCanvasColor}" />
  <SolidColorBrush x:Key="AccentPrimaryBrush" Color="{StaticResource AccentPrimaryColor}" />
  <SolidColorBrush x:Key="TextPrimaryBrush" Color="{StaticResource TextPrimaryColor}" />
  <SolidColorBrush x:Key="TextSecondaryBrush" Color="{StaticResource TextSecondaryColor}" />
  <SolidColorBrush x:Key="TextMutedBrush" Color="{StaticResource TextMutedColor}" />

  <LinearGradientBrush x:Key="NavActivePillBrush" StartPoint="0%,50%" EndPoint="100%,50%">
    <GradientStop Color="#563119" Offset="0.0" />
    <GradientStop Color="#442716" Offset="0.58" />
    <GradientStop Color="#362014" Offset="1.0" />
  </LinearGradientBrush>

  <LinearGradientBrush x:Key="CardSurfaceBrush" StartPoint="50%,0%" EndPoint="50%,100%">
    <GradientStop Color="#2D2119" Offset="0.0" />
    <GradientStop Color="#261C15" Offset="1.0" />
  </LinearGradientBrush>

  <LinearGradientBrush x:Key="AccentGradientBrush" StartPoint="0%,50%" EndPoint="100%,50%">
    <GradientStop Color="#FF7A21" Offset="0.0" />
    <GradientStop Color="#FF9F43" Offset="0.55" />
    <GradientStop Color="#FFB347" Offset="1.0" />
  </LinearGradientBrush>
</ResourceDictionary>
```
