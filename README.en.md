<p align="center"><img src="docs/icon-1.5.0.png" width="120" alt="FrameForge"></p>

<h1 align="center">FrameForge</h1>

<p align="center"><b>Lightweight Windows FPS Gaming Toolkit</b><br>
One-Click Reversible Boost · PresentMon / RTSS Modern HUD · Hardware Screen Filters · Post-Match Reports</p>

<p align="center">Single-File · Portable · ~7 MB · Zero DLL Injection by Default · Optional RTSS OSD</p>

<p align="center">
  <img src="https://github.com/caijun-1/frameforge/actions/workflows/build.yml/badge.svg" alt="build">
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-blue" alt="platform">
  <img src="https://img.shields.io/badge/.NET%20Framework-4.8-512BD4" alt=".NET Framework 4.8">
  <img src="https://img.shields.io/badge/size-7%20MB-brightgreen" alt="size 7 MB">
  <img src="https://img.shields.io/badge/license-MIT-green" alt="MIT">
  <img src="https://img.shields.io/badge/source-1.7.5-orange" alt="Source v1.7.5">
</p>

<p align="center">
  <a href="https://github.com/caijun-1/frameforge/releases/latest">Download latest (v1.7.5)</a> ·
  <a href="https://caijun-1.github.io/frameforge/">Website</a> ·
  <a href="#why-frameforge">Why FrameForge</a> ·
  <a href="README.md">简体中文</a>
</p>

<p align="center"><img src="docs/social-preview.png" width="840" alt="FrameForge v1.7.5"></p>

---

## Why FrameForge

| Dimension | FrameForge | Typical Optimizer / Monitor Suites |
| --- | --- | --- |
| **Footprint** | Single ~7 MB portable `.exe`, no installer, no lingering services | Tens to hundreds of MB, multiple drivers and background services |
| **Anti-Cheat Safety** | **Zero DLL injection by default** (Intel PresentMon ETW), optional RTSS | Hook injection often conflicts with kernel anti-cheat |
| **Rollback Guarantee** | **SCTL v2 Write-Ahead Journal** with HMAC verification and watchdog auto-restore | Registry and power tweaks rarely tracked or rolled back after a crash |
| **All-in-One Scope** | Boost + telemetry + modern HUD + hardware filters / ICC + match reports | Usually requires 2–3 separate utilities running at once |
| **Open Source & Privacy** | MIT open source (compiles via in-box `csc.exe`), zero telemetry, zero ads | Closed source, ads, popups, or mandatory accounts |

---

## Highlights

- **One-click transactional boost** — process priority, high-performance power plan, 1 ms timer resolution, Game DVR / fullscreen optimization off, working-set trim, plus opt-in advanced steps: suspend background hogs (with confirmation), physical core reservation / P-core or single-CCD scheduling, NIC/GPU interrupt affinity steering, and per-game profiles. Every system change is recorded in an HMAC-signed write-ahead journal (`BoostJournal`) and restored automatically on exit or crash recovery.
- **Live hardware monitoring** — CPU/GPU rings, a five-axis radar (CPU / GPU / RAM / clock / temperature), a RAM arc, and a GPU temperature / clock / power / VRAM strip using NVML (NVIDIA) and ADL (AMD).
- **Modern in-game overlay & RTSS sync** — translucent glass HUD layered window with three layouts (`Row` / `Stack` / `Mini`), three backdrop tiers (`HUD` / `Subtle` / `None`), and five unified colour themes (`Cinnabar` / `Emerald` / `Neon` / `Cyber` / `Mono`). Features an enlarged hero FPS readout, monospaced fixed-width columns (no horizontal jitter), ten selectable stats (FPS, 5s 1% low, frame time, CPU, GPU, GPU temp, RAM, RAM %, clock, session), screen-corner presets or free drag, scaling and position lock. In exclusive fullscreen, it hands off seamlessly to RTSS with matching colour themes and hero FPS sizing.
- **Non-invasive screen filters & ICC** — 15 general presets + 8 per-game presets (Delta Force, VALORANT, Genshin Impact, Apex Legends, CS2, PUBG, Naraka, League of Legends) with 6-axis tuning via Windows Magnification / display gamma LUT + NVIDIA NVAPI Digital Vibrance (zero injection), 16:9 draggable A/B preview, hardware DDC/CI & WMI backlight control, and `.icc` / `.icm` profile import (matrix & LUT).
- **Real game detection & My Games** — scans Steam, Epic, GOG, WeGame, miHoYo Launcher and uninstall registries with local caching; resolves generic binaries like `*-Win64-Shipping.exe` to real titles while excluding anti-cheat services, launchers, browsers and overlays.
- **Post-match reports & records** — automatic post-game summary (average/max/min FPS, 1% low, hardware peaks, energy & CO₂ estimate) plus a 300-session history with per-match FPS charts and CSV export.
- **System check-up** — diagnostic Optimize page auditing VBS/HVCI, HAGS, MPO, Game DVR, fullscreen optimization, windowed-game optimization, power plan, MSI interrupts and GPU driver status, with one-click presets and a change journal.
- **Compatibility & privacy first** — anti-cheat components (ACE, EAC, BattlEye, Vanguard) and protected apps (OBS, Discord, recording tools) are never suspended or trimmed. Bilingual UI (Chinese / English), dark and light Wuxia themes, tray mode, zero telemetry.

