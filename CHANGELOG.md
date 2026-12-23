# Changelog

All notable changes to **Mi Manager** (originally forked as a WinUI 3 edition of [Oksion/XiControl](https://github.com/Oksion/XiControl)) are documented in this file.

## Historical & Versioning Notes

- **Evidence basis:** At the time of writing (`0.2.5.1`), the root Git repository on branch `main` has **no Git commits or release tags yet**. This changelog was reconstructed from the current codebase (`src/`, `tests/`, `tools/`), existing project documentation (`README.md`, `UPSTREAM_SYNC.md`), the pinned upstream Git submodule (`upstream/` at `Oksion/XiControl` commit `db8168b`), the initial `implementation_plan.md`, and the complete Antigravity development session logs (`2026-12-14` – `2026-12-15` UTC).
- **Established vs. Reconstructed versions:**
  - **Established** versions (`0.2.0`, `0.2.2`, `0.2.3`, `0.2.4`, `0.2.5`, `0.2.5.1`) preserve the exact version numbers explicitly assigned during development.
  - **Reconstructed** versions (`0.1.0`, `0.1.1`, `0.1.2`, `0.1.3`, `0.2.1`) are retrospectively assigned to earlier unnumbered development stages to form a coherent chronological timeline. Boundaries between reconstructed milestones reflect distinct user-driven development iterations and are approximate.
  - None of the versions below have been published as formal GitHub/Git-tagged releases yet; all entries represent internal development milestones built locally as Release `x64` packages.
- **Upstream attribution:** Hardware protocol research, `MiCommonInterface` (MIFS) WMI/HID/sensor/driver integration, core controllers (`AppController`, `TrayIconController`, `ModeUi`, `UiNav`), SVG/WAV assets, and `en`/`ru`/`zh` base translations are inherited untouched from [Oksion/XiControl](https://github.com/Oksion/XiControl) under the **GNU General Public License v3.0 (GPL-3.0)** via the `upstream/` submodule (`db8168b`). Entries below distinguish Mi Manager's own changes from inherited upstream capabilities.
- **Verification honesty:** Automated builds, unit tests, and localization parity checks were executed locally during development; hardware-specific paths (MIFS firmware calls, sleep/resume power events, Samsung Store Quick Share launch, and multi-DPI/light-dark interactive visual checks) are explicitly marked where only partially verified or unverified on live hardware.

---

## [0.8.3] — 2026-12-23 *(First GitHub Release — `v0.8.3`)*

### Overview
Polish release modernizing pop-ups to Windows 11 styling, adding full inline feedback to every Debug Mode hardware test card, and wiring OSD simulation to the real WinUI 3 `OsdOverlayWindow`.

### Added & Improved
- **Modern Windows 11 pop-ups:** Upgraded `WindowInterop.ShowMessageBox` from classic `MessageBoxW` to Windows `TaskDialog` (`comctl32.dll`), and replaced the `[SIMULATED] Unsupported model` popup in Developer Options with a native theme-aware WinUI 3 `ContentDialog`.
- **Detailed inline feature test feedback:** Every **Run test** card in Debug Mode now shows a compact status badge (`Testing…` / `✓ Passed` / `✕ Failed`) plus a full, untruncated, selectable monospace result line directly underneath the card.
- **Live OSD simulation:** Added `IShellNavigator.FlashSimulatedOsd` and wired **Simulate OSD** to flash the real `OsdOverlayWindow` overlay using the selected `OsdKind`.

---

## [0.8.2] — 2026-12-23

### Fixed & Improved
- **Persistent `Mi Hardware Service` lifecycle:** Removed blocking `IpcShutdownRequest` on normal GUI exit so daemon-managed hardware guards stay active; `MiHardwareService.exe` now parses and logs `--ephemeral`.
- **`EnergySaverSync` disposal & event hygiene:** Deferred `_disposeCts.Dispose()` to the write worker when active during shutdown and suppressed redundant `EnergySaverChanged` events.
- **IPC handle safety:** Switched `GetNamedPipeClientProcessId` P/Invoke to take `SafePipeHandle` directly instead of `DangerousGetHandle()`.
- **Portable capability cache:** `HardwareCapabilityEngine.DefaultCachePath` now uses `AppPaths.DataDir` when running in portable mode.
- **Installer & UI polish:** Fixed `NeedsElevation` for per-user uninstalls, coalesced rapid Debug Mode log refreshes, and added 5-second auto-disarm timers to reset confirmation buttons.

---

## [0.8.1] — 2026-12-23

### Fixed
- **Factory Reset launcher:** Added `DesktopLaunchService.LaunchExecutable` so Factory Reset properly launches `MiManager-Setup.exe` (instead of `OpenUrl`, which rejected local paths).
- **Live sidebar refresh on reset:** Subscribed `SettingsWindow` to `UiPreferencesService.Changed` so **Developer Options** disappears from the sidebar immediately after Reset All Settings / Factory Reset.
- **Consolidated reset logic:** `UiPreferencesService.ResetAllSettings` now delegates to `ForkConfig.ResetUserPreferences`.
- **Safety & reliability:** Added post-probe `_disposed` guard in `HardwareCapabilityEngine`, fixed `VariableSizedWrapGrid` clipping & added export error banner in `DeveloperPage`, switched `ComponentRegistrar` stdout/stderr reads to async (preventing deadlocks), and removed redundant `esSwitch.Unloaded` unsubscribe in `HomePage`.

---

## [0.8.0] — 2026-12-23 *(Phase 5 — Configuration & Reset Infrastructure)*

### Added
- **Centralised configuration authority (`ConfigurationManager`):** Explicitly classifies all 8 configuration domains (`UserPreferences`, `QuickSettingsLayout`, `HomepageLayout`, `DeveloperOptions`, `HardwareOverrides`, `RecommendationDismissals`, `ApplicationConfiguration`, and protected `SystemRecovery`).
- **Reset All Settings & Factory Reset:** Added two-step confirmed reset controls under **Settings → System** that preserve integral app files and keep `system-recovery.json` protected until safely restored.
- Added 3 unit tests in `ConfigurationManagerTests.cs`.

---

## [0.7.4] — 2026-12-23 *(Codewide Audit & Fixes)*

### Fixed
- Published cached capabilities immediately on warm launch (`InProcessHardwareBackend.StartAsync`).
- Mapped transient `null` brightness reads to `Unknown` (instead of `Unsupported`).
- Fixed `_capabilityEngine` creation/disposal TOCTOU race.
- Aligned `HardwareCapabilityEngine.DefaultCachePath` with `SessionUser.Expand("%LOCALAPPDATA%")`.
- Updated stale `"0.4.0"` version fallbacks in `MmhpPipeServer` and `NamedPipeHardwareBackend`.

---

## [0.7.3] — 2026-12-23 *(Developer Options & Debug Mode Coherency Pass)*

### Fixed
- Export report now reads live `Capabilities` and `CapabilityOverrides` at click time and includes `RefreshRates`.
- Fixed narrow-window simulation button layout and aligned `osdCombo` / `clearSimBtn` margins.
- Added spurious `SelectionChanged` guard on override dropdowns and removed unused local variable.

---

## [0.7.2] — 2026-12-23 *(Phase 4.3 — UI Simulation)*

### Added
- **Full hardware checklist:** Added **Run full check** outputting every feature in `FEATURE IDENTIFIER - DETECTED/UNDETECTED/UNKNOWN` format plus **Open log file**.
- **UI Simulation:** Non-destructive `[SIMULATED]` previews for unsupported model, unsupported feature, hardware error, low battery, important (red) & informational (yellow) recommendations, manual override warning triangle, unavailable hardware, OSD simulation, and empty state.

---

## [0.7.1] — 2026-12-23 *(Phase 4.2 — Debug Mode)*

### Added
- **Live diagnostic ring buffer (`DiagnosticLogBuffer`):** Thread-safe 250-entry buffer with timestamp, component, operation, result, error, live event updates, and `.txt` report export.
- **Debug Mode in Developer Options:** Hardware diagnostics, individual feature tests (filtered to relevant hardware), and live exportable diagnostic log.

---

## [0.7.0] — 2026-12-23 *(Phase 4.1 — Developer Options)*

### Added
- **Developer Options page:** Accessible from **About** with an option to pin to the main sidebar (with official Microsoft Fluent Color `wrench_screwdriver_24_color` icon) and an initial warning banner.
- **Manual capability overrides:** `Automatic` / `Force enabled` / `Force disabled` per capability with a **yellow warning triangle** and tooltip across Settings. Overrides never bypass the mandatory `MiCommonInterface` compatibility check.

---

## [0.6.2] — 2026-12-23 *(Phases 3.3 & 3.4 — Capability States & Integration)*

### Added
- Exposed centralized `FeatureCapabilities` on `CapabilitiesSnapshot` with `GetFeatureState` defaulting to `Unknown` (never automatically treated as `Unsupported`).
- Added `Win11Ui.WithCapabilityIndicator` showing a neutral blue/grey info icon for `Unknown` (remains usable) and disabling/muting `Unsupported` with an explanatory tooltip.
- Wired capability indicators across Battery, Performance, Display, and Touchpad Settings pages.

---

## [0.6.1] — 2026-12-23 *(Phase 3.2 — Hardware Capability Detection Engine)*

### Added
- **`HardwareCapabilityEngine`:** Runs read-only capability detection on first launch, caches results atomically to `hardware-capabilities.json` keyed by `Board|Bios` fingerprint, refreshes every 6 hours, and emits `Changed` only when capabilities differ.

---

## [0.6.0] — 2026-12-23 *(Phase 3.1 — Mandatory Compatibility Check)*

### Added
- **`HardwareCompatibility.IsSupported()`:** Startup WMI check for `root\wmi:MiCommonInterface` (fails open on `AccessDenied`). Displays `"Model not supported."` and exits cleanly on unsupported machines.

---

## [0.5.3] — 2026-12-23 *(Installer Hardening & Test Hygiene)*

### Fixed & Improved
- In-place upgrades now delete obsolete tracked files (e.g., legacy `MiManager.Hardware.exe`).
- Added explicit DACL on `Local\MiManager.Shutdown.<UserSid>` (`System.Threading.AccessControl` `8.0.0`) and increased graceful-shutdown wait to 5 s.
- Parsed Task Scheduler XML in `DetectExistingLogonTrigger` to preserve user-disabled triggers.
- Upgraded `RecoveryJournalRestorer.TryWriteRemainingJournal` to durable `WriteThrough` atomic writes.
- Moved `InstallOrchestratorTests` temp directories to `Path.GetTempPath()`.

---

## [0.5.2] — 2026-12-23 *(GUI Stability & Performance)*

### Fixed & Improved
- Stopped infinite OEM service query/rebuild loop on `DriversPage` when disconnected.
- Synchronized `DeviceStateService` cached `Nullable<T>` fields with a lock.
- Cached `CapabilitiesSnapshot` in `InProcessHardwareBackend` to avoid heavy OS/hardware queries on brightness slider ticks.
- Guarded `SettingsWindow` `RenderActivePage`/`Rebuild`/`Navigate` against hidden/closed state.
- Fixed `MonitorWindow` mid-drag hide, volume `0` `"✕"` label, `ToggleMute` fault logging, and leftover `"XiControl"` update recommendation label.

---

## [0.5.1] — 2026-12-23 *(Recovery Journal & Energy Saver Reliability)*

### Fixed
- Preserved `ForcedActive` and `PendingRestore` in `RecoveryJournalRestorer.RecoveryJournalEnergySaver` across partial-failure round-trips; warned on `"null"` JSON.
- Eliminated `EnergySaverSync` shutdown race, sync-over-async ThreadPool blocking, and UI-thread `_recovery.Load()` disk read; checked all `powrprof.dll` write return codes and cross-checked 24H2 latch clear.
- Handled `PowerModes.Resume` re-arming when AC state is unchanged and moved `GetAdapterWatts()` off the UI thread.
- Added `_loadDegraded` guards in `AtomicConfigStore` and `ForkConfig` to protect intact configs on transient I/O errors.
- Added `catch` block in `UpdateService.CheckMiManagerUpdatesAsync`.

---

## [0.5.0] — 2026-12-23 *(IPC Correctness & Crash-Proofing)*

### Fixed
- **Critical:** Remapped incoming server revisions to a client-monotonic sequence in `NamedPipeHardwareBackend` so `DeviceStateStore` never freezes after `MiHardwareService.exe` restarts.
- Tracked/drained per-client handlers in `MmhpPipeServer.HandleClientAsync`, wrapped all 5 previously unprotected IPC handlers in `try/catch`, validated `ProtocolVersion` on handshake, and fixed pipe leak on cancellation.
- Boxed `_latestTelemetry` to prevent torn struct reads, returned `OperationBusy` for disconnected brightness commands, guarded `CoalescedAsyncWriter.Dispose`, and added jitter to reconnect backoff.

---

## [0.4.0] — 2026-12-22 *(Two-Process Architecture & Process Branding)*

### Added & Changed
- **Two-process split:** Separated unelevated **`MiManager.exe`** (`asInvoker`) from elevated headless **`MiHardwareService.exe`** (formerly `MiManager.Hardware.exe`), communicating over ACL-protected local Named Pipe IPC (`MiManager_MMHP_<UserSid>` Scheduled Task).
- **Custom executable icon:** Added dedicated multi-resolution Fluent-inspired icon for `MiHardwareService.exe`.
- **Installer & recovery integration:** Standalone Windows 11 Fluent installer (`MiManager-Setup.exe`) with Scheduled Task registration, session-scoped graceful shutdown (`Local\MiManager.Shutdown.<UserSid>`), and independent `RecoveryJournalRestorer`.
- **Fluent iconography & GUI modularisation:** Adopted official Microsoft Fluent System Icons (Color for sidebar, Regular for cards), introduced `IHardwareBackend` abstraction, decoupled `XiControl.WinUI` from `XiControlHost`/`AppConfig`, and added 60 s idle `SettingsWindow` reclamation.

---

## [0.2.5.1] — 2026-12-15 *(Established — Development Milestone)*

### Overview
Focused visual refinement of the Quick Settings editing interface, removing heavy rectangular borders around modules so edit mode looks like the normal Quick Settings panel with lightweight editing controls layered on top.

### Improved
- **Borderless Quick Settings Edit Overlays:** Updated `WrapEditableModule` in `QuickPanelWindow.xaml.cs` to remove permanent outer rectangular borders (`BorderBrush = transparentBrush`, `BorderThickness = 0` at rest) around toggle tiles, sliders, and larger modules (Monitor, Performance mode).
- **Subtle Hover & Drag Affordances:** Added subtle pointer-enter/exit hover shading on the interactive edit shield (`ThemeBrush("SubtleFillColorSecondaryBrush")`) while preserving the compact top-right remove (`×`) badges and accent-colored drag-and-drop insertion indicators.

### Verification Status
- **Verified:** Debug and Release `x64` builds (`0` warnings, `0` errors), Release `x64` publish packaging (`publish\win-x64\MiManager.exe`, `MiManager.dll`, `MiManager.pri`, `XiControl.Core.dll`, assets, `10` `.xbf` files), `48/48` filtered `XiControl.Core.Tests` passing, `560/560` EN/ES/FR key parity (`tools/sync-check.ps1`), `upstream/` submodule clean.
- **Not interactively verified:** Live visual rendering of the borderless edit overlays in both Light and Dark themes on desktop.

---

## [0.2.5] — 2026-12-15 *(Established — Development Milestone)*

### Overview
Reworked the transition between compact Quick Settings and expanded Quick Settings editing mode into a continuous, bottom-anchored upward panel expansion that keeps the panel locked to the taskbar without affecting normal taskbar open/close animations.

### Improved
- **Pixel-Locked Bottom-Anchored Height Morph:** Added `HwndSlideAnimator.MorphHeightAnchored(x, bottomY, widthPx, toHeightPx, ...)` which computes `nextH` on each VSync frame and sets `nextY = bottomY - nextH` (`SWP_NOZORDER`), keeping the panel's bottom edge locked to the taskbar with zero 1-pixel drift.
- **Zero-Size-Shift Edit Overlays:** Changed `WrapEditableModule` so editing controls (`×` badge and interaction shield) overlay existing modules inside a shared `Grid` without adding outer padding or altering tile dimensions during mode switches.
- **Simultaneous Frame-0 Expansion & Contraction:** Updated `SetEditMode` in `QuickPanelWindow.xaml.cs` so entering and leaving edit mode animate smoothly from the current visual height (`260ms` expand, `220ms` collapse, cubic ease-out) while fading/revealing the Available Modules tray in place.
- **DPI & Resolution Clamping:** Added `ComputeMaxBodyDip()` to clamp expanded panel height safely against the current monitor work area and DPI scale.

### Architecture & Internal Changes
- Kept normal Quick Settings taskbar slide-up/down open/close animations, Energy Saver synchronization, and Quick Share completely untouched.

### Verification Status
- **Verified:** Debug/Release `x64` builds, `48/48` core unit tests, `560/560` localization parity, Release publish bundle.
- **Not interactively verified:** Live animation fluidity across multiple DPI scales, screen resolutions, and varying module counts.

---

## [0.2.4] — 2026-12-15 *(Established — Development Milestone)*

### Overview
Restored the original Windows-style taskbar slide-up/down animations for Quick Settings, reworked Quick Settings edit mode into a fixed-width vertical drawer, restored full Google/Samsung Quick Share integration, and upgraded Windows Energy Saver synchronization to use Windows 11 24H2 event notifications.

### Added
- **Full Quick Share Integration (`QuickShare.cs`, `QuickShareHelper.cs`):**
  - Detects **Google Quick Share** via Uninstall registry entries with `C:\Program Files\Google\NearbyShare` fallback and version extraction.
  - Detects **Samsung Quick Share** via AppModel package identity (`SAMSUNGELECTRONICSCoLtd.QuickShare`) and package version parsing.
  - Caches detection results for 30 seconds to avoid repeated filesystem/registry scans.
  - Launches Quick Share non-elevated via Explorer desktop shell context even when Mi Manager runs elevated, preserving drag-and-drop into Quick Share.
  - Restored the Quick Settings tile (`Quick Share` when installed; `Get Quick Share` opening Google's official download page when absent).
  - Restored the **System & drivers** Quick Share settings card (tile visibility toggle enabled by default, detected version display, download button when missing, Google/Samsung provider selector shown only when both are installed) plus Settings search entries (`Quick Share`, `Samsung`) and 5-language translations (`en`, `ru`, `zh`, `es`, `fr`).
- **Windows 11 24H2 Event-Driven Energy Saver Sync (`EnergySaverSync.cs`):**
  - Added `GUID_ENERGY_SAVER_STATUS` (`550E8400-E29B-41D4-A716-446655440000`) alongside `GUID_POWER_SAVING_STATUS` via `PowerSettingRegisterNotification`.
  - When Windows Energy Saver is disabled externally, Mi Manager now switches cleanly to `PerfMode.Auto` (instead of an arbitrary previous mode) while avoiding feedback loops.
  - Added unit tests covering all four bidirectional transitions, sync-disabled isolation, and loop prevention.

### Changed & Improved
- **Quick Settings Normal Open/Close:** Restored the original bottom-up taskbar slide-up (`225ms` ease-out open / `190ms` resume) and slide-down (`170ms` close) with `behindTaskbar: true`, keeping `SyncCareFromFirmware()` off the UI thread so opening does not stall on WMI/MIFS.
- **Quick Settings Edit Mode Layout:** Replaced the side-widening drawer with a fixed-width (`364 DIP`) in-place vertical Available Modules tray above the active modules.

### Verification Status
- **Verified:** Debug/Release `x64` builds, `48/48` unit tests (including Energy Saver sync state machine and Quick Share helper tests), Google Quick Share detection on host (`v1.0.2757.0`), `PowerSettingRegisterNotification` registration returning `0` on host Windows 11.
- **Unverified on live hardware:** Samsung Quick Share launch (not installed on development machine; package identity/launch path validated against code/AppModel conventions only) and live Windows sleep/resume Energy Saver transitions.

---

## [0.2.3] — 2026-12-15 *(Established — Development Milestone)*

### Overview
Focused on Quick Settings appearance and reliability, initial Quick Share restoration, Energy Saver synchronization reliability, an expanded contextual Homepage recommendation engine with dismissal controls, and a Settings organization pass.

### Added
- **Contextual Homepage Recommendation Engine (`HomeRecommendations.cs`, `HomePage.cs`):**
  - Generates contextual, non-duplicate recommendations based on actual device/configuration state (Battery Care, charging limits, Eco/Energy Saver sync, Mi Button configuration, Quick Settings personalization, thermal/performance hints, and related checks).
  - Added per-recommendation dismissal controls: **Dismiss for 1 week**, **Dismiss permanently**, and a **Reset dismissed** control, persisted in `ForkConfig` (`extensions.json`).
- **Initial Quick Share Module (`QuickShareHelper.cs`):** Re-introduced Quick Share detection and a modular Quick Settings tile (subsequently expanded and completed in `0.2.4`).

### Changed & Improved
- **Quick Settings Acrylic Opacity:** Increased `FluentAcrylicController` tint opacity and luminosity balance to bring the frosted background closer to native Windows 11 Quick Settings in both Light and Dark themes.
- **Quick Settings Open/Close Experiment *(superseded in `0.2.4`)*:** Replaced the taskbar slide with a short-travel (`40 DIP`) rise + alpha fade (`165ms` open / `115ms` close) and moved `SyncCareFromFirmware()` off `ShowFlyout()` onto `RefreshHardwareStateAsync()`. *(The short-travel rise was reverted in `0.2.4` in favor of the original taskbar slide, while the background firmware sync improvement was retained.)*
- **Energy Saver Sync Reliability:** Added a `100 → 0` `ESBATTTHRESHOLD` latch-clear pulse when disabling Windows Energy Saver, wired `OnSyncSettingChanged` to the Settings toggle, and added power-resume state reconciliation.
- **Settings Organization Review:** Added a direct Battery Care toggle, surfaced a Quick Settings card under Personalization, and refined section headers (including Touchpad Gestures) and control descriptions.

### Verification Status
- **Verified:** Debug/Release `x64` builds, unit tests for `HomeRecommendations` dismissal persistence/reset and `EnergySaverSync`, `560/560` localization parity.
- **Partially verified:** Bidirectional Windows Energy Saver detection from Windows 11 24H2 Quick Settings still proved incomplete on live Windows 11, leading directly to the `GUID_ENERGY_SAVER_STATUS` upgrade in `0.2.4`.

---

## [0.2.2] — 2026-12-15 *(Established — Development Milestone)*

### Overview
Resolved elevated drag-and-drop failures in both customizers, refined OSD opacity, simplified Settings search and title-bar navigation, reworked the Quick Settings edit transition, and expanded Windows Energy Saver synchronization.

### Added
- **Energy Saver Sync Setting & Poller:** Added an explicit enable/disable setting for Windows Energy Saver ↔ Eco Mode synchronization in Settings, a 1-second state poller, and a `1 → 0` threshold pulse for disabling Energy Saver.

### Changed & Improved
- **Pointer-Driven Drag-and-Drop (`QuickPanelWindow.xaml.cs`, `HomePage.cs`):** Replaced WinUI/Win32 OLE `CanDrag`/`AllowDrop` (which silently fails across elevated UAC COM boundaries) with capture-based pointer drag-and-drop (`CapturePointer`, 6-DIP drag threshold, floating ghost preview, `TransformToVisual` hit-testing, and insertion indicators) for both Quick Settings modules and Settings Homepage Bento cards.
- **OSD Opacity & Contrast (`FluentAcrylicController.cs`, `OsdOverlayWindow.xaml.cs`):** Added dedicated OSD acrylic tint/luminosity tuning (`isOsd: true`) to make OSD pills more substantial and readable in both Light and Dark modes while preserving frosted transparency.
- **Settings Search Simplification (`SettingsSearchIndex.cs`):** Removed the `" - Category"` suffix from Settings search result labels so results show concise setting names only.
- **Settings Title-Bar Navigation (`SettingsWindow.xaml`, `SettingsWindow.xaml.cs`):** Moved the navigation sidebar hamburger toggle into the top title bar immediately next to the Back button so device identity information stays aligned when the window narrows.
- **Quick Settings Edit Transition:** Replaced abrupt panel switching with an initial GPU-animated transition *(later replaced by the fixed-width vertical tray in `0.2.4` and bottom-anchored morph in `0.2.5`)*.

### Fixed
- Fixed drag-and-drop failing to initiate or drop items when running elevated as Administrator.
- Fixed layout persistence so reordered/added/removed Quick Settings modules and Homepage cards save reliably to `extensions.json` across restarts.

---

## [0.2.1] — 2026-12-15 *(Reconstructed Milestone — Unnumbered UX Refinements Pass)*

### Overview
Unnumbered UX refinement iteration between `0.2.0` and `0.2.2` that introduced direct visual customization for Quick Settings and the Settings Homepage, upgraded the five-finger pinch gesture to work without clicking the touchpad, consolidated credits, and smoothed OSD animation pacing. *(Retrospectively numbered `0.2.1` to bridge `0.2.0` and `0.2.2`.)*

### Added
- **In-Place Quick Settings Visual Editor:** Added direct edit mode inside `QuickPanelWindow` with an Available Modules drawer, drag-and-drop reordering/addition/removal, and Restore Default Layout *(initially implemented with WinUI OLE drag-and-drop, later replaced by pointer capture in `0.2.2`)*.
- **Direct Homepage Card Customization:** Added drag-and-drop card reordering and add/remove management directly on the Settings Homepage Bento dashboard.
- **Tray Menu Quick Settings Entry:** Added a Quick Settings action to the native Win32 system tray context menu.

### Changed & Improved
- **Press-Free Five-Finger Pinch (`TouchpadFiveFingerPinch.cs`):** Refined Raw Input PTP HID parsing with multi-frame split-packet stitching so a 5-finger pinch triggers a screenshot via touch geometry alone, without requiring a physical touchpad click.
- **Credits Consolidation:** Moved the Buy Me a Coffee link into the XiControl acknowledgements/credits section on the About page while preserving attribution to Oksion.
- **OSD Animation Pacing:** Refined `HwndSlideAnimator` VSync `CompositionTarget.Rendering` easing and frame pacing to eliminate micro-stuttering during repeated OSD triggers.
- **General UX & Wording Pass:** Polished labels, descriptions, spacing, and terminology across Settings pages.

---

## [0.2.0] — 2026-12-15 *(Established — Major Feature & Rebranding Milestone)*

### Overview
Transformed the fork from a WinUI 3 XiControl frontend into **Mi Manager** — introducing full rebranding, legacy data migration, complete HTTP API removal, a modular Quick Settings architecture, a redesigned Settings Homepage Bento dashboard, Monitor layout fixes, a five-finger pinch screenshot gesture, improved OSD morphing, and initial Windows Energy Saver synchronization. Includes an immediate post-build crash hotfix for tray-icon clicks.

### Added
- **Mi Manager Rebranding & Data Migration (`AppPaths.cs`, `StartMenuShortcut.cs`, `Assets/mi-manager.ico`, `Assets/mi-manager.png`):**
  - Rebranded executable, assembly title, product identity, window titles, tray icon, and Start Menu shortcut (`Mi Manager.lnk`) to **Mi Manager** (`MiManager.exe`).
  - Converted and integrated the supplied custom application icon (`mi-manager.png` / `mi-manager.ico`).
  - Migrated application data directory from `%APPDATA%\XiControl` to `%APPDATA%\Mi Manager`, with automatic one-time migration of existing user settings, configurations, and extensions.
  - Added prominent GPL-3.0 upstream attribution and link to [Oksion/XiControl](https://github.com/Oksion/XiControl) on the About page.
- **Modular Quick Settings System (`QuickSettingsModules.cs`, `ForkConfig.cs`):**
  - Replaced the fixed Quick Settings grid with a modular registry supporting toggle tiles, sliders (brightness/volume), performance mode strip, and live Monitor widget, with add/remove/reorder persistence.
- **Settings Homepage Bento Dashboard (`HomePage.cs`):**
  - Replaced the basic landing view with a Windows 11-style device hero banner (live device/battery/power state), contextual recommendations card, customizable Bento cards, quick power controls, and upstream XiControl release/update info.
- **Five-Finger Pinch Touchpad Gesture (`TouchpadFiveFingerPinch.cs`):**
  - Added background Raw Input Precision Touchpad five-finger pinch detection to trigger screenshots, with an enable/disable setting *(initially sensitive to physical press; refined to touch-only in `0.2.1`)*.
- **Initial Windows Energy Saver ↔ Eco Mode Sync (`EnergySaverSync.cs`):**
  - Added initial bidirectional synchronization between Windows Energy Saver and Mi Manager Eco Mode *(later expanded and fixed in `0.2.2`–`0.2.4`)*.

### Changed & Improved
- **Monitor Window Overhaul (`MonitorWindow.xaml`, `MonitorWindow.xaml.cs`):** Fixed bottom clipping, redesigned the Medium/compact grid view, and reduced excessive vertical whitespace while keeping all telemetry values visible.
- **OSD Shapes, Proportions & Resize Morphing (`OsdOverlayWindow.xaml.cs`, `EdgeLevelWindow.xaml.cs`):**
  - Refined proportions for bottom, center, and compact vertical side-positioned OSDs.
  - Added smooth animated resizing when OSD content changes dimensions (e.g. microphone on/off) instead of snapping abruptly.
  - Fixed brightness/volume OSDs replaying entrance animations on repeated trackpad edge-slider adjustments.
- **Quick Settings Visual Polish:** Improved acrylic backdrop transparency/blur, fixed taskbar shadow artifacts, and eliminated flickering on unavailable controls such as Travel Mode.

### Removed
- **HTTP API Removal:** Completely removed the HTTP API (`ApiRouter.cs`, `ApiSettings.cs`, `HttpApi.cs`, `Webhook.cs` excluded from `XiControl.Core.csproj`) and all associated Settings UI and localization entries.

### Fixed *(Post-build hotfix included in `0.2.0`)*
- **Tray-Click Crash (`QuickPanelWindow.xaml`, `QuickPanelWindow.xaml.cs`, `Win32NotifyIcon.cs`):** Fixed a `COMException` caused by reparenting `BrightnessRow` and `VolumeRow` out of a collapsed placeholder `Grid` before initial layout (when `FrameworkElement.Parent` is `null` in WinUI 3), and hardened native WndProc callbacks around tray icon clicks.

---

## [0.1.3] — 2026-12-15 *(Reconstructed Milestone — Windows 11 Settings Redesign & Adaptive Polish)*

### Overview
Rebuilt the Settings window to closely mirror native Windows 11 24H2 Settings, added responsive sidebar collapse, introduced position-aware OSD animations for side and center screen placements, and fixed Quick Settings active toggle hover styling. *(Retrospectively assigned; spans two consecutive unnumbered iterations.)*

### Added
- **Windows 11 24H2 Settings Shell (`SettingsWindow.xaml`, `SettingsSearchIndex.cs`):**
  - Reorganized all hardware, hotkey, battery, display, touchpad, and driver controls into a native Windows 11 Settings hierarchy with Mica backdrop, integrated search box, Back navigation, and BreadcrumbBar.
- **Position-Aware OSD Animations (`HwndSlideAnimator.cs`, `WindowInterop.cs`, `OsdOverlayWindow.xaml.cs`):**
  - Added horizontal bezel sliding (`SlideX`) for middle-left and middle-right OSD positions.
  - Added layered-window unified fade + subtle vertical float (`FadeAndFloatY` via `SetLayeredWindowAttributes`) for center-screen OSD positions, while preserving top/bottom bezel slides.

### Changed & Improved
- **Responsive Settings Sidebar:** Configured `NavigationView` compact/minimal adaptive collapse so narrow window widths hide the sidebar off-screen and open it as an overlay when toggled.

### Fixed
- **Quick Settings Active Toggle Hover:** Fixed active Quick Settings toggle tiles turning solid white on pointer hover, restoring proper accent-colored hover states.

---

## [0.1.2] — 2026-12-15 *(Reconstructed Milestone — Native Win11 Quick Settings, Unified HWND Animations & OSD Overhaul)*

### Overview
Replaced XAML-transform animations (which left static acrylic rectangles behind) with unified Win32/DWM HWND motion, rebuilt OSDs to match modern compact Windows 11 24H2 bottom-sliding indicators, added a Windows Quick Settings (`Win+A`) custom action, and fixed Quick Settings visual/icon bugs. *(Retrospectively assigned; spans two consecutive unnumbered iterations.)*

### Added
- **Unified Win32/DWM Animation Engine (`HwndSlideAnimator.cs`):** Replaced XAML `RenderTransform` window animations with native HWND position/alpha animations so the `DesktopAcrylicController` backdrop, border, shadow, and XAML content move as a single physical surface.
- **`Win+A` Custom Action (`CustomActionRunner.cs`):** Added an assignable custom action allowing the hardware `Mi` button (and other remappable keys/gestures) to open Windows' native Quick Settings (`Win+A`).

### Changed & Improved
- **Taskbar Slide-Up/Down Quick Settings:** Rebuilt Quick Settings open/close motion to slide smoothly up from behind the taskbar and back down on dismissal.
- **Modern Windows 11 OSDs (`OsdOverlayWindow.xaml`, `EdgeLevelWindow.xaml`):** Rebuilt OSD pills with compact Windows 11 proportions and bottom-edge slide-up entrance/exit animations.
- **Monitor & Icon Polish:** Replaced mismatched Fluent glyph icons (such as the edge-sliders icon) with appropriate Segoe Fluent Icons and refined `MonitorWindow` layout and visuals.

### Fixed
- **Quick Settings Power Mode Buttons:** Fixed inactive performance-mode pills rendering with invisible/white icons and text caused by clearing `Foreground = null` on inactive `FontIcon` and `TextBlock` elements.

---

## [0.1.1] — 2026-12-14 / 2026-12-15 *(Reconstructed Milestone — Phase 2 Additions, Theme Switching & Startup Fix)*

### Overview
First major refinement pass after the initial WinUI 3 prototype: added Phase 2 components (`MonitorWindow`, vector SVG OSDs, Edge-Slider level pill), fixed live Light/Dark theme switching under UAC elevation, filled missing labels/descriptions, and resolved an unpackaged WinUI 3 `.xbf` publish startup failure. *(Retrospectively assigned; spans two consecutive unnumbered iterations.)*

### Added
- **Phase 2 UI Components:** Implemented `MonitorWindow` (live hardware telemetry), vector SVG rendering for OSDs (`SvgImageHelper.cs`), and `EdgeLevelWindow` (Windows 11-style edge-slider brightness/volume pill).
- **Explicit Theme Service (`ThemeService.cs`):** Added live Light/Dark theme resolution that reads the logged-in user's theme preference rather than the elevated UAC token's default registry state, dynamically updating WinUI 3 `ThemeDictionaries` and acrylic backdrops across all open windows.

### Fixed
- **Unpackaged WinUI 3 Startup Failure (`XiControl.WinUI.csproj`):** Diagnosed immediate exit on launch from custom `dotnet publish -o publish\win-x64` output directories caused by Windows App SDK omitting compiled `.xbf` XAML binaries (`App.xbf`, `Controls\*.xbf`, `Views\**\*.xbf`). Added the `CopyXbfToPublishDir` MSBuild target so published bundles include all `.xbf` files and `.pri` resources.
- **Missing UI Text & Descriptions:** Populated missing localized labels, tooltips, and setting descriptions across Settings pages and controls.

---

## [0.1.0] — 2026-12-14 *(Reconstructed Milestone — Initial Modular WinUI 3 Fork of Oksion/XiControl)*

### Overview
Initial creation of the modular WinUI 3 (Windows App SDK) fork of [Oksion/XiControl](https://github.com/Oksion/XiControl), originally built under the name **XiControl (WinUI 3 Native Edition)**. Established the zero-modification `upstream/` submodule architecture so hardware logic can be synced cleanly from upstream while replacing the entire WinForms UI with native Windows 11 Fluent UI.

### Inherited from Upstream (`Oksion/XiControl` @ `db8168b`, GPL-3.0)
- Driver-free Xiaomi/Redmi laptop hardware control via `MiCommonInterface` (MIFS) WMI protocol, HID touchpad/keyboard hooks, thermal/fan/CPU/GPU/battery telemetry, Battery Care, Keyboard Backlight, Auto-Brightness curve engine, Fn/Mi/Copilot/Xiaomi key remapping, OSD/tray state controllers (`AppController`, `TrayIconController`, `ModeUi`, `UiNav`), embedded SVG icons and WAV sounds, and `en`/`ru`/`zh` translations.

### Added (Mi Manager / Fork-Original)
- **Zero-Modification Upstream Architecture (`XiControl.Core`):**
  - Linked `Oksion/XiControl` untouched in `upstream/` as a Git submodule and compiled 80+ upstream backend/controller files directly into `XiControl.Core` via MSBuild `<Compile Include>` links.
  - Replaced WinForms dependencies with lightweight Win32/Dispatcher shims (`IAppTimer.cs`, `IPowerEvents.cs`, `SettingsActions.cs`, `UiPrimitives.cs`) and a UI-agnostic host layer (`XiControlHost.cs`, `IShellUi.cs`).
- **WinUI 3 Native Frontend (`XiControl.WinUI`):**
  - Native Windows 11 Settings window (`MicaBackdrop`, `NavigationView`, custom `SettingsCardControl`, `SettingsExpanderControl`, `SegmentedSwitchControl`, `PageHeaderControl`, `CurveEditorControl`, `OsdPositionPickerControl`) covering all hardware and comfort categories.
  - Native `DesktopAcrylicBackdrop` Quick Settings flyout (`QuickPanelWindow`), non-activating acrylic OSD overlay (`OsdOverlayWindow`), and Win32 system tray icons & dark/light context menu (`Win32NotifyIcon`, `Win32TrayMetricIcon`, `Win32TrayMenu`).
- **Extensible Custom Actions & Fork Configuration (`Extensions/`):**
  - Added `ForkConfig.cs` (`extensions.json`), `CustomActionRunner.cs` (`ext:*` actions for Touchpad Force Press, Mi button, Copilot key, and Xiaomi keys — mute speakers/mic, show desktop, clipboard history, emoji picker, close tab, lock PC, custom shortcuts), and `ForkLoc.cs` for 5-language extension strings.
- **Expanded Localization & Sync Tooling:**
  - Added full Spanish (`es.json`) and French (`fr.json`) translations alongside upstream `en`/`ru`/`zh`.
  - Created `UPSTREAM_SYNC.md` and `tools/sync-check.ps1` to check upstream commits and enforce localization key parity, backed by `XiControl.Core.Tests`.
