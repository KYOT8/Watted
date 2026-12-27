# How Watted works

[Back to the project page](../README.md) · [Polski](how-it-works.pl.md)

Watted is a native Windows app written in **C# / .NET 8 (WPF)**. The main building blocks:

| Area | Solution |
|---|---|
| CPU / GPU power, temperature and load | [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) – RAPL (Intel), SMU (AMD) and graphics driver sensors |
| Access to CPU registers | The [PawnIO](https://pawnio.eu) driver (a modern, signed successor to WinRing0) |
| Laptop battery | `IOCTL_BATTERY_*` via SetupAPI, with a WMI `root\wmi` fallback, plus `GetSystemPowerStatus` |
| Bluetooth device batteries | PnP device properties (`DEVPKEY` battery level and connection state), read every 5 s |
| Power modes and plans | `powrprof.dll`: `PowerSetActiveScheme`, `PowerRead/WriteAC/DCValueIndex`, `PowerSetUserConfiguredAC/DCPowerMode` (Windows 11 power mode), `PowerSetActiveOverlayScheme` (older versions) |
| Taskbar on Windows 11 | The same small library as for the Start menu, loaded by Windows into Explorer through the documented XAML diagnostics API (`InitializeXamlDiagnosticsEx`); it moves the taskbar elements and shows pictures drawn by Watted from shared memory. It lets go of the taskbar as soon as Watted ends, also after a crash |
| Tray icon and notifications | `NotifyIcon` (Windows Forms) with a drawn icon, a custom WPF notification pop-up |
| Start with Windows | A Task Scheduler task (starts elevated without a UAC prompt, also on battery) |
| Computer specs | WMI (`Win32_*`, `MSFT_PhysicalDisk`, `WmiMonitorID`), the registry and display APIs – read once, in the background |
| Computer model | Its own polygon drawing in WPF, without a 3D engine or textures; the layout is computed from the hardware list and redrawn only on changes |
| CPU fallback | Windows "Energy Meter" counters (RAPL), `GetSystemTimes` and the ACPI thermal zone – no driver needed |
| Taskbar on Windows 10 | A window region (`SetWindowRgn`) for the floating shape and a small WPF window for the widget |
| Windows tweaks | Per-user registry settings with `WM_SETTINGCHANGE`, `SystemParametersInfo`, `SHAppBarMessage`; original values are stored for one-click restore |
| Desktop widgets | WPF windows that belong to the desktop window and always stay below other windows; no timers while covered |
| Widgets with files and the file shelf | A separate small C++ program without administrator rights (`native/shelf`), because Windows does not let files be dragged between Explorer and administrator windows. It uses OLE drag and drop, and dropping into a folder is left to Explorer's own code. It runs only while one of them is on and ends together with Watted |
| Volume and brightness bar | `RegisterHotKey` for the volume keys, power notifications and `SetWinEventHook` for brightness (the Windows bar is hidden only when brightness or volume caused it), Core Audio for the level, Windows media controls (`GlobalSystemMediaTransportControls`) for music |
| Startup programs and right-click menu | The same registry switches Task Manager and Windows use (`StartupApproved`, `Shell Extensions\Blocked`); startup cost comes from the reports Windows writes itself |
| Window background | DWM system backdrop (Mica / Acrylic) on Windows 11 22H2+ |
| Statistics | Local CSV files in `%AppData%\Watted\history` |
| Installer | Watted's own: WPF on .NET Framework 4.7.2 (built into every Windows 10/11, so it starts instantly), files packed with LZMS from the Windows Compression API and checked with SHA-256, replaced atomically with rollback; component dependencies (Tests → PawnIO), PawnIO installed only when missing; uninstalling is handled by Watted itself (`Watted.exe --uninstall`) |
| Builds and releases | PowerShell (`scripts/build.ps1`) and GitHub Actions – a `v*` tag builds the installer, the portable version and a release |

The app is published as a single `Watted.exe` (self-contained, no .NET install needed, code compiled ahead of time with ReadyToRun)
without file compression – so it starts fast and uses little CPU, while the download size is reduced by the installer's LZMS compression.
Pages and modules are created only when first opened, slow Windows counters are prepared in the background, and memory the hidden
window doesn't need is given back to Windows.

## Measurement accuracy

- CPU and GPU power comes from the chips' own sensors. It measures the chip, not the wall socket – the power
  supply, motherboard, RAM, drives and fans are not included.
- On a desktop, "Total" is CPU + GPU. On a laptop running on battery, it's the real power drawn by the whole
  computer from the battery.
- Some batteries update their reading only every few seconds, so "rest of the system" may lag behind.
