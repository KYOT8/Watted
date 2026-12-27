# What Watted can do

[Back to the project page](../README.md) · [Polski](features.pl.md)

## Appearance
Fifteen sections in five groups, laid out the way things are on the screen: Theme, Taskbar, Start and desktop, Screen, Windows. Every change shows a **Save / Revert** bar.

- **Sets** – taskbar, Start menu, colors, wallpaper, widgets and the volume bar matched to each other: Watted, Graphite, Night waves, Forest, Paper, Black, Calm and Plain Windows. You choose which parts to change, one button brings back the look from before, and your own looks can be saved, exported and imported
- **Style and colors** – Orange, Graphite, Navy, Forest or Light for the window, widgets, panels and the volume bar, with your own accent color if you like. The same light or dark mode and accent can go to Windows too. **Dark mode on a schedule**, transparency and animations are in the same place
- **Taskbar shape** – standard, **floating** (rounded, with a gap from the edge), **island** (a background just under the icons, the clock separate on the right) or **dock**: one rectangle in the middle of the screen that grows with the number of icons. Rounding and gap are adjustable, on all monitors. It is the real Windows taskbar, and it goes back to normal the moment Watted closes. Windows 10 and Windows on ARM have standard and floating
- **Icons and buttons** – icons left or centered, search, Task View and Widgets buttons, auto-hide, badges, button combining, "End task" in the right-click menu. **Start button** (Windows 11): Watted, grid, ring, spark, hexagon, orbit, a letter or your own image
- **Clock and tray** (Windows 11) – Watted's own network, volume, battery and clock inside the taskbar, with optional ping, network speed, the next calendar event and notifications, in your own order; app icons stay real
- **Watted readings** – values you pick (total, CPU, GPU, temperatures, load, battery, Bluetooth devices) on the taskbar, and a tray icon with the current watts
- **File shelf** – drag a file towards the taskbar and a shelf slides out. Files wait there until you pull them out in another folder or program, one by one or all at once. They stay in their folders until then
- **Start menu** (Windows 11) – dragged on a preview: order and hiding of parts, size, place on the screen, corners, background, icons and tiles. Five layouts to start from. The search window can follow the same look
- **Wallpaper and icons** – wallpaper with a preview of its fit, desktop icons
- **Volume and brightness** – Watted's bar instead of the Windows one, with the song that's playing and its controls. While music plays, the level moves like a wave; the color is yours to pick or taken from the album cover. Five animations
- **In-game overlay** – power, temperature, load, battery and the **game's FPS** (DirectX 9-12, nothing injected into the game). Drag it anywhere or lock it so clicks pass through
- **OLED protection** – the taskbar, widgets and overlay shift by a few pixels every few minutes. Separately, after a chosen time without mouse or keyboard, the screen goes black with a clock that changes place. It stays off during videos, video calls, full-screen games and presentations
- **Windows and files** – classic right-click menu, file extensions, hidden files, compact view, where Explorer opens, snap layouts, shake to minimize
- **Watted window** – Mica, Acrylic or solid background, corners, spacing, interface size, side menu, start page, always on top
- **One-click restore** – Watted remembers every original Windows value before changing it, so you can bring them all back at once, also when uninstalling

## Desktop widgets
They lie under every window, snap to each other when you drag them, and rest while a window covers them, in full-screen games and when the screen is locked. Size, background and locking are shared.

- **Clock, calendar, weather, hardware, battery**
- **Folders** – Downloads or any other folder, up to eight widgets. Newest files first, the wheel scrolls to older ones. Click to open, drag files in and out as in Explorer
- **Shelf** – the same files as on the shelf above the taskbar
- **Pinned** – your own list of files, folders and programs, in your own order
- **Note, countdown, photo**

## Panels above the taskbar
Watted's tray icons and clock open them (Windows 11).

- **Quick settings** – Wi-Fi networks (connect with a password, Wi-Fi on/off), Bluetooth (on/off, connect and disconnect headphones and speakers), sound output, volume, brightness, dark mode and power mode
- **Calendar** – events from Google, Outlook, iCloud or any other private iCal address, or an .ics file. Read-only, without signing in

