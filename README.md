<p align="center"><b>English</b> · <a href="README.pl.md">Polski</a></p>

<p align="center"><img src="Assets/icon.png" width="104" alt="Watted"></p>

<h1 align="center">Watted</h1>

<p align="center">
  <b>See how many watts your PC is drawing – live, component by component.</b><br>
  CPU, every graphics card, laptop battery and Bluetooth devices in one simple window.
</p>

<p align="center">
  <a href="https://github.com/KYOT8/Watted/releases/latest"><img src="https://img.shields.io/github/v/release/KYOT8/Watted?label=release&color=2ea043" alt="Release"></a>
  <a href="https://github.com/KYOT8/Watted/releases"><img src="https://img.shields.io/github/downloads/KYOT8/Watted/total?label=downloads" alt="Downloads"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows" alt="Windows 10 | 11">
  <img src="https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet" alt=".NET 8">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"></a>
</p>

<p align="center">
  <img src="docs/screenshots/en-readings.png" width="49%" alt="Readings – live power draw of CPU, GPU and the rest of the system">
  <img src="docs/screenshots/en-power.png" width="49%" alt="Power modes – Eco, Quiet, Balanced, Performance and the CPU power limit">
</p>

---

## Contents

- [Features](#features)
- [Download and install](#download-and-install)
- [Simple and expert mode](#simple-and-expert-mode)
- [How it works](#how-it-works)
- [Measurement accuracy](#measurement-accuracy)
- [Privacy](#privacy)
- [Building from source](#building-from-source)
- [Author and license](#author)

## Features

### Readings
- **CPU** – package power (and, when the sensor exists, cores and integrated graphics separately), temperature and load
- **Every graphics card separately** – NVIDIA, AMD Radeon, Intel Arc and integrated graphics, including several at once (e.g. a laptop with iGPU + GeForce)
- **Rest of the system** (display, storage, Wi-Fi…) – on a laptop running on battery, as an estimate: battery drain minus CPU and GPU
- **Total power** shown in a big number at the top of the window
- **Laptop battery** – health in % and Wh, cycle count, charge level, charge/discharge rate and estimated time
- **Bluetooth device batteries** – mouse, keyboard, headset, gamepad; they disappear when the device disconnects

Everything is detected automatically, without a list of supported models. When a sensor can't be read, Watted
shows "no data" instead of zeros, and a desktop PC doesn't show a battery section at all.

### Power modes
- **Eco / Quiet / Balanced / Performance** – one click sets Windows: the power mode (also shown in Windows Settings), max processor performance and turbo. Works even on laptops where Windows offers a single power plan
- **Automatic mode switching** when plugging in and unplugging (laptops)
- **Screen and sleep** – when to turn off the display and put the PC to sleep
- **CPU power limit in watts** (expert mode) – e.g. "no more than 25 W"; Watted enforces it every 250 ms
- **Windows power plans** (expert mode) – switch plans, add hidden built-in plans and delete your own

### Taskbar
- **Widget next to the clock** – the values you pick (total, CPU, GPU, temperatures, load, battery, Bluetooth devices with an icon) in your own order; fixed width, so nothing jumps around when numbers change. Color, size, bold, labels, separator, background, position, mouse dragging and hiding during full-screen games
- **Tray icon** – a tile with the current watts, colored by load, with a tooltip

### Statistics (optional, off by default)
- Per-minute averages, daily, weekly and monthly charts, energy in kWh
- On laptops: **battery health over time** (a battery wear chart)
- CSV export formatted for Excel, keep data for 7 / 30 / 90 days or forever

### Notifications (optional)
- Low Bluetooth device battery, low or fully charged laptop battery, high CPU and GPU temperature, high total power draw
- Each type is enabled separately with its own threshold; a notification appears once when the threshold is crossed
- Watted's own pop-up in the corner of the screen or a regular Windows notification

### Comfort
- English and Polish, light / dark / system theme
- Start with Windows, run in the background next to the clock, always-on-top window
- Fast and lightweight – a sensor read usually takes a dozen or so milliseconds, about 0.5% CPU

## Download and install

1. Download **`Watted-Setup-x.y.z.exe`** from [Releases](https://github.com/KYOT8/Watted/releases/latest).
2. Run it and click "Next".

That's it – the installer contains the app (no need to install .NET) and the **PawnIO** driver needed to read
CPU power and temperature. The default location is `C:\Program Files\Watted`; you get desktop and Start menu
shortcuts, and the app can be uninstalled normally in *Settings → Apps*.

**Portable version:** `Watted-x.y.z-portable.zip` – unzip and run `Watted.exe`. If the driver is missing, the app
shows an "Install automatically" button.

**Requirements:** Windows 10 (1809) or Windows 11, 64-bit. The app asks for administrator rights – without them
Windows doesn't allow reading CPU sensors or changing power settings.

> [!NOTE]
> The files are not digitally signed yet, so Windows SmartScreen may show a warning
> ("More info" → "Run anyway"). On PCs with Smart App Control turned on, the installer may be blocked.
> Signing is in progress – see [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md).

## Simple and expert mode

The **Simple / Expert** switch is in the top right corner, under the settings button.

| | Simple | Expert |
|---|---|---|
| Readings, battery, devices | ✓ | ✓ |
| Chart of the last minutes | – | ✓ |
| Eco / Quiet / Balanced / Performance modes | ✓ | ✓ |
| Max processor performance, turbo on/off | ✓ | ✓ |
| CPU power limit in watts | – | ✓ |
| Min processor performance, turbo variants, energy preference (EPP) | – | ✓ |
| Windows power plan list | – | ✓ |

**How does the watt limit work?** Windows has no "max X W" setting, so every 250 ms Watted compares the CPU's
power draw with the limit and adjusts its max performance on the fly (a proportional controller). The range
adapts to the hardware: from 10 W on laptops and 30 W on desktops, up to at least 150 / 400 W, and higher for
more powerful CPUs. The limit works while Watted is running – when the app closes, the previous settings are
restored. A limit set in the BIOS (PL1/PPT, ECO mode) is more precise; Watted's advantage is that you can change
it instantly, without a restart.

## How it works

Watted is a native Windows app written in **C# / .NET 8 (WPF)**. The main building blocks:

| Area | Solution |
|---|---|
| CPU / GPU power, temperature and load | [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) – RAPL (Intel), SMU (AMD) and graphics driver sensors |
| Access to CPU registers | The [PawnIO](https://pawnio.eu) driver (a modern, signed successor to WinRing0) |
| Laptop battery | `IOCTL_BATTERY_*` via SetupAPI, with a WMI `root\wmi` fallback, plus `GetSystemPowerStatus` |
| Bluetooth device batteries | PnP device properties (`DEVPKEY` battery level and connection state), read every 5 s |
| Power modes and plans | `powrprof.dll`: `PowerSetActiveScheme`, `PowerRead/WriteAC/DCValueIndex`, `PowerSetUserConfiguredAC/DCPowerMode` (Windows 11 power mode), `PowerSetActiveOverlayScheme` (older versions) |
| Taskbar widget | A transparent WPF window attached to the taskbar (`Shell_TrayWnd`), `SHAppBarMessage`, full-screen game detection (`SetWinEventHook`) |
| Tray icon and notifications | `NotifyIcon` (Windows Forms) with a drawn icon, a custom WPF notification pop-up |
| Start with Windows | A Task Scheduler task (starts elevated without a UAC prompt, also on battery) |
| Statistics | Local CSV files in `%AppData%\Watted\history` |
| Installer | [Inno Setup 6](https://jrsoftware.org/isinfo.php) – also installs PawnIO; uninstalling is handled by Watted itself (`Watted.exe --uninstall`), because the Inno uninstaller can be blocked by Smart App Control |
| Builds and releases | PowerShell (`scripts/build.ps1`) and GitHub Actions – a `v*` tag builds the installer, the portable version and a release |

The app is published as a single `Watted.exe` (self-contained, no .NET install needed) without file compression –
so it starts fast, while the download size is reduced by the installer's LZMA2 compression.

## Measurement accuracy

- CPU and GPU power comes from the chips' own sensors. It measures the chip, not the wall socket – the power
  supply, motherboard, RAM, drives and fans are not included.
- On a desktop, "Total" is CPU + GPU. On a laptop running on battery, it's the real power drawn by the whole
  computer from the battery.
- Some batteries update their reading only every few seconds, so "rest of the system" may lag behind.

## Privacy

Watted doesn't collect or send any data – no ads, no telemetry. It connects to the internet only when you click
"Install automatically" for the PawnIO driver. Settings and statistics stay on your disk in `%AppData%\Watted`.

## Building from source

All you need is Windows 10/11 and PowerShell – the script installs the .NET 8 SDK and Inno Setup if they're missing:

```powershell
git clone https://github.com/KYOT8/Watted.git
cd Watted
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
```

The output goes to `dist\`: the installer `Watted-Setup-x.y.z.exe` and the portable `.zip`.
The app alone, without the installer: `build.bat`.

**New release:** change `<Version>` in `Watted.csproj`, then `git tag v1.9.3 && git push --tags` –
GitHub Actions builds everything and publishes the files under Releases.

### Project structure

```
Core/        sensors (LibreHardwareMonitor), battery, Bluetooth devices, power plans,
             statistics, notifications, autostart, PawnIO, uninstaller, PL/EN texts
UI/          view models, charts, taskbar widget, tray icon, power modes, themes
installer/   Inno Setup script
scripts/     build.ps1 – full build (exe, zip, installer, optional signing)
.github/     GitHub Actions and issue templates
```

### Code signing

`scripts\build.ps1` signs `Watted.exe`, the installer and the uninstaller when you provide a certificate
(`-SignThumbprint`, or `-SignPfx` + `-SignPassword`). In GitHub Actions this uses repository secrets; a step for
free signing by [SignPath Foundation](https://signpath.org) for open-source projects is prepared as well.
Details: [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md).

## Reporting issues

Something doesn't work or you have an idea? Open an [issue](https://github.com/KYOT8/Watted/issues/new/choose).
For bugs, the `%AppData%\Watted\watted.log` file and your CPU, GPU and laptop model help a lot.

## Author

**Maciej Adamczyk (KYOTO)** – idea, design and development.

## Acknowledgements

Watted builds on the work of other open-source projects – above all LibreHardwareMonitor and the PawnIO driver.
The full list of components and their licenses: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## License

MIT © 2026 Maciej Adamczyk (KYOTO) – see [LICENSE](LICENSE).
