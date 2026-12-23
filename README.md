# XiControl (WinUI 3 Native Edition)

A modular **WinUI 3 (Windows App SDK)** frontend fork of [Oksion/XiControl](https://github.com/Oksion/XiControl) — the driver-free hardware control utility for **Xiaomi & Redmi** laptops on Windows 11.

## Highlights
* **Pure Windows 11 Native UI (WinUI 3):**
  * **Windows 11 Settings Window** (`MicaBackdrop` + `NavigationView` + `SettingsCard` / `SettingsExpander` across all 11 hardware & comfort categories, including an interactive XAML Auto-Brightness Curve Editor).
  * **Windows 11 `Win+A` Quick Settings Flyout** (`DesktopAcrylicBackdrop` popup anchored above the system tray or triggered via the hardware `Mi` button).
  * **Non-Activating Acrylic OSD Overlays & Native System Tray** (SVG mode tray icon, optional second live-metric numeric tray icon, and OS-native dark/light Windows 11 context menu).
* **Zero-Modification Upstream Architecture:**
  * Upstream [Oksion/XiControl](https://github.com/Oksion/XiControl) lives untouched inside `upstream/` as a Git submodule and compiles directly into `XiControl.Core` via MSBuild file links (with 2 tiny WinForms-free Win32/Dispatcher shims).
  * Future upstream updates can be adapted in minutes — see [UPSTREAM_SYNC.md](UPSTREAM_SYNC.md).
* **5 Languages Out of the Box:** English (`en`), Русский (`ru`), 中文 (`zh`), Español (`es`), and Français (`fr`).
* **Extensible Custom Actions (`Extensions/`):** Extra actions for **Touchpad Force Press**, `Mi` gestures, Copilot key, and Xiaomi keys (mute speakers/mic, show desktop, clipboard history, emoji picker, close tab, lock PC, and custom keyboard shortcuts) without modifying upstream files.

## Build & Run

> Requires Windows 10/11 x64, .NET 8 SDK, Administrator privileges (`requireAdministrator`), and a compatible Xiaomi/Redmi laptop with `MiCommonInterface` (MIFS) WMI firmware.

```powershell
# Stop any running XiControl instance first
Stop-Process -Name XiControl -Force -ErrorAction SilentlyContinue

# Restore & build Release x64
dotnet restore XiControl.sln
dotnet build src/XiControl.WinUI/XiControl.WinUI.csproj -c Release

# Run unit tests (65+ protocol, guard, controller & 5-language parity tests)
dotnet test tests/XiControl.Core.Tests/XiControl.Core.Tests.csproj -c Release

# Launch (triggers UAC prompt; --show opens the Settings window immediately)
Start-Process src/XiControl.WinUI/bin/Release/net8.0-windows10.0.17763.0/win-x64/XiControl.exe -ArgumentList "--show"
```

## Syncing Upstream Updates

See [UPSTREAM_SYNC.md](UPSTREAM_SYNC.md) or run:
```powershell
powershell -ExecutionPolicy Bypass -File tools/sync-check.ps1 -FetchUpstream
```

## License

Licensed under the **GNU General Public License v3.0 (GPLv3)** — see [LICENSE](LICENSE).
Hardware protocol research, WMI/Win32 backend, SVG assets, and original design credits belong to [Oksion/XiControl](https://github.com/Oksion/XiControl).
UI icons include [Microsoft Fluent System Icons](https://github.com/microsoft/fluentui-system-icons) under the MIT License — see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
