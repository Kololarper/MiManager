<div align="center">

<img src="src/MiManager.WinUI/Assets/mi-manager.png" alt="Mi Manager" width="96" height="96" />

# Mi Manager

**A native Windows 11 (WinUI 3) frontend fork of [Oksion/XiControl](https://github.com/Oksion/XiControl) for Xiaomi & Redmi laptops.**

[![Version](https://img.shields.io/badge/version-0.8.3-0078D4?style=flat-square)](https://github.com/Kololarper/MiManager/releases)
[![Platform](https://img.shields.io/badge/platform-Windows%2011%20x64-0078D4?style=flat-square&logo=windows11&logoColor=white)](https://github.com/Kololarper/MiManager/releases)
[![UI](https://img.shields.io/badge/UI-WinUI%203-512BD4?style=flat-square)](https://learn.microsoft.com/windows/apps/winui/winui3/)
[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-green?style=flat-square)](LICENSE)
[![Upstream: Oksion/XiControl](https://img.shields.io/badge/upstream-Oksion%2FXiControl-181717?style=flat-square&logo=github)](https://github.com/Oksion/XiControl)
[![Support Oksion](https://img.shields.io/badge/Buy%20Me%20a%20Coffee-Support%20Oksion-FFDD00?style=flat-square&logo=buymeacoffee&logoColor=black)](https://buymeacoffee.com/3CLiAI1)

</div>

**⚠️⚠️⚠️⚠️ This repo is only public as of now because I need to test something on this software. This is NOT yet really that usable (in my opinion), so don't expect much from it </3**
This whole readme is a placeholder tbf

> **Credits first:** This project would **not** exist without **[Oksion/XiControl](https://github.com/Oksion/XiControl)**. Almost all of the underlying hardware protocol research, WMI/Win32 backend, and original functionality are **Oksion's work**. I simply used AI to build a native Windows 11 frontend on top of it and add a handful of extra features for my own laptop.
>
> If you find this useful and want to support the person who actually made it possible, please consider **[buying Oksion a coffee ☕](https://buymeacoffee.com/3CLiAI1)** and starring **[Oksion/XiControl](https://github.com/Oksion/XiControl)**!

> **⚠️ Disclaimer:** I am **not** a professional developer. This is a fun personal side project built mainly for my own use with AI assistance. It **may contain bugs, quirks, or unexpected behavior**, and is provided **"as is"** with no warranty or liability of any kind. Use it at your own risk — and make sure you understand what changes you apply to your laptop. 
> **🤝 Fork it & do whatever you want with it:** For **my own changes and UI work**, I genuinely don't need credit — anyone is welcome to fork this, tear it apart, learn from it, and make it way better! Because this project builds on [Oksion/XiControl](https://github.com/Oksion/XiControl) (**GPL-3.0**), the combined repo must stay under **GPL-3.0** (which still lets anyone freely use, modify, and redistribute it — just keep the GPL-3.0 license and Oksion's attribution intact).

---

## Compatibility Check

Tested on the **Xiaomi Book Pro 14 (TM2424)**. Should work on Xiaomi / Redmi laptops made by ODM **Bitland** that expose the `MiCommonInterface` WMI class.

Check your machine in PowerShell:

```powershell
Get-CimClass -Namespace root/wmi -ClassName MiCommonInterface
```

If the class is found, the interface is present. Supported features depend on your specific model — Mi Manager automatically detects what is available at startup and marks unsupported features cleanly without crashing.

---

## Installation

1. Go to the **[Releases page](https://github.com/Kololarper/MiManager/releases)** and download **`MiManager-Setup.exe`**.
2. Run the installer and click **Install**.
   - Automatically checks for and installs missing dependencies (such as the .NET 8 Runtime).
   - Installs both **`MiManager.exe`** (unelevated GUI) and **`MiHardwareService.exe`** (elevated background process).
   - Registers the per-user Scheduled Task (`MiManager_MMHP_<UserSid>`) so hardware control works without repeated UAC prompts.
3. The same installer also supports **Repair**, **Factory Reset**, and **Uninstall**.

---

## Features

| Icon | Category | What's included |
| :---: | :--- | :--- |
| <img src="src/MiManager.WinUI/Assets/Icons/Color/home.svg" width="22" alt="Home" /> | **Dashboard Home** | Customizable drag-and-drop dashboard cards, live device hero section, contextual recommendations with dismissal, and quick power controls. |
| <img src="src/MiManager.WinUI/Assets/Icons/Color/battery.svg" width="22" alt="Battery" /> | **Battery & Care** | Charge threshold limit (`40%–80% / 100%`), Travel Mode, PD adapter wattage OSD, battery health readout, and software alert fallback when firmware doesn't support limits. |
| <img src="src/MiManager.WinUI/Assets/Icons/Color/performance.svg" width="22" alt="Performance" /> | **Performance & Energy Saver** | Eco / Quiet / Auto / Turbo / Full Speed mode switching, per-source visibility, startup strategy, and bidirectional **Windows Energy Saver ↔ Eco Mode** synchronization. |
| <img src="src/MiManager.WinUI/Assets/Icons/Color/display.svg" width="22" alt="Display" /> | **Display & Brightness** | Brightness cap, Ambient Light Sensor auto-brightness with interactive curve editor, per-source brightness memory, Panel Profiles (Intel IGCL 3D LUT & ICC), and internal panel refresh-rate switching (`60/120 Hz`). |
| <img src="src/MiManager.WinUI/Assets/Icons/Color/touchpad.svg" width="22" alt="Touchpad" /> | **Touchpad & Gestures** | Touchpad HID toggle, edge sliders, haptics settings, bottom dead zone, force press actions, and **five-finger pinch to screenshot**. |
| <img src="src/MiManager.WinUI/Assets/Icons/Color/keys.svg" width="22" alt="Keys" /> | **Keys & Shortcuts** | Remap the `Mi`, Copilot/AI, Projection, Settings, and custom keys with built-in Windows actions or custom commands. |
| <img src="src/MiManager.WinUI/Assets/Icons/Color/personalization.svg" width="22" alt="Personalization" /> | **Personalization & Quick Settings** | Windows 11 `Win+A`-style Acrylic Quick Settings flyout with drag-and-drop customization, Cleaning Mode (`2:00` input lock), Light/Dark/System themes, and **18 languages**. |
| <img src="src/MiManager.WinUI/Assets/Icons/Color/osd.svg" width="22" alt="OSD" /> | **OSDs & Monitor** | Minimal centered dark translucent OSD overlays with 43 custom pure-vector SVGs, plus a resizable live telemetry Monitor widget and optional tray metric icon. |
| <img src="src/MiManager.WinUI/Assets/Icons/Color/system.svg" width="22" alt="System" /> | **System & Reset** | Autostart, **Quick Share** integration (Google & Samsung), OEM driver/service management, **Reset all settings**, and **Factory Reset** with system-recovery safety. |
| <img src="src/MiManager.WinUI/Assets/Icons/Color/developer.svg" width="22" alt="Developer Options" /> | **Developer Options & Debug Mode** | Accessible from **About** (optionally pinned to the sidebar). Manual capability overrides (`Automatic` / `Force enabled` / `Force disabled`) with yellow warning indicators, live diagnostics, per-feature tests, UI simulation, and exportable reports. |

---

## Architecture

Mi Manager uses a **two-process architecture** for cleaner privilege separation and reliability:

```text
MiManager.exe (unelevated WinUI 3 GUI — asInvoker, src/MiManager.WinUI)
        │
        │  ACL-protected local Named Pipe IPC
        ▼
MiHardwareService.exe (elevated interactive Scheduled Task, src/MiManager.Hardware)
        │
        └── MiManager.Core (unified WMI/MIFS hardware, config, telemetry & IPC core)
```

- **`MiManager.exe`** — Handles Settings, Home, Quick Settings, Monitor, OSDs, and System Tray with no permanent admin elevation.
- **`MiHardwareService.exe`** — Headless elevated background process hosting WMI/MIFS hardware access, telemetry (`UnifiedTelemetryHub`), Energy Saver sync, and the system recovery journal (`system-recovery.json`).
- **`docs/hardware/`** — Hardware WMI/MIFS/EC protocol reverse-engineering reference docs originally authored by [Oksion/XiControl](https://github.com/Oksion/XiControl).
- **`hardware-capabilities.json`** — Caches detected hardware capabilities (`Supported` / `Unsupported` / `Unknown`) per hardware/firmware fingerprint. `Unknown` features remain usable with a neutral info icon, and manual overrides never bypass the required `MiCommonInterface` compatibility check.

---

## Developer Options & Debug Mode

Open **Settings → About → Developer Options** (you can also pin it to the sidebar from inside the page):

- **Capability Overrides:** Switch any feature between `Automatic`, `Force enabled`, and `Force disabled`. Overridden features display a **yellow warning triangle** with a tooltip across the app.
- **Debug Mode:** Shows laptop/motherboard/BIOS info, runs individual feature tests with full inline feedback, generates a `FEATURE IDENTIFIER - DETECTED/UNDETECTED/UNKNOWN` checklist, and exports diagnostic reports.
- **UI Simulation:** Preview `[SIMULATED]` dialogs, notifications, recommendation indicators, unavailable states, empty states, and live OSD flashes without changing your real hardware settings.

---

## Build & Test

Requires **Windows 10/11 x64** and the **.NET 8 SDK**.

```powershell
# Restore & build Release x64
dotnet restore MiManager.sln
dotnet build MiManager.sln -c Release

# Run tests
dotnet test tests/MiManager.Core.Tests/MiManager.Core.Tests.csproj -c Release
dotnet test tests/MiManager.Installer.Tests/MiManager.Installer.Tests.csproj -c Release

# Build standalone installer (outputs dist/MiManager-Setup.exe)
powershell -NoProfile -ExecutionPolicy Bypass -File tools/build-installer.ps1
```

---

## License & Acknowledgements

- Licensed under the **GNU General Public License v3.0 (GPL-3.0)** — see [LICENSE](LICENSE).
- Original project, hardware protocol research, WMI/Win32 backend, SVG assets, and core design by **[Oksion/XiControl](https://github.com/Oksion/XiControl)** — **[Support Oksion on Buy Me a Coffee ☕](https://buymeacoffee.com/3CLiAI1)**.
- UI icons from **[Microsoft Fluent System Icons](https://github.com/microsoft/fluentui-system-icons)** (MIT License) — see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- Mi Manager is unofficial and not affiliated with Xiaomi or Microsoft.

## Panel Profiles

Mi Manager supports hardware-accelerated `17×17×17` 3D LUT screen modes (`.m3d`) via Intel IGCL (`ControlLib.dll`) and standard `.icc`/`.icm` color profiles via Windows Color System (`mscms.dll`).

### Built-in Modes
Out of the box, Mi Manager includes clean mathematical presets (**Native**, **Eye Care**, **Reading (eBook)**, **Coding**, and **Vivid**) that require no external files.

### Using Xiaomi's Original Profiles (Personal Use)
Due to licensing restrictions, Mi Manager **cannot** bundle Xiaomi's proprietary calibration files (`.m3d` / `.icc`). If you already own a Xiaomi/Redmi laptop with Xiaomi PC Manager:

1. **Automatic detection:** If Xiaomi PC Manager is installed on your laptop, Mi Manager automatically checks `C:\Program Files\MI\XiaomiPCManager\modules\svrc\icc\` and matches files to your display's EDID panel ID (e.g., `EBOOK_EDO4503.m3d`, `Protect01_SDR_EDO4503.m3d`, `Coding.m3d`).
2. **Manual import:** Open **Settings → Display → Panel profiles**, click **Import profile…**, and select your `.m3d`, `.icc`, or `.icm` files (or click **Open folder** to drop them into `%APPDATA%\Mi Manager\PanelProfiles\`).
