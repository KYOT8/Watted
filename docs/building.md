# Building Watted

[Back to the project page](../README.md) · [Polski](building.pl.md)

All you need is Windows 10/11 and PowerShell – the script installs the .NET 8 SDK if it's missing:

```powershell
git clone https://github.com/KYOT8/Watted.git
cd Watted
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
```

The output goes to `dist\`: the installer `Watted-Setup-x.y.z.exe`, the portable `.zip` and the modules
(`Watted.Module.*.dll` + `modules.json`) – add these to the GitHub release so in-app module downloads work.
The app alone, without the installer: `build.bat`.

**New release:** change `<Version>` in the four `.csproj` files, then `git tag vX.Y.Z && git push --tags` –
GitHub Actions builds everything and publishes the files under Releases.

The C++ parts are already built in `Assets`, so the script doesn't need a C++ compiler. To rebuild them, run `build.sh` in their folders (the only requirement is Zig: `pip install ziglang==0.17.1`).

## Project structure

```
Core/        sensors (LibreHardwareMonitor + Windows fallback), battery, Bluetooth devices, power plans,
             computer specs, taskbar shape, Windows tweaks, statistics, notifications, autostart,
             PawnIO, quick actions, updates, uninstaller, PL/EN texts
Core/Modules/ module system: loading, downloading from the release (SHA-256), removal
UI/          view models, charts, taskbar widget, on-screen overlay, tray icon, power modes,
             personalization, specs, themes and app look
modules/Tests/ Tests module: stability, CPU, RAM, DirectX 11 graphics (separate process), disk, monitor,
             keyboard and mouse, sound, battery, hardware report
modules/Tools/ Tools module: startup programs, right-click menu, privacy, cleanup, disk space, duplicates,
             apps, program updates, internet speed and ping, DNS, connection
native/start/ the library that arranges the Start menu and the taskbar (C++); built into Assets/Watted.Start.dll
native/shelf/ the file shelf and widgets with files (C++); built into Assets/Watted.Shelf.exe
installer/Setup/ the installer: step-by-step pages with animations, (i) bubbles, component choice with dependencies, install with rollback
scripts/     build.ps1 – full build (exe, zip, installer, optional signing); pack/ – packs files for the installer
.github/     GitHub Actions and issue templates
```

## Code signing

`scripts\build.ps1` signs `Watted.exe`, the installer and the uninstaller when you provide a certificate
(`-SignThumbprint`, or `-SignPfx` + `-SignPassword`). In GitHub Actions this uses repository secrets; a step for
free signing by [SignPath Foundation](https://signpath.org) for open-source projects is prepared as well.
Details: [CODE_SIGNING_POLICY.md](../CODE_SIGNING_POLICY.md).
