# Third-party notices

Watted uses the following projects. Many thanks to their authors.

| Component | License | Source |
|---|---|---|
| LibreHardwareMonitorLib 0.9.6 | Mozilla Public License 2.0 | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor |
| HidSharp (LibreHardwareMonitorLib dependency) | Apache License 2.0 | https://www.zer7.com/software/hidsharp |
| RAMSPDToolkit-NDD (LibreHardwareMonitorLib dependency) | Mozilla Public License 2.0 | https://github.com/Blacktempel/RAMSPDToolkit |
| DiskInfoToolkit (LibreHardwareMonitorLib dependency) | Mozilla Public License 2.0 | https://github.com/Blacktempel/DiskInfoToolkit |
| BlackSharp.Core (dependency of the above) | Mozilla Public License 2.0 | https://github.com/Blacktempel/BlackSharp |
| Mono.Posix.NETStandard (indirect dependency) | MIT | https://github.com/mono/mono |
| .NET 8 Runtime, WPF, Windows Forms, System.Management, System.IO.Ports, System.CodeDom | MIT | https://github.com/dotnet |
| libc++, compiler-rt (part of Watted.Start.dll and Watted.Shelf.exe) | Apache License 2.0 with LLVM Exceptions | https://llvm.org |
| MinGW-w64 runtime (part of Watted.Start.dll and Watted.Shelf.exe) | Zope Public License 2.1 / public domain | https://www.mingw-w64.org |
| PawnIO (driver, bundled installer) | GPL-2.0-or-later with an exception for programs using the IOCTL interface | https://github.com/namazso/PawnIO · https://pawnio.eu |

Weather in the desktop widget: data by [Open-Meteo.com](https://open-meteo.com), licensed under CC BY 4.0
(requested only after the user picks a city).

The icons in the user interface come from Windows system fonts (Segoe Fluent Icons / Segoe MDL2 Assets) and are
not bundled with the app.

The MPL-2.0 libraries are used unmodified, as NuGet packages; their source code is available at the addresses above.

## PawnIO

The Watted installer and portable version include the **unmodified, official, digitally signed** `PawnIO_setup.exe`
installer by namazso, downloaded from https://github.com/namazso/PawnIO.Setup/releases. It is a separate program,
run only with the user's consent (an option in the installer or a button in the app). Driver source code:
https://github.com/namazso/PawnIO.

The PawnIO driver is **not removed** together with Watted, because other programs (e.g. FanControl,
LibreHardwareMonitor) may use it. It can be uninstalled separately in *Settings → Apps*.