---

## Screenshots

| Boost (Day · Paper Ink) | Boost (Night · Shadow Blade) |
| --- | --- |
| ![Boost Day](docs/screenshots/v1.5.0/boost.png) | ![Boost Night](docs/screenshots/v1.5.0/boost-dark.png) |

| My Games | Screen Filters |
| --- | --- |
| ![My Games](docs/screenshots/v1.5.0/games.png) | ![Filters](docs/screenshots/v1.5.0/filter.png) |

| Overlay (v1.6.5 Modern HUD) | Match Records |
| --- | --- |
| ![Overlay](docs/screenshots/v1.6.5/overlay-hud.png) | ![Records](docs/screenshots/v1.5.0/report.png) |

| System Check-up | Settings |
| --- | --- |
| ![Optimize](docs/screenshots/v1.5.0/health.png) | ![Settings](docs/screenshots/v1.5.0/settings.png) |

---

## Quick Start

1. Download `FrameForge.exe` from [Releases](https://github.com/caijun-1/frameforge/releases/latest) (verify with `FrameForge.exe.sha256` if desired) and run it directly — no installation required.
2. Launch your game; FrameForge detects the active game window automatically.
3. Click **Boost**; exiting the game or clicking **Restore** rolls back all applied system settings.
4. For live FPS & 1% Low: open **Settings → FPS Engine → Download / Repair** to fetch Intel PresentMon (~1 MB, MIT) and run as administrator.

### Global Hotkeys

| Shortcut | Action |
| --- | --- |
| `Ctrl + Alt + O` | Toggle in-game overlay |
| `Ctrl + Alt + B` | Toggle one-click boost / restore |
| `Ctrl + Alt + F` | Toggle screen filter (remembers last preset) |

---

## Requirements

- Windows 10 1809+ or Windows 11 (x64)
- .NET Framework 4.8 (pre-installed on Windows 10 1809+ and Windows 11)
- Administrator privileges for ETW FPS capture, power-plan switching and system working-set trimming

## Build from Source

No Visual Studio or .NET SDK is required — Windows' built-in .NET Framework `csc.exe` compiles the entire project directly:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
.\FrameForge.exe --selftest
```

> Source files intentionally target C# 5 syntax for compatibility with the in-box `csc.exe`.

## Data & Privacy

- All settings, per-game profiles, session records and logs stay locally in `%LOCALAPPDATA%\FrameForge\`.
- Startup update checks are off by default. Manual and enabled startup checks contact GitHub. Installing an update, downloading PresentMon and installing optional RTSS require network access. FrameForge does not upload your settings, session records or logs.
- **Settings → About → Copy diagnostics** writes a three-line status report to the clipboard. It excludes user names, paths, game names, process IDs and raw logs. You decide whether to share it.

---

## Recent Changelog

### v1.7.5

> [Full notes](docs/release-notes/v1.7.5.en.md) · Enable startup directly on fresh Windows installations and repair moved executables from Settings.

- Fixed the first-run `0x80070002` startup error. Migration verifies the new task before removing legacy entries and leaves conflicts untouched.
- Settings shows startup status and error codes. Copy a three-line diagnostic report for support.
- Shared counter warm-up and window scans reduce duplicate work. PresentMon limits retries when frames are unavailable and leaves Windows diagnostic sessions running.
- Both ink backgrounds are preserved. Cards now refresh correctly after resizing, and in-game HUD and RTSS readings are larger. Window text follows display scaling changes, and a missing subtitle on first paint is fixed.
- Updates match assets by name and version, show byte-based progress and fall back to the release page sooner.

### v1.7.4

> [Full notes](docs/release-notes/v1.7.4.en.md) · More reliable FPS reporting and clearer recovery after a crash or failed update.

- Improved PresentMon capture, status, and game-to-game handoff.
- Check recovery records before boosting and distinguish complete, pending, and unreadable restores.
- Protect unreadable settings and validate the full version and hash before swapping executables.
- Improved filter, brightness, RTSS, and background shutdown handling.

### v1.7.3

> [Full notes](docs/release-notes/v1.7.3.en.md) · Colour recovery, background capture and primary-surface FPS.

- Save each display's original colour curve until restoration is verified.
- Start and stop PresentMon in the background without mixing consecutive sessions.
- Measure the primary swap chain and correct one-second counts and 0.1% Low for short samples.
- Refresh overlay colours even when readings stay constant. Self-tests no longer write to live game profiles.

### v1.7.2.1

> Colour studio visual and usability revision. The colour roles and picker are reorganized, the preview becomes a calm instrument strip without a black backdrop, and it now blends into the light theme.

- **Layout**: Eight colour roles and a live preview sit on the left; the picker, HEX field, quick colours and presets sit on the right. Presets use a three-row grid and no longer overlap the preview.
- **Preview**: Removed gradients, glows and the black card. The HUD is a translucent instrument strip with tabular figures on a shared baseline, lowercase labels and colour reserved for temperature warnings.
- **Controls**: Click the swatch to open the system picker; ↑/↓ switch roles, Enter applies, Esc cancels; HEX edits apply immediately.
- **Presets**: Save and delete sit next to the preset list; delete appears only for user presets, and the selected preset is remembered.
- Upgrade notes: Replace `FrameForge.exe` to upgrade. Settings, game lists and custom presets remain compatible.

### v1.7.2

> Game detection and colour studio release: anti-cheat games (such as ARC Raiders) and games added to My Games are now detected reliably, and the overlay colour editor is rebuilt in the app's style with live preview.

- **Detection fixes**: Process paths use a minimal-rights query so EAC / BattlEye / elevated games are no longer missed; UE `-Win64-Shipping` process names are normalised.
- **My Games**: After adding an exe, every process under its install folder is recognised and the entry is saved immediately; manual entries are no longer dropped by the utility filter; known games are no longer rejected by layered/owned window rules and fall back to process-level detection.
- **Colour studio**: Dark/light parity, one-click presets, live preview, picker with HEX and quick colours; changes apply instantly and Cancel rolls back.
- Upgrade notes: Replace `FrameForge.exe` to upgrade. Existing settings and history remain compatible.

### v1.7.1.1

> Game detection precision release: tightens automatic detection so non-game apps are no longer treated as games just because they are fullscreen or in the foreground, with broader exclusions for desktop window classes and utility processes.

- **Precise detection**: The score threshold rises from 50 to 80, so being in the foreground alone can no longer qualify a window. Processes without a known game entry, game-library path or engine signature must now be fullscreen and use significant 3D GPU resources.
- **Desktop app exclusions**: Added WinForms, WPF, Qt, Java AWT, CEF and console window classes, plus processes such as Wallpaper Engine, Lossless Scaling, VTube Studio, benchmark/monitoring tools, terminals, remote streaming, virtual machines, chat and note apps.
- **My Games**: Utility entries are filtered again when the game list is synced, so previously mis-scanned software cannot keep triggering false detection.
- Upgrade notes: Replace `FrameForge.exe` to upgrade. Existing settings, game lists and session history remain compatible.

### v1.7.1

> Overlay custom colours and update reliability release: every FPS / 1% Low / frametime / ambient field gets an individually tunable colour for letters and numbers, with five savable custom presets that remember the last choice; the colour panel and settings layout are rebuilt, the main window grows to 1140×790, and the updater now recovers from DNS failures, 302 redirects and interrupted downloads while enforcing three-way version consistency.

- **Custom overlay colours**: Eight field roles (FPS, 1% Low, frametime, label, ambient, value, warning, hot) each expose their own colour, with letters and numbers controlled separately. The panel supports direct hex editing, saves on selection, reopens by clicking "Colours" again, and stays in sync across the layered overlay, RTSS output and the settings preview.
- **Layout**: Default window size is now 1140×790 with a 1040×780 minimum, fixing the clipped settings page; the colour panel expands to 600×640 with wider rows and fully clickable swatches; the memory, RTSS and about cards are reflowed.
- **Updater fixes**: API requests retry on DNS failures and fall back to the release-page 302 redirect, downloads resume after interruption, the install directory is checked for writability, and the downloaded binary's version attributes are verified.
- **Version consistency**: `AssemblyVersion`, `AssemblyFileVersion` and `AssemblyInformationalVersion` must match; both `build.ps1` and the updater validate this to prevent "UI says 1.7.0, properties say 1.6.5".

### v1.7.0

> Milestone release introducing sub-millisecond 0.5ms timer resolution, ISLC-grade standby list memory guarding, EcoQoS non-freezing background throttling, native powrprof.dll power management, live frametime sparklines, in-game OSD toast notifications, 6 major launcher scanners, and full per-game automation (bilingual parity at 691/691 keys).

- **Performance Engine**: Win11 0.5ms timer resolution with tray-throttling bypass; ISLC-grade standby list purge based on true free memory; EcoQoS background throttling without app freezing; native powrprof.dll power engine supporting Win11 Modern Standby laptops and handhelds; real hot-thread CPU steering; anti-cheat friendly IFEO priority tuning.
- **Overlay, Telemetry & OSD**: Live 90-sample frametime sparkline with stutter spike highlighting; 0.1% Low and discrete stutter count; in-game OSD toast confirmations for hotkeys and auto-boost; GPU thermal/power throttle indicators (`THRM`/`PWR`); full per-game automated filter/overlay/core-policy switching.
- **Desktop UX & Ecosystem**: Home readiness banner; quantified boost results; 6-item tray quick console; unified `ProcessGuardList` anti-cheat & peripheral protection; 95+ new 2024–2026 game entries; native scanning for Xbox (PC Game Pass), HoYoPlay, Battle.net, Riot, EA App, Ubisoft Connect, and WeGame with `LaunchUri` execution; in-place Health page revert; 10-match historical baseline comparisons in post-match reports.

### v1.6.6

> Comprehensive stability, state-rollback, concurrency, and update-security hardening release across 32 files (Zh/En localization parity at 659/659 keys).

- **Display & Overlay**: Fixed `Display.PathTargetInfo` struct size (+8 bytes to 48 bytes) for `QueryDisplayConfig`; added crash-safe disk persistence & startup recovery for hardware Gamma LUT and NVIDIA DVC; refreshed gamma HDCs on `WM_DISPLAYCHANGE`; fixed 64-bit `Rtss.ZeroMemory`, fallback `MapViewOfFile` access mask, and ANSI truncation; cached the 1×1 probe bitmap in `Overlay.Render()`.
- **State Rollback & Concurrency**: Added `SYSTEM\GAMECONFIGSTORE` to `Tune.AllowedJournalKey()`; retained failed items in `Tune.RestoreAll()`; upgraded `SafeFile.WriteAllText()` to unique `.tmp` + `WriteThrough`; enforced `Revertible` & `StartTime` guards in `BoostJournal`; added `BusyToken` generation guards in `SystemResourceArbiter`; synchronized `FpsEngine` start/stop/watchdog; eliminated per-tick reflection and tray-minimized `StateHub` polling.
- **Update Security & UX**: Used exclusive GUID updater scripts and publisher certificate pinning in `UpdateCheck`; moved `schtasks` off the UI thread; rebuilt tray menus on theme/language switch; disposed control animation timers and enabled keyboard focus; expanded `--selftest` with HMAC tamper, missing `sum=`, and unknown schema `v=99` quarantine checks.

### v1.6.5

> Overlay HUD redesign and reliability hardening release: overhauls both the built-in and RTSS overlays with a modern translucent HUD backdrop, five unified colour themes and a shared preview pipeline, while fixing resource-handover persistence, background steering races, generic process name caching and high-DPI preview scaling.

**Overlay visuals & UX**

- Added a modern translucent HUD backdrop (default): rounded dark vertical-gradient plate, thin glass border, subtle top sheen and a theme-coloured left accent bar; switchable in the UI between `HUD`, `Subtle` and `None` (`overlayBackdrop=hud|subtle|none`).
- Added five unified colour themes — Cinnabar (default), Emerald, Neon, Cyber and Mono (`overlayTheme=cinnabar|green|pink|cyan|mono`) — synced across the live overlay, RTSS output and settings preview, with automatic migration from legacy `rtssColor` settings.
- Improved visual hierarchy: enlarged bold hero FPS with a compact baseline-aligned `FPS` unit, subtle horizontal divider between FPS and hardware rows in stacked mode, vertical dividers between groups in horizontal and mini capsule modes, and right-aligned ambient rows (clock/uptime) that no longer widen hardware columns.
- Upgraded RTSS output to share the same colour themes, use `<S=...>` tags for a larger hero FPS readout, pad labels to fixed width in stacked mode, and separate groups with `|` in single-line mode.
- Settings preview now calls `Overlay.PaintPreview` directly with DPI-aware scaling, eliminating drift between the preview card and the live in-game HUD.

**Reliability & fixes**

- Real-time boost immediately persists updated ownership snapshots when one-click boost hands over PowerScheme/Timer ownership, guaranteeing crash recovery restores the power plan.
- One-click boost overlaying real-time boost as `SHARED` now records the arbiter's original power plan instead of `SchemeHigh`.
- Background ideal-CPU steering verifies the active transaction generation before writing to disk; non-Auto rebalance also logs ideal-CPU updates.
- Generic process names (`Client-Win64-Shipping.exe`) resolved via folder or version metadata no longer pollute the permanent name-only cache.
- Font-pool cleanup runs safely at frame boundaries; `CoreConfig` cache invalidates immediately on settings save.
- Fixed `Settings.Sanitize()` overwriting `overlayBackdrop=hud`, mini mode ignoring metric toggles, desktop position-lock toggle not refreshing overlay visibility, `Ctrl+Alt+O` not syncing the UI toggle, and shutdown not stopping warm-up/update timers.
- Self-test now validates all 5 themes × 3 backdrops × 3 styles and balanced RTSS `<C>` tags (zh/en string parity 650/650).

### v1.6.2

- Arbiter records owner pointers in `SHARED` mode; lock-free I/O busy flags guarded by `try/finally` with a 30 s cap; atomic HMAC key publication; unverified legacy journal handling; concurrent game-DB caches; parent start-time validation in watchdog; deterministic `--restore` exit codes (`0`/`1`/`2`).
- Monospaced Consolas overlay columns with role-based colours and GPU temperature thresholds.

### v1.6.0

- Fixed colour-matrix orientation (column-vector internal math, single transpose on export), recalibrated all 23 presets, continuous Planckian white balance (2700–10000 K), HDR/ACM detection.
- Locked DLL search path to System32, SHA-256 verification for RTSS/updates, Intel signature verification for PresentMon, HMAC-signed journals, safe NVAPI bindings.
- Lock-free arbiter I/O eliminating AB-BA deadlocks, improved CPU load sampling and single-pass real-time process enumeration.

> For earlier release notes (v1.5.0 and prior), see [docs/release-notes/](docs/release-notes/).

---

## License & Security

- License: [MIT](LICENSE)
- Third-party notices: [NOTICE](NOTICE)
- Release verification (current binaries are unsigned): [SIGNING.md](SIGNING.md)
- Vulnerability reporting: [SECURITY.md](SECURITY.md)
