# Changelog

## 1.9.2
- CPU power limit range: from 10 W (laptop) / 30 W (desktop) up to at least 150 / 400 W, extended automatically for more powerful CPUs
- Author shown in the app, installer and license

## 1.9.1
- Power limit slider range adapts to the measured CPU power draw
- No more battery mentions on desktop PCs (mode descriptions, taskbar widget)

## 1.9.0
- Redesigned **Power modes** tab – every option in one place, plugged-in and battery settings switched with one button
- The power limit reacts 8× faster (measured every 250 ms, proportional controller)
- **Simple / Expert** switch under the settings button and an expert mode badge

## 1.8.0
- **Expert mode**: chart, CPU power limit in watts, min processor performance, turbo variants, energy preference (EPP)
- The power mode is set the same way as in Windows 11 Settings (visible in *System → Power*)

## 1.7.1
- Built-in uninstaller (`Watted.exe --uninstall`) – the Inno Setup uninstaller could be blocked by Smart App Control

## 1.7.0
- **Eco / Quiet / Balanced / Performance** modes that also work with a single Windows power plan
- New tab names: Readings, Power modes, Statistics

## 1.6.0
- Power tab: Windows power plans, power mode, screen timeout, sleep, automatic switching when plugging in
- Custom notification pop-up (independent of Do Not Disturb)

## 1.5.0
- Notifications with selectable types and thresholds
- Laptop battery health chart (only with statistics enabled)
- The close button exits the app unless the taskbar widget or tray icon is on; minimizing to the tray is opt-in

## 1.4.1
- The widget is attached to the taskbar – it no longer disappears when pressing the Windows key
- Bluetooth devices disappear when disconnected, refreshed every 5 s

## 1.4.0
- Bluetooth device batteries (icon and % also in the widget)
- Custom order of widget values

## 1.3.1
- Fixed-width widget – it no longer moves when numbers change

## 1.3.0
- Taskbar widget with extensive customization
- Statistics (history) – optional, off by default
- English version
- Code signing support in the build script and GitHub Actions

## 1.2.0
- Light / dark / system theme, tray icon with watts, more settings
- Battery section hidden on desktop PCs, empty fields hidden

## 1.1.0
- Faster startup and a smaller installer (49 MB instead of 63 MB)

## 1.0.0
- First version: power draw of the CPU, every graphics card and the rest of the system, temperature and load, 5-minute chart, laptop battery
- Inno Setup installer with automatic PawnIO driver installation