## First screen: your computer
- **A 3D model built from detected parts** – a laptop, desktop or mini PC is recognized automatically, and inside is what's really there: the processor (or several), integrated graphics, up to four graphics cards, memory sticks, every NVMe, SSD and hard drive, fans, battery, external drives and an external graphics card. Turn it with the mouse, scroll to zoom
- **It shows real readings** – parts get warmer in color with temperature, the battery and memory are filled as much as they really are, and the numbers are right next to them
- **A laptop** has its keyboard in place; it rises when you point at it and shows the parts underneath (in View: on hover, always or never). The screen says what the chart is, and shows a part's own chart when you point at that part
- **Click a part** for everything about it: temperature and power over time, load, clock speed, cores, graphics memory and driver, memory modules and free slots, battery wear, every fan. The big number opens the power chart, the computer's name opens Windows, displays and network
- **View** – on a desktop you choose the case (classic, fish tank, compact, open frame), air or liquid cooling and where the radiator is, because Windows can't tell. A **plain list** with live readings can replace the model
- **Drives** – SMART health (good / warning / bad), **bad sectors** (reallocated, pending, unreadable), uncorrectable and cable errors, temperature, SSD life left, data written and power-on hours; for NVMe also media errors, spare cells and unsafe shutdowns
- If the sensor library can't read the CPU, Watted falls back to Windows' own counters (power, load and temperature without a driver)

## Readings
- **CPU** – package power (and, when the sensor exists, cores and integrated graphics separately), temperature and load
- **Every graphics card separately** – NVIDIA, AMD Radeon, Intel Arc and integrated graphics, including several at once (e.g. a laptop with iGPU + GeForce)
- **Rest of the system** (display, storage, Wi-Fi…) – on a laptop running on battery, as an estimate: battery drain minus CPU and GPU
- **Total power** in a big number on the first screen and in the header of every page
- **Laptop battery** – health in % and Wh, cycle count, charge level, charge/discharge rate and estimated time
- **Bluetooth device batteries** – mouse, keyboard, headset, gamepad; they disappear when the device disconnects

Everything is detected automatically, without a list of supported models. When a sensor can't be read, Watted
shows "no data" instead of zeros, and a desktop PC doesn't show a battery section at all.

## Power
- **Eco / Quiet / Balanced / Performance** – one click sets Windows: the power mode (also shown in Windows Settings), max processor performance and turbo. Works even on laptops where Windows offers a single power plan
- **Automatic mode switching** when plugging in and unplugging (laptops)
- **Screen and sleep** – when to turn off the display and put the PC to sleep
- **CPU power limit in watts** (advanced option) – e.g. "no more than 25 W"; Watted enforces it every 250 ms
- **Windows power plans** (advanced option) – switch plans, add hidden built-in plans and delete your own
- **Screen brightness and quick actions** – brightness slider (laptop screen), turn off screen, lock, sleep, hibernate
- **App rules** (advanced option) – e.g. "when `cs2.exe` is running, switch to Performance"; the previous mode comes back when the program closes

## Tests (module)
Sections in two groups, performance and hardware, in a list on the side. Results in standard units (no made-up points), each with the change since your previous test:
- **Stability** – processor, AVX (AVX-512), cache, RAM and the graphics card at the same time or separately, from 1 minute to no limit. Every calculation result is checked, so an unstable overclock, too low voltage or bad memory shows up as an error, not just as a crash. Live temperature, power and clock charts, a performance drop indicator (throttling) and an automatic stop at the temperature you set
- **Processor** – file compression, AES encryption, SHA-256, FP64 and integer speed on one core and on all cores, and how many times faster all cores are than one. **Each core separately** runs checked calculations pinned to every physical core in turn and shows a core that makes errors (e.g. too aggressive undervolting) or is clearly slower than the rest; P- and E-cores are compared separately
- **RAM** – read, write, copy and latency, compared with the theoretical bandwidth of DDR4 / DDR5 and of your own memory
- **Graphics** – FP32 / FP64 compute power and graphics memory bandwidth through DirectX 11, as a percentage of your card's specification and next to similar cards (manufacturer data). It runs in a separate process, so even a driver error doesn't close Watted
- **Disk** – large and small file reads and writes like CrystalDiskMark (SEQ1M Q8T1, SEQ1M Q1T1, RND4K Q32T1, RND4K Q1T1), bypassing the Windows cache; the drive model and type (NVMe / SATA / HDD) are detected automatically and compared with typical drives. The test file is always deleted
- **Monitor** – full-screen patterns: dead and stuck pixels, backlight uniformity, gradients, black and white steps, sharpness and motion (smearing) with animation smoothness
- **Keyboard and mouse** – every key lights up on a full keyboard layout (Win and Print Screen included), most keys at once, mouse buttons and wheel, double clicks and the mouse polling rate
- **Sound** – left / right / both channels and a 20 Hz - 20 kHz sweep with output selection; live microphone level, 5-second recording and playback
- **Battery** – real battery life at your current use (average drain and how long a full battery lasts) and the Windows battery report
- **Hardware report** – specs, sensors, drives, battery and test results in one HTML or PDF file, or as text to paste

