# Upstream Sync Guide (AI Playbook)

This fork keeps [Oksion/XiControl](https://github.com/Oksion/XiControl) **100% untouched** inside the `upstream/` Git submodule and compiles its backend directly into `src/XiControl.Core` via MSBuild file links.

When the user says: **"There was an upstream update, adapt it"**, follow these 5 steps:

## 1. Pull Latest Upstream
```powershell
powershell -ExecutionPolicy Bypass -File tools/sync-check.ps1 -FetchUpstream
git -C upstream checkout main
git -C upstream pull origin main
```

## 2. Check Localization Parity (`ES` & `FR`)
Run:
```powershell
powershell -ExecutionPolicy Bypass -File tools/sync-check.ps1
```
* Add any newly reported keys from `upstream/src/Localization/lang/en.json` into:
  * `src/XiControl.Core/Localization/lang/es.json`
  * `src/XiControl.Core/Localization/lang/fr.json`
* Remove any obsolete keys reported by the script so `LocalizationTests` stays green.
* Note: Fork-only extension strings (`ext.*`) belong in `src/XiControl.Core/Extensions/ForkLoc.cs`, **never** in `es.json` / `fr.json`.

## 3. Build `XiControl.Core` & Wire Compiler-Flagged Seam Changes
```powershell
dotnet build XiControl.sln
```
* Because `SettingsActions.cs` marks all fields `required`, any new setting added upstream will produce a clear `CS9035` compile error in `src/XiControl.Core/Host/XiControlHost.cs` (`BuildSettingsActions()`).
* Check `git -C upstream log -n 10 --oneline` and diff `upstream/src/Ui/TrayApp.cs`, `AppController.cs`, and `AppConfig.cs` to wire new DI services or `AppController` callbacks in `XiControlHost.cs`.
* Check if `upstream/src/SystemIntegration/IAppTimer.cs` or `IPowerEvents.cs` changed, and mirror any interface changes into `src/XiControl.Core/Shims/`.

## 4. Expose New Settings in `XiControl.WinUI`
Add any new UI controls to the corresponding page builder in `src/XiControl.WinUI/Views/Settings/Pages/`:
* `GeneralAndFeaturesPages.cs` (`General`, `Features`, `Battery`)
* `PerfAndDisplayPages.cs` (`Performance`, `Display`)
* `TouchpadAndKeysPages.cs` (`Touchpad`, `Keys`)
* `SystemAndAboutPages.cs` (`Notifications`, `HTTP API`, `Drivers`, `About`)

## 5. Run All Unit Tests
```powershell
dotnet test tests/XiControl.Core.Tests/XiControl.Core.Tests.csproj
```
All upstream protocol, guard, controller, and 5-language parity tests must pass.

---

## Adding Custom Fork Features (Zero Upstream Conflicts)
* **New assignable actions** (for *Touchpad Force Press*, *Mi button*, *Copilot key*, etc.): add them to `src/XiControl.Core/Extensions/CustomActionRunner.cs` (`ext:<name>`) and add 5-language labels in `src/XiControl.Core/Extensions/ForkLoc.cs`. They will automatically appear in every Touchpad & Keys dropdown!
* **New fork-only settings**: store them in `src/XiControl.Core/Extensions/ForkConfig.cs` (`%APPDATA%\XiControl\extensions.json`) instead of editing upstream's `AppConfig.cs`.
