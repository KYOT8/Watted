<p align="center"><b>English</b> · <a href="README.pl.md">Polski</a></p>

<p align="center"><img src="Assets/icon.png" width="96" alt=""></p>

<h1 align="center">Watted</h1>

<p align="center">
  <b>Windows, tailored to you.</b><br>
  The taskbar, Start menu, widgets and system panels in one consistent style,<br>
  together with live hardware monitoring, power management, tests and system tools.
</p>

<p align="center">
  <a href="https://github.com/KYOT8/Watted/releases/latest"><img src="https://img.shields.io/github/v/release/KYOT8/Watted?label=version&color=EC7016" alt="Release"></a>
  <a href="https://github.com/KYOT8/Watted/releases"><img src="https://img.shields.io/github/downloads/KYOT8/Watted/total?label=downloads&color=EC7016" alt="Downloads"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-333" alt="Windows 10 | 11">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-333" alt="MIT"></a>
</p>

<p align="center"><b><a href="https://github.com/KYOT8/Watted/releases/latest">Download for Windows</a></b></p>

<p align="center"><img src="docs/screenshots/en/desktop.png" alt="Desktop with the Watted dock and widgets"></p>

## Taskbar and Start menu

![Start menu arranged in Watted](docs/screenshots/en/start.png)

- **Taskbar shape:** standard, floating, island or dock, with the corner radius and gap you choose, on every monitor. It remains the real Windows taskbar, so icons, menus and thumbnails work as before
- **Start button:** six ready-made marks, a letter or your own image
- **Clock and tray:** network, volume, battery, ping, network speed, next event and notifications, in the order you choose
- **Readings on the taskbar:** power draw, temperatures, load and battery level, including Bluetooth devices
- **Icons and buttons:** icon alignment, button combining, badges, search, Task View, auto-hide and "End task" in the icon menu
- **Start menu** arranged by dragging: order and visibility of its parts, size, position, corners, background and icon size. Five ready-made layouts, and the search window can share the same look

## System panels

<table><tr>
<td width="50%"><img src="docs/screenshots/en/quick.png" alt="Quick settings"></td>
<td width="50%"><img src="docs/screenshots/en/calendar.png" alt="Calendar"></td>
</tr></table>

![Volume and brightness bar with the song that is playing](docs/screenshots/en/volume.png)

- **Quick settings:** Wi-Fi networks, Bluetooth devices, sound output, volume, brightness, dark mode and power mode
- **Calendar** with events from Google, Outlook, iCloud or any other iCal address, read-only
- **Volume and brightness bar** in place of the Windows one, with the current song and music controls. The color, position and one of five animations are up to you

## Desktop

![Desktop widgets](docs/screenshots/en/widgets.png)

- **Widgets:** clock, calendar, weather, hardware, battery, note, countdown and photo
- **Folders on the desktop:** Downloads or any other folder, up to eight widgets, with files dragged in and out
- **Pinned:** your own list of files, folders and programs
- **File shelf:** slides out at the taskbar when you drag a file and holds it until you need it somewhere else. It can also stay on the desktop as a widget
- **Wallpaper and desktop icons,** with a preview of the fit

## Themes and sets

![Ready-made sets](docs/screenshots/en/sets.png)

- **Eight sets** in which the taskbar, Start menu, colors, wallpaper, widgets and volume bar match each other. One button restores the previous look
- **Your own sets,** which can be saved, exported and imported
- **Five styles** and any accent color, shared by the app and Windows
- **Dark mode on a schedule,** transparency and system animations

## Screen and windows

- **OLED protection:** the taskbar and widgets shift by a few pixels every few minutes, and an idle screen turns black with a clock that changes position
- **In-game overlay:** FPS counter, power draw, temperatures, load and battery, with nothing injected into the game
- **Explorer and windows:** classic right-click menu, file extensions, hidden files, compact view, start folder, snap layouts

## Your computer, live

![Computer model with live readings](docs/screenshots/en/home.png)

- **3D model** of your laptop or desktop, assembled from the detected components. Clicking a part shows all of its data and charts
- **Power draw,** temperature and load of the processor and every graphics card, and the draw of the whole laptop on battery
- **Drives:** SMART health, bad sectors, temperature, remaining life, data written and hours of use
- **Battery:** health, cycle count, charging power and estimated time left, plus the battery level of Bluetooth devices
- **Statistics:** daily, weekly and monthly charts, energy use in kWh, export to CSV
- **Notifications** about temperature, battery, drives, fans and power draw, with your own thresholds

## Power

- **Modes:** Eco, Quiet, Balanced and Performance, switched automatically when you plug in the charger
- **Processor power limit** in watts
- **App rules:** a chosen mode turns on together with a program and off when it closes
- **Detailed settings:** processor performance, turbo, energy preference, Windows power plans, screen and sleep timers

## Tests

![Stability test](docs/screenshots/en/tests.png)

- **Stability** of the processor, memory and graphics card, with every result verified and a stop at the temperature you set
- **Performance** of the processor (including each core separately), RAM, graphics card and drives, compared with similar hardware
- **Monitor:** dead pixels, backlight uniformity, gradients and motion blur
- **Keyboard and mouse, sound and microphone, battery**
- **Hardware report** as HTML, PDF or text

## Tools

![Privacy settings](docs/screenshots/en/tools.png)

- **Startup programs,** with their measured effect on boot time
- **Right-click menu:** hide the entries you don't need
- **Privacy:** 16 settings, including ads, suggestions, Recall, Copilot and diagnostic data
- **Cleanup** with a preview, **disk space** and **duplicates** found by content
- **Windows app removal** and **program updates** through winget
- **Internet:** speed test, ping with packet loss, DNS comparison and switching, connection details

Tests and Tools are separate modules. You can select them in the installer or add them later.

**[Detailed description of all features](docs/features.md)**

## Installation

1. Download **`Watted-Setup-x.y.z.exe`** from [Releases](https://github.com/KYOT8/Watted/releases/latest)
2. Run the installer and select the components

A portable version, `Watted-x.y.z-portable.zip`, is also available. Watted is free of charge.

**Requirements:** Windows 10 (1809) or Windows 11, 64-bit. The dock, the island, the Start menu and Watted's own clock and panels require Windows 11 on an Intel or AMD processor.

> [!NOTE]
> The files are not digitally signed yet, so Windows may show a warning. Select "More info", then "Run anyway".

## Good to know

- **Changes to the look are reversible.** When Watted closes, the taskbar and Start menu return to the Windows look, and one button restores the changed system settings, also during uninstallation
- **Windows files stay untouched**
- **Low overhead.** Readings, widgets and animations slow down or stop when they are not visible
- **Administrator rights** are required to read the processor's sensors and change power settings
- **Languages:** English and Polish
- **Updates** are installed from within the app

## Privacy

Watted does not collect data and has no telemetry. It connects to the internet to check for a new version and for features you turn on yourself, such as weather or the speed test. [Details](docs/privacy.md)

## For developers

C# and .NET 8 (WPF), with two small C++ components for the taskbar and file dragging. [How it works](docs/how-it-works.md) · [Building from source](docs/building.md) · [Changelog](CHANGELOG.md)

Bugs and suggestions can be reported in [Issues](https://github.com/KYOT8/Watted/issues/new/choose).

## Author

**Maciej Adamczyk (KYOTO)**

Sensor readings use [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) and the [PawnIO](https://pawnio.eu) driver. [All components](THIRD-PARTY-NOTICES.md)

[MIT](LICENSE) © 2026 Maciej Adamczyk (KYOTO)
