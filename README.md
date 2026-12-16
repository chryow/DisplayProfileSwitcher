# Display & Profile Switcher

A lightweight, portable Windows 11 system-tray utility written in **C# (.NET 8, WinForms)** using pure native Win32 P/Invoke and `System.Text.Json`. It automatically switches monitor refresh rate, Windows power plan, Dark/Light theme, and hardware DDC/CI monitor brightness when target applications or games launch—and cleanly reverts every setting back to your exact live baseline when they close.

Runs **without Administrator privileges**, starts minimized in the system tray, and requires zero external NuGet dependencies.

---

## Features

- **Zero Hardcoded Hardware — Live System Discovery**
  - **Monitors & Refresh Rates (`user32.dll`):** Queries connected displays, EDID friendly names (`QueryDisplayConfig` / `EnumDisplayDevices`), and valid progressive refresh rates (`EnumDisplaySettings`), handling NTSC fractional reporting (`59 Hz` vs `60 Hz`, `119 Hz` vs `120 Hz`, `239 Hz` vs `240 Hz`) seamlessly while preserving resolution and DPI scaling (`ChangeDisplaySettingsEx`).
  - **Power Plans (`powrprof.dll`):** Dynamically enumerates installed Windows power schemes (`PowerEnumerate`, `PowerReadFriendlyName`) and switches schemes via `PowerSetActiveScheme`.
  - **Windows 11 Dark / Light Theme (`HKCU` + `user32.dll`):** Reads and updates `AppsUseLightTheme` and `SystemUsesLightTheme`, broadcasting `WM_SETTINGCHANGE` (`"ImmersiveColorSet"`) via `SendMessageTimeoutW` for instant taskbar and app refresh.
  - **DDC/CI Hardware Brightness (`dxva2.dll`):** Reads and sets hardware monitor brightness (`0–100%`) via `GetPhysicalMonitorsFromHMONITOR`, `GetMonitorBrightness`, `SetMonitorBrightness`, and deterministic `DestroyPhysicalMonitors` cleanup—failing gracefully on internal laptop panels or monitors with DDC/CI disabled.
- **Lightweight Process Watcher**
  - Driven by a 1.5-second `PeriodicTimer` scanning `Process.GetProcesses()` (with deterministic handle disposal every cycle).
  - Case-insensitive matching with or without `.exe`, resolving multi-app conflicts via **Priority** (higher priority wins).
- **Lossless Baseline Snapshot & Crash Recovery**
  - Captures a live `BaselineSnapshot` immediately before applying overrides—never hardcoding fallback defaults.
  - Reverts unclaimed fields cleanly during direct Profile A → Profile B transitions, and restores the full baseline when the last matched app exits.
  - Persists active baselines atomically to `recovery.json` and hooks both `Application.ApplicationExit` and `SystemEvents.SessionEnding`. If the PC loses power or crashes while a profile is active, `recovery.json` automatically restores your baseline on next launch.
- **Portable Configuration & Live Reload (`profiles.json`)**
  - Stored next to `DisplayProfileSwitcher.exe` with a debounced `FileSystemWatcher` so manual edits in any text editor reload live.
  - Any `null` override property (`RefreshRateHz`, `PowerPlanGuid`, `DarkMode`, `Brightness`) is left untouched.
- **Editorial E-Ink Interface**
  - Minimalist warm paper canvas (`#F7F5F0`), deep charcoal ink (`#1A1A1A`), muted slate accents (`#5C5C5C`), and 1px hairline borders (`#D8D4CC`) across both the profile editor and system tray context menu.

---

## Configuration Format (`profiles.json`)

`profiles.json` is created automatically next to `DisplayProfileSwitcher.exe` on first launch:

```json
{
  "AutoRestoreOnCrash": true,
  "Profiles": [
    {
      "Name": "Competitive Gaming",
      "Enabled": true,
      "Priority": 100,
      "ProcessNames": [
        "cs2.exe",
        "valorant-win64-shipping.exe"
      ],
      "TargetMonitor": null,
      "RefreshRateHz": 240,
      "PowerPlanGuid": null,
      "DarkMode": true,
      "Brightness": 100
    },
    {
      "Name": "Late Night Writing",
      "Enabled": true,
      "Priority": 20,
      "ProcessNames": [
        "obsidian",
        "Code.exe"
      ],
      "TargetMonitor": "\\\\.\\DISPLAY1",
      "RefreshRateHz": 60,
      "PowerPlanGuid": null,
      "DarkMode": true,
      "Brightness": 35
    }
  ]
}
```

---

## Building via GitHub Actions

Push this repository to GitHub (branch `main`) or trigger **Build & Publish DisplayProfileSwitcher** manually from the **Actions** tab (`workflow_dispatch`). The `windows-latest` runner compiles and uploads a standalone, self-contained single-file `DisplayProfileSwitcher.exe` artifact (`DisplayProfileSwitcher-win-x64`).

### Local CLI Publish Command

```bash
dotnet publish DisplayProfileSwitcher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o ./publish
```

---

## Project Layout

```text
DisplayProfileSwitcher/
├── .github/workflows/build.yml
├── Assets/app.ico
├── DisplayProfileSwitcher.csproj
├── app.manifest
├── Program.cs
├── Models/
│   ├── BaselineSnapshot.cs
│   ├── MonitorInfo.cs
│   ├── PowerPlanInfo.cs
│   └── ProfileRule.cs
├── Services/
│   ├── BrightnessService.cs
│   ├── ConfigService.cs
│   ├── DisplayService.cs
│   ├── PowerPlanService.cs
│   ├── ProcessWatcherService.cs
│   ├── ProfileManager.cs
│   └── ThemeService.cs
└── UI/
    ├── EditorialTheme.cs
    ├── SettingsForm.cs
    └── TrayApplicationContext.cs
```