## Tools (module)
A list on the side in four groups: Windows, Files, Programs and Internet.
- **Startup programs** – what opens with Windows and how much it slows the start down (measured by Windows), with a switch for each – the same one as in Task Manager
- **Right-click menu** – hide items added by programs and by Windows; the programs themselves stay, and every item can be brought back
- **Cleanup with a preview** – temporary files, Windows update downloads, Delivery Optimization, error reports, memory dumps, shader caches, browser caches and the Recycle Bin. You see the size and the largest files first; files in use and anything outside these folders stay
- **Disk space** – which folders take the most (click to go deeper) and the largest files; read-only
- **Duplicate files** – found by contents, not just by name; one copy always stays and the rest goes to the Recycle Bin
- **Privacy** – 16 switches: ads, suggestions, web results in search, activity history, typing data, Recall, Copilot, diagnostic data. Watted keeps the previous values – turning a switch off restores exactly what was there
- **Apps** – remove Windows extras (news, weather, games, partner apps…), system parts are protected, and every removed app can be reinstalled from the Store with one click
- **Program updates** – a list from winget (built into Windows), updated one at a time or all together without installer windows
- **Internet speed** – ping and jitter, then download and upload measured against the nearest Cloudflare server (several connections at once, live values and a chart); the last results are kept
- **Ping** – to the router, 1.1.1.1, google.com or any address, with a live chart, jitter and packet loss
- **DNS** – Cloudflare, Google, Quad9, AdGuard, OpenDNS or automatic, with a measurement of which one answers fastest for you
- **Connection** – every active network adapter (link speed, IPv4 / IPv6, gateway, DNS, MAC) and Wi-Fi details (signal in dBm, band and channel, standard, link speed)

## Statistics (optional, off by default)
- Per-minute averages, daily, weekly and monthly charts, energy in kWh
- On laptops: **battery health over time** (a battery wear chart)
- CSV export formatted for Excel, keep data for 7 / 30 / 90 days or forever

## Notifications (optional)
- Low Bluetooth device battery, low or fully charged laptop battery, high CPU, GPU and drive temperature, high total power draw, a stopped fan, worse drive health, low disk space, charger plugged in / unplugged, yesterday's summary (energy and time of use), a new Watted version
- Each type is enabled separately with its own threshold; a notification appears once when the threshold is crossed
- Watted's own pop-up in the corner of the screen or a regular Windows notification

## Comfort
- English and Polish
- Start with Windows, run in the background next to the clock
- Keyboard shortcuts anywhere in Windows: **Ctrl+Alt+W** show/hide, **Ctrl+Alt+O** overlay, **Ctrl+Alt+P** next power mode; in the window **Ctrl+1…6** switch pages, **Ctrl+,** opens settings
- **One-click update** from GitHub, checked before installing, with the same modules
- Settings export / import / reset, diagnostic info for bug reports
- Event log of the session (advanced option): mode changes, app rules, charger, sleep and resume
- With the window hidden, readings come less often, and with the screen off almost never

## Advanced options

Turn on **Settings → More options → Show advanced options** for the tools most people don't need:

- CPU power limit in watts
- Min processor performance, turbo variants and the energy preference (EPP)
- Windows power plan list
- App rules and the event log of the session

**How does the watt limit work?** Windows has no "max X W" setting, so every 250 ms Watted compares the CPU's
power draw with the limit and adjusts its max performance on the fly (a proportional controller). The range
adapts to the hardware: from 10 W on laptops and 30 W on desktops, up to at least 150 / 400 W, and higher for
more powerful CPUs. The limit works while Watted is running – when the app closes, the previous settings are
restored. A limit set in the BIOS (PL1/PPT, ECO mode) is more precise; Watted's advantage is that you can change
it instantly, without a restart.
